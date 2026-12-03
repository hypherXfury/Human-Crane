using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Rope interactions (GDD 5.2): attach, tie off, take a rope end, route over a pulley, release, operate a winch, ping.
    ///
    /// The owning client picks a target and shows the prompt; it then only sends a request.
    /// The host validates distance, socket availability and the rope budget before changing anything (GDD 10).
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public class PlayerInteraction : NetworkBehaviour
    {
        public static PlayerInteraction Local { get; private set; }

        /// <summary>Interactable the local player is aiming at (used for socket highlights).</summary>
        public static NetworkBehaviour LocalTarget { get; private set; }

        [SerializeField] float interactRange = 2.6f;
        [Tooltip("Extra range the host allows, to absorb network latency.")]
        [SerializeField] float serverRangeTolerance = 1.5f;
        [Tooltip("Targets further than this angle from the camera's aim are ignored.")]
        [SerializeField] float maxAimAngle = 65f;
        [Tooltip("Seconds Release must be held (prevents accidental detach, GDD 12).")]
        [SerializeField] float releaseHoldTime = 0.6f;
        [SerializeField] float resetHoldTime = 1.2f;
        [SerializeField] float pingRange = 80f;

        PlayerController controller;
        float releaseHold;
        bool releaseConsumed;
        float resetHold;
        bool resetConsumed;
        float nextPingTime; // host only
        readonly RaycastHit[] aimHits = new RaycastHit[16];

        static readonly NetworkBehaviourReference NoTarget = new NetworkBehaviourReference(null);

        public NetworkBehaviour Target { get; private set; }
        /// <summary>Crane part the local player (off the rig) is aiming at and can take with E, or None.</summary>
        public RigPart RigTarget { get; private set; }
        Vector3 rigTargetPoint;
        public float ReleaseProgress => releaseHoldTime > 0f ? Mathf.Clamp01(releaseHold / releaseHoldTime) : 0f;
        public float ResetProgress => resetHoldTime > 0f ? Mathf.Clamp01(resetHold / resetHoldTime) : 0f;

        Vector3 ReachOrigin => transform.position + Vector3.up * 1.1f;

        void Awake()
        {
            controller = GetComponent<PlayerController>();
        }

        public override void OnNetworkSpawn()
        {
            if (IsOwner) Local = this;
        }

        public override void OnNetworkDespawn()
        {
            if (Local == this)
            {
                Local = null;
                LocalTarget = null;
            }
        }

        // ================================================================== owner

        void Update()
        {
            if (!IsSpawned || !IsOwner) return;

            LocalInput input = LocalInput.Instance;
            float dt = Time.deltaTime;

            Target = FindTarget();
            LocalTarget = Target;

            // Crane rig: which part we're aiming at (off the rig), or what our part does with E.
            CraneRig rig = CraneRig.Instance;
            RigPart part = rig != null ? rig.SeatOf(OwnerClientId) : RigPart.None;
            RigTarget = RigPart.None;
            if (rig != null && part == RigPart.None)
            {
                Camera cam = Camera.main;
                Vector3 camPosition = cam != null ? cam.transform.position : ReachOrigin;
                Vector3 camForward = cam != null ? cam.transform.forward : transform.forward;
                RigTarget = rig.FindStation(ReachOrigin, camPosition, camForward, rig.MountRange, maxAimAngle, out rigTargetPoint);
            }

            // Interact (E)
            if (input.InteractPressed)
            {
                RopeWinch operating = RopeWinch.FindOperatedBy(OwnerClientId);
                if (part == RigPart.Hook) rig.RequestGrabRpc();                  // grab / let go of the load
                else if (part != RigPart.None && UsesHookBlock(rig)) rig.RequestGrabRpc(); // no Hook player: hook / unhook
                else if (part != RigPart.None) rig.RequestDismountRpc();         // E again = get off
                else if (RigTarget != RigPart.None) rig.RequestMountRpc(RigTarget);
                else if (operating != null) InteractRpc(new NetworkBehaviourReference(operating.Point)); // E again = stop
                else if (Target != null) InteractRpc(new NetworkBehaviourReference(Target));
            }

            // Swap parts (F): the crew rotates through the parts they hold (the host checks it is between lifts).
            if (input.SwapPressed && part != RigPart.None) rig.RequestSwapRpc();

            // Hold-to-release (R): drop a rope, or get off the crane rig.
            bool canRelease = part != RigPart.None || controller.HeldRope != null ||
                              (Target is RopeAttachPoint point && point.Occupant != null);
            if (input.ReleaseHeld && canRelease && !releaseConsumed)
            {
                releaseHold += dt;
                if (releaseHold >= releaseHoldTime)
                {
                    releaseConsumed = true;
                    releaseHold = 0f;
                    if (part != RigPart.None) rig.RequestDismountRpc();
                    else ReleaseRpc(Target != null ? new NetworkBehaviourReference(Target) : NoTarget);
                }
            }
            else
            {
                releaseHold = 0f;
                if (!input.ReleaseHeld) releaseConsumed = false;
            }

            // Hold-to-reset the load to its checkpoint (Backspace)
            ChallengeManager manager = ChallengeManager.Instance;
            if (input.ResetLoadHeld && !resetConsumed && manager != null && manager.IsSpawned)
            {
                resetHold += dt;
                if (resetHold >= resetHoldTime)
                {
                    resetConsumed = true;
                    resetHold = 0f;
                    manager.RequestLoadResetRpc();
                }
            }
            else
            {
                resetHold = 0f;
                if (!input.ResetLoadHeld) resetConsumed = false;
            }

            // Ping (Q / middle mouse)
            if (input.PingPressed && TryGetAimPoint(out Vector3 aimPoint)) PingRpc(aimPoint);
        }

        NetworkBehaviour FindTarget()
        {
            Camera cam = Camera.main;
            Vector3 origin = ReachOrigin;
            Vector3 camPosition = cam != null ? cam.transform.position : origin;
            Vector3 camForward = cam != null ? cam.transform.forward : transform.forward;

            NetworkBehaviour best = null;
            float bestScore = float.MaxValue;

            void Consider(NetworkBehaviour candidate, Vector3 position)
            {
                float distance = Vector3.Distance(origin, position);
                if (distance > interactRange) return;
                float angle = Vector3.Angle(camForward, position - camPosition);
                if (angle > maxAimAngle) return;
                float score = angle + distance * 10f; // prefer what you aim at, then what is close
                if (score < bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }

            foreach (RopeAttachPoint point in RopeAttachPoint.All)
            {
                if (point.IsSpawned && point.IsTargetable) Consider(point, point.WorldPosition);
            }
            foreach (RopePulley pulley in RopePulley.All)
            {
                if (pulley.IsSpawned) Consider(pulley, pulley.InteractPosition);
            }
            return best;
        }

        bool TryGetAimPoint(out Vector3 point)
        {
            point = default;
            Camera cam = Camera.main;
            if (cam == null) return false;

            var ray = new Ray(cam.transform.position, cam.transform.forward);
            int count = Physics.RaycastNonAlloc(ray, aimHits, pingRange, ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = aimHits[i];
                if (hit.collider.GetComponentInParent<PlayerController>() == controller) continue; // ignore self
                if (hit.distance < best)
                {
                    best = hit.distance;
                    point = hit.point;
                }
            }
            return best < float.MaxValue;
        }

        /// <summary>
        /// No Hook player and this player runs the winch (solo: the player on the beam): E hooks / unhooks the load
        /// with the hook block instead of getting off (hold R gets off). Every peer.
        /// </summary>
        bool UsesHookBlock(CraneRig rig)
        {
            return rig != null && rig.IsSpawned && rig.HookBlockInUse && rig.Controls(OwnerClientId, RigPart.Winch) && rig.HookBlock != null;
        }

        /// <summary>Context prompt for the HUD (null when there is nothing to say).</summary>
        public string GetPrompt(out Vector3 worldPosition) => GetPrompt(out worldPosition, out _);

        /// <summary>
        /// Context prompt for the HUD (null when there is nothing to say). <paramref name="fixedOnScreen"/>: show it at
        /// a fixed spot on screen instead of at <paramref name="worldPosition"/> (the crane's stations, whose labels
        /// it would otherwise cover).
        /// </summary>
        public string GetPrompt(out Vector3 worldPosition, out bool fixedOnScreen)
        {
            worldPosition = transform.position + Vector3.up * 2f;
            fixedOnScreen = false;
            string rigPrompt = GetRigPrompt(ref worldPosition, ref fixedOnScreen);
            if (rigPrompt != null) return rigPrompt;
            Rope held = controller.HeldRope;

            RopeWinch operating = RopeWinch.FindOperatedBy(OwnerClientId);
            if (operating != null)
            {
                worldPosition = operating.transform.position + Vector3.up * 0.6f;
                return operating.Stalled.Value
                    ? "TOO HEAVY!  [S] Pay out   [E] Stop"
                    : "[W] Reel in   [S] Pay out   [E] Stop";
            }

            // Walking away with a taut rope = hauling. Say so when one worker isn't enough.
            if (held != null && controller.IsHaulStalled)
            {
                worldPosition = transform.position + Vector3.up * 2.1f;
                return "TOO HEAVY to haul alone! Get a teammate on another rope";
            }

            // Bracing with a rope in hand = hand winding mode.
            if (held != null && LocalInput.Instance.BraceHeld)
            {
                worldPosition = transform.position + Vector3.up * 2.1f;
                if (controller.IsHandWindStalled) return "TOO HEAVY to haul alone!   Holding...   [S] Pay out";
                return held.State.Value == RopeState.Slack
                    ? "[W] Wind in slack   [S] Pay out"
                    : "[W] Haul in   [S] Pay out   (let go of Right Mouse to walk)";
            }

            if (Target is RopeAttachPoint point)
            {
                worldPosition = point.WorldPosition + Vector3.up * 0.35f;
                Rope occupant = point.Occupant;
                RopeSystem ropes = RopeSystem.Instance;
                if (held == null)
                {
                    if (occupant == null)
                    {
                        string budget = ropes != null ? $"  ({ropes.ActiveRopeCount}/{ropes.RopeBudget} ropes)" : "";
                        return "[E] Attach rope" + budget;
                    }
                    if (point.Winch != null) return "[E] Operate winch    [Hold R] Remove rope";
                    return "[E] Take rope end    [Hold R] Remove rope";
                }
                if (occupant != null) return "Occupied    [Hold R] Drop your rope";
                RopeAttachPoint otherEnd = held.OtherEnd(controller.Harness);
                if (otherEnd != null && otherEnd.Body != null && otherEnd.Body == point.Body) return "Your rope is already on this object";
                return "[E] Tie your rope here";
            }

            if (Target is RopePulley pulley)
            {
                worldPosition = pulley.InteractPosition + Vector3.up * 0.35f;
                if (held == null) return "Pulley: hold a rope to route it";
                if (held.Pulley == pulley) return "[E] Take rope off pulley";
                return "[E] Route rope over pulley";
            }

            if (held != null) return "[Hold R] Drop rope";
            return null;
        }

        /// <summary>
        /// Crane rig prompt: taking a part, the Hook's grab / let go, or hooking a load with the hook block. Null when the
        /// rig has nothing to say.
        /// </summary>
        string GetRigPrompt(ref Vector3 worldPosition, ref bool fixedOnScreen)
        {
            CraneRig rig = CraneRig.Instance;
            if (rig == null || !rig.IsSpawned) return null;
            RigPart part = rig.SeatOf(OwnerClientId);

            if (part == RigPart.Hook)
            {
                Load held = rig.VisibleHeldLoad;
                if (held != null)
                {
                    worldPosition = CraneRig.RingPoint(held) + Vector3.up * 0.4f;
                    return "[E] Let go of the " + held.DisplayName.ToLowerInvariant();
                }
                Load near = rig.FindGrabbableLoad(rig.HookHandsPoint(controller), rig.GrabRange);
                if (near != null)
                {
                    worldPosition = CraneRig.RingPoint(near) + Vector3.up * 0.4f;
                    return "[E] Grab the " + near.DisplayName.ToLowerInvariant();
                }
                return null;
            }
            if (part != RigPart.None)
            {
                // No Hook player: whoever runs the winch hooks the load with the hook block (E).
                if (!UsesHookBlock(rig)) return null; // the HUD shows the part's controls
                Load held = rig.VisibleHeldLoad;
                if (held != null)
                {
                    worldPosition = CraneRig.RingPoint(held) + Vector3.up * 0.5f;
                    return "[E] Unhook the " + held.DisplayName.ToLowerInvariant();
                }
                Load near = rig.FindGrabbableLoad(rig.HookBlock.VisualSlingPoint, rig.HookBlockGrabRange);
                if (near == null) return null;
                worldPosition = CraneRig.RingPoint(near) + Vector3.up * 0.5f;
                return "[E] Hook the " + near.DisplayName.ToLowerInvariant();
            }

            if (RigTarget == RigPart.None) return null;
            worldPosition = rigTargetPoint + Vector3.up * 0.5f;
            fixedOnScreen = true;
            ulong rider = rig.RiderOf(RigTarget);
            if (rider != CraneRig.Nobody)
            {
                string name = PlayerController.FindByClientId(rider) is PlayerController p ? p.DisplayName : "someone";
                return $"{RigHUD.PartName(RigTarget)}: {name}";
            }
            switch (RigTarget)
            {
                case RigPart.Counterweight: return "[E] Climb on as the COUNTERWEIGHT";
                case RigPart.Pivot: return "[E] Take the PIVOT (turn the crane)";
                case RigPart.Winch: return "[E] Take the WINCH";
                case RigPart.Hook: return "[E] Clip in as the HOOK";
                default: return null;
            }
        }

        // ================================================================== host: requests

        bool InRange(Vector3 position)
        {
            return Vector3.Distance(ReachOrigin, position) <= interactRange + serverRangeTolerance;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void InteractRpc(NetworkBehaviourReference targetReference)
        {
            if (RopeSystem.Instance == null || !targetReference.TryGet(out NetworkBehaviour target)) return;

            InteractionResult result = InteractionResult.None;
            if (target is RopeAttachPoint point) result = ServerInteractWithPoint(point);
            else if (target is RopePulley pulley) result = ServerInteractWithPulley(pulley);

            if (result != InteractionResult.None) NotifyRpc(result);
        }

        InteractionResult ServerInteractWithPoint(RopeAttachPoint point)
        {
            if (!point.IsTargetable) return InteractionResult.None;
            if (!InRange(point.WorldPosition)) return InteractionResult.TooFar;

            RopeSystem ropes = RopeSystem.Instance;
            ChallengeManager manager = ChallengeManager.Instance;
            Rope held = controller.HeldRope;
            Rope occupant = point.Occupant;

            // Winch with a rope on it and empty hands: start / stop operating.
            if (point.Winch != null && held == null && occupant != null)
            {
                RopeWinch winch = point.Winch;
                if (winch.OperatorClientId.Value == OwnerClientId)
                {
                    winch.ServerClearOperator();
                    return InteractionResult.WinchStopped;
                }
                if (winch.HasOperator) return InteractionResult.Occupied;

                RopeWinch previous = RopeWinch.FindOperatedBy(OwnerClientId);
                if (previous != null) previous.ServerClearOperator();
                winch.ServerSetOperator(OwnerClientId);
                return InteractionResult.WinchStarted;
            }

            if (held == null)
            {
                if (occupant == null)
                {
                    // Grab / attach: new rope from this point to my harness.
                    if (!ropes.ServerCanCreateRope()) return InteractionResult.NoRopesLeft;
                    if (ropes.ServerCreateRope(point, controller.Harness, controller.PlayerIndex.Value) == null) return InteractionResult.None;
                    if (manager != null) manager.ServerFeedback(FeedbackType.Attach, point.WorldPosition);
                    return InteractionResult.RopeAttached;
                }

                // Take an existing rope end into my hands.
                if (!ropes.ServerMoveEndpoint(occupant, point, controller.Harness, false)) return InteractionResult.RopeTooShort;
                if (manager != null) manager.ServerFeedback(FeedbackType.Attach, point.WorldPosition);
                return InteractionResult.RopeTaken;
            }

            // Holding a rope: tie it off here.
            if (occupant != null) return InteractionResult.Occupied;
            RopeAttachPoint otherEnd = held.OtherEnd(controller.Harness);
            if (otherEnd != null && otherEnd.Body != null && otherEnd.Body == point.Body) return InteractionResult.SameObject;
            if (!ropes.ServerMoveEndpoint(held, controller.Harness, point, true)) return InteractionResult.RopeTooShort;
            if (manager != null) manager.ServerFeedback(FeedbackType.Attach, point.WorldPosition);
            return InteractionResult.RopeTied;
        }

        InteractionResult ServerInteractWithPulley(RopePulley pulley)
        {
            if (!InRange(pulley.InteractPosition)) return InteractionResult.TooFar;

            Rope held = controller.HeldRope;
            if (held == null) return InteractionResult.NeedRopeForPulley;

            RopeSystem ropes = RopeSystem.Instance;
            if (held.Pulley == pulley)
            {
                ropes.ServerSetPulley(held, null, controller.Harness);
                return InteractionResult.RopeUnrouted;
            }
            if (pulley.RopeCount >= pulley.MaxRopes) return InteractionResult.PulleyFull;
            if (!ropes.ServerSetPulley(held, pulley, controller.Harness)) return InteractionResult.RopeTooShort;
            return InteractionResult.RopeRouted;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void ReleaseRpc(NetworkBehaviourReference targetReference)
        {
            RopeSystem ropes = RopeSystem.Instance;
            if (ropes == null) return;
            ChallengeManager manager = ChallengeManager.Instance;

            // 1) Let go of the rope in my hands.
            Rope held = controller.HeldRope;
            if (held != null)
            {
                if (manager != null) manager.ServerFeedback(FeedbackType.Detach, controller.Harness.WorldPosition);
                ropes.ServerRemoveRope(held);
                NotifyRpc(InteractionResult.RopeReleased);
                return;
            }

            // 2) Otherwise remove the rope attached to the targeted point.
            if (targetReference.TryGet(out RopeAttachPoint point) && point.IsTargetable && InRange(point.WorldPosition))
            {
                Rope occupant = point.Occupant;
                if (occupant != null)
                {
                    if (manager != null) manager.ServerFeedback(FeedbackType.Detach, point.WorldPosition);
                    ropes.ServerRemoveRope(occupant);
                    NotifyRpc(InteractionResult.RopeReleased);
                    return;
                }
            }

            NotifyRpc(InteractionResult.NothingToRelease);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        void PingRpc(Vector3 point)
        {
            if (Time.time < nextPingTime) return;
            nextPingTime = Time.time + 0.4f;
            ShowPingRpc(point, controller.PlayerIndex.Value);
        }

        [Rpc(SendTo.ClientsAndHost, InvokePermission = RpcInvokePermission.Server)]
        void ShowPingRpc(Vector3 point, int playerIndex)
        {
            PingSystem.Add(point, playerIndex);
            FeedbackFX.Play(FeedbackType.Ping, point);
        }

        [Rpc(SendTo.Owner, InvokePermission = RpcInvokePermission.Server)]
        void NotifyRpc(InteractionResult result)
        {
            GameHUD.ShowInteractionResult(result);
        }
    }
}
