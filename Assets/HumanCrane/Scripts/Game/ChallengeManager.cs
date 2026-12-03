using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>Final numbers shown on the end screen (GDD 8: time, damage, rope breaks, teamwork bonus, grade).</summary>
    public struct ChallengeResult : INetworkSerializable, IEquatable<ChallengeResult>
    {
        public bool Delivered;
        public FailReason Fail;
        public float Seconds;
        public float DamagePercent;   // average over the job's loads
        public int RopeBreaks;
        public int Resets;
        public int Contributors;
        public float CoopSeconds;
        public int TimeBonus;
        public int DamagePenalty;
        public int RopeBreakPenalty;
        public int ResetPenalty;
        public int TeamworkBonus;
        public int Score;
        public byte Grade; // 'S', 'A', 'B', 'C', 'D' or 'F'
        // The human crane (new GDD)
        public int TipOvers;
        public int TipOverPenalty;
        public int ProtectedHits;
        public int ProtectedPenalty;
        public int LiftsDelivered;
        public int LiftCount;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Delivered);
            serializer.SerializeValue(ref Fail);
            serializer.SerializeValue(ref Seconds);
            serializer.SerializeValue(ref DamagePercent);
            serializer.SerializeValue(ref RopeBreaks);
            serializer.SerializeValue(ref Resets);
            serializer.SerializeValue(ref Contributors);
            serializer.SerializeValue(ref CoopSeconds);
            serializer.SerializeValue(ref TimeBonus);
            serializer.SerializeValue(ref DamagePenalty);
            serializer.SerializeValue(ref RopeBreakPenalty);
            serializer.SerializeValue(ref ResetPenalty);
            serializer.SerializeValue(ref TeamworkBonus);
            serializer.SerializeValue(ref Score);
            serializer.SerializeValue(ref Grade);
            serializer.SerializeValue(ref TipOvers);
            serializer.SerializeValue(ref TipOverPenalty);
            serializer.SerializeValue(ref ProtectedHits);
            serializer.SerializeValue(ref ProtectedPenalty);
            serializer.SerializeValue(ref LiftsDelivered);
            serializer.SerializeValue(ref LiftCount);
        }

        public bool Equals(ChallengeResult o)
        {
            return Delivered == o.Delivered && Fail == o.Fail && Seconds == o.Seconds && DamagePercent == o.DamagePercent
                   && RopeBreaks == o.RopeBreaks && Resets == o.Resets && Contributors == o.Contributors
                   && CoopSeconds == o.CoopSeconds && TimeBonus == o.TimeBonus && DamagePenalty == o.DamagePenalty
                   && RopeBreakPenalty == o.RopeBreakPenalty && ResetPenalty == o.ResetPenalty
                   && TeamworkBonus == o.TeamworkBonus && Score == o.Score && Grade == o.Grade
                   && TipOvers == o.TipOvers && TipOverPenalty == o.TipOverPenalty && ProtectedHits == o.ProtectedHits
                   && ProtectedPenalty == o.ProtectedPenalty && LiftsDelivered == o.LiftsDelivered && LiftCount == o.LiftCount;
        }

        public override bool Equals(object obj) => obj is ChallengeResult other && Equals(other);
        public override int GetHashCode() => (Score * 397) ^ Seconds.GetHashCode() ^ Grade;
    }

    /// <summary>
    /// Runs the challenge loop on the host (GDD 4 / 7): timer, fail states, delivery, checkpoints/resets,
    /// teamwork tracking and scoring. Everything players see is replicated through NetworkVariables.
    /// Lives in the scene on a GameObject with a NetworkObject (together with RopeSystem).
    ///
    /// Crane jobs (new GDD, "First playable: the Balcony Job") add: several lifts in a row (a delivered load stays put
    /// and the next lift starts: a checkpoint), a clock that starts when the crew climbs on, the Tip-Over meter
    /// (<see cref="Challenge.MaxTipOvers"/> tip-overs and the crew is fired), protected objects that cost points, and
    /// those numbers on the results screen.
    /// </summary>
    public class ChallengeManager : NetworkBehaviour
    {
        public static ChallengeManager Instance { get; private set; }

        /// <summary>Host: a challenge is (re)starting. Raised before loads are reset and players teleported to their spawns.</summary>
        public static event System.Action ServerChallengeStarting;
        /// <summary>Host: this load is about to be put back on its checkpoint.</summary>
        public static event System.Action<Load> ServerLoadResetting;
        /// <summary>Host: this load was just delivered as one lift of a job (it is about to be frozen in place).</summary>
        public static event System.Action<Load> ServerLiftCompleted;

        [Tooltip("All challenge rooms in this scene, in play order.")]
        [SerializeField] Challenge[] challenges;
        [Tooltip("Start the first challenge as soon as the host starts. Off = host presses Start in the Esc menu.")]
        [SerializeField] bool autoStartOnHost = true;
        [Tooltip("Minimum seconds between player-requested load resets.")]
        [SerializeField] float loadResetCooldown = 3f;

        [Header("Scoring (GDD 7)")]
        [SerializeField] int deliveryScore = 1000;
        [SerializeField] int timeBonusPerSecondUnderPar = 5;
        [SerializeField] int damagePenaltyPerPercent = 4;
        [SerializeField] int ropeBreakPenalty = 75;
        [SerializeField] int resetPenalty = 100;
        [Tooltip("Bonus for every additional player who pulled on the load (crane: who played a part).")]
        [SerializeField] int bonusPerExtraContributor = 100;
        [Tooltip("Bonus per second during which 2+ players pulled taut ropes on the load at the same time " +
                 "(crane: 2+ players on the crane while a load is on the hook).")]
        [SerializeField] int coopBonusPerSecond = 5;
        [SerializeField] int maxCoopBonus = 300;
        [Tooltip("Crane: points lost per tip-over.")]
        [SerializeField] int tipOverPenalty = 150;
        [Tooltip("Crane: seconds between the last tip-over's crash and the FIRED screen.")]
        [SerializeField] float firedDelay = 3f;

        [Header("Grades (score thresholds)")]
        [SerializeField] int gradeS = 1500;
        [SerializeField] int gradeA = 1250;
        [SerializeField] int gradeB = 1000;
        [SerializeField] int gradeC = 750;

        public NetworkVariable<int> CurrentIndex = new NetworkVariable<int>(0);
        public NetworkVariable<ChallengePhase> Phase = new NetworkVariable<ChallengePhase>(ChallengePhase.Waiting);
        public NetworkVariable<double> StartTime = new NetworkVariable<double>(0.0);
        public NetworkVariable<float> PenaltySeconds = new NetworkVariable<float>(0f);
        public NetworkVariable<float> DeliveryProgress = new NetworkVariable<float>(0f);
        public NetworkVariable<int> RopeBreaks = new NetworkVariable<int>(0);
        public NetworkVariable<int> Resets = new NetworkVariable<int>(0);
        public NetworkVariable<int> Contributors = new NetworkVariable<int>(0);
        public NetworkVariable<ChallengeResult> Result = new NetworkVariable<ChallengeResult>();
        // ---- crane jobs
        /// <summary>Which lift of the job is being worked on (0-based).</summary>
        public NetworkVariable<int> CurrentLift = new NetworkVariable<int>(0);
        /// <summary>False while waiting for the crew to climb on (the clock shows 0).</summary>
        public NetworkVariable<bool> ClockRunning = new NetworkVariable<bool>(true);
        public NetworkVariable<int> TipOvers = new NetworkVariable<int>(0);
        public NetworkVariable<TipOverLog> TipOverHistory = new NetworkVariable<TipOverLog>();
        public NetworkVariable<int> ProtectedHits = new NetworkVariable<int>(0);
        public NetworkVariable<int> ProtectedPenalty = new NetworkVariable<int>(0);

        public int ChallengeCount => challenges != null ? challenges.Length : 0;

        public Challenge GetChallenge(int index)
        {
            return challenges != null && index >= 0 && index < challenges.Length ? challenges[index] : null;
        }

        public Challenge Current => GetChallenge(CurrentIndex.Value);

        /// <summary>The load being worked on: the challenge's load, or the current lift's.</summary>
        public Load CurrentLoad
        {
            get
            {
                Challenge challenge = Current;
                return challenge != null ? challenge.GetLoad(IsSpawned ? CurrentLift.Value : 0) : null;
            }
        }

        /// <summary>Where the current load goes.</summary>
        public DeliveryZone CurrentZone
        {
            get
            {
                Challenge challenge = Current;
                return challenge != null ? challenge.GetZone(IsSpawned ? CurrentLift.Value : 0) : null;
            }
        }

        public int MaxTipOvers
        {
            get
            {
                Challenge challenge = Current;
                return challenge != null ? challenge.MaxTipOvers : 3;
            }
        }

        public int CurrentRopeBudget
        {
            get
            {
                Challenge challenge = Current;
                return challenge != null ? challenge.RopeBudget : 4;
            }
        }

        /// <summary>Challenge clock in seconds, including reset penalties. Works on every peer.</summary>
        public float ElapsedTime
        {
            get
            {
                if (!IsSpawned) return 0f;
                switch (Phase.Value)
                {
                    case ChallengePhase.Running:
                        if (!ClockRunning.Value) return 0f;
                        return Mathf.Max(0f, (float)(NetworkManager.ServerTime.Time - StartTime.Value)) + PenaltySeconds.Value;
                    case ChallengePhase.Completed:
                    case ChallengePhase.Failed:
                        return Result.Value.Seconds;
                    default:
                        return 0f;
                }
            }
        }

        /// <summary>True while the crew is being fired (the last tip-over's crash plays before the end screen).</summary>
        public bool CrewBeingFired => IsSpawned && Phase.Value == ChallengePhase.Running && TipOvers.Value >= MaxTipOvers;

        // ---- host-only state
        readonly HashSet<ulong> contributorIds = new HashSet<ulong>();
        readonly List<Vector3> pathBuffer = new List<Vector3>(4);
        float coopSeconds;
        float deliveryTimer;
        float lastResetRequestTime = -100f;
        float firedAt = -1f;
        bool pendingAutoStart;
        LoadCheckpoint activeCheckpoint;

        void Awake()
        {
            Instance = this;
        }

        public override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        public override void OnNetworkSpawn()
        {
            // Wait one frame so every in-scene object (loads, anchors...) is spawned before we reset them.
            if (IsServer && autoStartOnHost) pendingAutoStart = true;
        }

        public bool TryGetSpawnPose(int playerIndex, out Vector3 position, out Quaternion rotation)
        {
            Challenge challenge = Current;
            if (challenge != null) return challenge.TryGetSpawnPose(playerIndex, out position, out rotation);
            position = Vector3.up;
            rotation = Quaternion.identity;
            return false;
        }

        /// <summary>
        /// Can the crane hook take this load now (every peer)? Not when it is broken or already delivered, and in a job
        /// with lifts only the current lift's load.
        /// </summary>
        public bool IsGrabbable(Load load)
        {
            if (load == null || load.IsBroken || load.IsPlaced) return false;
            Challenge challenge = Current;
            if (challenge == null || !challenge.HasLifts || !challenge.IsJobLoad(load)) return true;
            return load == CurrentLoad;
        }

        // ================================================================== host loop

        void Update()
        {
            if (!IsSpawned || !IsServer) return;

            if (pendingAutoStart)
            {
                pendingAutoStart = false;
                ServerStartChallenge(CurrentIndex.Value);
                return;
            }

            if (Phase.Value != ChallengePhase.Running) return;

            Challenge challenge = Current;
            Load load = CurrentLoad;
            if (challenge == null || load == null) return;

            // Crane jobs: the clock starts once the first worker has climbed on.
            if (!ClockRunning.Value)
            {
                CraneRig crane = CraneRig.Instance;
                if (crane != null && crane.IsSpawned && !crane.AnySeatTaken) return;
                StartTime.Value = NetworkManager.ServerTime.Time;
                ClockRunning.Value = true;
                ServerFeedback(FeedbackType.ClockStarted, crane != null ? crane.transform.position : Vector3.zero);
            }

            // Fired: the last tip-over's crash plays, then the end screen.
            if (firedAt >= 0f)
            {
                if (Time.time >= firedAt) ServerFinish(false, FailReason.Fired);
                return;
            }

            // Fail states (GDD 7)
            if (challenge.TimeLimit > 0f && ElapsedTime >= challenge.TimeLimit)
            {
                ServerFinish(false, FailReason.TimeUp);
                return;
            }
            for (int i = 0; i < challenge.LiftCount; i++)
            {
                Load jobLoad = challenge.GetLoad(i);
                if (jobLoad != null && jobLoad.IsSpawned && jobLoad.Destroyed.Value)
                {
                    ServerFinish(false, FailReason.LoadDestroyed);
                    return;
                }
            }

            // Nothing counts while the crane lies on its side (it resets itself after a few seconds).
            CraneRig rig = CraneRig.Instance;
            if (rig != null && rig.IsSpawned && rig.IsTipping)
            {
                deliveryTimer = 0f;
                DeliveryProgress.Value = 0f;
                return;
            }

            if (load.VisualCenter.y < challenge.KillHeight)
            {
                ServerResetLoad(true);
                return;
            }

            // Delivery: inside the zone and nearly still for RequiredHoldTime seconds. In a forgiving zone a wobble only
            // runs the timer back slowly; leaving the zone starts it over.
            DeliveryZone zone = CurrentZone;
            bool inside = zone != null && zone.IsLoadInside(load);
            if (inside && zone.IsLoadSettled(load)) deliveryTimer += Time.deltaTime;
            else if (inside && zone.Forgiving) deliveryTimer = Mathf.Max(0f, deliveryTimer - Time.deltaTime * 0.5f);
            else deliveryTimer = 0f;

            float progress = zone != null && zone.RequiredHoldTime > 0f ? Mathf.Clamp01(deliveryTimer / zone.RequiredHoldTime) : 0f;
            DeliveryProgress.Value = Mathf.Round(progress * 20f) / 20f;
            if (zone != null && deliveryTimer >= zone.RequiredHoldTime)
            {
                if (challenge.HasLifts && CurrentLift.Value < challenge.LiftCount - 1) ServerCompleteLift(load, zone);
                else ServerFinish(true, FailReason.None);
                return;
            }

            TrackTeamwork(load, Time.deltaTime);
        }

        void TrackTeamwork(Load load, float dt)
        {
            CraneRig rig = CraneRig.Instance;
            if (rig != null && rig.IsSpawned)
            {
                // The crane: everyone who played a part counts; "together" = 2+ players on the crane with a load on the hook.
                int onRig = 0;
                for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
                {
                    ulong id = rig.RiderOf(part);
                    if (id == CraneRig.Nobody) continue;
                    onRig++;
                    contributorIds.Add(id);
                }
                if (onRig >= 2 && rig.VisibleHeldLoad == load) coopSeconds += dt;
                Contributors.Value = contributorIds.Count;
                return;
            }

            int playersPulling = 0;
            foreach (Rope rope in Rope.All)
            {
                if (rope.State.Value == RopeState.Slack) continue;
                RopeAttachPoint a = rope.A, b = rope.B;
                if (a == null || b == null || (a.Load != load && b.Load != load)) continue;

                PlayerController player = a.Player != null ? a.Player : b.Player;
                if (player == null)
                {
                    // A winch operator counts as pulling on the rope they control.
                    RopeWinch winch = a.Winch != null ? a.Winch : b.Winch;
                    if (winch != null && winch.HasOperator) player = PlayerController.FindByClientId(winch.OperatorClientId.Value);
                }
                if (player == null) continue;

                playersPulling++;
                contributorIds.Add(player.OwnerClientId);
            }

            if (playersPulling >= 2) coopSeconds += dt; // simultaneous action bonus
            Contributors.Value = contributorIds.Count;
        }

        // ================================================================== host actions

        public void ServerStartChallenge(int index)
        {
            if (!IsServer || ChallengeCount == 0) return;

            index = Mathf.Clamp(index, 0, ChallengeCount - 1);
            CurrentIndex.Value = index;
            Challenge challenge = challenges[index];
            CurrentLift.Value = 0;
            firedAt = -1f;
            TipOvers.Value = 0;
            TipOverHistory.Value = default;
            ProtectedHits.Value = 0;
            ProtectedPenalty.Value = 0;
            ServerChallengeStarting?.Invoke(); // e.g. the crane rig lets everyone off and resets

            foreach (RopeWinch winch in RopeWinch.All)
            {
                if (winch.IsSpawned) winch.ServerClearOperator();
            }
            RopeSystem ropes = RopeSystem.Instance;
            if (ropes != null) ropes.ServerRemoveAllRopes();

            foreach (Load load in Load.All)
            {
                if (load.IsSpawned) load.ServerResetToStart();
            }

            foreach (PlayerController player in PlayerController.All)
            {
                if (challenge.TryGetSpawnPose(player.PlayerIndex.Value, out Vector3 position, out Quaternion rotation))
                {
                    player.ServerTeleport(position, rotation);
                }
            }

            RopeBreaks.Value = 0;
            Resets.Value = 0;
            PenaltySeconds.Value = 0f;
            DeliveryProgress.Value = 0f;
            Contributors.Value = 0;
            Result.Value = default;
            contributorIds.Clear();
            coopSeconds = 0f;
            deliveryTimer = 0f;
            activeCheckpoint = null;

            StartTime.Value = NetworkManager.ServerTime.Time;
            ClockRunning.Value = !(challenge.ClockStartsWhenCrewClimbsOn && CraneRig.Instance != null);
            Phase.Value = ChallengePhase.Running;
            ServerFeedback(FeedbackType.ChallengeStart, challenge.transform.position, index);
        }

        /// <summary>One lift of the job is delivered: the load stays where it is and the next lift starts (a checkpoint).</summary>
        void ServerCompleteLift(Load load, DeliveryZone zone)
        {
            ServerLiftCompleted?.Invoke(load); // the crane hook lets go of it
            load.ServerPlace();
            CurrentLift.Value = CurrentLift.Value + 1;
            deliveryTimer = 0f;
            DeliveryProgress.Value = 0f;
            activeCheckpoint = null;
            ServerFeedback(FeedbackType.LiftDelivered, zone != null ? zone.Center : load.transform.position, CurrentLift.Value);
        }

        void ServerFinish(bool delivered, FailReason reason)
        {
            Challenge challenge = Current;
            float seconds = ElapsedTime;
            firedAt = -1f;

            int liftCount = challenge != null ? challenge.LiftCount : 1;
            float damage = 0f;
            int counted = 0;
            for (int i = 0; i < liftCount; i++)
            {
                Load jobLoad = challenge != null ? challenge.GetLoad(i) : null;
                if (jobLoad == null) continue;
                damage += jobLoad.DamagePercent;
                counted++;
            }

            var result = new ChallengeResult
            {
                Delivered = delivered,
                Fail = reason,
                Seconds = seconds,
                DamagePercent = counted > 0 ? damage / counted : 0f,
                RopeBreaks = RopeBreaks.Value,
                Resets = Resets.Value,
                Contributors = contributorIds.Count,
                CoopSeconds = coopSeconds,
                TipOvers = TipOvers.Value,
                ProtectedHits = ProtectedHits.Value,
                ProtectedPenalty = ProtectedPenalty.Value,
                LiftCount = liftCount,
                LiftsDelivered = delivered ? liftCount : Mathf.Clamp(CurrentLift.Value, 0, liftCount),
            };

            if (delivered)
            {
                float par = challenge != null ? challenge.ParTime : 0f;
                result.TimeBonus = seconds < par ? Mathf.RoundToInt((par - seconds) * timeBonusPerSecondUnderPar) : 0;
                result.DamagePenalty = Mathf.RoundToInt(result.DamagePercent * 100f * damagePenaltyPerPercent);
                result.RopeBreakPenalty = result.RopeBreaks * ropeBreakPenalty;
                result.ResetPenalty = result.Resets * resetPenalty;
                result.TipOverPenalty = result.TipOvers * tipOverPenalty;
                result.TeamworkBonus = Mathf.Max(0, result.Contributors - 1) * bonusPerExtraContributor
                                       + Mathf.Min(maxCoopBonus, Mathf.RoundToInt(coopSeconds * coopBonusPerSecond));
                int score = deliveryScore + result.TimeBonus - result.DamagePenalty - result.RopeBreakPenalty
                            - result.ResetPenalty - result.TipOverPenalty - result.ProtectedPenalty + result.TeamworkBonus;
                result.Score = Mathf.Max(0, score);
                result.Grade = (byte)(score >= gradeS ? 'S' : score >= gradeA ? 'A' : score >= gradeB ? 'B' : score >= gradeC ? 'C' : 'D');
            }
            else
            {
                result.Grade = (byte)'F';
            }

            // Write Result before Phase so clients never see "Completed" with an empty result.
            Result.Value = result;
            Phase.Value = delivered ? ChallengePhase.Completed : ChallengePhase.Failed;
            DeliveryProgress.Value = delivered ? 1f : 0f;

            DeliveryZone zone = CurrentZone;
            Vector3 where = zone != null ? zone.Center : Vector3.zero;
            ServerFeedback(delivered ? FeedbackType.Delivered : FeedbackType.Failed, where, (int)reason);
        }

        /// <summary>Puts the current load back on its checkpoint (GDD 7 Recovery: time penalty, no full restart).</summary>
        public void ServerResetLoad(bool automatic)
        {
            ServerResetLoad(true, true);
        }

        /// <param name="countAsReset">False after a crane tip-over (the tip-over is its own penalty, no reset counted).</param>
        /// <param name="feedback">Play the "Load reset" cue and toast.</param>
        public void ServerResetLoad(bool countAsReset, bool feedback)
        {
            if (!IsServer) return;
            Load load = CurrentLoad;
            if (load == null || load.Destroyed.Value) return; // broken apart: only a restart brings it back

            RopeSystem ropes = RopeSystem.Instance;
            if (ropes != null) ropes.ServerRemoveRopesOnLoad(load);
            ServerLoadResetting?.Invoke(load); // e.g. the crane hook lets go of it
            load.ServerResetToCheckpoint();
            deliveryTimer = 0f;

            if (countAsReset && Phase.Value == ChallengePhase.Running)
            {
                Resets.Value = Resets.Value + 1;
                Challenge challenge = Current;
                PenaltySeconds.Value = PenaltySeconds.Value + (challenge != null ? challenge.ResetTimePenalty : 0f);
            }
            if (feedback) ServerFeedback(FeedbackType.LoadReset, load.transform.position);
        }

        /// <summary>
        /// Host, from the crane: it just went over. Counts on the Tip-Over meter while a job runs and returns true if
        /// that got the crew fired (the job then fails after the crash).
        /// </summary>
        public bool ServerOnTipOver(TipOverRecord record)
        {
            if (!IsServer || Phase.Value != ChallengePhase.Running || firedAt >= 0f) return false;
            record.Seconds = ElapsedTime;
            record.Lift = (byte)Mathf.Clamp(CurrentLift.Value, 0, 255);
            TipOvers.Value = TipOvers.Value + 1;
            TipOverHistory.Value = TipOverHistory.Value.With(record);
            deliveryTimer = 0f;

            if (TipOvers.Value < MaxTipOvers) return false;
            firedAt = Time.time + firedDelay;
            return true;
        }

        /// <summary>Host, from a <see cref="ProtectedObject"/>: a load hit it. Returns false if it didn't count.</summary>
        public bool ServerOnProtectedHit(ProtectedObject target, Vector3 point)
        {
            if (!IsServer || target == null || Phase.Value != ChallengePhase.Running || !ClockRunning.Value) return false;
            ProtectedHits.Value = ProtectedHits.Value + 1;
            ProtectedPenalty.Value = ProtectedPenalty.Value + target.Penalty;
            ServerFeedback(FeedbackType.ProtectedHit, point, target.Penalty);
            return true;
        }

        public void ServerOnRopeSnapped(Rope rope)
        {
            if (!IsServer) return;
            if (Phase.Value == ChallengePhase.Running) RopeBreaks.Value = RopeBreaks.Value + 1;

            Vector3 where = rope.transform.position;
            if (rope.TryGetPath(pathBuffer, true)) where = Vector3.Lerp(pathBuffer[0], pathBuffer[pathBuffer.Count - 1], 0.5f);
            ServerFeedback(FeedbackType.RopeSnap, where);
        }

        public void ServerTryActivateCheckpoint(LoadCheckpoint checkpoint, Load load)
        {
            if (!IsServer || checkpoint == null || load == null || activeCheckpoint == checkpoint) return;
            activeCheckpoint = checkpoint;
            load.ServerSetCheckpoint(checkpoint.RespawnPosition, checkpoint.RespawnRotation);
            ServerFeedback(FeedbackType.Checkpoint, checkpoint.RespawnPosition);
        }

        // ---- host menu buttons (the host is the server, so these run locally)

        public void HostRestart()
        {
            if (IsServer) ServerStartChallenge(CurrentIndex.Value);
        }

        public void HostNext()
        {
            if (IsServer && ChallengeCount > 0) ServerStartChallenge((CurrentIndex.Value + 1) % ChallengeCount);
        }

        public void HostSelect(int index)
        {
            if (IsServer) ServerStartChallenge(index);
        }

        // ================================================================== RPCs

        /// <summary>Any player may ask for a load reset (hold Backspace). Rate limited on the host.</summary>
        [Rpc(SendTo.Server)]
        public void RequestLoadResetRpc()
        {
            if (Time.time - lastResetRequestTime < loadResetCooldown) return;
            CraneRig rig = CraneRig.Instance;
            if (rig != null && rig.IsSpawned && rig.IsTipping) return; // the crane resets everything itself
            lastResetRequestTime = Time.time;
            ServerResetLoad(false);
        }

        /// <param name="data">Extra info for the event (the challenge index for ChallengeStart).</param>
        public void ServerFeedback(FeedbackType type, Vector3 position, int data = 0)
        {
            if (IsServer && IsSpawned) FeedbackRpc(type, position, data);
        }

        // RPCs can arrive before NetworkVariable deltas of the same tick, so anything the receiver
        // needs (like the new challenge index) travels inside the RPC itself.
        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void FeedbackRpc(FeedbackType type, Vector3 position, int data)
        {
            FeedbackFX.Play(type, position, data);
        }
    }
}
