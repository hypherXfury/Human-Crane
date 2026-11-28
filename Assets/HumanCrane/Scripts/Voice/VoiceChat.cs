using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Proximity voice chat + walkie-talkies, sent over the existing Netcode connection
    /// (no extra packages, accounts or services; works on LAN / direct IP like the rest of the game).
    ///
    /// Pipeline
    ///   microphone -> 16 kHz mono -> voice activation or push-to-talk -> IMA-ADPCM (~64 kbit/s, only while talking)
    ///   -> named message to the host -> the host relays it ONLY to players who can hear it:
    ///        proximity voice: listeners within range;   walkie-talkie (hold T): everyone
    ///   -> each listener plays it on a 3D AudioSource at the talker's head and/or a crackly 2D radio.
    ///
    /// Created automatically when the game starts; nothing to set up. To change the inspector values below,
    /// add a VoiceChat component to any scene object (e.g. the NetworkManager) and the automatic one is skipped.
    /// Player settings (mic, mode, volumes) live in the Esc menu and are saved in PlayerPrefs.
    /// </summary>
    [DefaultExecutionOrder(-40)]
    public class VoiceChat : MonoBehaviour
    {
        public const int SampleRate = 16000;
        /// <summary>Highest voice / walkie-talkie volume setting (2 = 200%, a +6 dB boost with a limiter).</summary>
        public const float MaxVolume = 2f;
        const float DefaultVoiceVolume = 1.5f;
        const float DefaultRadioVolume = 1.25f;
        public const int FrameSamples = SampleRate / 50;      // 20 ms analysis frame
        public const int MaxPacketSamples = FrameSamples * 2; // 40 ms per network packet (25 packets/s while talking)

        const int HeaderBytes = 8;                            // flags, sequence, ADPCM state (3), sample count
        const string UpMessage = "HumanCrane.Voice.Up";       // talker -> host
        const string DownMessage = "HumanCrane.Voice.Down";   // host -> listeners
        const string Prefs = "HumanCrane.Voice.";
        const int MaxPacketsPerSecond = 60;                   // host-side flood guard (normal is 25)

        public enum MicMode : byte
        {
            VoiceActivated,
            PushToTalk
        }

        [Flags]
        enum PacketFlags : byte
        {
            None = 0,
            Radio = 1, // sent over the walkie-talkie
            Start = 2, // first packet of a transmission
            End = 4    // last packet of a transmission
        }

        struct PacketHeader
        {
            public byte Flags;
            public ushort Sequence;
            public short Predictor;
            public byte Index;
            public ushort Samples;
        }

        struct RateWindow
        {
            public float Start;
            public int Count;
        }

        public static VoiceChat Instance { get; private set; }

        [Header("Proximity voice")]
        [Tooltip("Players further apart than this (m) can't hear each other without the walkie-talkie.")]
        [SerializeField] float proximityRange = 25f;
        [Tooltip("Voices are at full volume up to this distance (m) from your camera, then fade out toward the proximity range. " +
                 "The camera sits ~7 m behind your player, so this keeps nearby teammates at full volume.")]
        [SerializeField] float fullVolumeDistance = 8f;
        [Tooltip("Extra range (m) the host still relays proximity voice for (your camera sits behind your player).")]
        [SerializeField] float relayMargin = 8f;
        [Tooltip("Muffle voices when a wall / platform is between the talker and your camera.")]
        [SerializeField] bool occlusion = true;
        [SerializeField, Range(0f, 1f)] float occlusionStrength = 0.75f;

        [Header("Walkie-talkie")]
        [Tooltip("Max range (m) of the walkie-talkie. 0 = the whole map.")]
        [SerializeField] float radioRange = 0f;
        [Tooltip("Radio loudness when the talker stands right next to you (you also hear them directly).")]
        [SerializeField, Range(0f, 1f)] float radioNearbyVolume = 0.4f;
        [Tooltip("Give every worker a visible walkie-talkie (raised to the mouth while transmitting).")]
        [SerializeField] bool showWalkieTalkies = true;

        [Header("Voice activation")]
        [Tooltip("Seconds the mic stays open after you stop talking, so word endings are not cut off.")]
        [SerializeField] float activationHoldTime = 0.45f;

        [Header("Playback")]
        [Tooltip("Jitter buffer (ms). Higher = smoother over bad connections, but more delay.")]
        [SerializeField, Range(40, 300)] int jitterBufferMs = 100;
        [Tooltip("If playback falls further behind than this (ms), old audio is skipped.")]
        [SerializeField, Range(200, 1000)] int maxLatencyMs = 400;

        public float ProximityRange => proximityRange;
        public float FullVolumeDistance => fullVolumeDistance;
        public bool Occlusion => occlusion;
        public float OcclusionStrength => occlusionStrength;
        public int JitterBufferMs => jitterBufferMs;
        public int MaxLatencyMs => maxLatencyMs;

        // ------------------------------------------------------------------ player settings (saved)

        MicMode mode;
        bool muted;
        string deviceName; // null = system default
        float sensitivity;
        float thresholdRms;
        float micGain;
        float voiceVolume;
        float radioVolume;
        bool micTest;

        public MicMode Mode
        {
            get => mode;
            set { mode = value; PlayerPrefs.SetInt(Prefs + "Mode", (int)value); }
        }

        public bool Muted
        {
            get => muted;
            set { muted = value; PlayerPrefs.SetInt(Prefs + "Muted", value ? 1 : 0); }
        }

        /// <summary>Voice-activation threshold on the 0..1 level-meter scale (-60..0 dBFS).</summary>
        public float Sensitivity
        {
            get => sensitivity;
            set
            {
                sensitivity = Mathf.Clamp01(value);
                thresholdRms = MeterToRms(sensitivity);
                PlayerPrefs.SetFloat(Prefs + "Sensitivity", sensitivity);
            }
        }

        public float MicGain
        {
            get => micGain;
            set { micGain = Mathf.Clamp(value, 0.25f, 4f); PlayerPrefs.SetFloat(Prefs + "MicGain", micGain); }
        }

        /// <summary>0..<see cref="MaxVolume"/>. Above 1 the voice is boosted.</summary>
        public float VoiceVolume
        {
            get => voiceVolume;
            set { voiceVolume = Mathf.Clamp(value, 0f, MaxVolume); PlayerPrefs.SetFloat(Prefs + "VoiceLevel", voiceVolume); }
        }

        /// <summary>0..<see cref="MaxVolume"/>. Above 1 the walkie-talkie is boosted.</summary>
        public float RadioVolume
        {
            get => radioVolume;
            set { radioVolume = Mathf.Clamp(value, 0f, MaxVolume); PlayerPrefs.SetFloat(Prefs + "RadioLevel", radioVolume); }
        }

        /// <summary>Hear your own mic (as the others hear it) to check levels and the radio sound.</summary>
        public bool MicTest
        {
            get => micTest;
            set
            {
                micTest = value;
                if (!value && loopback != null)
                {
                    Destroy(loopback.gameObject);
                    loopback = null;
                }
            }
        }

        public string DeviceLabel => string.IsNullOrEmpty(deviceName) ? "Default microphone" : deviceName;

        /// <summary>Default -> each device -> default.</summary>
        public void CycleDevice()
        {
            RefreshDevices();
            int index = string.IsNullOrEmpty(deviceName) ? -1 : Array.IndexOf(devices, deviceName);
            index++;
            deviceName = index < devices.Length ? devices[index] : null;
            PlayerPrefs.SetString(Prefs + "Device", deviceName ?? "");
        }

        // ------------------------------------------------------------------ state for HUD / visuals

        public bool HasMicrophone => devices.Length > 0;
        /// <summary>Human-readable microphone problem, or null.</summary>
        public string MicStatus { get; private set; }
        /// <summary>Your mic level on a 0..1 meter scale (-60..0 dBFS).</summary>
        public float LocalLevel { get; private set; }
        /// <summary>You are sending voice right now (proximity or radio).</summary>
        public bool LocalTalking { get; private set; }
        /// <summary>You are sending over the walkie-talkie right now.</summary>
        public bool LocalRadio { get; private set; }
        public bool SessionActive { get; private set; }

        // ------------------------------------------------------------------ capture

        string[] devices = new string[0];
        float nextDeviceRefresh;
        AudioClip micClip;
        bool micRunning;
        string micDeviceArg;   // what was passed to Microphone.* (null = default)
        string micDeviceInUse; // the setting it was started for
        float micRetryTime;
        int micRate;
        int micReadPos;
        int micChunk;
        float[] micChunkBuffer;
        Biquad antiAlias;
        Biquad highPass;
        double resampleStep;
        double resamplePos;
        float resamplePrev;

        readonly float[] frame = new float[FrameSamples];
        int frameFill;
        readonly float[] preRoll = new float[FrameSamples];
        bool hasPreRoll;
        int activationHoldFrames;

        bool radioHeld;
        bool pttHeld;

        // ------------------------------------------------------------------ sending

        readonly float[] packet = new float[MaxPacketSamples];
        int packetFill;
        bool packetRadio;
        bool packetStart;
        bool transmitting;
        ushort sequence;
        ImaAdpcm.State encoder;
        readonly byte[] encodeBuffer = new byte[ImaAdpcm.EncodedSize(MaxPacketSamples)];

        // ------------------------------------------------------------------ network / receiving

        CustomMessagingManager registeredMessaging;
        readonly List<ulong> recipients = new List<ulong>(4);
        readonly Dictionary<ulong, RateWindow> rateWindows = new Dictionary<ulong, RateWindow>();
        readonly byte[] relayPayload = new byte[ImaAdpcm.EncodedSize(MaxPacketSamples)];
        readonly byte[] downPayload = new byte[ImaAdpcm.EncodedSize(MaxPacketSamples)];
        readonly float[] decoded = new float[MaxPacketSamples];
        readonly Dictionary<ulong, VoiceSpeaker> speakers = new Dictionary<ulong, VoiceSpeaker>();
        readonly List<ulong> staleSpeakers = new List<ulong>();
        VoiceSpeaker loopback;

        // ================================================================== lifecycle

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoCreate()
        {
            if (Instance != null) return; // a VoiceChat placed in the scene wins
            var go = new GameObject("[VoiceChat]");
            DontDestroyOnLoad(go);
            go.AddComponent<VoiceChat>();
        }

        void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(this);
                return;
            }
            Instance = this;
            LoadSettings();
            RefreshDevices();
        }

        void OnDestroy()
        {
            if (Instance != this) return;
            Teardown();
            Instance = null;
        }

        void LoadSettings()
        {
            mode = (MicMode)PlayerPrefs.GetInt(Prefs + "Mode", (int)MicMode.VoiceActivated);
            muted = PlayerPrefs.GetInt(Prefs + "Muted", 0) == 1;
            string savedDevice = PlayerPrefs.GetString(Prefs + "Device", "");
            deviceName = string.IsNullOrEmpty(savedDevice) ? null : savedDevice;
            sensitivity = Mathf.Clamp01(PlayerPrefs.GetFloat(Prefs + "Sensitivity", 0.42f)); // about -35 dBFS
            thresholdRms = MeterToRms(sensitivity);
            micGain = Mathf.Clamp(PlayerPrefs.GetFloat(Prefs + "MicGain", 1f), 0.25f, 4f);
            // New keys (0..200%): the louder defaults also reach players who saved the old 0..100% sliders.
            voiceVolume = Mathf.Clamp(PlayerPrefs.GetFloat(Prefs + "VoiceLevel", DefaultVoiceVolume), 0f, MaxVolume);
            radioVolume = Mathf.Clamp(PlayerPrefs.GetFloat(Prefs + "RadioLevel", DefaultRadioVolume), 0f, MaxVolume);
        }

        void RefreshDevices()
        {
            devices = Microphone.devices ?? new string[0];
        }

        static bool IsSessionActive(NetworkManager nm)
        {
            return nm != null && nm.IsListening && !nm.ShutdownInProgress && (nm.IsServer || nm.IsConnectedClient);
        }

        void Update()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (IsSessionActive(nm))
            {
                EnsureHandlers(nm);
                SessionActive = true;
            }
            else if (SessionActive || registeredMessaging != null)
            {
                Teardown();
            }

            PlayerController local = SessionActive ? PlayerController.Local : null;
            LocalInput input = LocalInput.Instance;

            if (SessionActive && input.VoiceMutePressed)
            {
                Muted = !Muted;
                GameHUD.Toast(muted ? "Microphone muted  [M]" : "Microphone on", muted ? new Color(1f, 0.6f, 0.4f) : new Color(0.45f, 1f, 0.5f));
            }

            bool radioNow = local != null && !muted && input.RadioHeld;
            if (radioNow != radioHeld) FeedbackFX.PlayRadioKey(radioNow);
            radioHeld = radioNow;
            pttHeld = input.PushToTalkHeld;

            if (Time.unscaledTime >= nextDeviceRefresh)
            {
                RefreshDevices();
                nextDeviceRefresh = Time.unscaledTime + 3f;
            }

            bool wantMic = SessionActive && HasMicrophone && (micTest || (local != null && !muted));
            if (wantMic) UpdateMic();
            else if (micRunning) StopMic();

            if (!SessionActive) MicStatus = null;
            else if (!HasMicrophone) MicStatus = "No microphone found";

            LocalLevel = Mathf.MoveTowards(LocalLevel, 0f, Time.unscaledDeltaTime * 1.2f);
            MaintainPlayers();
            GameAudio.UpdateDucking(AnyoneAudible(), Time.unscaledDeltaTime);
        }

        /// <summary>True while a teammate's voice (or your mic test) is playing here: game sounds duck for it.</summary>
        bool AnyoneAudible()
        {
            if (loopback != null && loopback.IsTalking) return true;
            foreach (VoiceSpeaker speaker in speakers.Values)
            {
                if (speaker != null && speaker.IsTalking) return true;
            }
            return false;
        }

        void Teardown()
        {
            EndTransmission();
            StopMic();

            if (registeredMessaging != null)
            {
                try
                {
                    registeredMessaging.UnregisterNamedMessageHandler(UpMessage);
                    registeredMessaging.UnregisterNamedMessageHandler(DownMessage);
                }
                catch (Exception)
                {
                    // The manager is already shut down; nothing left to unregister.
                }
                registeredMessaging = null;
            }

            foreach (VoiceSpeaker speaker in speakers.Values)
            {
                if (speaker != null) Destroy(speaker.gameObject);
            }
            speakers.Clear();
            rateWindows.Clear();
            MicTest = false;

            radioHeld = false;
            LocalTalking = false;
            LocalRadio = false;
            SessionActive = false;
        }

        void EnsureHandlers(NetworkManager nm)
        {
            CustomMessagingManager messaging = nm.CustomMessagingManager;
            if (messaging == null || messaging == registeredMessaging) return;
            messaging.RegisterNamedMessageHandler(UpMessage, OnVoiceUp);
            messaging.RegisterNamedMessageHandler(DownMessage, OnVoiceDown);
            registeredMessaging = messaging;
        }

        void MaintainPlayers()
        {
            // Forget talkers whose player left (their voice objects were destroyed with the player).
            if (speakers.Count > 0)
            {
                staleSpeakers.Clear();
                foreach (KeyValuePair<ulong, VoiceSpeaker> pair in speakers)
                {
                    if (pair.Value == null) staleSpeakers.Add(pair.Key);
                }
                foreach (ulong id in staleSpeakers) speakers.Remove(id);
            }

            if (!showWalkieTalkies) return;
            foreach (PlayerController player in PlayerController.All)
            {
                if (player != null && player.GetComponent<PlayerWalkieTalkie>() == null) player.gameObject.AddComponent<PlayerWalkieTalkie>();
            }
        }

        // ================================================================== microphone

        void UpdateMic()
        {
            if (micRunning)
            {
                bool deviceChanged = micDeviceInUse != deviceName;
                bool lost = !Microphone.IsRecording(micDeviceArg);
                if (deviceChanged || lost)
                {
                    StopMic();
                    if (lost && !deviceChanged)
                    {
                        MicStatus = "Microphone disconnected";
                        micRetryTime = Time.unscaledTime + 2f;
                    }
                }
            }

            if (!micRunning)
            {
                if (Time.unscaledTime < micRetryTime) return;
                StartMic();
                if (!micRunning) return;
            }

            ReadMic();
        }

        void StartMic()
        {
            string device = deviceName;
            if (!string.IsNullOrEmpty(device) && Array.IndexOf(devices, device) < 0) device = null; // unplugged: use the default
            if (string.IsNullOrEmpty(device)) device = null;

            Microphone.GetDeviceCaps(device, out int minRate, out int maxRate);
            AudioClip clip = Microphone.Start(device, true, 1, ChooseCaptureRate(minRate, maxRate));
            if (clip == null)
            {
                MicStatus = "Could not open the microphone";
                micRetryTime = Time.unscaledTime + 3f;
                return;
            }

            micClip = clip;
            micDeviceArg = device;
            micDeviceInUse = deviceName;
            micRunning = true;
            MicStatus = null;
            micRate = clip.frequency;
            micReadPos = 0;

            // Read in ~10 ms chunks that divide the looping clip exactly, so a read never wraps around its end.
            int length = clip.samples;
            micChunk = length;
            for (int d = 100; d >= 1; d--)
            {
                if (length % d == 0)
                {
                    micChunk = length / d;
                    break;
                }
            }
            if (micChunkBuffer == null || micChunkBuffer.Length != micChunk) micChunkBuffer = new float[micChunk];

            antiAlias = micRate > SampleRate ? Biquad.LowPass(micRate, SampleRate * 0.45f) : null;
            highPass = Biquad.HighPass(SampleRate, 100f); // rumble, desk knocks, DC offset
            resampleStep = micRate / (double)SampleRate;
            resamplePos = 0.0;
            resamplePrev = 0f;
            frameFill = 0;
            hasPreRoll = false;
            activationHoldFrames = 0;
        }

        static int ChooseCaptureRate(int minRate, int maxRate)
        {
            if (minRate == 0 && maxRate == 0) return SampleRate; // the device accepts any rate
            if (SampleRate >= minRate && SampleRate <= maxRate) return SampleRate;
            int[] preferred = { 48000, 44100, 32000, 24000, 22050 };
            foreach (int rate in preferred)
            {
                if (rate >= minRate && rate <= maxRate) return rate;
            }
            return maxRate > 0 ? maxRate : SampleRate;
        }

        void StopMic()
        {
            if (micRunning) Microphone.End(micDeviceArg);
            micRunning = false;
            if (micClip != null)
            {
                Destroy(micClip);
                micClip = null;
            }
            frameFill = 0;
            EndTransmission();
        }

        void ReadMic()
        {
            int position = Microphone.GetPosition(micDeviceArg);
            int length = micClip.samples;
            if (position < 0 || position >= length) return;

            int available = position - micReadPos;
            if (available < 0) available += length;
            if (available > length / 2)
            {
                // Long hitch (loading, breakpoint): skip the stale audio instead of sending it late.
                micReadPos = position / micChunk * micChunk;
                return;
            }

            while (available >= micChunk)
            {
                micClip.GetData(micChunkBuffer, micReadPos);
                micReadPos += micChunk;
                if (micReadPos >= length) micReadPos = 0;
                available -= micChunk;
                for (int i = 0; i < micChunk; i++) PushCaptureSample(micChunkBuffer[i]);
            }
        }

        /// <summary>Converts from the device rate to 16 kHz (anti-alias low-pass + linear interpolation).</summary>
        void PushCaptureSample(float x)
        {
            if (micRate == SampleRate)
            {
                AddToFrame(x);
                return;
            }

            if (antiAlias != null) x = antiAlias.Process(x);
            while (resamplePos < 1.0)
            {
                AddToFrame(resamplePrev + (x - resamplePrev) * (float)resamplePos);
                resamplePos += resampleStep;
            }
            resamplePos -= 1.0;
            resamplePrev = x;
        }

        void AddToFrame(float x)
        {
            frame[frameFill++] = x;
            if (frameFill < FrameSamples) return;
            frameFill = 0;
            ProcessFrame();
        }

        void ProcessFrame()
        {
            float sum = 0f;
            for (int i = 0; i < FrameSamples; i++)
            {
                float x = highPass.Process(frame[i]) * micGain;
                x = x > 1f ? 1f : x < -1f ? -1f : x;
                frame[i] = x;
                sum += x * x;
            }
            float rms = Mathf.Sqrt(sum / FrameSamples);
            LocalLevel = Mathf.Max(LocalLevel, LevelToMeter(rms));

            // Voice activation with a hold time so pauses between words don't chop the stream.
            bool loud = rms >= thresholdRms;
            if (loud) activationHoldFrames = Mathf.CeilToInt(activationHoldTime * 50f);
            else if (activationHoldFrames > 0) activationHoldFrames--;
            bool voiceActive = loud || activationHoldFrames > 0;

            bool canTalk = SessionActive && PlayerController.Local != null && !muted;
            bool radio = canTalk && radioHeld; // the walkie-talkie is push-to-talk and always sends while held
            bool voice = canTalk && (mode == MicMode.PushToTalk ? pttHeld : voiceActive);
            bool send = radio || voice;

            // Mic test: hear exactly what is sent (or everything while muted, to check the mic).
            if (micTest && (send || !canTalk)) Loopback.Receive(frame, FrameSamples, radio, false, !radio, 1f);

            if (send)
            {
                if (transmitting && radio != packetRadio) EndTransmission(); // switching proximity <-> radio
                if (!transmitting)
                {
                    transmitting = true;
                    packetRadio = radio;
                    packetStart = true;
                    // Voice activation triggers one frame late: also send the frame before, so the first syllable survives.
                    if (!radio && mode == MicMode.VoiceActivated && hasPreRoll) AppendToPacket(preRoll);
                }
                AppendToPacket(frame);
            }
            else
            {
                EndTransmission();
            }

            Array.Copy(frame, preRoll, FrameSamples);
            hasPreRoll = true;
            LocalTalking = transmitting;
            LocalRadio = transmitting && packetRadio;
        }

        VoiceSpeaker Loopback
        {
            get
            {
                if (loopback == null) loopback = VoiceSpeaker.Create(ulong.MaxValue, transform, false, this);
                return loopback;
            }
        }

        // ================================================================== sending (talker)

        void AppendToPacket(float[] source)
        {
            Array.Copy(source, 0, packet, packetFill, FrameSamples);
            packetFill += FrameSamples;
            if (packetFill >= MaxPacketSamples) FlushPacket(false);
        }

        void EndTransmission()
        {
            if (transmitting) FlushPacket(true);
            transmitting = false;
            packetFill = 0;
            LocalTalking = false;
            LocalRadio = false;
        }

        void FlushPacket(bool end)
        {
            int samples = packetFill;
            packetFill = 0;
            if (samples == 0 && !end) return;

            NetworkManager nm = NetworkManager.Singleton;
            if (!IsSessionActive(nm) || nm.CustomMessagingManager == null) return;

            var flags = PacketFlags.None;
            if (packetRadio) flags |= PacketFlags.Radio;
            if (packetStart) flags |= PacketFlags.Start;
            if (end) flags |= PacketFlags.End;
            packetStart = false;

            int bytes = ImaAdpcm.EncodedSize(samples);
            using (var writer = new FastBufferWriter(HeaderBytes + bytes, Allocator.Temp))
            {
                writer.WriteValueSafe((byte)flags);
                writer.WriteValueSafe(sequence++);
                writer.WriteValueSafe(encoder.Predictor); // the state this packet starts from (loss tolerant)
                writer.WriteValueSafe(encoder.Index);
                writer.WriteValueSafe((ushort)samples);
                if (bytes > 0)
                {
                    ImaAdpcm.Encode(packet, 0, samples, ref encoder, encodeBuffer, 0);
                    writer.WriteBytesSafe(encodeBuffer, bytes);
                }
                // On the host this is delivered locally (straight into OnVoiceUp).
                nm.CustomMessagingManager.SendNamedMessage(UpMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.UnreliableSequenced);
            }
        }

        // ================================================================== relay (host)

        void OnVoiceUp(ulong senderId, FastBufferReader reader)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return;
            if (!TryReadPacket(reader, relayPayload, out PacketHeader header)) return;

            PlayerController talker = PlayerController.FindByClientId(senderId);
            if (talker == null || !AllowPacket(senderId)) return;

            // Only send each packet to the players who can actually hear it.
            bool radio = (header.Flags & (byte)PacketFlags.Radio) != 0;
            Vector3 origin = talker.transform.position;
            float relayRange = proximityRange + relayMargin;
            recipients.Clear();
            IReadOnlyList<ulong> clients = nm.ConnectedClientsIds;
            for (int i = 0; i < clients.Count; i++)
            {
                ulong id = clients[i];
                if (id == senderId) continue;
                PlayerController listener = PlayerController.FindByClientId(id);
                float distance = listener != null ? Vector3.Distance(origin, listener.transform.position) : float.MaxValue;
                bool hears = distance <= relayRange || (radio && (radioRange <= 0f || distance <= radioRange));
                if (hears) recipients.Add(id);
            }
            if (recipients.Count == 0) return;

            int bytes = ImaAdpcm.EncodedSize(header.Samples);
            using (var writer = new FastBufferWriter(sizeof(ulong) + HeaderBytes + bytes, Allocator.Temp))
            {
                writer.WriteValueSafe(senderId);
                writer.WriteValueSafe(header.Flags);
                writer.WriteValueSafe(header.Sequence);
                writer.WriteValueSafe(header.Predictor);
                writer.WriteValueSafe(header.Index);
                writer.WriteValueSafe(header.Samples);
                if (bytes > 0) writer.WriteBytesSafe(relayPayload, bytes);
                // If the host itself is a recipient, Netcode delivers it locally (straight into OnVoiceDown).
                nm.CustomMessagingManager.SendNamedMessage(DownMessage, recipients, writer, NetworkDelivery.UnreliableSequenced);
            }
        }

        bool AllowPacket(ulong senderId)
        {
            float now = Time.unscaledTime;
            rateWindows.TryGetValue(senderId, out RateWindow window);
            if (now - window.Start >= 1f)
            {
                window.Start = now;
                window.Count = 0;
            }
            window.Count++;
            rateWindows[senderId] = window;
            return window.Count <= MaxPacketsPerSecond;
        }

        static bool TryReadPacket(FastBufferReader reader, byte[] payload, out PacketHeader header)
        {
            header = default;
            try
            {
                reader.ReadValueSafe(out byte flags);
                reader.ReadValueSafe(out ushort sequence);
                reader.ReadValueSafe(out short predictor);
                reader.ReadValueSafe(out byte index);
                reader.ReadValueSafe(out ushort samples);
                if (samples > MaxPacketSamples || index > ImaAdpcm.MaxIndex) return false;

                int bytes = ImaAdpcm.EncodedSize(samples);
                if (reader.Length - reader.Position < bytes) return false;
                if (bytes > 0) reader.ReadBytesSafe(ref payload, bytes);

                header = new PacketHeader { Flags = flags, Sequence = sequence, Predictor = predictor, Index = index, Samples = samples };
                return true;
            }
            catch (Exception)
            {
                return false; // malformed packet
            }
        }

        // ================================================================== receiving (listener)

        void OnVoiceDown(ulong senderId, FastBufferReader reader)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null) return;

            ulong talkerId;
            try
            {
                reader.ReadValueSafe(out talkerId);
            }
            catch (Exception)
            {
                return;
            }
            if (!TryReadPacket(reader, downPayload, out PacketHeader header)) return;
            if (talkerId == nm.LocalClientId) return;

            PlayerController talker = PlayerController.FindByClientId(talkerId);
            if (talker == null) return;

            int count = header.Samples;
            if (count > 0)
            {
                var state = new ImaAdpcm.State { Predictor = header.Predictor, Index = header.Index };
                ImaAdpcm.Decode(downPayload, 0, count, state, decoded, 0);
            }

            var flags = (PacketFlags)header.Flags;
            bool radio = (flags & PacketFlags.Radio) != 0;
            bool end = (flags & PacketFlags.End) != 0;

            // Radio packets are also heard through the air when the talker is close; the radio is quieter then.
            float distance = DistanceToLocalListener(talker.transform.position);
            bool hearDirect = !radio || distance <= proximityRange;
            float radioGain = Mathf.Lerp(radioNearbyVolume, 1f, Mathf.InverseLerp(fullVolumeDistance, proximityRange, distance));

            GetSpeaker(talker).Receive(decoded, count, radio, end, hearDirect, radioGain);
        }

        VoiceSpeaker GetSpeaker(PlayerController player)
        {
            ulong id = player.OwnerClientId;
            if (speakers.TryGetValue(id, out VoiceSpeaker speaker) && speaker != null && speaker.transform.parent == player.transform)
            {
                return speaker;
            }
            if (speaker != null) Destroy(speaker.gameObject);
            speaker = VoiceSpeaker.Create(id, player.transform, true, this);
            speakers[id] = speaker;
            return speaker;
        }

        static float DistanceToLocalListener(Vector3 position)
        {
            PlayerController local = PlayerController.Local;
            if (local != null) return Vector3.Distance(local.transform.position, position);
            Camera cam = Camera.main;
            return cam != null ? Vector3.Distance(cam.transform.position, position) : 0f;
        }

        // ================================================================== queries (HUD, walkie-talkie visuals)

        bool IsLocal(ulong clientId)
        {
            NetworkManager nm = NetworkManager.Singleton;
            return SessionActive && nm != null && clientId == nm.LocalClientId;
        }

        /// <summary>Is this player talking (as heard on this machine)?</summary>
        public bool IsTalking(ulong clientId)
        {
            if (IsLocal(clientId)) return LocalTalking;
            return speakers.TryGetValue(clientId, out VoiceSpeaker speaker) && speaker != null && speaker.IsTalking;
        }

        /// <summary>Is this player transmitting on the walkie-talkie?</summary>
        public bool IsOnRadio(ulong clientId)
        {
            if (IsLocal(clientId)) return LocalRadio;
            return speakers.TryGetValue(clientId, out VoiceSpeaker speaker) && speaker != null && speaker.IsOnRadio;
        }

        /// <summary>0..1 voice level of this player (for speaking indicators).</summary>
        public float GetLevel(ulong clientId)
        {
            if (IsLocal(clientId)) return LocalTalking ? LocalLevel : 0f;
            return speakers.TryGetValue(clientId, out VoiceSpeaker speaker) && speaker != null ? speaker.Level : 0f;
        }

        /// <summary>True if anyone other than <paramref name="clientId"/> is on the walkie-talkie right now.</summary>
        public bool IsRadioBusyExcept(ulong clientId)
        {
            if (LocalRadio && !IsLocal(clientId)) return true;
            foreach (KeyValuePair<ulong, VoiceSpeaker> pair in speakers)
            {
                if (pair.Key != clientId && pair.Value != null && pair.Value.IsOnRadio) return true;
            }
            return false;
        }

        public static float LevelToMeter(float rms) => rms <= 1e-6f ? 0f : Mathf.Clamp01((20f * Mathf.Log10(rms) + 60f) / 60f);
        public static float MeterToRms(float meter) => Mathf.Pow(10f, (Mathf.Clamp01(meter) * 60f - 60f) / 20f);
    }
}
