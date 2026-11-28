using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// The crane's sounds (every peer, from the replicated gauge; new GDD "Audio and visual: beam creaks that rise
    /// with imbalance"):
    /// - the beam groans louder and higher the further the gauge is from the middle;
    /// - a soft warning beep in the yellow, a fast urgent one in the red that rises as it is about to go over.
    /// The tip-over crash itself is a feedback event (see <see cref="FeedbackFX"/>).
    /// Added automatically by <see cref="CraneRig"/>.
    /// </summary>
    [RequireComponent(typeof(CraneRig))]
    public class RigAudio : MonoBehaviour
    {
        [Tooltip("Loudest beam creak (0..1, times the Game sounds volume).")]
        [SerializeField] float creakVolume = 0.55f;
        [Tooltip("Only players this close to the crane (m) hear the warning beeps (everyone on it always does).")]
        [SerializeField] float warningRange = 45f;

        CraneRig rig;
        AudioSource creak;
        float nextBeep;

        void Awake()
        {
            rig = GetComponent<CraneRig>();
        }

        void EnsureSource()
        {
            if (creak != null || rig.BeamPivot == null) return;
            var go = new GameObject("Beam Creak");
            go.transform.SetParent(rig.BeamPivot, false);
            creak = go.AddComponent<AudioSource>();
            creak.clip = FeedbackFX.CreakLoopClip;
            creak.loop = true;
            creak.playOnAwake = false;
            creak.spatialBlend = 0.7f; // mostly 3D, but the crew always hears their crane
            creak.rolloffMode = AudioRolloffMode.Linear;
            creak.minDistance = 8f;
            creak.maxDistance = 60f;
            creak.dopplerLevel = 0f;
            creak.volume = 0f;
        }

        void Update()
        {
            if (rig == null || !rig.IsSpawned)
            {
                if (creak != null && creak.isPlaying) creak.Stop();
                return;
            }
            EnsureSource();
            if (creak == null) return;
            float dt = Time.deltaTime;

            float gauge = Mathf.Abs(rig.Gauge.Value);
            bool tipping = rig.IsTipping;
            bool justTipped = tipping && Time.time - rig.TipStartedAt < 1.2f;
            // A heavy, low groan (the rope creak played slowly), louder and higher with the strain.
            float strain = justTipped ? 1f : tipping ? 0f : Mathf.InverseLerp(0.3f, 1f, gauge);
            float target = strain * creakVolume * GameAudio.Level;
            creak.volume = Mathf.MoveTowards(creak.volume, target, dt * 1.5f);
            creak.pitch = Mathf.Lerp(creak.pitch, Mathf.Lerp(0.42f, 0.75f, strain), 1f - Mathf.Exp(-dt * 4f));
            if (creak.volume > 0.001f)
            {
                if (!creak.isPlaying) creak.Play();
            }
            else if (creak.isPlaying)
            {
                creak.Stop();
            }

            // Warning tone: soft and slow in the yellow, fast and rising in the red.
            if (tipping || gauge <= 0.5f || !CanHearWarnings()) return;
            if (Time.time < nextBeep) return;
            bool red = gauge > CraneRig.RedZone;
            float urgency = red ? Mathf.Clamp01(rig.RedTime.Value / Mathf.Max(0.1f, rig.RedTimeToTip)) : 0f;
            FeedbackFX.PlayWarning(red, urgency);
            nextBeep = Time.time + (red ? Mathf.Lerp(0.2f, 0.08f, urgency) : 0.8f);
        }

        bool CanHearWarnings()
        {
            PlayerController local = PlayerController.Local;
            if (local == null) return false;
            if (rig.SeatOf(local.OwnerClientId) != RigPart.None) return true;
            Transform root = rig.Turntable != null ? rig.Turntable : rig.transform;
            return (local.transform.position - root.position).sqrMagnitude < warningRange * warningRange;
        }
    }
}
