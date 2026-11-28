using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// The human crane (new GDD: "The crane parts", "Rig physics model"). A beam on a post, turned by the Pivot,
    /// balanced by the Counterweight walking its back end, with one winch rope from the beam tip down to the Hook.
    ///
    /// Balance: the beam's tilt comes from the turning force about the pivot,
    ///   M_net = (rope pull at the tip × share) × L_tip + swing − counterweight mass × distance − beam correction,
    /// shown as a gauge from -1 (back heavy) to +1 (front heavy). The rope pull is measured by the rope solver, so a
    /// load only counts once it actually hangs on the rope, and a swinging load pulls harder. The beam tilt is a damped
    /// spring toward the gauge (max 25°); it is not a free rigidbody.
    ///
    /// Parts: players take one by walking up to it and pressing E (hold R / E again to get off). A part nobody plays is
    /// merged into a teammate's (Pivot → the Counterweight's A/D, Winch → the Hook's wheel / triggers), and an empty
    /// Counterweight is a robot arm that slides to keep the beam level (so the rig works with any number of players).
    /// Counterweight, Pivot and Winch players ride the rig: the host places them from the rig's pose every step.
    /// The Hook player stays a normal physics body: the rope holds their harness (walk when it is slack, swing when it
    /// lifts them), and the load they grab hangs below their feet on a short sling.
    ///
    /// Host only simulates. Clients see the turntable and beam through NetworkTransforms on those children, players
    /// through their own NetworkTransforms, and the gauge, rope length and seats through NetworkVariables.
    ///
    /// Tip-over (new GDD, "Shared failure: the Tip-Over meter"): red on the gauge for 1.5 s and the beam tips like a
    /// seesaw. The crew is launched off their parts, the load drops off the hook and takes damage, and 4 s later the
    /// crane stands up again pointing at the load's checkpoint, the load is back there and everyone is back on their
    /// part. The ChallengeManager counts it on the Tip-Over meter (3 and the crew is fired).
    /// Role swap (new GDD: "Each player switches roles with one button between lifts"): F rotates the crew through the
    /// parts they hold, while no load is on the hook.
    /// </summary>
    [DefaultExecutionOrder(-60)] // before PlayerController (-50): riders follow this step's beam pose
    public class CraneRig : NetworkBehaviour
    {
        public const ulong Nobody = ulong.MaxValue;
        public static CraneRig Instance { get; private set; }

        [Header("Parts (set by Human Crane → Balcony Job → Build Graybox Scene)")]
        [Tooltip("Turns with the rig (yaw). The post, winch drum and stations are its children. Needs a NetworkTransform " +
                 "(local space, rotation Y only).")]
        [SerializeField] Transform turntable;
        [Tooltip("Top of the post: the beam tilts around this point's local X axis; beam forward = +Z. Needs a " +
                 "NetworkTransform (local space, rotation X only).")]
        [SerializeField] Transform beamPivot;
        [Tooltip("Where the rope leaves the front end of the beam (child of the beam pivot).")]
        [SerializeField] Transform tip;
        [SerializeField] Transform winchDrum;
        [Tooltip("Foot of the ladder: walk here and press E to climb on as the Counterweight.")]
        [SerializeField] Transform counterweightStation;
        [Tooltip("Where the Pivot player stands, hugging the post.")]
        [SerializeField] Transform pivotStation;
        [Tooltip("Where the Winch player stands, at the drum.")]
        [SerializeField] Transform winchStation;
        [SerializeField] RigHook hookBlock;
        [Tooltip("Riders on the rig don't collide with these (post, deck, beam, walkway, drum).")]
        [SerializeField] Collider[] rigColliders;

        [Header("Beam")]
        [Tooltip("Height (m) of the walkway the Counterweight stands on, above the beam pivot.")]
        [SerializeField] float walkwayHeight = 0.21f;
        [Tooltip("Closest (m) the Counterweight can stand to the pivot.")]
        [SerializeField] float backArmMin = 0.6f;
        [Tooltip("Farthest (m) the Counterweight can stand behind the pivot (the back end).")]
        [SerializeField] float backArmMax = 4.6f;
        [Tooltip("The beam never tilts more than this (degrees).")]
        [SerializeField] float maxTilt = 25f;
        [Tooltip("How quickly the beam follows the balance (spring frequency, rad/s).")]
        [SerializeField] float tiltFrequency = 2.2f;
        [SerializeField, Range(0.1f, 1.5f)] float tiltDampingRatio = 0.55f;

        [Header("Balance (kg·m)")]
        [Tooltip("Turning force (kg·m) for a full gauge. Beyond 80% of it the gauge is red.")]
        [SerializeField] float tolerance = 150f;
        [Tooltip("Share of the rope's real pull that counts toward the balance (lets one person balance a person " +
                 "plus a load; lower = more forgiving).")]
        [SerializeField, Range(0.05f, 1f)] float tipPullShare = 0.4f;
        [Tooltip("How heavy (kg) a player on the back end counts.")]
        [SerializeField] float counterweightMass = 90f;
        [Tooltip("Crouching makes the Counterweight this much heavier (GDD: +25%).")]
        [SerializeField] float crouchBonus = 0.25f;
        [Tooltip("A hop makes the Counterweight weightless for this long (GDD: 0.3 s).")]
        [SerializeField] float hopTime = 0.3f;
        [Tooltip("How much a swinging load adds (sideways rope pull, as a share of the vertical rule).")]
        [SerializeField] float swingFactor = 0.6f;
        [Tooltip("Seconds the swing effect takes to build up and die down.")]
        [SerializeField] float swingSmoothing = 0.6f;
        [Tooltip("Fixed correction (kg·m, + = front heavy) so an empty beam sits level.")]
        [SerializeField] float beamCorrection = 0f;
        [Tooltip("Smoothing (s) of the measured rope pull.")]
        [SerializeField] float pullSmoothing = 0.12f;

        [Header("Robot arm (when nobody plays the Counterweight)")]
        [SerializeField] bool autoCounterweight = true;
        [Tooltip("The robot arm counts like a person of this mass (kg).")]
        [SerializeField] float autoArmMass = 90f;
        [Tooltip("How fast (m/s) the robot arm slides along the beam.")]
        [SerializeField] float autoArmSpeed = 2.5f;

        [Header("Turning (Pivot)")]
        [Tooltip("Where the beam points when a job starts (degrees, 0 = +Z).")]
        [SerializeField] float startYaw = 180f;
        [Tooltip("Fastest turn (degrees per second).")]
        [SerializeField] float maxTurnSpeed = 22f;
        [SerializeField] float turnAcceleration = 30f;
        [Tooltip("How hard (deg/s²) the rig holds still with nobody pushing it.")]
        [SerializeField] float idleHold = 20f;
        [Tooltip("How hard (deg/s²) the rig holds still while the Pivot braces (right mouse). A wild swing can still beat it.")]
        [SerializeField] float braceHold = 70f;
        [Tooltip("Rotational inertia (kg·m²): how much a sideways rope pull at the tip turns the rig.")]
        [SerializeField] float yawInertia = 9000f;

        [Header("Winch")]
        [SerializeField] float minRopeLength = 0.5f;
        [SerializeField] float maxRopeLength = 8f;
        [Tooltip("Rope length (m) at the start of a job (long enough for the hook block to lie on the ground).")]
        [SerializeField] float startRopeLength = 8f;
        [SerializeField] float reelInSpeed = 1.1f;
        [SerializeField] float payOutSpeed = 1.6f;
        [Tooltip("Above this rope pull (N) the winch can't raise the hook any further.")]
        [SerializeField] float maxReelForce = 4200f;

        [Header("Hook & load")]
        [Tooltip("Height (m) of the Hook player's harness (where the rope holds them) above their feet.")]
        [SerializeField] float hookHeight = 1.15f;
        [Tooltip("How close (m) the Hook player's hands must be to a load's attachment point to grab it.")]
        [SerializeField] float grabRange = 2.2f;
        [Tooltip("The load hangs this far (m) below the Hook player's feet once lifted.")]
        [SerializeField] float slingLength = 0.35f;
        [Tooltip("How fast (m/s) the sling shortens to that once the Hook player is off the ground.")]
        [SerializeField] float slingReelSpeed = 0.6f;

        [Header("Riders")]
        [Tooltip("How close (m) you must be to a part's station to take it.")]
        [SerializeField] float mountRange = 2.6f;
        [SerializeField] float beamWalkSpeed = 1.5f;
        [Tooltip("Walking the beam with Left Shift held (GDD: the Counterweight sprints back before the rig tips).")]
        [SerializeField] float beamRunSpeed = 3f;
        [SerializeField] float hopHeight = 0.35f;

        [Header("Tip-over (new GDD: red for 1.5 s and it goes over)")]
        [SerializeField] bool tipOvers = true;
        [Tooltip("Seconds the gauge may stay red (beyond 80%) before the crane tips over.")]
        [SerializeField] float redTimeToTip = 1.5f;
        [Tooltip("How far (degrees) the beam goes over, like a seesaw hitting its stop.")]
        [SerializeField] float tipOverAngle = 68f;
        [Tooltip("How fast the beam falls over (deg/s²).")]
        [SerializeField] float tipAcceleration = 160f;
        [Tooltip("How much it bounces back off the stop (0..1).")]
        [SerializeField, Range(0f, 0.8f)] float tipBounce = 0.3f;
        [Tooltip("Seconds until the crane, the crew and the load reset (GDD: 4 s).")]
        [SerializeField] float tipResetTime = 4f;
        [Tooltip("Seconds after a reset (or a job start) before the crane can go over again.")]
        [SerializeField] float tipGraceTime = 2f;
        [Tooltip("How hard (m/s) the Counterweight is launched when the back end flies up.")]
        [SerializeField] float launchSpeed = 8.5f;
        [Tooltip("How hard (m/s) the Pivot and Winch are knocked off the turntable.")]
        [SerializeField] float knockSpeed = 3.5f;
        [Tooltip("Damage (of the load's 100) a load on the hook takes in a tip-over. Its fall does no more damage.")]
        [SerializeField] float tipOverLoadDamage = 15f;

        [Header("Rope solver")]
        [SerializeField, Range(1, 30)] int iterations = 12;
        [SerializeField, Range(0.05f, 1f)] float stiffness = 0.3f;
        [SerializeField] float slop = 0.01f;
        [SerializeField] float maxCorrectionSpeed = 3f;

        // ---- replicated
        public NetworkVariable<ulong> CounterweightRider = new NetworkVariable<ulong>(Nobody);
        public NetworkVariable<ulong> PivotRider = new NetworkVariable<ulong>(Nobody);
        public NetworkVariable<ulong> HookRider = new NetworkVariable<ulong>(Nobody);
        public NetworkVariable<ulong> WinchRider = new NetworkVariable<ulong>(Nobody);
        /// <summary>-1 back heavy .. +1 front heavy (beyond ±1 = off the scale). Red beyond ±0.8.</summary>
        public NetworkVariable<float> Gauge = new NetworkVariable<float>(0f);
        public NetworkVariable<float> RopeLength = new NetworkVariable<float>(8f);
        /// <summary>Rope pull at the tip (N).</summary>
        public NetworkVariable<float> TipPull = new NetworkVariable<float>(0f);
        public NetworkVariable<bool> WinchStalled = new NetworkVariable<bool>(false);
        /// <summary>Robot arm distance (m) behind the pivot, or -1 while a player is the Counterweight.</summary>
        public NetworkVariable<float> AutoArm = new NetworkVariable<float>(-1f);
        /// <summary>x = front turning force, y = back turning force (kg·m), for the HUD / debug view.</summary>
        public NetworkVariable<Vector2> Moments = new NetworkVariable<Vector2>(Vector2.zero);
        public NetworkVariable<NetworkObjectReference> HeldLoad = new NetworkVariable<NetworkObjectReference>();
        /// <summary>The crane is going over / lying on its side (until it resets).</summary>
        public NetworkVariable<bool> Tipping = new NetworkVariable<bool>(false);
        /// <summary>+1 it went over front first (tip down), -1 back first.</summary>
        public NetworkVariable<sbyte> TipSide = new NetworkVariable<sbyte>(0);
        /// <summary>Seconds the gauge has been red (it tips at <see cref="RedTimeToTip"/>).</summary>
        public NetworkVariable<float> RedTime = new NetworkVariable<float>(0f);

        /// <summary>Beyond this gauge value (either way) the gauge is red.</summary>
        public const float RedZone = 0.8f;
        public bool IsTipping => IsSpawned && Tipping.Value;
        public float RedTimeToTip => redTimeToTip;
        public float TipResetTime => tipResetTime;
        /// <summary>When (Time.time on this peer) the current tip-over started.</summary>
        public float TipStartedAt { get; private set; } = -100f;
        /// <summary>True if anyone plays a part (every peer).</summary>
        public bool AnySeatTaken => IsSpawned && (CounterweightRider.Value != Nobody || PivotRider.Value != Nobody ||
                                                  HookRider.Value != Nobody || WinchRider.Value != Nobody);

        public Transform Turntable => turntable;
        public Transform BeamPivot => beamPivot;
        public Transform Tip => tip;
        public Transform WinchDrum => winchDrum;
        public RigHook HookBlock => hookBlock;
        public float WalkwayHeight => walkwayHeight;
        public float BackArmMax => backArmMax;
        public float MinRopeLength => minRopeLength;
        public float MaxRopeLength => maxRopeLength;
        public float HookHeight => hookHeight;
        public float GrabRange => grabRange;
        public float MountRange => mountRange;
        /// <summary>Where the beam points, flattened (rendered pose).</summary>
        public Vector3 BeamForwardFlat => Flat(turntable != null ? turntable.forward : transform.forward, Vector3.forward);

        const float Gravity = 9.81f;
        const float HangingPull = 150f; // rope pull (N) above which a Hook player off the ground is hanging

        // ---- host state
        float yaw, yawRate, tilt, tiltRate;
        float previousYaw, previousTilt;
        float ropeLength;
        Vector3 pullForce;     // smoothed rope force on the tip (N)
        float lastTension;     // this step's rope tension (N)
        float swingKg;
        float autoMoment;      // robot arm (kg·m)
        float cwDistance = 1f;
        float hopStart = -10f, hopUntil = -10f;
        Vector3 tipPrevious, tipVelocity;
        bool hasTipPrevious;
        Load heldLoad;
        Rigidbody heldBody;
        Collider[] heldColliders;
        Vector3 heldLocalRing;
        float slingMax;
        // tip-over
        bool tipping, tipFired;
        float tipSign, tipStart, redTimer, tipGraceUntil;
        readonly ulong[] tipSeats = { Nobody, Nobody, Nobody, Nobody, Nobody }; // by RigPart
        Load droppedLoad;

        enum RestoreKind { Rig, HookBlock, Load }

        /// <summary>
        /// Collisions to turn back on later, once the two are apart (a launched rider clear of the beam, a Hook player
        /// clear of the hook block or of the load they just let go).
        /// </summary>
        struct PendingRestore
        {
            public Collider[] A, B;   // A = the player
            public float At, Deadline;
            public ulong ClientId;
            public RestoreKind Kind;
            public Load Load;
        }
        readonly System.Collections.Generic.List<PendingRestore> pendingRestores = new System.Collections.Generic.List<PendingRestore>();

        // ================================================================== lifecycle

        void Awake()
        {
            Instance = this;
            if (GetComponent<CraneRigSolver>() == null) gameObject.AddComponent<CraneRigSolver>();
            if (GetComponent<RigVisuals>() == null) gameObject.AddComponent<RigVisuals>();
            if (GetComponent<RigHUD>() == null) gameObject.AddComponent<RigHUD>();
            if (GetComponent<RigAudio>() == null) gameObject.AddComponent<RigAudio>();
            if (turntable == null || beamPivot == null || tip == null || hookBlock == null)
            {
                Debug.LogError("[CraneRig] Turntable, Beam Pivot, Tip and Hook Block must be assigned " +
                               "(Human Crane → Balcony Job → Build Graybox Scene sets them).", this);
            }
        }

        public override void OnDestroy()
        {
            if (Instance == this) Instance = null;
            base.OnDestroy();
        }

        public override void OnNetworkSpawn()
        {
            Tipping.OnValueChanged += OnTippingChanged;
            if (Tipping.Value) TipStartedAt = Time.time;
            if (!IsServer) return;
            ChallengeManager.ServerChallengeStarting += ServerResetRig;
            ChallengeManager.ServerLoadResetting += OnLoadResetting;
            ChallengeManager.ServerLiftCompleted += OnLiftCompleted;
            ServerResetRig();
        }

        public override void OnNetworkDespawn()
        {
            Tipping.OnValueChanged -= OnTippingChanged;
            ChallengeManager.ServerChallengeStarting -= ServerResetRig;
            ChallengeManager.ServerLoadResetting -= OnLoadResetting;
            ChallengeManager.ServerLiftCompleted -= OnLiftCompleted;
        }

        /// <summary>A lift was delivered: the hook lets go, and the crew gets a moment to rebalance the suddenly light crane.</summary>
        void OnLiftCompleted(Load load)
        {
            OnLoadResetting(load);
            tipGraceUntil = Mathf.Max(tipGraceUntil, Time.time + tipGraceTime);
        }

        void OnTippingChanged(bool previous, bool current)
        {
            if (current && !previous) TipStartedAt = Time.time;
        }

        void OnLoadResetting(Load load)
        {
            if (load != null && load == heldLoad) ServerReleaseLoad();
        }

        // ================================================================== seats (every peer)

        public ulong RiderOf(RigPart part)
        {
            switch (part)
            {
                case RigPart.Counterweight: return CounterweightRider.Value;
                case RigPart.Pivot: return PivotRider.Value;
                case RigPart.Hook: return HookRider.Value;
                case RigPart.Winch: return WinchRider.Value;
                default: return Nobody;
            }
        }

        /// <summary>The part this player took (not the parts merged into it).</summary>
        public RigPart SeatOf(ulong clientId)
        {
            if (!IsSpawned || clientId == Nobody) return RigPart.None;
            if (CounterweightRider.Value == clientId) return RigPart.Counterweight;
            if (PivotRider.Value == clientId) return RigPart.Pivot;
            if (HookRider.Value == clientId) return RigPart.Hook;
            if (WinchRider.Value == clientId) return RigPart.Winch;
            return RigPart.None;
        }

        /// <summary>Who drives a part: its rider, or the teammate it is merged into (Pivot → Counterweight, Winch → Hook).</summary>
        public ulong ControllerIdOf(RigPart part)
        {
            switch (part)
            {
                case RigPart.Pivot: return PivotRider.Value != Nobody ? PivotRider.Value : CounterweightRider.Value;
                case RigPart.Winch: return WinchRider.Value != Nobody ? WinchRider.Value : HookRider.Value;
                default: return RiderOf(part);
            }
        }

        public bool Controls(ulong clientId, RigPart part) => clientId != Nobody && ControllerIdOf(part) == clientId;

        /// <summary>The local player's part (None if they are not on the rig or there is no rig).</summary>
        public static RigPart LocalPart
        {
            get
            {
                CraneRig rig = Instance;
                PlayerController local = PlayerController.Local;
                return rig != null && local != null ? rig.SeatOf(local.OwnerClientId) : RigPart.None;
            }
        }

        /// <summary>True when the local player runs the winch with the mouse wheel / triggers (so the wheel doesn't zoom).</summary>
        public static bool LocalUsesWinchLever
        {
            get
            {
                CraneRig rig = Instance;
                PlayerController local = PlayerController.Local;
                return rig != null && local != null && rig.IsSpawned && rig.Controls(local.OwnerClientId, RigPart.Winch);
            }
        }

        /// <summary>Riders are placed by the rig (Counterweight, Pivot, Winch); the Hook moves on their own.</summary>
        public bool IsRider(ulong clientId)
        {
            RigPart part = SeatOf(clientId);
            return part == RigPart.Counterweight || part == RigPart.Pivot || part == RigPart.Winch;
        }

        /// <summary>A Hook player who is off the ground with the rope holding them (every peer).</summary>
        public bool IsHanging(PlayerController player)
        {
            return player != null && IsSpawned && HookRider.Value == player.OwnerClientId && !player.Grounded.Value &&
                   TipPull.Value > HangingPull;
        }

        /// <summary>The load on the hook (every peer), or null.</summary>
        public Load VisibleHeldLoad
        {
            get
            {
                if (!IsSpawned || !HeldLoad.Value.TryGet(out NetworkObject networkObject) || networkObject == null) return null;
                return networkObject.GetComponent<Load>();
            }
        }

        // ================================================================== host: step

        void FixedUpdate()
        {
            if (!IsSpawned || !IsServer || turntable == null || beamPivot == null || tip == null) return;
            float dt = Time.fixedDeltaTime;

            ServerValidateSeats();
            ServerProcessRestores(false);
            if (heldLoad != null && (!heldLoad.IsSpawned || heldLoad.Destroyed.Value || heldBody == null)) ServerReleaseLoad();

            previousYaw = yaw;
            previousTilt = tilt;
            if (tipping)
            {
                StepTipOver(dt);
            }
            else
            {
                StepWinch(dt);
                StepYaw(dt);
                StepBalance(dt);
            }
            ApplyPose(yaw, tilt);

            Vector3 tipNow = tip.position;
            tipVelocity = hasTipPrevious ? (tipNow - tipPrevious) / dt : Vector3.zero;
            tipPrevious = tipNow;
            hasTipPrevious = true;

            PlayerController hook = ServerHookPlayer();
            if (hook != null && hookBlock != null) hookBlock.ServerFollow(HookRopePoint(hook));

            ShareState();
        }

        void Update()
        {
            // Host: draw the beam between physics steps, like the riders' interpolated bodies (clients get the pose
            // from the NetworkTransforms).
            if (!IsSpawned || !IsServer || turntable == null || beamPivot == null) return;
            float a = Mathf.Clamp01((Time.time - Time.fixedTime) / Time.fixedDeltaTime);
            ApplyPose(Mathf.LerpAngle(previousYaw, yaw, a), Mathf.Lerp(previousTilt, tilt, a));
        }

        void ApplyPose(float yawDegrees, float tiltDegrees)
        {
            turntable.localRotation = Quaternion.Euler(0f, yawDegrees, 0f);
            beamPivot.localRotation = Quaternion.Euler(tiltDegrees, 0f, 0f); // + = front (tip) down
        }

        void StepWinch(float dt)
        {
            PlayerController wincher = PlayerController.FindByClientId(ControllerIdOf(RigPart.Winch));
            float input = wincher != null ? wincher.InputState.Value.Winch : 0f;
            bool stalled = false;
            if (Mathf.Abs(input) >= 0.05f)
            {
                if (input > 0f && lastTension > maxReelForce) stalled = true; // too heavy: the drum slips
                else ropeLength -= (input > 0f ? reelInSpeed : payOutSpeed) * input * dt;
            }
            ropeLength = Mathf.Clamp(ropeLength, minRopeLength, maxRopeLength);
            if (WinchStalled.Value != stalled) WinchStalled.Value = stalled;
        }

        void StepYaw(float dt)
        {
            PlayerController turner = PlayerController.FindByClientId(ControllerIdOf(RigPart.Pivot));
            float input = turner != null ? Mathf.Clamp(turner.InputState.Value.RawMove.x, -1f, 1f) : 0f;
            bool brace = turner == null || turner.InputState.Value.Brace; // nobody at the post: it holds

            // A sideways rope pull at the tip turns the rig (a swinging load drags it round).
            Vector3 right = turntable.right;
            float sidePull = Vector3.Dot(pullForce, right);
            float tipArm = Mathf.Abs(tip.localPosition.z);
            float dragAcceleration = sidePull * tipArm / Mathf.Max(1f, yawInertia) * Mathf.Rad2Deg;
            yawRate += dragAcceleration * dt;

            if (brace) yawRate = Mathf.MoveTowards(yawRate, 0f, braceHold * dt);
            else if (Mathf.Abs(input) > 0.05f) yawRate = Mathf.MoveTowards(yawRate, input * maxTurnSpeed, turnAcceleration * dt);
            else yawRate = Mathf.MoveTowards(yawRate, 0f, idleHold * dt);

            yawRate = Mathf.Clamp(yawRate, -maxTurnSpeed * 2.5f, maxTurnSpeed * 2.5f);
            yaw = Mathf.Repeat(yaw + yawRate * dt, 360f);
        }

        void StepBalance(float dt)
        {
            float tipArm = Mathf.Abs(tip.localPosition.z);
            float verticalKg = Mathf.Max(0f, -pullForce.y) / Gravity;
            float sidewaysKg = new Vector2(pullForce.x, pullForce.z).magnitude / Gravity;
            swingKg = Mathf.Lerp(swingKg, sidewaysKg, 1f - Mathf.Exp(-dt / Mathf.Max(0.01f, swingSmoothing)));

            float front = (verticalKg + swingKg * swingFactor) * tipPullShare * tipArm + beamCorrection;

            // Robot arm: slides to cancel the front when nobody is the Counterweight, parks at the pivot otherwise.
            // In the red it hurries (it never tips the crane on its own when a load is let go).
            bool autoActive = autoCounterweight && CounterweightRider.Value == Nobody;
            float autoTarget = autoActive ? Mathf.Clamp(front, 0f, autoArmMass * backArmMax) : 0f;
            float armSpeed = autoArmSpeed * (Mathf.Abs(Gauge.Value) > RedZone ? 2f : 1f);
            autoMoment = Mathf.MoveTowards(autoMoment, autoTarget, autoArmMass * armSpeed * dt);

            float back = CounterweightMoment() + autoMoment;
            float gauge = (front - back) / Mathf.Max(1f, tolerance);
            if (Gauge.Value != Round(gauge, 0.01f)) Gauge.Value = Round(gauge, 0.01f);

            Vector2 moments = new Vector2(Round(front, 5f), Round(back, 5f));
            if (Moments.Value != moments) Moments.Value = moments;

            // Red for too long: it goes over (GDD: "Red for 1.5 s means the rig tips over").
            bool red = Mathf.Abs(gauge) > RedZone;
            if (red && tipOvers && Time.time >= tipGraceUntil) redTimer += dt;
            else redTimer = Mathf.Max(0f, redTimer - dt * 2f);
            float shownRed = Round(redTimer, 0.1f);
            if (RedTime.Value != shownRed) RedTime.Value = shownRed;
            if (redTimer >= redTimeToTip)
            {
                ServerTipOver(gauge >= 0f ? 1f : -1f);
                return;
            }

            // Tilt: damped spring toward the gauge, never past the stops.
            float target = Mathf.Clamp(gauge, -1f, 1f) * maxTilt;
            float k = tiltFrequency * tiltFrequency;
            float c = 2f * tiltDampingRatio * tiltFrequency;
            tiltRate += (k * (target - tilt) - c * tiltRate) * dt;
            tilt += tiltRate * dt;
            if (Mathf.Abs(tilt) > maxTilt)
            {
                tilt = Mathf.Clamp(tilt, -maxTilt, maxTilt);
                tiltRate = 0f;
            }
        }

        float CounterweightMoment()
        {
            ulong id = CounterweightRider.Value;
            if (id == Nobody) return 0f;
            PlayerController rider = PlayerController.FindByClientId(id);
            if (rider == null) return 0f;
            if (Time.time < hopUntil) return 0f; // weightless for a moment
            float mass = counterweightMass * (rider.InputState.Value.Crouch ? 1f + crouchBonus : 1f);
            return mass * cwDistance;
        }

        void ShareState()
        {
            float length = Round(ropeLength, 0.01f);
            if (RopeLength.Value != length) RopeLength.Value = length;
            float pull = Round(lastTension, 10f);
            if (TipPull.Value != pull) TipPull.Value = pull;
            float arm = !tipping && (autoCounterweight && CounterweightRider.Value == Nobody || autoMoment > 1f)
                ? Round(autoMoment / Mathf.Max(1f, autoArmMass), 0.02f)
                : -1f;
            if (AutoArm.Value != arm) AutoArm.Value = arm;
        }

        static float Round(float value, float step) => Mathf.Round(value / step) * step;

        // ================================================================== host: tip-over

        /// <summary>Host: the gauge stayed red too long. The beam goes over, the crew flies, the load drops.</summary>
        void ServerTipOver(float sign)
        {
            if (tipping) return;
            tipping = true;
            tipFired = false;
            tipSign = sign >= 0f ? 1f : -1f;
            tipStart = Time.time;
            redTimer = 0f;
            RedTime.Value = 0f;

            TipOverRecord record = BuildRecord(tipSign);
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++) tipSeats[(int)part] = RiderOf(part);

            // The load drops off the hook and takes a knock; its fall does no further damage.
            droppedLoad = heldLoad;
            Vector3 ring = heldBody != null ? HeldRingPoint() : tip.position;
            ServerReleaseLoad();
            if (droppedLoad != null)
            {
                droppedLoad.ServerApplyDamage(tipOverLoadDamage, ring);
                droppedLoad.ServerSuppressImpactDamage(tipResetTime + 1f);
            }

            // The crew is launched off their parts (kept clear of the beam for a moment so nobody snags on it).
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
            {
                ulong id = tipSeats[(int)part];
                if (id == Nobody) continue;
                PlayerController player = PlayerController.FindByClientId(id);
                ServerRemoveFromRig(id, false, false, 1.5f);
                if (player != null) ServerLaunch(player, part, tipSign);
            }

            ropeLength = maxRopeLength; // the drum slips: the rope runs out instead of yanking the hook
            tiltRate = tipSign * Mathf.Max(tipSign * tiltRate, 25f);
            yawRate *= 0.5f;
            Tipping.Value = true;
            TipSide.Value = (sbyte)tipSign;
            Gauge.Value = tipSign * 1.2f;

            // On the Tip-Over meter while a job runs (the stamp then shows "TIP-OVER n/3"; otherwise just "TIP-OVER!").
            ChallengeManager manager = ChallengeManager.Instance;
            int before = manager != null ? manager.TipOvers.Value : 0;
            tipFired = manager != null && manager.ServerOnTipOver(record);
            int after = manager != null ? manager.TipOvers.Value : 0;
            ServerFeedback(FeedbackType.TipOver, tip.position, after > before ? after : 0);
        }

        /// <summary>Who was standing where (for the results screen).</summary>
        TipOverRecord BuildRecord(float sign)
        {
            var record = new TipOverRecord
            {
                Side = (sbyte)(sign > 0f ? 1 : -1),
                LoadOnHook = heldLoad != null,
                Counterweight = TipOverRecord.Nobody,
                Pivot = TipOverRecord.Nobody,
                Hook = TipOverRecord.Nobody,
                Winch = TipOverRecord.Nobody,
            };

            PlayerController counterweight = PlayerController.FindByClientId(CounterweightRider.Value);
            if (counterweight != null)
            {
                record.Counterweight = IndexOf(counterweight);
                record.CounterweightDistance = cwDistance;
                record.Crouched = counterweight.InputState.Value.Crouch;
                record.Hopping = Time.time < hopUntil;
            }
            else if (autoCounterweight)
            {
                record.Counterweight = TipOverRecord.RobotArm;
                record.CounterweightDistance = autoMoment / Mathf.Max(1f, autoArmMass);
            }

            record.Pivot = IndexOf(PlayerController.FindByClientId(ControllerIdOf(RigPart.Pivot)));
            if (PivotRider.Value == Nobody && record.Pivot >= 0) record.MergedMask |= 1 << (int)RigPart.Pivot;
            record.Winch = IndexOf(PlayerController.FindByClientId(ControllerIdOf(RigPart.Winch)));
            if (WinchRider.Value == Nobody && record.Winch >= 0) record.MergedMask |= 1 << (int)RigPart.Winch;

            PlayerController hook = ServerHookPlayer();
            if (hook != null)
            {
                record.Hook = IndexOf(hook);
                if (TryFindGround(hook.Body.position + Vector3.up * 0.3f, out float groundY))
                {
                    record.HookHeight = Mathf.Max(0f, hook.Body.position.y - groundY);
                }
            }
            return record;
        }

        static sbyte IndexOf(PlayerController player)
        {
            return player != null ? (sbyte)Mathf.Clamp(player.PlayerIndex.Value, 0, 127) : TipOverRecord.Nobody;
        }

        /// <summary>Host: throws a crew member off their part (pure slapstick; nobody gets hurt).</summary>
        void ServerLaunch(PlayerController player, RigPart part, float sign)
        {
            Vector3 forward = BeamForwardFlat;
            Vector3 back = -forward;
            Vector3 side = Vector3.Cross(Vector3.up, forward);
            Vector3 velocity;
            switch (part)
            {
                case RigPart.Counterweight:
                    // Front heavy: the back end whips up and catapults them. Back heavy: they slide off the end.
                    velocity = sign > 0f ? Vector3.up * launchSpeed + back * 3.5f : Vector3.up * 2.5f + back * 4f;
                    velocity += side * Random.Range(-1.2f, 1.2f);
                    break;
                case RigPart.Hook:
                    // Front heavy: the rope goes slack and they drop. Back heavy: the tip yanks them up.
                    velocity = sign > 0f ? Vector3.up * 2f + forward * 2.5f : Vector3.up * 7f + forward * 1.5f;
                    break;
                default:
                {
                    Vector3 away = Flat(player.Body.position - turntable.position, back);
                    velocity = away * knockSpeed + Vector3.up * 4f;
                    break;
                }
            }
            player.ServerLaunch(velocity, 3f);
        }

        /// <summary>Host, each step while it is over: the beam falls to its stop like a seesaw and bounces.</summary>
        void StepTipOver(float dt)
        {
            float target = tipSign * tipOverAngle;
            tiltRate += tipSign * tipAcceleration * dt;
            tilt += tiltRate * dt;
            bool past = tipSign > 0f ? tilt >= target : tilt <= target;
            if (past)
            {
                tilt = target;
                tiltRate = Mathf.Abs(tiltRate) > 30f ? -tiltRate * tipBounce : 0f;
            }
            yawRate = Mathf.MoveTowards(yawRate, 0f, braceHold * dt);
            yaw = Mathf.Repeat(yaw + yawRate * dt, 360f);
            lastTension = 0f;

            // Fired: it stays down for the end screen. Otherwise it stands up again.
            if (!tipFired && Time.time - tipStart >= tipResetTime) ServerRecoverFromTipOver();
        }

        /// <summary>
        /// Host: 4 s after a tip-over. The crane stands up pointing at the load's checkpoint, the load goes back there,
        /// and the crew is back on the parts they had.
        /// </summary>
        void ServerRecoverFromTipOver()
        {
            tipping = false;
            Tipping.Value = false;
            TipSide.Value = 0;
            tipGraceUntil = Time.time + tipGraceTime;
            redTimer = 0f;
            tilt = previousTilt = 0f;
            tiltRate = yawRate = 0f;
            pullForce = Vector3.zero;
            lastTension = 0f;
            swingKg = 0f;
            autoMoment = 0f;
            cwDistance = backArmMin + 0.3f;
            hopUntil = -10f;
            ropeLength = Mathf.Clamp(startRopeLength, minRopeLength, maxRopeLength);

            // The load back to its checkpoint (no reset counted: the tip-over is its own penalty).
            ChallengeManager manager = ChallengeManager.Instance;
            Load target = droppedLoad;
            if (manager != null && manager.Phase.Value == ChallengePhase.Running && manager.CurrentLoad != null)
            {
                target = manager.CurrentLoad;
                manager.ServerResetLoad(false, false);
            }
            else if (droppedLoad != null && droppedLoad.IsSpawned && !droppedLoad.Destroyed.Value)
            {
                droppedLoad.ServerResetToCheckpoint();
            }
            droppedLoad = null;

            // Point the crane at it, so the hook hangs right next to the load.
            if (target != null)
            {
                Vector3 to = target.CheckpointPosition - turntable.position;
                to.y = 0f;
                if (to.sqrMagnitude > 0.25f && to.sqrMagnitude < 20f * 20f) yaw = Mathf.Repeat(Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg, 360f);
            }
            previousYaw = yaw;
            ApplyPose(yaw, tilt);
            hasTipPrevious = false;
            Physics.SyncTransforms();
            PlaceHookBlockUnderTip();

            // Everyone back on their part.
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
            {
                ulong id = tipSeats[(int)part];
                tipSeats[(int)part] = Nobody;
                if (id == Nobody || SeatOf(id) != RigPart.None || RiderOf(part) != Nobody) continue;
                if (PlayerController.FindByClientId(id) == null) continue; // left meanwhile
                Vector3? feet = part == RigPart.Hook ? FindHookStandSpot(target) : (Vector3?)null;
                if (ServerSeat(id, part, true, feet, true)) Notify(id, RigNotice.Reseated, part);
            }
            ShareState();
        }

        /// <summary>Where the Hook player stands when put back: on the ground beside the load, toward the crane.</summary>
        Vector3 FindHookStandSpot(Load load)
        {
            Vector3 center = load != null ? load.CheckpointPosition : tip.position;
            Vector3 toPost = Flat(turntable.position - center, Vector3.forward);
            float[] distances = { 1.4f, 1.9f, 2.5f };
            float[] angles = { 0f, 40f, -40f, 80f, -80f };
            foreach (float distance in distances)
            {
                foreach (float angle in angles)
                {
                    Vector3 p = center + Quaternion.Euler(0f, angle, 0f) * toPost * distance;
                    if (!TryFindGround(new Vector3(p.x, center.y + 4f, p.z), out float groundY)) continue;
                    Vector3 feet = new Vector3(p.x, groundY + 0.03f, p.z);
                    if (Physics.CheckCapsule(feet + Vector3.up * 0.45f, feet + Vector3.up * 1.45f, 0.3f, Physics.DefaultRaycastLayers,
                            QueryTriggerInteraction.Ignore)) continue;
                    return feet;
                }
            }
            Vector3 under = tip.position;
            if (TryFindGround(under, out float y)) under.y = y + 0.03f;
            return under;
        }

        /// <summary>Host: turns collisions back on that were kept off for a moment (or all of them now).</summary>
        void ServerProcessRestores(bool all)
        {
            for (int i = pendingRestores.Count - 1; i >= 0; i--)
            {
                PendingRestore restore = pendingRestores[i];
                if (!all && Time.time < restore.At) continue;

                // Back on the rig (or holding that load again) meanwhile: they must keep ignoring it.
                RigPart part = SeatOf(restore.ClientId);
                bool holdsIt = restore.ClientId == Nobody ? HookRider.Value == Nobody : part == RigPart.Hook; // block / player
                bool keepIgnoring = restore.Kind == RestoreKind.Rig ? IsRider(restore.ClientId)
                    : restore.Kind == RestoreKind.HookBlock ? part == RigPart.Hook
                    : holdsIt && restore.Load != null && restore.Load == heldLoad;
                if (!keepIgnoring && !all && Time.time < restore.Deadline && Overlapping(restore.A, restore.B))
                {
                    restore.At = Time.time + 0.25f; // still inside each other: turning collisions on would shove them apart
                    pendingRestores[i] = restore;
                    continue;
                }
                pendingRestores.RemoveAt(i);
                if (!keepIgnoring) IgnorePairs(restore.A, restore.B, false);
            }
        }

        static bool Overlapping(Collider[] a, Collider[] b)
        {
            if (a == null || b == null) return false;
            foreach (Collider x in a)
            {
                if (x == null || !x.enabled) continue;
                Bounds bx = x.bounds;
                foreach (Collider y in b)
                {
                    if (y != null && y.enabled && bx.Intersects(y.bounds)) return true;
                }
            }
            return false;
        }

        void DeferRestore(ulong clientId, Collider[] own, Collider[] other, RestoreKind kind, float seconds, Load load = null)
        {
            if (own == null || other == null) return;
            pendingRestores.Add(new PendingRestore
            {
                A = own, B = other, At = Time.time + seconds, Deadline = Time.time + seconds + 8f, ClientId = clientId, Kind = kind, Load = load,
            });
        }

        // ================================================================== host: swapping parts

        /// <summary>A crew member pressed F: everyone moves on to the next part the crew holds (between lifts only).</summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestSwapRpc(RpcParams rpcParams = default)
        {
            ulong requester = rpcParams.Receive.SenderClientId;
            if (SeatOf(requester) == RigPart.None) return;
            if (tipping)
            {
                Notify(requester, RigNotice.RigDown, RigPart.None);
                return;
            }
            if (heldLoad != null)
            {
                Notify(requester, RigNotice.SwapNotNow, RigPart.None);
                return;
            }
            ServerSwapParts();
        }

        void ServerSwapParts()
        {
            var ids = new System.Collections.Generic.List<ulong>(4);
            var parts = new System.Collections.Generic.List<RigPart>(4);
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
            {
                ulong id = RiderOf(part);
                if (id == Nobody) continue;
                ids.Add(id);
                parts.Add(part);
            }
            if (ids.Count == 0) return;

            // Two or more: each moves to the next held part (two players: Counterweight <-> Hook).
            // Alone: between the two main parts.
            var next = new RigPart[ids.Count];
            if (ids.Count == 1)
            {
                RigPart p = parts[0];
                next[0] = p == RigPart.Counterweight || p == RigPart.Pivot ? RigPart.Hook : RigPart.Counterweight;
            }
            else
            {
                for (int i = 0; i < ids.Count; i++) next[i] = parts[(i + 1) % parts.Count];
            }

            // The new Hook takes the old Hook's place (they swap places), else clips in at the hook block.
            PlayerController oldHook = ServerHookPlayer();
            Vector3 hookFeet = oldHook != null ? oldHook.Body.position : HookFeetAtBlock();

            for (int i = 0; i < ids.Count; i++) ServerRemoveFromRig(ids[i], false, false);
            for (int i = 0; i < ids.Count; i++)
            {
                // A new Counterweight starts near the pivot (the hook is empty between lifts).
                if (ServerSeat(ids[i], next[i], true, next[i] == RigPart.Hook ? hookFeet : (Vector3?)null, true))
                {
                    Notify(ids[i], RigNotice.Swapped, next[i]);
                }
            }
            tipGraceUntil = Mathf.Max(tipGraceUntil, Time.time + tipGraceTime); // a moment to find your feet
            ServerFeedback(FeedbackType.CrewSwapped, turntable.position);
        }

        /// <summary>Where a player clipping in at the hook block stands: harness at the block, never under the ground.</summary>
        Vector3 HookFeetAtBlock()
        {
            Vector3 block = hookBlock.Body.position;
            float feetY = block.y - hookHeight;
            if (TryFindGround(block + Vector3.up * 0.5f, out float groundY)) feetY = Mathf.Max(feetY, groundY + 0.03f);
            return new Vector3(block.x, feetY, block.z);
        }

        // ================================================================== host: riders

        /// <summary>
        /// Host, called by a rider's PlayerController each physics step: places Counterweight / Pivot / Winch players on
        /// the rig. Returns false for everyone else (they move normally).
        /// </summary>
        public bool ServerDriveRider(PlayerController player, PlayerInputState input, bool jumpPressed, float dt)
        {
            if (!IsSpawned || !IsServer || player == null) return false;
            RigPart part = SeatOf(player.OwnerClientId);
            Vector3 target, face;
            bool grounded = true;
            float approachSpeed = 6f;

            switch (part)
            {
                case RigPart.Counterweight:
                {
                    float speed = input.Run ? beamRunSpeed : beamWalkSpeed;
                    // W = toward the pivot / load, S = back toward the end.
                    cwDistance = Mathf.Clamp(cwDistance - Mathf.Clamp(input.RawMove.y, -1f, 1f) * speed * dt, backArmMin, backArmMax);
                    if (jumpPressed && Time.time > hopUntil + 0.15f)
                    {
                        hopStart = Time.time;
                        hopUntil = Time.time + hopTime;
                    }
                    float hop = 0f;
                    if (Time.time < hopUntil)
                    {
                        float t = Mathf.Clamp01((Time.time - hopStart) / Mathf.Max(0.05f, hopTime));
                        hop = hopHeight * 4f * t * (1f - t);
                        grounded = false;
                    }
                    target = CounterweightTarget(hop);
                    face = BeamForwardFlat; // facing the load
                    approachSpeed = 12f;
                    break;
                }
                case RigPart.Pivot:
                    target = pivotStation.position;
                    face = turntable.position - target;
                    break;
                case RigPart.Winch:
                    target = winchStation.position;
                    face = (winchDrum != null ? winchDrum.position : turntable.position) - target;
                    break;
                default:
                    return false;
            }

            Rigidbody body = player.Body;
            if (body.useGravity) body.useGravity = false;
            Vector3 toTarget = target - body.position;
            if (toTarget.sqrMagnitude > 4f * 4f)
            {
                player.ServerTeleport(target, FacingRotation(face, body.rotation));
            }
            else
            {
                body.linearVelocity = Vector3.ClampMagnitude(toTarget / dt, Mathf.Max(approachSpeed, tipVelocity.magnitude * 2f + 4f));
                body.MoveRotation(Quaternion.RotateTowards(body.rotation, FacingRotation(face, body.rotation), 540f * dt));
            }
            if (player.Grounded.Value != grounded) player.Grounded.Value = grounded;
            return true;
        }

        Vector3 CounterweightTarget(float hop)
        {
            return beamPivot.TransformPoint(new Vector3(0f, walkwayHeight, -cwDistance)) + Vector3.up * hop;
        }

        static Quaternion FacingRotation(Vector3 face, Quaternion fallback)
        {
            face.y = 0f;
            return face.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(face.normalized, Vector3.up) : fallback;
        }

        static Vector3 Flat(Vector3 v, Vector3 fallback)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v.normalized : fallback;
        }

        // ================================================================== host: taking and leaving parts

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestMountRpc(RigPart part, RpcParams rpcParams = default)
        {
            if (tipping)
            {
                Notify(rpcParams.Receive.SenderClientId, RigNotice.RigDown, part);
                return;
            }
            ServerMount(rpcParams.Receive.SenderClientId, part);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestDismountRpc(RpcParams rpcParams = default)
        {
            ServerRemoveFromRig(rpcParams.Receive.SenderClientId, true, true);
        }

        /// <summary>Hook player: E grabs the load in reach, or lets go of the one on the hook.</summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        public void RequestGrabRpc(RpcParams rpcParams = default)
        {
            ulong clientId = rpcParams.Receive.SenderClientId;
            if (HookRider.Value != clientId || tipping) return;
            PlayerController player = PlayerController.FindByClientId(clientId);
            if (player == null) return;

            if (heldLoad != null)
            {
                Vector3 at = heldBody != null ? heldBody.position : player.transform.position;
                ServerReleaseLoad();
                ServerFeedback(FeedbackType.Detach, at);
                Notify(clientId, RigNotice.LoadReleased, RigPart.Hook);
                return;
            }

            Load load = FindGrabbableLoad(HookRopePoint(player));
            if (load == null)
            {
                Notify(clientId, RigNotice.NothingInReach, RigPart.Hook);
                return;
            }
            ServerAttachLoad(load);
            ServerFeedback(FeedbackType.Attach, RingPoint(load));
            Notify(clientId, RigNotice.LoadGrabbed, RigPart.Hook);
        }

        void ServerMount(ulong clientId, RigPart part)
        {
            PlayerController player = PlayerController.FindByClientId(clientId);
            if (player == null || part == RigPart.None || hookBlock == null) return;
            RigPart current = SeatOf(clientId);
            if (current == part) return;
            if (RiderOf(part) != Nobody)
            {
                Notify(clientId, RigNotice.Occupied, part);
                return;
            }

            Vector3 reach = player.Body.position + Vector3.up * 1.1f;
            Vector3 station = StationPoint(part);
            if (Vector3.Distance(reach, station) > mountRange + 1.2f) // a little extra for network latency
            {
                Notify(clientId, part == RigPart.Hook ? RigNotice.HookOutOfReach : RigNotice.TooFar, part);
                return;
            }

            if (current != RigPart.None) ServerRemoveFromRig(clientId, false, false);
            ServerSeat(clientId, part, false, null, true);
            ServerFeedback(FeedbackType.Attach, station);
            Notify(clientId, RigNotice.Mounted, part);
        }

        /// <summary>
        /// Host: puts a player on a part (no range check; the part must be free). <paramref name="place"/> teleports
        /// them there (a swap or the reset after a tip-over) instead of letting them climb on from where they stand;
        /// <paramref name="hookFeet"/> is where a new Hook stands. <paramref name="freshStart"/> puts a Counterweight
        /// at the near end of the walkway (else they keep the current spot), and gives a placed Hook just the rope it
        /// needs (else the rope only ever gets longer, so nothing is yanked).
        /// </summary>
        bool ServerSeat(ulong clientId, RigPart part, bool place, Vector3? hookFeet, bool freshStart)
        {
            PlayerController player = PlayerController.FindByClientId(clientId);
            if (player == null || part == RigPart.None || hookBlock == null || RiderOf(part) != Nobody) return false;
            SetRider(part, clientId);
            Collider[] own = player.GetComponentsInChildren<Collider>(true);

            switch (part)
            {
                case RigPart.Counterweight:
                    if (freshStart) cwDistance = backArmMin + 0.3f;
                    hopUntil = -10f;
                    IgnorePairs(own, rigColliders, true);
                    player.Body.useGravity = false;
                    player.ServerTeleport(CounterweightTarget(0f), FacingRotation(BeamForwardFlat, player.Body.rotation)); // climbed up
                    break;
                case RigPart.Pivot:
                case RigPart.Winch:
                    IgnorePairs(own, rigColliders, true);
                    player.Body.useGravity = false;
                    Transform station = part == RigPart.Pivot ? pivotStation : winchStation;
                    if (place && station != null)
                    {
                        Vector3 face = (part == RigPart.Winch && winchDrum != null ? winchDrum.position : turntable.position) - station.position;
                        player.ServerTeleport(station.position, FacingRotation(face, player.Body.rotation));
                    }
                    break;
                case RigPart.Hook:
                    if (hookFeet.HasValue) player.ServerTeleport(hookFeet.Value, player.Body.rotation);
                    IgnorePairs(own, hookBlock.Colliders, true);
                    if (heldLoad != null)
                    {
                        // The load on the hook block moves to the player's sling without a yank.
                        IgnorePairs(hookBlock.Colliders, heldColliders, false);
                        IgnorePairs(own, heldColliders, true);
                        slingMax = Mathf.Max(slingMax, Vector3.Distance(HookSlingPoint(player), HeldRingPoint()) + 0.02f);
                    }
                    hookBlock.ServerSetClipped(true, HookRopePoint(player), Vector3.zero);
                    // Clipping in pays out whatever rope it takes to reach the harness (no yank). Put back after a
                    // tip-over: just that much rope, so the hook hangs right there.
                    float reach = Vector3.Distance(tip.position, HookRopePoint(player)) + 0.05f;
                    ropeLength = Mathf.Clamp(place && freshStart ? reach + 0.15f : Mathf.Max(ropeLength, reach),
                        minRopeLength, maxRopeLength);
                    break;
            }
            return true;
        }

        /// <summary>
        /// Host: takes a player off the rig. <paramref name="placeOnGround"/> puts a Counterweight back at the foot of
        /// the ladder (not wanted when the caller teleports them anyway, e.g. a job restart). <paramref name="keepClear"/>
        /// keeps them from colliding with the rig for that long (a rider launched by a tip-over).
        /// </summary>
        public void ServerRemoveFromRig(ulong clientId, bool placeOnGround, bool notify, float keepClear = 0f)
        {
            if (!IsServer) return;
            RigPart part = SeatOf(clientId);
            if (part == RigPart.None) return;
            SetRider(part, Nobody);

            PlayerController player = PlayerController.FindByClientId(clientId);
            Collider[] own = player != null ? player.GetComponentsInChildren<Collider>(true) : null;
            switch (part)
            {
                case RigPart.Counterweight:
                case RigPart.Pivot:
                case RigPart.Winch:
                    if (player != null)
                    {
                        if (keepClear > 0f) DeferRestore(clientId, own, rigColliders, RestoreKind.Rig, keepClear);
                        else IgnorePairs(own, rigColliders, false);
                        player.Body.useGravity = true;
                        player.Grounded.Value = true;
                        if (placeOnGround && part == RigPart.Counterweight && counterweightStation != null)
                        {
                            Vector3 foot = counterweightStation.position - BeamForwardFlat * 0.2f;
                            player.ServerTeleport(foot, FacingRotation(BeamForwardFlat, player.Body.rotation)); // climbed down
                        }
                    }
                    break;
                case RigPart.Hook:
                    if (hookBlock != null)
                    {
                        Vector3 at = player != null ? HookRopePoint(player) : hookBlock.Body.position;
                        Vector3 velocity = player != null ? player.Body.linearVelocity : Vector3.zero;
                        hookBlock.ServerSetClipped(false, at, velocity);
                        if (own != null)
                        {
                            // The block reappears in their hands: they only collide again once they are apart.
                            DeferRestore(clientId, own, hookBlock.Colliders, RestoreKind.HookBlock, Mathf.Max(0.8f, keepClear));
                            if (heldLoad != null) DeferRestore(clientId, own, heldColliders, RestoreKind.Load, 0.3f, heldLoad);
                        }
                        if (heldLoad != null)
                        {
                            // The load stays on the rope: the hook block takes it.
                            IgnorePairs(hookBlock.Colliders, heldColliders, true);
                            slingMax = Mathf.Max(slingMax, Vector3.Distance(hookBlock.SlingPoint, HeldRingPoint()) + 0.02f);
                        }
                    }
                    break;
            }

            if (player != null) ServerFeedback(FeedbackType.Detach, player.transform.position);
            if (notify) Notify(clientId, RigNotice.Dismounted, part);
        }

        void SetRider(RigPart part, ulong clientId)
        {
            switch (part)
            {
                case RigPart.Counterweight: CounterweightRider.Value = clientId; break;
                case RigPart.Pivot: PivotRider.Value = clientId; break;
                case RigPart.Hook: HookRider.Value = clientId; break;
                case RigPart.Winch: WinchRider.Value = clientId; break;
            }
        }

        void ServerValidateSeats()
        {
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
            {
                ulong id = RiderOf(part);
                if (id != Nobody && PlayerController.FindByClientId(id) == null) ServerRemoveFromRig(id, false, false);
            }
        }

        /// <summary>Host: a job (re)starts. Everyone off, rig level and pointing at its start, hook block on the ground.</summary>
        public void ServerResetRig()
        {
            if (!IsServer) return;
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
            {
                ulong id = RiderOf(part);
                if (id != Nobody) ServerRemoveFromRig(id, false, false);
            }
            ServerReleaseLoad();
            ServerProcessRestores(true);

            tipping = false;
            tipFired = false;
            droppedLoad = null;
            redTimer = 0f;
            tipGraceUntil = Time.time + tipGraceTime;
            for (int i = 0; i < tipSeats.Length; i++) tipSeats[i] = Nobody;
            if (Tipping.Value) Tipping.Value = false;
            if (TipSide.Value != 0) TipSide.Value = 0;
            if (RedTime.Value != 0f) RedTime.Value = 0f;

            yaw = previousYaw = Mathf.Repeat(startYaw, 360f);
            tilt = previousTilt = 0f;
            yawRate = tiltRate = 0f;
            ropeLength = Mathf.Clamp(startRopeLength, minRopeLength, maxRopeLength);
            autoMoment = 0f;
            pullForce = Vector3.zero;
            lastTension = 0f;
            swingKg = 0f;
            cwDistance = backArmMin + 0.3f;
            hopUntil = -10f;
            if (turntable != null && beamPivot != null) ApplyPose(yaw, tilt);
            hasTipPrevious = false;
            PlaceHookBlockUnderTip();
            ShareState();
        }

        /// <summary>Host: the hook block hanging from the tip, or resting on whatever is below it.</summary>
        void PlaceHookBlockUnderTip()
        {
            if (hookBlock == null || tip == null) return;
            Vector3 hang = tip.position + Vector3.down * Mathf.Max(0.3f, ropeLength - 0.3f);
            if (TryFindGround(tip.position, out float groundY)) hang.y = Mathf.Max(hang.y, groundY + 0.3f);
            hookBlock.ServerSetClipped(false, hang, Vector3.zero);
        }

        bool TryFindGround(Vector3 from, out float groundY)
        {
            groundY = 0f;
            RaycastHit[] hits = Physics.RaycastAll(from, Vector3.down, 40f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            foreach (RaycastHit hit in hits)
            {
                if (IsRigCollider(hit.collider) || (hookBlock != null && System.Array.IndexOf(hookBlock.Colliders, hit.collider) >= 0)) continue;
                if (hit.rigidbody != null && !hit.rigidbody.isKinematic) continue; // not on a player or a load
                if (hit.distance < best)
                {
                    best = hit.distance;
                    groundY = hit.point.y;
                }
            }
            return best < float.MaxValue;
        }

        bool IsRigCollider(Collider c) => rigColliders != null && System.Array.IndexOf(rigColliders, c) >= 0;

        // ================================================================== host: the load

        void ServerAttachLoad(Load load)
        {
            if (load == null || load.Body == null) return;
            ServerReleaseLoad();
            heldLoad = load;
            heldBody = load.Body;
            heldColliders = load.GetComponentsInChildren<Collider>(true);
            Vector3 ring = RingPoint(load);
            heldLocalRing = Quaternion.Inverse(load.transform.rotation) * (ring - load.transform.position);

            PlayerController player = ServerHookPlayer();
            Vector3 slingPoint = player != null ? HookSlingPoint(player) : hookBlock.SlingPoint;
            slingMax = Mathf.Max(slingLength, Vector3.Distance(slingPoint, ring) + 0.02f); // no yank when grabbing
            IgnorePairs(player != null ? player.GetComponentsInChildren<Collider>(true) : hookBlock.Colliders, heldColliders, true);
            HeldLoad.Value = new NetworkObjectReference(load.NetworkObject);
        }

        void ServerReleaseLoad()
        {
            if (heldLoad == null && heldBody == null) return;
            PlayerController player = ServerHookPlayer();
            if (heldColliders != null)
            {
                // They often end up inside each other as the load is set down: collide again once they're apart.
                if (player != null) DeferRestore(player.OwnerClientId, player.GetComponentsInChildren<Collider>(true), heldColliders, RestoreKind.Load, 0.3f, heldLoad);
                if (hookBlock != null) DeferRestore(Nobody, hookBlock.Colliders, heldColliders, RestoreKind.Load, 0.3f, heldLoad);
            }
            heldLoad = null;
            heldBody = null;
            heldColliders = null;
            if (IsSpawned) HeldLoad.Value = default;
        }

        Vector3 HeldRingPoint() => heldBody != null ? heldBody.position + heldBody.rotation * heldLocalRing : Vector3.zero;

        /// <summary>The load whose attachment point is nearest to <paramref name="hands"/> and within grab range (every peer).</summary>
        public Load FindGrabbableLoad(Vector3 hands)
        {
            Load best = null;
            float bestDistance = grabRange;
            ChallengeManager manager = ChallengeManager.Instance;
            bool checkJob = manager != null && manager.IsSpawned;
            foreach (Load load in Load.All)
            {
                if (load == null || !load.IsSpawned || load.IsBroken || load.IsPlaced) continue;
                if (checkJob && !manager.IsGrabbable(load)) continue; // a later lift of the job, or already delivered
                float distance = Vector3.Distance(hands, RingPoint(load));
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = load;
                }
            }
            return best;
        }

        /// <summary>Where a load hangs from: its <see cref="RigAttachPoint"/>, else the top middle of its bounds.</summary>
        public static Vector3 RingPoint(Load load)
        {
            if (load == null) return Vector3.zero;
            RigAttachPoint point = load.GetComponentInChildren<RigAttachPoint>();
            if (point != null) return point.transform.position;
            Bounds bounds = load.GetWorldBounds();
            return new Vector3(bounds.center.x, bounds.max.y, bounds.center.z);
        }

        /// <summary>Host: colliders the Hook player's ground check must ignore (the load on their sling, the hook block).</summary>
        public bool IgnoreAsGround(Collider c)
        {
            if (c == null) return false;
            if (heldColliders != null && System.Array.IndexOf(heldColliders, c) >= 0) return true;
            return hookBlock != null && System.Array.IndexOf(hookBlock.Colliders, c) >= 0;
        }

        // ================================================================== host: rope + sling solver

        PlayerController ServerHookPlayer()
        {
            ulong id = HookRider.Value;
            return id != Nobody ? PlayerController.FindByClientId(id) : null;
        }

        Vector3 HookRopePoint(PlayerController player) =>
            player != null ? player.Body.position + Vector3.up * hookHeight : hookBlock.RopePoint;

        Vector3 HookSlingPoint(PlayerController player) =>
            player != null ? player.Body.position + Vector3.up * 0.1f : hookBlock.SlingPoint;

        /// <summary>
        /// Host, after the players moved (CraneRigSolver, execution order 90): the rope (tip → hook) and the sling
        /// (hook → load) as one-sided distance constraints, solved together with sequential impulses. The rope's
        /// impulse gives its tension, which feeds the balance next step.
        /// </summary>
        public void ServerSolve(float dt)
        {
            if (!IsSpawned || !IsServer || tip == null || hookBlock == null) return;

            PlayerController player = ServerHookPlayer();
            Rigidbody hookRb = player != null ? player.Body : hookBlock.Body;
            if (hookRb == null || hookRb.isKinematic)
            {
                lastTension = 0f;
                SmoothPull(Vector3.zero, dt);
                return;
            }

            var hook = SolverBody.From(hookRb);
            bool hasLoad = heldBody != null && !heldBody.isKinematic;
            SolverBody load = hasLoad ? SolverBody.From(heldBody) : default;

            // Rope: tip (moves with the rig) → hook.
            Vector3 ropePoint = HookRopePoint(player);
            Vector3 ropeDelta = ropePoint - tip.position;
            float ropeDistance = ropeDelta.magnitude;
            Vector3 ropeDir = ropeDistance > 1e-4f ? ropeDelta / ropeDistance : Vector3.down;
            Vector3 ropeArm = ropePoint - hook.CenterOfMass;
            float ropeK = hook.InverseMassAlong(ropeArm, ropeDir);
            float ropeMass = ropeK > 1e-8f ? 1f / ropeK : 0f;
            float ropeBias = Bias(ropeDistance - ropeLength, dt);
            float ropeImpulse = 0f;

            // Sling: hook → the load's attachment point.
            Vector3 slingDir = Vector3.down, armA = Vector3.zero, armB = Vector3.zero;
            float slingMass = 0f, slingBias = 0f, slingImpulse = 0f;
            if (hasLoad)
            {
                Vector3 a = HookSlingPoint(player);
                Vector3 b = HeldRingPoint();
                Vector3 delta = b - a;
                float distance = delta.magnitude;
                slingDir = distance > 1e-4f ? delta / distance : Vector3.down;
                armA = a - hook.CenterOfMass;
                armB = b - load.CenterOfMass;
                float k = hook.InverseMassAlong(armA, slingDir) + load.InverseMassAlong(armB, slingDir);
                slingMass = k > 1e-8f ? 1f / k : 0f;
                slingBias = Bias(distance - slingMax, dt);
            }

            for (int i = 0; i < iterations; i++)
            {
                if (ropeMass > 0f)
                {
                    float rate = Vector3.Dot(ropeDir, hook.PointVelocity(ropeArm) - tipVelocity);
                    float lambda = (rate + ropeBias) * ropeMass;
                    float previous = ropeImpulse;
                    ropeImpulse = Mathf.Max(0f, previous + lambda); // a rope only pulls
                    lambda = ropeImpulse - previous;
                    if (lambda != 0f) hook.ApplyImpulse(ropeArm, -lambda * ropeDir);
                }
                if (slingMass > 0f)
                {
                    float rate = Vector3.Dot(slingDir, load.PointVelocity(armB) - hook.PointVelocity(armA));
                    float lambda = (rate + slingBias) * slingMass;
                    float previous = slingImpulse;
                    slingImpulse = Mathf.Max(0f, previous + lambda);
                    lambda = slingImpulse - previous;
                    if (lambda != 0f)
                    {
                        hook.ApplyImpulse(armA, lambda * slingDir);
                        load.ApplyImpulse(armB, -lambda * slingDir);
                    }
                }
            }
            hook.WriteBack();
            if (hasLoad) load.WriteBack();

            lastTension = ropeImpulse / dt;
            SmoothPull(ropeDir * lastTension, dt); // the tip is pulled toward the hook

            // Once the Hook player is off the ground, the sling draws the load up under their feet.
            if (hasLoad && player != null && !player.Grounded.Value && slingMax > slingLength)
            {
                slingMax = Mathf.Max(slingLength, slingMax - slingReelSpeed * dt);
            }
        }

        void SmoothPull(Vector3 pull, float dt)
        {
            pullForce = Vector3.Lerp(pullForce, pull, 1f - Mathf.Exp(-dt / Mathf.Max(0.01f, pullSmoothing)));
        }

        float Bias(float stretch, float dt)
        {
            // Slack: only stop the ends overshooting the full length this step. Stretched: pull back, capped.
            return stretch < 0f
                ? stretch / dt
                : Mathf.Min(stiffness * Mathf.Max(0f, stretch - slop) / dt, maxCorrectionSpeed);
        }

        struct SolverBody
        {
            public Rigidbody Body;
            public Vector3 LinearVelocity;
            public Vector3 AngularVelocity;
            public Vector3 CenterOfMass;
            public float InverseMass;
            public Matrix4x4 InverseInertia;
            public bool CanRotate;
            public bool Touched;

            public static SolverBody From(Rigidbody rb)
            {
                var body = new SolverBody
                {
                    Body = rb,
                    LinearVelocity = rb.linearVelocity,
                    AngularVelocity = rb.angularVelocity,
                    CenterOfMass = rb.worldCenterOfMass,
                    InverseMass = rb.mass > 0f ? 1f / rb.mass : 0f,
                    CanRotate = (rb.constraints & RigidbodyConstraints.FreezeRotation) == 0,
                };
                if (body.CanRotate)
                {
                    Vector3 inertia = rb.inertiaTensor;
                    Matrix4x4 rotation = Matrix4x4.Rotate(rb.rotation * rb.inertiaTensorRotation);
                    Matrix4x4 inverseDiagonal = Matrix4x4.Scale(new Vector3(Inverse(inertia.x), Inverse(inertia.y), Inverse(inertia.z)));
                    body.InverseInertia = rotation * inverseDiagonal * rotation.transpose;
                }
                return body;
            }

            static float Inverse(float value) => value > 1e-6f ? 1f / value : 0f;

            public Vector3 PointVelocity(Vector3 arm) => CanRotate ? LinearVelocity + Vector3.Cross(AngularVelocity, arm) : LinearVelocity;

            public float InverseMassAlong(Vector3 arm, Vector3 direction)
            {
                float k = InverseMass;
                if (CanRotate)
                {
                    Vector3 rn = Vector3.Cross(arm, direction);
                    k += Vector3.Dot(rn, InverseInertia.MultiplyVector(rn));
                }
                return k;
            }

            public void ApplyImpulse(Vector3 arm, Vector3 impulse)
            {
                LinearVelocity += impulse * InverseMass;
                if (CanRotate) AngularVelocity += InverseInertia.MultiplyVector(Vector3.Cross(arm, impulse));
                Touched = true;
            }

            public void WriteBack()
            {
                if (!Touched || Body == null) return;
                Body.linearVelocity = LinearVelocity;
                if (CanRotate) Body.angularVelocity = AngularVelocity;
            }
        }

        static void IgnorePairs(Collider[] a, Collider[] b, bool ignore)
        {
            if (a == null || b == null) return;
            foreach (Collider x in a)
            {
                if (x == null) continue;
                foreach (Collider y in b)
                {
                    if (y != null && x != y) Physics.IgnoreCollision(x, y, ignore);
                }
            }
        }

        // ================================================================== stations (every peer)

        /// <summary>Where a part is taken: the ladder foot, the post, the drum, or the hook block.</summary>
        public Vector3 StationPoint(RigPart part)
        {
            switch (part)
            {
                case RigPart.Counterweight: return counterweightStation != null ? counterweightStation.position + Vector3.up * 1.1f : transform.position;
                case RigPart.Pivot: return pivotStation != null ? pivotStation.position + Vector3.up * 1.1f : transform.position;
                case RigPart.Winch: return winchDrum != null ? winchDrum.position : transform.position;
                case RigPart.Hook: return hookBlock != null ? hookBlock.transform.position : transform.position;
                default: return transform.position;
            }
        }

        /// <summary>The part a player off the rig is aiming at and close enough to take (None if none).</summary>
        public RigPart FindStation(Vector3 reachOrigin, Vector3 cameraPosition, Vector3 cameraForward, float range, float maxAngle,
            out Vector3 point)
        {
            point = default;
            if (!IsSpawned) return RigPart.None;
            RigPart best = RigPart.None;
            float bestScore = float.MaxValue;
            for (RigPart part = RigPart.Counterweight; part <= RigPart.Winch; part++)
            {
                if (part == RigPart.Hook && HookRider.Value != Nobody) continue; // the block is on someone's harness
                Vector3 station = StationPoint(part);
                float distance = Vector3.Distance(reachOrigin, station);
                if (distance > range) continue;
                float angle = Vector3.Angle(cameraForward, station - cameraPosition);
                if (angle > maxAngle) continue;
                float score = angle + distance * 10f;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = part;
                    point = station;
                }
            }
            return best;
        }

        /// <summary>Rendered rope end at the hook: the Hook player's top hand, or the hook block (every peer).</summary>
        public Vector3 VisualHookRopePoint()
        {
            PlayerController player = PlayerController.FindByClientId(HookRider.Value);
            if (player != null)
            {
                if (player.Worker != null && player.Worker.TryGetRigRopeGrip(out Vector3 grip)) return grip;
                return player.transform.position + Vector3.up * hookHeight;
            }
            return hookBlock != null ? hookBlock.VisualRopePoint : tip.position + Vector3.down;
        }

        /// <summary>Rendered top of the sling (every peer).</summary>
        public Vector3 VisualSlingPoint()
        {
            PlayerController player = PlayerController.FindByClientId(HookRider.Value);
            if (player != null) return player.transform.position + Vector3.up * 0.1f;
            return hookBlock != null ? hookBlock.VisualSlingPoint : tip.position;
        }

        // ================================================================== feedback

        void ServerFeedback(FeedbackType type, Vector3 position, int data = 0)
        {
            ChallengeManager manager = ChallengeManager.Instance;
            if (manager != null) manager.ServerFeedback(type, position, data);
        }

        void Notify(ulong clientId, RigNotice notice, RigPart part)
        {
            if (IsSpawned) NotifyRpc(notice, part, RpcTarget.Single(clientId, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        void NotifyRpc(RigNotice notice, RigPart part, RpcParams rpcParams)
        {
            RigHUD.ShowNotice(notice, part);
        }
    }
}
