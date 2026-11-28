using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Describes one compact challenge room (GDD 6), or one crane job (new GDD: "Each job is 2-4 lifts"). Put it on
    /// the room's root GameObject and list it on the ChallengeManager. Several challenges can live side by side in the
    /// same scene; the host picks which one runs.
    ///
    /// A job with <see cref="Lifts"/> is played lift by lift: each lift's load goes to its own delivery zone, a
    /// delivered load stays where it was set down, and the next lift starts (a checkpoint). Without lifts, the
    /// challenge has one load and one zone (the rope course).
    /// </summary>
    public class Challenge : MonoBehaviour
    {
        /// <summary>One lift of a job: a load and where it goes.</summary>
        [System.Serializable]
        public class JobLift
        {
            public string liftName = "the crate";
            [TextArea(1, 3)] public string objective = "Lift it onto the balcony.";
            public Load load;
            public DeliveryZone zone;
        }

        [SerializeField] string challengeName = "Lift the Crate";
        [SerializeField, TextArea(2, 4)] string objective = "Rig ropes to the crate and lift it onto the platform.";

        [Header("References")]
        [Tooltip("The load (with lifts: unused, each lift has its own).")]
        [SerializeField] Load load;
        [Tooltip("Where the load goes (with lifts: unused, each lift has its own).")]
        [SerializeField] DeliveryZone deliveryZone;
        [Tooltip("One per player (P1..P4). Blue arrow = facing direction.")]
        [SerializeField] Transform[] spawnPoints;

        [Header("Job (crane): lifts in order")]
        [Tooltip("Leave empty for a one-load challenge. Otherwise the job is these lifts, one after the other.")]
        [SerializeField] JobLift[] lifts;

        [Header("Rules")]
        [Tooltip("Max ropes that may exist at the same time (GDD: 2–4).")]
        [SerializeField, Range(1, 6)] int ropeBudget = 3;
        [Tooltip("Length of a fresh rope in this challenge (m).")]
        [SerializeField] float ropeLength = 10f;
        [Tooltip("Finish under this time for a time bonus (s).")]
        [SerializeField] float parTime = 120f;
        [Tooltip("Challenge fails when the timer reaches this (s). 0 = no limit.")]
        [SerializeField] float timeLimit = 300f;
        [Tooltip("Seconds added to the timer for every load reset.")]
        [SerializeField] float resetTimePenalty = 15f;
        [Tooltip("A load that falls below this height is reset to its checkpoint. A player who falls below it is put back " +
                 "on solid ground (where they last stood, else their spawn point). Keep it below the lowest floor players walk on.")]
        [SerializeField] float killHeight = -10f;
        [Tooltip("On: only FRAGILE loads break apart at 100% damage (and fail the job); other loads just cost points " +
                 "(the new GDD). Off: every load breaks apart at 100% (the rope course's rule).")]
        [SerializeField] bool onlyFragileLoadsBreak;
        [Tooltip("The clock starts when the first worker climbs onto the crane (new GDD: players choose their parts by " +
                 "climbing on), instead of when the challenge starts.")]
        [SerializeField] bool clockStartsWhenCrewClimbsOn;
        [Tooltip("Crane jobs: this many tip-overs and the crew is fired (the job fails). New GDD: 3.")]
        [SerializeField, Range(1, TipOverLog.Capacity)] int maxTipOvers = 3;

        [Header("Onboarding")]
        [Tooltip("Show the step-by-step tutorial hints (attach → pull → brace → release) in this challenge.")]
        [SerializeField] bool showTutorialHints;

        public string ChallengeName => challengeName;
        public string Objective => objective;
        public Load Load => HasLifts ? GetLoad(0) : load;
        public DeliveryZone DeliveryZone => HasLifts ? GetZone(0) : deliveryZone;
        public int RopeBudget => ropeBudget;
        public float RopeLength => ropeLength;
        public float ParTime => parTime;
        public float TimeLimit => timeLimit;
        public float ResetTimePenalty => resetTimePenalty;
        public float KillHeight => killHeight;
        public bool ShowTutorialHints => showTutorialHints;
        public bool OnlyFragileLoadsBreak => onlyFragileLoadsBreak;
        public bool ClockStartsWhenCrewClimbsOn => clockStartsWhenCrewClimbsOn;
        public int MaxTipOvers => maxTipOvers;

        // ------------------------------------------------------------------ lifts

        /// <summary>True for a job made of several lifts.</summary>
        public bool HasLifts => lifts != null && lifts.Length > 0;
        public int LiftCount => HasLifts ? lifts.Length : 1;

        JobLift GetLift(int index) => HasLifts && index >= 0 && index < lifts.Length ? lifts[index] : null;

        public Load GetLoad(int lift)
        {
            if (!HasLifts) return load;
            JobLift entry = GetLift(lift);
            return entry != null ? entry.load : null;
        }

        public DeliveryZone GetZone(int lift)
        {
            if (!HasLifts) return deliveryZone;
            JobLift entry = GetLift(lift);
            return entry != null ? entry.zone : null;
        }

        public string GetLiftName(int lift)
        {
            JobLift entry = GetLift(lift);
            if (entry != null && !string.IsNullOrEmpty(entry.liftName)) return entry.liftName;
            Load l = GetLoad(lift);
            return l != null ? l.DisplayName.ToLowerInvariant() : "the load";
        }

        /// <summary>What to do in this lift (the challenge's objective without lifts).</summary>
        public string GetLiftObjective(int lift)
        {
            JobLift entry = GetLift(lift);
            return entry != null && !string.IsNullOrEmpty(entry.objective) ? entry.objective : objective;
        }

        /// <summary>True if this load belongs to this challenge (any of its lifts).</summary>
        public bool IsJobLoad(Load candidate)
        {
            if (candidate == null) return false;
            for (int i = 0; i < LiftCount; i++)
            {
                if (GetLoad(i) == candidate) return true;
            }
            return false;
        }

        /// <summary>True if any lift of this job delivers to this zone.</summary>
        public bool UsesZone(DeliveryZone zone)
        {
            if (zone == null) return false;
            for (int i = 0; i < LiftCount; i++)
            {
                if (GetZone(i) == zone) return true;
            }
            return false;
        }

        public bool TryGetSpawnPose(int playerIndex, out Vector3 position, out Quaternion rotation)
        {
            if (spawnPoints == null || spawnPoints.Length == 0)
            {
                position = transform.position + new Vector3(playerIndex * 1.5f, 0.1f, 0f);
                rotation = transform.rotation;
                return true;
            }

            int index = Mathf.Abs(playerIndex) % spawnPoints.Length;
            Transform spawn = spawnPoints[index];
            if (spawn == null)
            {
                position = transform.position;
                rotation = transform.rotation;
                return true;
            }

            // If more players than spawn points, offset sideways so nobody spawns inside someone else.
            int lap = Mathf.Abs(playerIndex) / spawnPoints.Length;
            position = spawn.position + spawn.right * (lap * 1.2f);
            rotation = Quaternion.Euler(0f, spawn.eulerAngles.y, 0f);
            return true;
        }

        void OnDrawGizmos()
        {
            if (spawnPoints == null) return;
            for (int i = 0; i < spawnPoints.Length; i++)
            {
                Transform spawn = spawnPoints[i];
                if (spawn == null) continue;
                Gizmos.color = PlayerColors.Get(i);
                Gizmos.DrawWireCube(spawn.position + Vector3.up * 0.9f, new Vector3(0.7f, 1.8f, 0.7f));
                Gizmos.color = Color.blue;
                Gizmos.DrawLine(spawn.position + Vector3.up * 0.9f, spawn.position + Vector3.up * 0.9f + spawn.forward);
            }
        }
    }
}
