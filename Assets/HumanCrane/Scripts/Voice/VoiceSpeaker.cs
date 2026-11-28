using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// One talker as heard on this machine. Created and fed by <see cref="VoiceChat"/>; lives on the talker's player
    /// (or on the VoiceChat object for the mic test).
    ///  - Direct output: 3D AudioSource at the talker's head (proximity voice). Muffled when static geometry
    ///    (walls, platforms) is between the talker and your camera.
    ///  - Radio output: 2D AudioSource that sounds like a walkie-talkie (band-limited, overdriven, hiss and squelch).
    /// All DSP runs on the main thread when a packet arrives; the outputs only play buffered samples.
    /// </summary>
    public class VoiceSpeaker : MonoBehaviour
    {
        const int Rate = VoiceChat.SampleRate;
        const float HeadHeight = 1.6f;
        const float StreamTimeout = 0.3f; // no packet for this long = the talker stopped (End packet was lost)

        public ulong ClientId { get; private set; }
        /// <summary>0..1 meter value of the talker's voice (decays when they stop).</summary>
        public float Level { get; private set; }
        public bool IsTalking => Time.time - lastVoiceTime < StreamTimeout;
        public bool IsOnRadio => radioActive;

        static readonly RaycastHit[] hits = new RaycastHit[8];

        VoiceOutput direct;
        VoiceOutput radio;
        bool spatial;
        readonly float[] work = new float[VoiceChat.MaxPacketSamples];
        readonly float[] squelch = new float[Rate / 5];
        readonly System.Random rng = new System.Random();
        Biquad radioHighPass, radioLowPass, occlusionLowPass;

        bool radioActive;
        bool directOpen;
        float lastRadioTime;
        float lastDirectTime;
        float lastVoiceTime = -10f;
        float occlusion;
        float occlusionTarget;
        float nextOcclusionCheck;

        public static VoiceSpeaker Create(ulong clientId, Transform parent, bool spatial, VoiceChat settings)
        {
            var go = new GameObject("Voice");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = spatial ? new Vector3(0f, HeadHeight, 0f) : Vector3.zero;
            var speaker = go.AddComponent<VoiceSpeaker>();
            speaker.Setup(clientId, spatial, settings);
            return speaker;
        }

        void Setup(ulong clientId, bool is3D, VoiceChat settings)
        {
            ClientId = clientId;
            spatial = is3D;
            radioHighPass = Biquad.HighPass(Rate, 350f);
            radioLowPass = Biquad.LowPass(Rate, 2800f, 0.9f);
            occlusionLowPass = Biquad.LowPass(Rate, 700f);
            direct = CreateOutput("Direct", is3D, settings);
            radio = CreateOutput("Radio", false, settings);
        }

        VoiceOutput CreateOutput(string outputName, bool is3D, VoiceChat settings)
        {
            var go = new GameObject(outputName);
            go.transform.SetParent(transform, false);

            AudioSource source = go.AddComponent<AudioSource>();
            source.spatialBlend = is3D ? 1f : 0f;
            source.priority = 16; // voices must never be the sounds that get culled
            source.spread = 0f;
            if (is3D)
            {
                // Full volume up to FullVolumeDistance, then fades linearly to silence at ProximityRange.
                float range = Mathf.Max(2f, settings.ProximityRange);
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = Mathf.Clamp(settings.FullVolumeDistance, 0.1f, range * 0.5f);
                source.maxDistance = range;
            }

            VoiceOutput output = go.AddComponent<VoiceOutput>();
            output.Configure(settings.JitterBufferMs, settings.MaxLatencyMs);
            return output;
        }

        /// <summary>
        /// Feeds one decoded packet.
        /// </summary>
        /// <param name="hearDirect">Hear it through the air (proximity). Radio packets too when the talker is close.</param>
        /// <param name="radioGain">Radio loudness (quieter when the talker is right next to you).</param>
        public void Receive(float[] samples, int count, bool radioPacket, bool end, bool hearDirect, float radioGain)
        {
            float now = Time.time;
            if (count > 0)
            {
                float sum = 0f;
                for (int i = 0; i < count; i++) sum += samples[i] * samples[i];
                Level = Mathf.Max(Level, VoiceChat.LevelToMeter(Mathf.Sqrt(sum / count)));
                lastVoiceTime = now;
            }

            if (hearDirect)
            {
                if (count > 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float x = samples[i];
                        float muffled = occlusionLowPass.Process(x); // always run so the filter state stays warm
                        work[i] = occlusion > 0.01f ? Mathf.Lerp(x, muffled, occlusion) * (1f - 0.5f * occlusion) : x;
                    }
                    direct.Push(work, 0, count);
                    lastDirectTime = now;
                    directOpen = true;
                }
                if (end && directOpen)
                {
                    direct.MarkEndOfStream();
                    directOpen = false;
                }
            }

            if (radioPacket)
            {
                if (!radioActive)
                {
                    radioActive = true;
                    PushSquelch(true);
                }
                if (count > 0)
                {
                    for (int i = 0; i < count; i++) work[i] = RadioEffect(samples[i] * radioGain);
                    radio.Push(work, 0, count);
                }
                lastRadioTime = now;
                if (end) CloseRadio();
            }
        }

        void Update()
        {
            float now = Time.time;
            if (radioActive && now - lastRadioTime > StreamTimeout) CloseRadio();
            if (directOpen && now - lastDirectTime > StreamTimeout)
            {
                direct.MarkEndOfStream();
                directOpen = false;
            }
            Level = Mathf.MoveTowards(Level, 0f, Time.deltaTime * 2.5f);

            VoiceChat chat = VoiceChat.Instance;
            if (chat != null)
            {
                direct.SetVolume(chat.VoiceVolume);
                radio.SetVolume(chat.RadioVolume);
            }

            if (spatial) UpdateOcclusion(now, chat);
        }

        void CloseRadio()
        {
            PushSquelch(false);
            radio.MarkEndOfStream();
            radioActive = false;
        }

        float Noise() => (float)(rng.NextDouble() * 2.0 - 1.0);

        /// <summary>Small overdriven speaker with a narrow voice band and carrier hiss.</summary>
        float RadioEffect(float x)
        {
            x = radioLowPass.Process(radioHighPass.Process(x));
            x *= 3.2f;
            x /= 1f + Mathf.Abs(x);
            return x * 0.8f + Noise() * 0.02f;
        }

        /// <summary>Short "kshh" when a transmission opens, longer squelch tail when it closes.</summary>
        void PushSquelch(bool opening)
        {
            int count = opening ? Rate * 3 / 100 : Rate * 15 / 100;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)Rate;
                float envelope = opening ? 1f - i / (float)count : Mathf.Exp(-t * 16f);
                squelch[i] = RadioEffect(Noise() * envelope * (opening ? 0.35f : 0.55f));
            }
            radio.Push(squelch, 0, count);
        }

        void UpdateOcclusion(float now, VoiceChat chat)
        {
            if (chat == null || !chat.Occlusion)
            {
                occlusionTarget = 0f;
            }
            else if (now >= nextOcclusionCheck)
            {
                nextOcclusionCheck = now + 0.15f;
                Camera cam = Camera.main; // the AudioListener lives on the main camera
                occlusionTarget = cam != null && IsBlocked(cam.transform.position, transform.position) ? chat.OcclusionStrength : 0f;
            }
            occlusion = Mathf.MoveTowards(occlusion, occlusionTarget, Time.deltaTime * 3f);
        }

        static bool IsBlocked(Vector3 from, Vector3 to)
        {
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            if (distance < 0.5f) return false;

            int count = Physics.RaycastNonAlloc(from, delta / distance, hits, distance - 0.3f, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (hits[i].rigidbody == null) return true; // static geometry blocks; players and loads don't
            }
            return false;
        }
    }
}
