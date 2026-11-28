using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Plays a live stream of 16 kHz voice samples through this GameObject's AudioSource.
    ///
    /// The AudioSource loops a constant "carrier" clip (every sample = 1.0), so Unity applies its usual 3D distance
    /// attenuation and stereo panning to it. <see cref="OnAudioFilterRead"/> then multiplies the carrier by the voice
    /// pulled from a small jitter buffer (resampled to the output rate). Works the same whether Unity runs the
    /// filter before or after panning, because panning and attenuation are just gains.
    ///
    /// Thread safety: <see cref="Push"/> runs on the main thread, OnAudioFilterRead on the audio thread; both
    /// touch the ring buffer under <see cref="sync"/>.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public class VoiceOutput : MonoBehaviour
    {
        static AudioClip carrier;

        readonly object sync = new object();
        readonly float[] ring = new float[VoiceChat.SampleRate * 2]; // 2 s of headroom
        int readIndex;
        int writeIndex;
        int buffered;
        bool playing;
        bool endOfStream;
        int targetSamples = VoiceChat.SampleRate / 10; // start playing once 100 ms are buffered
        int maxSamples = VoiceChat.SampleRate * 2 / 5; // never let latency grow past 400 ms
        double step = VoiceChat.SampleRate / 48000.0;  // input samples per output sample
        double phase;
        float previous;
        float current;
        volatile float boost = 1f; // extra gain above 100% volume (AudioSource.volume tops out at 1)

        public AudioSource Source { get; private set; }

        /// <summary>
        /// 0..1 is plain AudioSource volume. Above 1 the samples are boosted too, through a soft limiter so peaks
        /// round off instead of clipping.
        /// </summary>
        public void SetVolume(float volume)
        {
            Source.volume = Mathf.Clamp01(volume);
            boost = Mathf.Max(1f, volume);
        }

        /// <summary>Linear up to the knee, then bends smoothly toward 1 (never exceeds it).</summary>
        static float SoftLimit(float x)
        {
            const float knee = 0.7f;
            float a = x < 0f ? -x : x;
            if (a <= knee) return x;
            float over = (a - knee) / (1f - knee);
            a = knee + (1f - knee) * over / (1f + over);
            return x < 0f ? -a : a;
        }

        static AudioClip Carrier
        {
            get
            {
                if (carrier == null)
                {
                    int rate = Mathf.Max(8000, AudioSettings.outputSampleRate);
                    carrier = AudioClip.Create("VoiceCarrier", rate, 1, rate, false);
                    var ones = new float[rate];
                    for (int i = 0; i < ones.Length; i++) ones[i] = 1f;
                    carrier.SetData(ones, 0);
                }
                return carrier;
            }
        }

        void Awake()
        {
            Source = GetComponent<AudioSource>();
            Source.playOnAwake = false;
            Source.loop = true;
            Source.dopplerLevel = 0f; // moving players must not bend the pitch of their voice
            Source.clip = Carrier;
            UpdateOutputRate();
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
        }

        void OnDestroy()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
        }

        void OnAudioConfigurationChanged(bool deviceWasChanged) => UpdateOutputRate();

        void UpdateOutputRate()
        {
            int rate = Mathf.Max(8000, AudioSettings.outputSampleRate);
            lock (sync) step = VoiceChat.SampleRate / (double)rate;
        }

        void Update()
        {
            // Keep the carrier running (it also stops when the audio device is changed).
            if (!Source.isPlaying && Source.enabled) Source.Play();
        }

        /// <summary>Jitter buffer depth (start delay) and the latency cap, in milliseconds.</summary>
        public void Configure(int jitterMs, int maxLatencyMs)
        {
            lock (sync)
            {
                targetSamples = Mathf.Clamp(jitterMs * VoiceChat.SampleRate / 1000, VoiceChat.FrameSamples, ring.Length / 2);
                maxSamples = Mathf.Clamp(maxLatencyMs * VoiceChat.SampleRate / 1000, targetSamples + VoiceChat.MaxPacketSamples, ring.Length);
            }
        }

        public void Push(float[] samples, int offset, int count)
        {
            if (count <= 0) return;
            lock (sync)
            {
                if (count > ring.Length)
                {
                    offset += count - ring.Length;
                    count = ring.Length;
                }

                // Latency built up (packet burst, or the source was culled while out of earshot):
                // drop the oldest audio so we are back at the normal buffer depth.
                if (buffered + count > maxSamples)
                {
                    int drop = Mathf.Min(buffered, buffered + count - targetSamples);
                    readIndex = (readIndex + drop) % ring.Length;
                    buffered -= drop;
                }

                for (int i = 0; i < count; i++)
                {
                    ring[writeIndex] = samples[offset + i];
                    if (++writeIndex == ring.Length) writeIndex = 0;
                }
                buffered += count;
                endOfStream = false;
            }
        }

        /// <summary>The talker stopped: play out what is buffered without waiting for a full jitter buffer.</summary>
        public void MarkEndOfStream()
        {
            lock (sync) endOfStream = true;
        }

        public void Clear()
        {
            lock (sync)
            {
                readIndex = writeIndex = buffered = 0;
                playing = endOfStream = false;
                previous = current = 0f;
                phase = 0.0;
            }
        }

        void OnAudioFilterRead(float[] data, int channels)
        {
            float gain = boost;
            bool boosted = gain > 1.001f;
            lock (sync)
            {
                if (!playing && (buffered >= targetSamples || (endOfStream && buffered > 0)))
                {
                    playing = true;
                    phase = 0.0;
                    previous = current = 0f;
                }

                for (int i = 0; i < data.Length; i += channels)
                {
                    float sample = 0f;
                    if (playing)
                    {
                        phase += step;
                        while (phase >= 1.0)
                        {
                            phase -= 1.0;
                            previous = current;
                            if (buffered > 0)
                            {
                                current = ring[readIndex];
                                if (++readIndex == ring.Length) readIndex = 0;
                                buffered--;
                            }
                            else
                            {
                                // Underrun: go quiet and wait for the buffer to refill.
                                current = 0f;
                                playing = false;
                                endOfStream = false;
                                break;
                            }
                        }
                        sample = previous + (current - previous) * (float)phase;
                        if (boosted) sample = SoftLimit(sample * gain);
                    }

                    for (int c = 0; c < channels; c++) data[i + c] *= sample;
                }
            }
        }
    }
}
