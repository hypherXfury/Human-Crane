using System;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Audio + toast feedback (GDD 8 / 9: tension, overload, impact, successful placement).
    /// All sounds are synthesized at startup so the prototype needs no audio assets.
    /// Created automatically on first use; nothing to set up in the scene.
    /// </summary>
    public class FeedbackFX : MonoBehaviour
    {
        const int SampleRate = 44100;
        const int PoolSize = 10;

        static FeedbackFX instance;
        static AudioClip creakLoop;
        static AudioClip handWindLoop;

        AudioClip attach, detach, snap, impact, success, fail, reset, start, ping, checkpoint, error, radioOn, radioOff, breakApart;
        AudioClip tipCrash, warnSoft, warnRed, glassShatter, glassCrack, sadTrombone, carHorn, whoosh;
        AudioSource uiSource;
        AudioSource alarmSource; // the crane's warning beeps (pitch rises with the danger)
        AudioSource[] pool;
        int poolIndex;

        static FeedbackFX Instance
        {
            get
            {
                if (instance == null)
                {
                    var go = new GameObject("[FeedbackFX]");
                    DontDestroyOnLoad(go);
                    instance = go.AddComponent<FeedbackFX>();
                }
                return instance;
            }
        }

        /// <summary>Seamless creak/strain loop used by every rope (volume follows tension).</summary>
        public static AudioClip CreakLoopClip
        {
            get
            {
                if (creakLoop == null) creakLoop = MakeCreakLoop();
                return creakLoop;
            }
        }

        /// <summary>Rope rasping through gloved hands, pulsing hand-over-hand (played while hand winding).</summary>
        public static AudioClip HandWindLoopClip
        {
            get
            {
                if (handWindLoop == null) handWindLoop = MakeHandWindLoop();
                return handWindLoop;
            }
        }

        void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;

            uiSource = gameObject.AddComponent<AudioSource>();
            uiSource.playOnAwake = false;
            uiSource.spatialBlend = 0f;
            alarmSource = gameObject.AddComponent<AudioSource>();
            alarmSource.playOnAwake = false;
            alarmSource.spatialBlend = 0f;

            pool = new AudioSource[PoolSize];
            for (int i = 0; i < PoolSize; i++)
            {
                var child = new GameObject("Voice" + i);
                child.transform.SetParent(transform, false);
                AudioSource source = child.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0.85f; // mostly 3D but never inaudible
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = 6f;
                source.maxDistance = 70f;
                pool[i] = source;
            }

            BuildClips();
        }

        void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        // ------------------------------------------------------------------ public API

        public static void Play(FeedbackType type, Vector3 position, int data = 0)
        {
            FeedbackFX fx = Instance;
            switch (type)
            {
                case FeedbackType.Attach:
                    fx.Play3D(fx.attach, position, 0.7f);
                    break;
                case FeedbackType.Detach:
                    fx.Play3D(fx.detach, position, 0.6f);
                    break;
                case FeedbackType.RopeSnap:
                    fx.Play3D(fx.snap, position, 1f);
                    GameHUD.Toast("Rope snapped!", new Color(1f, 0.35f, 0.25f));
                    break;
                case FeedbackType.Impact:
                    fx.Play3D(fx.impact, position, 0.9f);
                    break;
                case FeedbackType.Delivered:
                    fx.Play2D(fx.success, 0.8f);
                    break;
                case FeedbackType.Failed:
                    if (data == (int)FailReason.Fired)
                    {
                        fx.Play2D(fx.sadTrombone, 0.8f);
                        GameHUD.Toast("YOU'RE FIRED!", new Color(1f, 0.35f, 0.25f));
                    }
                    else
                    {
                        fx.Play2D(fx.fail, 0.8f);
                    }
                    break;
                case FeedbackType.LoadReset:
                    fx.Play3D(fx.reset, position, 0.8f);
                    GameHUD.Toast("Load reset to checkpoint", new Color(1f, 0.85f, 0.3f));
                    break;
                case FeedbackType.ChallengeStart:
                    fx.Play2D(fx.start, 0.6f);
                    ChallengeManager manager = ChallengeManager.Instance;
                    Challenge challenge = manager != null ? manager.GetChallenge(data) : null;
                    GameHUD.Toast(challenge != null ? "Challenge: " + challenge.ChallengeName : "Challenge started", Color.white);
                    break;
                case FeedbackType.Ping:
                    fx.Play3D(fx.ping, position, 0.7f);
                    break;
                case FeedbackType.Checkpoint:
                    fx.Play3D(fx.checkpoint, position, 0.7f);
                    GameHUD.Toast("Checkpoint reached", new Color(0.4f, 0.9f, 1f));
                    break;
                case FeedbackType.PlayerRespawn:
                    fx.Play3D(fx.reset, position, 0.6f);
                    PlayerController local = PlayerController.Local;
                    var respawnColor = new Color(1f, 0.85f, 0.3f);
                    if (local != null && local.PlayerIndex.Value == data) GameHUD.Toast("You fell off. Back on solid ground.", respawnColor);
                    else GameHUD.Toast((PlayerController.NameForIndex(data) ?? "A teammate") + " fell off and respawned", respawnColor);
                    break;
                case FeedbackType.LoadBroken:
                    fx.Play3D(fx.breakApart, position, 1f);
                    break;
                case FeedbackType.TipOver:
                    fx.Play2D(fx.tipCrash, 0.9f); // the comedy beat: everyone hears it in full
                    RigHUD.ShowTipOverStamp(data);
                    break;
                case FeedbackType.LiftDelivered:
                {
                    fx.Play2D(fx.success, 0.6f);
                    ChallengeManager jobManager = ChallengeManager.Instance;
                    Challenge job = jobManager != null ? jobManager.Current : null;
                    string next = job != null ? job.GetLiftName(data) : "the next load";
                    GameHUD.Toast($"LIFT {data} DONE!  Next: {next}", new Color(0.45f, 1f, 0.5f));
                    if (CraneRig.LocalPart != RigPart.None) GameHUD.Toast("Swap parts now? Press F", new Color(1f, 0.85f, 0.3f));
                    break;
                }
                case FeedbackType.ProtectedHit:
                {
                    fx.Play3D(fx.carHorn, position, 0.9f);
                    ProtectedObject hit = ProtectedObject.Nearest(position);
                    if (hit != null) hit.Flash();
                    string what = hit != null ? hit.DisplayName : "something protected";
                    GameHUD.Toast($"You hit {what}!  -{data}", new Color(1f, 0.35f, 0.25f));
                    break;
                }
                case FeedbackType.CrewSwapped:
                    fx.Play3D(fx.whoosh, position, 0.8f);
                    break;
                case FeedbackType.ClockStarted:
                    fx.Play2D(fx.start, 0.5f);
                    GameHUD.Toast("The crew is on: the clock is running!", Color.white);
                    break;
                case FeedbackType.GlassCrack:
                    fx.Play3D(fx.glassCrack, position, 0.9f);
                    break;
                case FeedbackType.GlassBroken:
                    fx.Play3D(fx.glassShatter, position, 1f);
                    break;
            }
        }

        public static void PlayError() => Instance.Play2D(Instance.error, 0.5f);
        public static void PlayConfirm() => Instance.Play2D(Instance.attach, 0.4f);

        /// <summary>
        /// The crane's warning tone: a soft beep in the yellow, an urgent one in the red. <paramref name="urgency"/>
        /// (0..1, how close it is to going over) raises the pitch.
        /// </summary>
        public static void PlayWarning(bool red, float urgency)
        {
            FeedbackFX fx = Instance;
            fx.alarmSource.pitch = red ? 1f + Mathf.Clamp01(urgency) * 0.6f : 1f;
            fx.alarmSource.PlayOneShot(red ? fx.warnRed : fx.warnSoft, (red ? 0.4f : 0.18f) * GameAudio.Level);
        }

        /// <summary>Local click when the walkie-talkie key goes down / up.</summary>
        public static void PlayRadioKey(bool down) => Instance.Play2D(down ? Instance.radioOn : Instance.radioOff, 0.35f);

        // Every game sound goes through GameAudio.Level (the "Game sounds" slider, ducked while teammates talk).
        void Play2D(AudioClip clip, float volume)
        {
            if (clip != null) uiSource.PlayOneShot(clip, volume * GameAudio.Level);
        }

        void Play3D(AudioClip clip, Vector3 position, float volume)
        {
            if (clip == null) return;
            AudioSource source = pool[poolIndex];
            poolIndex = (poolIndex + 1) % pool.Length;
            source.transform.position = position;
            source.clip = clip;
            source.volume = volume * GameAudio.Level;
            source.Play();
        }

        // ------------------------------------------------------------------ synthesis

        void BuildClips()
        {
            var rng = new System.Random(1234);
            float Noise() => (float)(rng.NextDouble() * 2.0 - 1.0);

            attach = Synth("attach", 0.16f, t =>
                Sine(t, t < 0.05f ? 950f : 620f) * Mathf.Exp(-t * 30f) * 0.8f);

            detach = Synth("detach", 0.18f, t =>
                Sine(t, Mathf.Lerp(700f, 380f, t / 0.18f)) * Mathf.Exp(-t * 22f) * 0.7f);

            snap = Synth("snap", 0.45f, t =>
                Noise() * Mathf.Exp(-t * 18f) * 0.9f + Sine(t, 75f) * Mathf.Exp(-t * 9f) * 0.6f);

            impact = Synth("impact", 0.3f, t =>
                Sine(t, 62f) * Mathf.Exp(-t * 14f) * 0.9f + Noise() * Mathf.Exp(-t * 40f) * 0.35f);

            success = Synth("success", 0.75f, t =>
            {
                float[] notes = { 523.25f, 659.25f, 783.99f, 1046.5f };
                int n = Mathf.Min(3, (int)(t / 0.13f));
                float local = t - n * 0.13f;
                return Sine(t, notes[n]) * Mathf.Exp(-local * 7f) * 0.5f;
            });

            fail = Synth("fail", 0.7f, t =>
                Saw(t, Mathf.Lerp(330f, 150f, t / 0.7f)) * Mathf.Exp(-t * 3f) * 0.35f);

            reset = Synth("reset", 0.45f, t =>
                Noise() * Mathf.Sin(Mathf.PI * t / 0.45f) * 0.35f + Sine(t, Mathf.Lerp(200f, 600f, t / 0.45f)) * 0.2f);

            start = Synth("start", 0.45f, t =>
                (Sine(t, 440f) + Sine(t, 660f)) * 0.3f * Mathf.Min(1f, t * 40f) * Mathf.Exp(-t * 4f));

            ping = Synth("ping", 0.2f, t =>
                Sine(t, 1320f + 30f * Mathf.Sin(t * 60f)) * Mathf.Exp(-t * 18f) * 0.6f);

            checkpoint = Synth("checkpoint", 0.3f, t =>
                Sine(t, t < 0.12f ? 880f : 1320f) * Mathf.Exp(-(t % 0.12f) * 10f) * 0.5f);

            error = Synth("error", 0.16f, t =>
                Square(t, 160f) * Mathf.Exp(-t * 12f) * 0.25f);

            radioOn = Synth("radio-on", 0.09f, t =>
                (t < 0.012f ? Noise() * 0.5f : 0f) + Sine(t, 1400f) * (t > 0.02f ? Mathf.Exp(-(t - 0.02f) * 40f) : 0f) * 0.3f);

            radioOff = Synth("radio-off", 0.16f, t =>
                Noise() * Mathf.Exp(-t * 22f) * 0.35f);

            // A load bursting apart: a heavy thump, a crunch, then splintering cracks trailing off.
            float[] cracks = { 0f, 0.05f, 0.11f, 0.19f, 0.3f, 0.46f };
            breakApart = Synth("break-apart", 0.85f, t =>
            {
                float sample = Sine(t, 58f) * Mathf.Exp(-t * 9f) * 0.75f + Noise() * Mathf.Exp(-t * 6f) * 0.3f;
                for (int i = 0; i < cracks.Length; i++)
                {
                    float local = t - cracks[i];
                    if (local >= 0f) sample += Noise() * Mathf.Exp(-local * 70f) * (0.55f - i * 0.06f);
                }
                return sample;
            });

            BuildCraneClips(rng);
        }

        /// <summary>The human crane's sounds: the tip-over crash, warning beeps, glass, the "fired" trombone, a car horn.</summary>
        void BuildCraneClips(System.Random rng)
        {
            float Noise() => (float)(rng.NextDouble() * 2.0 - 1.0);

            // Tip-over: a slide whistle down, then a crash of steel and wood, then things clattering down.
            float[] clatters = { 0.86f, 1.02f, 1.27f, 1.46f, 1.7f };
            float whistlePhase = 0f;
            tipCrash = Synth("tip-over", 2.1f, t =>
            {
                float sample = 0f;
                if (t < 0.6f)
                {
                    float k = t / 0.6f;
                    float frequency = 1700f * Mathf.Pow(350f / 1700f, k) * (1f + 0.02f * Mathf.Sin(t * 40f));
                    whistlePhase += 2f * Mathf.PI * frequency / SampleRate;
                    sample += Mathf.Sin(whistlePhase) * 0.32f * Mathf.Min(1f, t * 30f) * (1f - k * 0.3f);
                }
                float c = t - 0.6f;
                if (c >= 0f)
                {
                    sample += Noise() * Mathf.Exp(-c * 5f) * 0.75f;
                    sample += Sine(c, 52f) * Mathf.Exp(-c * 7f) * 0.9f;
                    sample += (Sine(c, 523f) + Sine(c, 811f) + Sine(c, 1187f) + Sine(c, 1663f)) * Mathf.Exp(-c * 3f) * 0.07f;
                }
                foreach (float at in clatters)
                {
                    float local = t - at;
                    if (local >= 0f) sample += (Noise() * 0.35f + Sine(local, 190f) * 0.4f) * Mathf.Exp(-local * 45f);
                }
                return sample;
            });

            warnSoft = Synth("warn-soft", 0.1f, t =>
                (Sine(t, 880f) + Sine(t, 1760f) * 0.3f) * Mathf.Sin(Mathf.PI * t / 0.1f) * 0.5f);

            warnRed = Synth("warn-red", 0.08f, t =>
                (Sine(t, 1320f) + Sine(t, 3960f) * 0.3f) * Mathf.Min(1f, t * 200f) * 0.5f);

            // Glass: a bright burst, then shards tinkling down.
            var tinkles = new float[16];
            var tinkleNotes = new float[16];
            for (int i = 0; i < tinkles.Length; i++)
            {
                tinkles[i] = (float)rng.NextDouble() * 0.85f;
                tinkleNotes[i] = 2400f + (float)rng.NextDouble() * 3800f;
            }
            float previousNoise = 0f;
            glassShatter = Synth("glass-shatter", 1.1f, t =>
            {
                float noise = Noise();
                float bright = noise - previousNoise; // high-passed
                previousNoise = noise;
                float sample = bright * Mathf.Exp(-t * 7f) * 0.45f;
                for (int i = 0; i < tinkles.Length; i++)
                {
                    float local = t - tinkles[i];
                    if (local >= 0f) sample += Sine(local, tinkleNotes[i]) * Mathf.Exp(-local * 28f) * 0.2f;
                }
                return sample;
            });

            float previousCrack = 0f;
            glassCrack = Synth("glass-crack", 0.2f, t =>
            {
                float noise = Noise();
                float bright = noise - previousCrack;
                previousCrack = noise;
                return bright * Mathf.Exp(-t * 70f) * 0.5f + Sine(t, 3150f) * Mathf.Exp(-t * 35f) * 0.28f;
            });

            // "You're fired": wah, wah, wah, waaah.
            float[] notes = { 233.1f, 220f, 207.7f, 196f };
            float[] starts = { 0f, 0.45f, 0.9f, 1.35f };
            float[] lengths = { 0.42f, 0.42f, 0.42f, 1.05f };
            float tromPhase = 0f;
            sadTrombone = Synth("sad-trombone", 2.45f, t =>
            {
                int n = 3;
                for (int i = 0; i < 3; i++)
                {
                    if (t < starts[i + 1])
                    {
                        n = i;
                        break;
                    }
                }
                float local = t - starts[n];
                if (local > lengths[n]) return 0f;
                float bend = 1f + 0.03f * Mathf.Exp(-local * 12f);                          // slides into each note
                float vibrato = n == 3 ? 1f + 0.025f * Mathf.Sin(local * 2f * Mathf.PI * 5.5f) * Mathf.Min(1f, local * 2f) : 1f;
                tromPhase += 2f * Mathf.PI * notes[n] * bend * vibrato / SampleRate;
                float tone = Mathf.Sin(tromPhase) + 0.5f * Mathf.Sin(2f * tromPhase) + 0.3f * Mathf.Sin(3f * tromPhase)
                             + 0.15f * Mathf.Sin(4f * tromPhase);
                float envelope = Mathf.Min(1f, local / 0.04f) * Mathf.Clamp01((lengths[n] - local) / 0.08f);
                return tone * envelope * 0.22f;
            });

            // The client's car: two honks.
            carHorn = Synth("car-horn", 0.58f, t =>
            {
                bool on = t < 0.22f || (t > 0.3f && t < 0.56f);
                if (!on) return 0f;
                float tone = Mathf.Clamp((Sine(t, 415f) + Sine(t, 523f)) * 1.6f, -1f, 1f);
                return tone * 0.28f;
            });

            float smooth = 0f;
            whoosh = Synth("whoosh", 0.4f, t =>
            {
                smooth += (Noise() - smooth) * 0.12f;
                return smooth * Mathf.Sin(Mathf.PI * t / 0.4f) * 0.9f + Sine(t, Mathf.Lerp(300f, 900f, t / 0.4f)) * Mathf.Sin(Mathf.PI * t / 0.4f) * 0.08f;
            });
        }

        static AudioClip MakeHandWindLoop()
        {
            // Low-passed noise (rope rasp) pulsing at 4 Hz (hand over hand). Integer rate over 1 s -> seamless loop.
            var rng = new System.Random(77);
            float smooth = 0f;
            return Synth("hand-wind", 1f, t =>
            {
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                smooth += (noise - smooth) * 0.25f;
                float pulse = Mathf.Pow(Mathf.Abs(Mathf.Sin(Mathf.PI * 4f * t)), 1.5f);
                return smooth * (0.25f + 0.75f * pulse) * 0.9f;
            }, fadeOut: false);
        }

        static AudioClip MakeCreakLoop()
        {
            // Integer frequencies over exactly 1 second -> the loop is seamless.
            return Synth("rope-creak", 1f, t =>
            {
                float body = Sine(t, 97f) * 0.5f + Sine(t, 131f) * 0.3f + Sine(t, 173f) * 0.2f;
                float wobble = 0.55f + 0.45f * Mathf.Sin(2f * Mathf.PI * 7f * t) * Mathf.Sin(2f * Mathf.PI * 3f * t);
                return body * wobble * 0.6f;
            }, fadeOut: false);
        }

        static AudioClip Synth(string name, float duration, Func<float, float> sample, bool fadeOut = true)
        {
            int count = Mathf.CeilToInt(duration * SampleRate);
            var data = new float[count];
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                float fade = fadeOut ? Mathf.Clamp01((duration - t) * 200f) : 1f; // avoid end clicks on one-shots
                data[i] = Mathf.Clamp(sample(t) * fade, -1f, 1f);
            }
            AudioClip clip = AudioClip.Create(name, count, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        static float Sine(float t, float frequency) => Mathf.Sin(2f * Mathf.PI * frequency * t);
        static float Square(float t, float frequency) => Sine(t, frequency) >= 0f ? 1f : -1f;
        static float Saw(float t, float frequency) => 2f * (t * frequency - Mathf.Floor(0.5f + t * frequency));
    }
}
