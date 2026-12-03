using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Animates a humanoid worker model (Kevin Iglesias "HumanM_Model" / "HumanF_Model") on every peer, using only
    /// what is already networked: the player's motion, Grounded, its input (brace, winding, winch) and its rope.
    /// Nothing extra is sent.
    ///
    /// Locomotion: idle / walk / run in 8 directions, blended from the real velocity relative to where the worker faces
    /// (so hauling a rope plays the walk-backward cycle), plus jump, fall and land.
    ///
    /// Rope IK:
    /// - Pulling: both hands grip the rope in front of the chest along the rope's direction. The rope is drawn into the
    ///   rear hand and a short tail hangs out behind it. The hips lean back against the pull with the feet planted.
    /// - Winding (right mouse + W/S): hand over hand, each hand reaching along the rope, gripping and pulling it in.
    /// - Slack rope: carried in the right hand at the side.
    /// - Winch: both hands turn the crank. Bracing: a crouch with planted feet. The head looks along the rope.
    /// - Walkie-talkie: worn on the left hip, raised to the mouth with the left hand.
    ///
    /// Crane rig parts (<see cref="CraneRig"/>): the Hook grips the rope above the head (both hands while hanging, with
    /// the Hang state if the controller has a "Hanging" bool), or, holding a load, holds its strap in front with both
    /// hands so the load hangs below the hands (the rope then holds the harness), the Counterweight walks the beam with arms out and
    /// crouches deep, the Pivot hugs the post, the Winch turns the drum's crank. Thrown off by a tip-over, a worker
    /// windmills their arms and tumbles head over heels until they land.
    ///
    /// Put it on the model's GameObject (the one with the Animator), under the Player prefab's "Visual" child.
    /// The Animator uses the controller made by Human Crane → Character → Build Worker Animator Controllers.
    /// </summary>
    [RequireComponent(typeof(Animator))]
    [DefaultExecutionOrder(-20)] // LateUpdate before Rope, so ropes are drawn to this frame's hands
    public class WorkerAnimator : MonoBehaviour
    {
        [Header("Look")]
        [Tooltip("Give the model a plain material in the player's color (readable teams, never pink). " +
                 "Off = keep the model's own materials.")]
        [SerializeField] bool tintWithPlayerColor = true;

        [Header("Rope grip (sizes for a 1.8 m worker, scaled to the model)")]
        [Tooltip("Height (m) of the hands when holding a rope in front.")]
        [SerializeField] float gripHeight = 1.12f;
        [Tooltip("Distance (m) from the chest to the rear hand along the rope.")]
        [SerializeField] float rearHandReach = 0.22f;
        [Tooltip("Distance (m) from the chest to the front hand along the rope.")]
        [SerializeField] float frontHandReach = 0.52f;
        [Tooltip("How far (m) each hand travels along the rope per stroke while winding hand over hand.")]
        [SerializeField] float windStroke = 0.42f;
        [Tooltip("Steepest angle (degrees up or down) the hands follow a rope, e.g. one running up to a pulley.")]
        [SerializeField, Range(10f, 85f)] float maxRopePitch = 60f;
        [Tooltip("How quickly the hands follow their targets.")]
        [SerializeField] float handSmoothing = 16f;

        [Header("Body")]
        [Tooltip("How much of the effort lean (worked out by Player Visuals) the hips take, 0..1.")]
        [SerializeField, Range(0f, 1f)] float leanAmount = 0.65f;
        [Tooltip("How deep (m) the worker crouches while bracing.")]
        [SerializeField] float braceCrouch = 0.16f;
        [Tooltip("How deep (m) the worker crouches at a winch.")]
        [SerializeField] float crankCrouch = 0.08f;
        [Tooltip("How deep (m) the crane's Counterweight crouches (crouching makes them heavier).")]
        [SerializeField] float counterweightCrouch = 0.34f;

        [Header("Rope tail (the loose end behind the hands)")]
        [SerializeField] bool showRopeTail = true;
        [SerializeField] float ropeTailLength = 0.65f;
        [SerializeField] float ropeTailWidth = 0.055f;

        enum HandsMode { Free, Carry, Grip, Winding, Crank }

        struct HandTarget
        {
            public Vector3 Position;
            public float Weight;
            public bool Active;
        }

        static readonly int MoveXId = Animator.StringToHash("MoveX");
        static readonly int MoveZId = Animator.StringToHash("MoveZ");
        static readonly int LocomotionSpeedId = Animator.StringToHash("LocomotionSpeed");
        static readonly int GroundedId = Animator.StringToHash("Grounded");
        static readonly int VerticalSpeedId = Animator.StringToHash("VerticalSpeed");
        static readonly int HangingId = Animator.StringToHash("Hanging");

        Animator animator;
        PlayerController player;
        PlayerVisuals visuals;
        PlayerWalkieTalkie walkie;

        bool hasMoveX, hasMoveZ, hasLocomotionSpeed, hasGrounded, hasVerticalSpeed, hasHanging;
        bool rigGripValid;
        Vector3 rigRopeGrip;
        bool rigLoadGripValid;
        Vector3 rigLoadGrip;
        float walkClipSpeed = 1.5f, runClipSpeed = 3.8f;
        int handsLayer = -1;
        float scale = 1f;
        Transform leftHand, rightHand, leftPalm, rightPalm, head, hips;

        Vector3 lastRootPosition, smoothedVelocity;
        bool hasLastRoot;

        HandsMode mode;
        bool leftHandBusy;
        Vector3 ropeDirection = Vector3.forward;
        Vector3 windEnd;
        HandTarget leftTarget, rightTarget;
        Vector3 leftIK, rightIK;
        float leftWeight, rightWeight;
        Vector3 lookTarget;
        float lookTargetWeight, lookWeight;
        float crouch, gripLayerWeight, windPhase, crankAngle;

        Rope lastRope;
        float lastRopeLength, windRate;

        Transform ropeGrip;
        LineRenderer tail;
        Material tailMaterial;
        Color tailColor = new Color(-1f, -1f, -1f, -1f);
        readonly Vector3[] tailPoints = new Vector3[6];

        Material bodyMaterial;
        int appliedColorIndex = int.MinValue;

        // Tip-over slapstick: flailing arms and a tumble around the hips (the model only; the body stays upright).
        bool flailing, tumbled;
        float tumble;
        Vector3 baseLocalPosition;
        Quaternion baseLocalRotation;

        void Awake()
        {
            animator = GetComponent<Animator>();
            player = GetComponentInParent<PlayerController>();
            visuals = player != null ? player.GetComponent<PlayerVisuals>() : null;

            animator.applyRootMotion = false;                          // the host moves the body; clips are in place
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;  // hands hold ropes even off screen
            baseLocalPosition = transform.localPosition;
            baseLocalRotation = transform.localRotation;

            CacheParameters();
            CacheBones();
            if (tintWithPlayerColor) SetUpTint();

            ropeGrip = new GameObject("RopeGrip").transform;
            ropeGrip.SetParent(transform, false);
            if (showRopeTail) CreateTail();

            if (player == null) Debug.LogWarning("[WorkerAnimator] Put the model under the Player prefab (its Visual child).", this);
            if (!animator.isHuman) Debug.LogWarning("[WorkerAnimator] The model's rig must be Humanoid for the rope IK.", this);
        }

        void OnDestroy()
        {
            if (player != null && player.Harness != null && player.Harness.VisualAnchor == ropeGrip) player.Harness.VisualAnchor = null;
            if (bodyMaterial != null) Destroy(bodyMaterial);
            if (tailMaterial != null) Destroy(tailMaterial);
        }

        void CacheParameters()
        {
            foreach (AnimatorControllerParameter parameter in animator.parameters)
            {
                switch (parameter.name)
                {
                    case "MoveX": hasMoveX = true; break;
                    case "MoveZ": hasMoveZ = true; break;
                    case "LocomotionSpeed": hasLocomotionSpeed = true; break;
                    case "Grounded": hasGrounded = true; break;
                    case "VerticalSpeed": hasVerticalSpeed = true; break;
                    case "Hanging": hasHanging = true; break;
                    // The controller builder stores the clips' real speeds as parameter defaults.
                    case "WalkClipSpeed": walkClipSpeed = Mathf.Max(0.3f, parameter.defaultFloat); break;
                    case "RunClipSpeed": runClipSpeed = Mathf.Max(walkClipSpeed + 0.3f, parameter.defaultFloat); break;
                }
            }
            handsLayer = animator.GetLayerIndex("Hands");
            if (!hasMoveX && animator.runtimeAnimatorController == null)
            {
                Debug.LogWarning("[WorkerAnimator] The Animator has no controller. Run Human Crane → Character → " +
                                 "Build Worker Animator Controllers and assign WorkerMale / WorkerFemale.", this);
            }
        }

        void CacheBones()
        {
            if (!animator.isHuman) return;
            leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            leftPalm = animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
            rightPalm = animator.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
            head = animator.GetBoneTransform(HumanBodyBones.Head);
            hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            // All sizes are tuned for a 1.8 m worker (head bone ~1.6 m up).
            if (head != null) scale = Mathf.Clamp((head.position.y - transform.position.y) / 1.6f, 0.6f, 1.6f);
        }

        void SetUpTint()
        {
            Renderer[] renderers = GetComponentsInChildren<Renderer>(true);
            // Toon style: the worker gets an ink outline, sized for the model's scale.
            float outlineScale = renderers.Length > 0 ? ToonStyle.WorldScaleOf(renderers[0]).y : transform.lossyScale.y;
            bodyMaterial = VisualUtil.CreateLitMaterial(Color.white, outlineScale);
            if (bodyMaterial.HasProperty("_Smoothness")) bodyMaterial.SetFloat("_Smoothness", 0.3f);
            foreach (Renderer r in renderers)
            {
                var materials = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                for (int i = 0; i < materials.Length; i++) materials[i] = bodyMaterial;
                r.sharedMaterials = materials;
            }
        }

        void CreateTail()
        {
            var go = new GameObject("RopeTail");
            go.transform.SetParent(transform, false);
            tail = go.AddComponent<LineRenderer>();
            tail.useWorldSpace = true;
            tail.positionCount = tailPoints.Length;
            tail.numCapVertices = 3;
            tail.numCornerVertices = 2;
            tail.widthMultiplier = ropeTailWidth;
            tail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            tailMaterial = VisualUtil.CreateUnlitMaterial(Color.white);
            tail.sharedMaterial = tailMaterial;
            tail.enabled = false;
        }

        // ================================================================== animation parameters

        void Update()
        {
            if (player == null) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (walkie == null) walkie = player.GetComponent<PlayerWalkieTalkie>(); // added at runtime by VoiceChat
            UpdateTint();
            UpdateLocomotion(dt);
            UpdateWindRate(dt);
            CraneRig crane = CraneRig.Instance;
            if (hasHanging) animator.SetBool(HangingId, crane != null && crane.IsHanging(player));
            flailing = crane != null && crane.IsTipping && !player.Grounded.Value && player.RigPart == RigPart.None;
            UpdateTumble(dt);

            float grip = mode == HandsMode.Free ? 0f : 1f;
            if (walkie != null && !leftHandBusy) grip = Mathf.Max(grip, walkie.Raise);
            gripLayerWeight = Mathf.MoveTowards(gripLayerWeight, grip, dt * 6f);
            if (handsLayer >= 0) animator.SetLayerWeight(handsLayer, gripLayerWeight);
        }

        /// <summary>Head over heels while flying off a tipped-over crane; rolls on to upright when they land.</summary>
        void UpdateTumble(float dt)
        {
            if (flailing)
            {
                tumble += 420f * dt;
            }
            else if (tumble != 0f)
            {
                float rest = Mathf.Round(tumble / 360f) * 360f;
                tumble = Mathf.MoveTowards(tumble, rest, 900f * dt);
                if (Mathf.Abs(tumble - rest) < 0.01f) tumble = 0f;
            }

            if (tumble == 0f)
            {
                if (!tumbled) return;
                transform.localPosition = baseLocalPosition;
                transform.localRotation = baseLocalRotation;
                tumbled = false;
                return;
            }

            Transform parent = transform.parent;
            Vector3 basePosition = parent != null ? parent.TransformPoint(baseLocalPosition) : baseLocalPosition;
            Quaternion baseRotation = parent != null ? parent.rotation * baseLocalRotation : baseLocalRotation;
            Vector3 pivot = player.transform.position + Vector3.up * (0.95f * scale);
            Quaternion spin = Quaternion.AngleAxis(tumble, player.transform.right);
            transform.SetPositionAndRotation(pivot + spin * (basePosition - pivot), spin * baseRotation);
            tumbled = true;
        }

        void UpdateTint()
        {
            if (bodyMaterial == null) return;
            int index = player.PlayerIndex.Value;
            if (index == appliedColorIndex) return;
            appliedColorIndex = index;
            VisualUtil.SetColor(bodyMaterial, PlayerColors.Get(index));
        }

        void UpdateLocomotion(float dt)
        {
            Transform root = player.transform;
            Vector3 position = root.position;
            if (!hasLastRoot)
            {
                lastRootPosition = position;
                hasLastRoot = true;
            }
            Vector3 velocity = (position - lastRootPosition) / dt;
            lastRootPosition = position;
            if (velocity.sqrMagnitude > 30f * 30f) velocity = smoothedVelocity; // teleport (respawn, restart)
            smoothedVelocity = Vector3.Lerp(smoothedVelocity, velocity, 1f - Mathf.Exp(-dt * 12f));

            // Velocity in the worker's own frame: x = sideways, y = forward.
            Vector3 local = Quaternion.Inverse(root.rotation) * new Vector3(smoothedVelocity.x, 0f, smoothedVelocity.z);
            var planar = new Vector2(local.x, local.z);
            float speed = planar.magnitude;

            // Slower than the walk clip: play the walk cycle slower. Between walk and run: blend. Faster than the
            // run clip: play the run cycle faster. Keeps the feet from sliding at any speed.
            Vector2 blend = Vector2.zero;
            float playback = 1f;
            if (speed >= 0.12f)
            {
                Vector2 direction = planar / speed;
                if (speed <= walkClipSpeed)
                {
                    blend = direction * walkClipSpeed;
                    playback = Mathf.Max(0.45f, speed / walkClipSpeed);
                }
                else if (speed <= runClipSpeed)
                {
                    blend = planar;
                }
                else
                {
                    blend = direction * runClipSpeed;
                    playback = Mathf.Min(1.6f, speed / runClipSpeed);
                }
            }

            if (hasMoveX) animator.SetFloat(MoveXId, blend.x, 0.12f, dt);
            if (hasMoveZ) animator.SetFloat(MoveZId, blend.y, 0.12f, dt);
            if (hasLocomotionSpeed) animator.SetFloat(LocomotionSpeedId, playback, 0.15f, dt);
            if (hasGrounded) animator.SetBool(GroundedId, player.Grounded.Value);
            if (hasVerticalSpeed) animator.SetFloat(VerticalSpeedId, smoothedVelocity.y);
        }

        /// <summary>How fast (m/s) the rope in hand is being wound in (+) or paid out (-), from its replicated length.</summary>
        void UpdateWindRate(float dt)
        {
            Rope rope = player.HeldRope;
            if (rope != lastRope)
            {
                lastRope = rope;
                lastRopeLength = rope != null ? rope.MaxLength.Value : 0f;
                windRate = 0f;
                return;
            }
            if (rope == null) return;
            float length = rope.MaxLength.Value;
            float rate = (lastRopeLength - length) / dt;
            lastRopeLength = length;
            windRate = Mathf.Lerp(windRate, rate, 1f - Mathf.Exp(-dt * 6f));
        }

        // ================================================================== IK

        void OnAnimatorIK(int layerIndex)
        {
            if (layerIndex != 0 || player == null || !animator.isHuman) return;
            float dt = Time.deltaTime;
            ChooseTargets(dt);
            ApplyBody(dt);
            ApplyHands(dt);

            lookWeight = Mathf.MoveTowards(lookWeight, lookTargetWeight, dt * 2f);
            animator.SetLookAtWeight(lookWeight, 0.15f, 0.6f, 0.9f, 0.5f);
            if (lookWeight > 0.001f) animator.SetLookAtPosition(lookTarget);
        }

        void ChooseTargets(float dt)
        {
            Transform root = player.transform;
            Vector3 basePosition = root.position;
            Vector3 forward = root.forward;
            Vector3 right = root.right;
            Vector3 chest = basePosition + Vector3.up * (gripHeight * scale) + forward * (0.06f * scale);

            mode = HandsMode.Free;
            leftHandBusy = false;
            leftTarget = default;
            rightTarget = default;
            lookTargetWeight = 0f;

            RopeWinch winch = RopeWinch.FindOperatedBy(player.OwnerClientId);
            Rope rope = player.HeldRope;
            RopeAttachPoint harness = player.Harness;
            CraneRig rig = CraneRig.Instance;
            RigPart part = player.RigPart;
            rigGripValid = false;
            rigLoadGripValid = false;

            if (flailing)
            {
                FlailTargets();
                return;
            }
            if (part != RigPart.None && rig != null)
            {
                RigTargets(rig, part, basePosition, forward, right, chest, dt);
            }
            else if (winch != null)
            {
                CrankTargets(winch, basePosition, forward, dt);
            }
            else if (rope != null && harness != null && rope.TryGetNeighborPoint(harness, false, out Vector3 next))
            {
                Vector3 toRope = next - chest;
                Vector3 direction = toRope.sqrMagnitude > 0.04f ? toRope.normalized : forward;
                var flat = new Vector3(direction.x, 0f, direction.z);
                float front = flat.sqrMagnitude > 1e-4f ? Vector3.Dot(flat.normalized, forward) : 1f;
                bool pulling = rope.State.Value != RopeState.Slack || player.IsBracing;

                lookTarget = next;
                lookTargetWeight = 0.6f;

                if (front > 0.2f && (pulling || player.IsHandWinding))
                {
                    direction = LimitPitch(direction, forward);
                    ropeDirection = direction;
                    leftHandBusy = true;
                    if (player.IsHandWinding)
                    {
                        WindingTargets(chest, direction, right, dt);
                    }
                    else
                    {
                        mode = HandsMode.Grip;
                        rightTarget = Target(chest + direction * (rearHandReach * scale) + right * (0.03f * scale), 1f);
                        leftTarget = Target(chest + direction * (frontHandReach * scale) - right * (0.02f * scale), 1f);
                    }
                }
                else
                {
                    // Slack rope (or still turning toward it): carried in the right hand at the side.
                    mode = HandsMode.Carry;
                    ropeDirection = direction;
                    rightTarget = Target(basePosition + Vector3.up * (0.95f * scale) + right * (0.22f * scale) + forward * (0.08f * scale), 0.9f);
                }
            }

            // Walkie-talkie to the mouth with the left hand, if it is free.
            if (!leftHandBusy && walkie != null && walkie.Raise > 0.01f && head != null)
            {
                Vector3 mouth = head.position + forward * (0.13f * scale) - right * (0.07f * scale) - Vector3.up * (0.06f * scale);
                leftTarget = Target(mouth, Mathf.SmoothStep(0f, 1f, walkie.Raise));
            }
        }

        void WindingTargets(Vector3 chest, Vector3 direction, Vector3 right, float dt)
        {
            mode = HandsMode.Winding;
            float input = player.InputState.Value.Winch;
            float sign = input >= 0f ? 1f : -1f;
            // One cycle = each hand pulls one stroke, so the rope moves two strokes per cycle.
            float rate = player.IsHandWindStalled
                ? 0.35f
                : Mathf.Clamp(Mathf.Abs(windRate) / Mathf.Max(0.05f, 2f * windStroke * scale), 0.6f, 2.4f);
            windPhase = Mathf.Repeat(windPhase + rate * dt * sign, 1f);

            rightTarget = Target(StrokePoint(chest, direction, right, windPhase, 0.035f), 1f);
            leftTarget = Target(StrokePoint(chest, direction, right, windPhase + 0.5f, -0.035f), 1f);
            windEnd = chest + direction * (0.06f * scale); // the rope runs through both hands to here
        }

        /// <summary>
        /// Hand over hand: for the first half of its cycle a hand grips and pulls the rope from far to near;
        /// for the second half it lets go and reaches forward again, lifted a little off the rope.
        /// </summary>
        Vector3 StrokePoint(Vector3 chest, Vector3 direction, Vector3 right, float phase, float side)
        {
            float p = Mathf.Repeat(phase, 1f);
            float near = 0.12f * scale;
            float far = near + windStroke * scale;
            float along, lift = 0f;
            if (p < 0.5f)
            {
                along = Mathf.Lerp(far, near, Mathf.SmoothStep(0f, 1f, p / 0.5f));
            }
            else
            {
                float k = (p - 0.5f) / 0.5f;
                along = Mathf.Lerp(near, far, Mathf.SmoothStep(0f, 1f, k));
                lift = Mathf.Sin(k * Mathf.PI) * 0.07f * scale;
            }
            return chest + direction * along + Vector3.up * lift + right * (side * scale);
        }

        /// <summary>Crane rig poses (see the class summary).</summary>
        void RigTargets(CraneRig rig, RigPart part, Vector3 basePosition, Vector3 forward, Vector3 right, Vector3 chest, float dt)
        {
            switch (part)
            {
                case RigPart.Hook:
                {
                    Vector3 shoulders = basePosition + Vector3.up * (1.45f * scale);
                    Load held = rig.VisibleHeldLoad;
                    mode = HandsMode.Grip;
                    leftHandBusy = true;
                    if (held != null)
                    {
                        // Holding a load: both hands on its strap in front, the load hanging below the hands. The rope
                        // holds the harness on the upper back (RigVisuals draws it there).
                        Vector3 hands = rig.HookHandsPoint(player);
                        Vector3 ring = CraneRig.RingPoint(held);
                        // Reach toward the strap, never further than an arm's length from the shoulders.
                        Vector3 reach = Vector3.Lerp(hands, ring + Vector3.up * 0.12f, 0.35f) - shoulders;
                        Vector3 grip = shoulders + Vector3.ClampMagnitude(reach, 0.66f * scale);
                        rightTarget = Target(grip + right * (0.1f * scale), 1f);
                        leftTarget = Target(grip - right * (0.1f * scale), 1f);
                        rigLoadGripValid = true;
                        lookTarget = ring;
                        lookTargetWeight = 0.4f;
                        break;
                    }

                    // Hands on the rope above the head, along the rope up to the beam tip (never above the tip).
                    Vector3 toTip = rig.Tip.position - shoulders;
                    Vector3 up = toTip.sqrMagnitude > 0.01f ? toTip.normalized : Vector3.up;
                    float room = Mathf.Max(0.05f, toTip.magnitude - 0.12f);
                    Vector3 low = shoulders + up * Mathf.Min(0.24f * scale, room) + forward * (0.08f * scale);
                    Vector3 high = shoulders + up * Mathf.Min(0.52f * scale, room) + forward * (0.06f * scale);
                    if (rig.IsHanging(player))
                    {
                        rightTarget = Target(high + right * (0.02f * scale), 1f);
                        leftTarget = Target(low - right * (0.02f * scale), 1f);
                    }
                    else
                    {
                        leftHandBusy = false;
                        rightTarget = Target(low + right * (0.05f * scale), 1f); // one hand on the rope while on the ground
                    }
                    rigGripValid = true; // the rope is drawn into the right hand (LateUpdate)
                    break;
                }
                case RigPart.Counterweight:
                    // Arms out for balance on the beam, watching the load.
                    leftHandBusy = true;
                    rightTarget = Target(chest + right * (0.58f * scale) - Vector3.up * (0.08f * scale), 0.55f);
                    leftTarget = Target(chest - right * (0.58f * scale) - Vector3.up * (0.08f * scale), 0.55f);
                    lookTarget = rig.Tip.position;
                    lookTargetWeight = 0.35f;
                    break;
                case RigPart.Pivot:
                {
                    // Both hands on the post.
                    Vector3 post = rig.Turntable.position;
                    post.y = chest.y;
                    Vector3 toPost = post - chest;
                    toPost.y = 0f;
                    Vector3 direction = toPost.sqrMagnitude > 1e-4f ? toPost.normalized : forward;
                    Vector3 side = Vector3.Cross(Vector3.up, direction);
                    Vector3 surface = post - direction * (0.24f * scale);
                    mode = HandsMode.Grip;
                    leftHandBusy = true;
                    rightTarget = Target(surface + side * (0.17f * scale), 1f);
                    leftTarget = Target(surface - side * (0.17f * scale), 1f);
                    lookTarget = rig.Tip.position;
                    lookTargetWeight = 0.3f;
                    break;
                }
                case RigPart.Winch:
                    if (rig.WinchDrum != null)
                    {
                        Vector3 drum = rig.WinchDrum.position;
                        CrankTargetsAt(drum, drum.y + 0.3f, 0.3f, rig.WinchStalled.Value, basePosition, forward, dt);
                    }
                    break;
            }
        }

        /// <summary>Thrown off the crane: both arms windmill (open hands), relative to the tumbling body.</summary>
        void FlailTargets()
        {
            leftHandBusy = true;
            Vector3 up = transform.up, forward = transform.forward, right = transform.right;
            Vector3 chest = (hips != null ? hips.position : player.transform.position + Vector3.up * scale) + up * (0.45f * scale);
            float a = Time.time * 13f;
            float radius = 0.42f * scale;
            rightTarget = Target(chest + right * (0.32f * scale) + up * (0.2f * scale) + (up * Mathf.Cos(a) + forward * Mathf.Sin(a)) * radius, 1f);
            leftTarget = Target(chest - right * (0.32f * scale) + up * (0.2f * scale) + (up * Mathf.Cos(a + 2.2f) + forward * Mathf.Sin(a + 2.2f)) * radius, 1f);
        }

        void CrankTargets(RopeWinch winch, Vector3 basePosition, Vector3 forward, float dt)
        {
            Vector3 winchPosition = winch.transform.position;
            Collider body = winch.GetComponent<Collider>();
            float top = body != null ? body.bounds.max.y : winchPosition.y + 0.5f;
            float radius = body != null ? Mathf.Max(body.bounds.extents.x, body.bounds.extents.z) : 0.4f;
            CrankTargetsAt(winchPosition, top, radius, winch.Stalled.Value, basePosition, forward, dt);
        }

        void CrankTargetsAt(Vector3 winchPosition, float top, float radius, bool stalled, Vector3 basePosition, Vector3 forward, float dt)
        {
            mode = HandsMode.Crank;
            leftHandBusy = true;

            Vector3 toPlayer = basePosition - winchPosition;
            toPlayer.y = 0f;
            toPlayer = toPlayer.sqrMagnitude > 1e-4f ? toPlayer.normalized : -forward;

            float height = Mathf.Clamp(top + 0.05f, basePosition.y + 0.7f * scale, basePosition.y + 1.2f * scale);
            Vector3 center = new Vector3(winchPosition.x, height, winchPosition.z) + toPlayer * (radius * 0.7f);

            // The handle turns around a horizontal axle; it slips (barely moves) when the winch stalls.
            float turn = player.InputState.Value.Winch * Mathf.PI * 2f * 0.9f * dt;
            if (stalled) turn *= 0.15f;
            crankAngle += turn;
            Vector3 axle = Vector3.Cross(Vector3.up, toPlayer).normalized;
            Vector3 handle = center + (toPlayer * Mathf.Cos(crankAngle) + Vector3.up * Mathf.Sin(crankAngle)) * (0.16f * scale);

            rightTarget = Target(handle - axle * (0.06f * scale), 1f);
            leftTarget = Target(handle + axle * (0.06f * scale), 1f);
            lookTarget = center;
            lookTargetWeight = 0.5f;
        }

        Vector3 LimitPitch(Vector3 direction, Vector3 forward)
        {
            var flat = new Vector3(direction.x, 0f, direction.z);
            if (flat.sqrMagnitude < 1e-4f) flat = forward;
            flat.Normalize();
            float pitch = Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg;
            pitch = Mathf.Clamp(pitch, -maxRopePitch, maxRopePitch) * Mathf.Deg2Rad;
            return flat * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch);
        }

        static HandTarget Target(Vector3 position, float weight) => new HandTarget { Position = position, Weight = weight, Active = true };

        /// <summary>Crouch (bracing, winch) and lean against the pull, with the feet kept where the animation put them.</summary>
        void ApplyBody(float dt)
        {
            bool grounded = player.Grounded.Value;
            float targetCrouch = 0f;
            RigPart part = player.RigPart;
            if (grounded)
            {
                if (part == RigPart.Counterweight)
                {
                    if (player.InputState.Value.Crouch) targetCrouch += counterweightCrouch;
                }
                else if (part == RigPart.Pivot)
                {
                    targetCrouch += player.InputState.Value.Brace ? braceCrouch : 0.04f; // dig in to hold the rig
                }
                else
                {
                    if (player.IsBracing) targetCrouch += braceCrouch;
                    if (mode == HandsMode.Crank) targetCrouch += crankCrouch;
                }
            }
            crouch = Mathf.MoveTowards(crouch, targetCrouch * scale, dt * 1.2f);

            float lean = 0f;
            Vector3 leanDirection = player.transform.forward;
            if (visuals != null && grounded)
            {
                lean = visuals.LeanAngle * leanAmount;
                leanDirection = visuals.LeanDirection;
            }
            if (crouch < 0.003f && lean < 0.5f) return;

            Vector3 leftFoot = animator.GetIKPosition(AvatarIKGoal.LeftFoot);
            Quaternion leftFootRotation = animator.GetIKRotation(AvatarIKGoal.LeftFoot);
            Vector3 rightFoot = animator.GetIKPosition(AvatarIKGoal.RightFoot);
            Quaternion rightFootRotation = animator.GetIKRotation(AvatarIKGoal.RightFoot);

            Vector3 axis = Vector3.Cross(Vector3.up, leanDirection);
            if (lean >= 0.5f && axis.sqrMagnitude > 1e-4f)
            {
                animator.bodyRotation = Quaternion.AngleAxis(lean, axis.normalized) * animator.bodyRotation;
                // Leaning back drops the hips back and down a little.
                animator.bodyPosition += leanDirection * (Mathf.Sin(lean * Mathf.Deg2Rad) * 0.12f * scale)
                                         + Vector3.down * (lean / 30f * 0.05f * scale);
            }
            animator.bodyPosition += Vector3.down * crouch;

            float footWeight = Mathf.Clamp01(Mathf.Max(crouch / (0.04f * scale), lean / 6f));
            PlantFoot(AvatarIKGoal.LeftFoot, leftFoot, leftFootRotation, footWeight);
            PlantFoot(AvatarIKGoal.RightFoot, rightFoot, rightFootRotation, footWeight);
        }

        void PlantFoot(AvatarIKGoal goal, Vector3 position, Quaternion rotation, float weight)
        {
            animator.SetIKPositionWeight(goal, weight);
            animator.SetIKRotationWeight(goal, weight);
            animator.SetIKPosition(goal, position);
            animator.SetIKRotation(goal, rotation);
        }

        void ApplyHands(float dt)
        {
            float k = 1f - Mathf.Exp(-dt * handSmoothing);
            SmoothHand(ref leftIK, ref leftWeight, leftTarget, k, dt);
            SmoothHand(ref rightIK, ref rightWeight, rightTarget, k, dt);

            SetHand(AvatarIKGoal.LeftHand, AvatarIKHint.LeftElbow, leftIK, leftWeight, -1f);
            SetHand(AvatarIKGoal.RightHand, AvatarIKHint.RightElbow, rightIK, rightWeight, 1f);
        }

        static void SmoothHand(ref Vector3 position, ref float weight, HandTarget target, float k, float dt)
        {
            if (target.Active)
            {
                position = weight < 0.01f ? target.Position : Vector3.Lerp(position, target.Position, k);
                weight = Mathf.MoveTowards(weight, target.Weight, dt * 5f);
            }
            else
            {
                weight = Mathf.MoveTowards(weight, 0f, dt * 5f);
            }
        }

        void SetHand(AvatarIKGoal goal, AvatarIKHint elbow, Vector3 position, float weight, float side)
        {
            animator.SetIKPositionWeight(goal, weight);
            animator.SetIKRotationWeight(goal, 0f); // keep the animated wrist; the grip pose layer closes the fingers
            if (weight <= 0.001f)
            {
                animator.SetIKHintPositionWeight(elbow, 0f);
                return;
            }
            animator.SetIKPosition(goal, position);

            // Elbows down and out, like holding a rope, instead of flipping up.
            Transform root = player.transform;
            Vector3 hint = root.position + Vector3.up * ((gripHeight - 0.25f) * scale) + root.right * (side * 0.4f * scale)
                           - root.forward * (0.05f * scale);
            animator.SetIKHintPositionWeight(elbow, weight * 0.6f);
            animator.SetIKHintPosition(elbow, hint);
        }

        // ================================================================== rope in hand

        void LateUpdate()
        {
            if (player == null) return;
            if (rigGripValid) rigRopeGrip = Palm(rightHand, rightPalm) + Vector3.up * (0.04f * scale); // the crane rope's end
            if (rigLoadGripValid && leftHand != null && rightHand != null)
            {
                rigLoadGrip = Vector3.Lerp(Palm(leftHand, leftPalm), Palm(rightHand, rightPalm), 0.5f); // the load's strap
            }
            RopeAttachPoint harness = player.Harness;
            Rope rope = player.HeldRope;
            bool holding = rope != null && harness != null &&
                           (mode == HandsMode.Carry || mode == HandsMode.Grip || mode == HandsMode.Winding);

            if (!holding)
            {
                if (harness != null && harness.VisualAnchor == ropeGrip) harness.VisualAnchor = null;
                if (tail != null && tail.enabled) tail.enabled = false;
                return;
            }

            // Drawn into the rear hand. While winding, the hands slide along the rope, so it ends just behind them.
            Vector3 end = mode == HandsMode.Winding ? windEnd : Palm(rightHand, rightPalm);
            ropeGrip.position = end;
            harness.VisualAnchor = ropeGrip;
            UpdateTail(rope, end);
        }

        static Vector3 Palm(Transform hand, Transform middleFinger)
        {
            if (hand == null) return Vector3.zero;
            return middleFinger != null ? Vector3.Lerp(hand.position, middleFinger.position, 0.6f) : hand.position;
        }

        void UpdateTail(Rope rope, Vector3 end)
        {
            if (tail == null) return;
            Transform root = player.transform;
            Vector3 back = mode == HandsMode.Carry ? -root.forward : -ropeDirection;
            back.y = Mathf.Min(back.y, 0f);
            back = back.sqrMagnitude > 1e-4f ? back.normalized : -root.forward;

            // Keep the loose end high enough for the rope's end hook (hanging from it) to clear the floor.
            bool endHook = RopeSystem.Instance != null && RopeSystem.Instance.SocketHookModel != null;
            float floor = root.position.y + (endHook ? 0.38f : 0.04f);
            Vector3 control = end + back * (0.22f * scale);
            Vector3 tip = end + back * (0.18f * scale) + Vector3.down * (ropeTailLength * scale);
            control.y = Mathf.Max(control.y, floor);
            tip.y = Mathf.Max(tip.y, floor);

            for (int i = 0; i < tailPoints.Length; i++)
            {
                float t = i / (float)(tailPoints.Length - 1);
                tailPoints[i] = (1f - t) * (1f - t) * end + 2f * (1f - t) * t * control + t * t * tip; // quadratic curve
            }
            tail.SetPositions(tailPoints);

            Color color = rope.BaseColor;
            if (color != tailColor)
            {
                tailColor = color;
                VisualUtil.SetColor(tailMaterial, color);
                tail.startColor = color;
                tail.endColor = color;
            }
            if (!tail.enabled) tail.enabled = true;
        }

        /// <summary>The Hook player's hand on the crane rope (the rope is drawn to here). This frame's value.</summary>
        public bool TryGetRigRopeGrip(out Vector3 point)
        {
            point = rigRopeGrip;
            return rigGripValid && rightHand != null;
        }

        /// <summary>The Hook player's hands holding a load's strap (the strap is drawn from here). This frame's value.</summary>
        public bool TryGetRigLoadGrip(out Vector3 point)
        {
            point = rigLoadGrip;
            return rigLoadGripValid && rightHand != null && leftHand != null;
        }

        /// <summary>Where the loose rope behind the hands ends (the rope's end hook hangs from here). This frame's value.</summary>
        public bool TryGetRopeTailEnd(out Vector3 point)
        {
            bool shown = tail != null && tail.enabled;
            point = shown ? tailPoints[tailPoints.Length - 1] : default;
            return shown;
        }

        // ================================================================== walkie-talkie

        /// <summary>
        /// Where the walkie-talkie sits: on the left hip, or (as <paramref name="raise"/> goes to 1) in the left hand at the
        /// mouth. Stays on the hip while both hands are on a rope or a crank.
        /// </summary>
        public bool TryGetWalkiePose(float raise, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;
            if (player == null || hips == null || leftHand == null) return false;

            Transform root = player.transform;
            Vector3 hip = hips.position - root.right * (0.19f * scale) + root.forward * (0.02f * scale) - Vector3.up * (0.04f * scale);
            Quaternion hipRotation = root.rotation * Quaternion.Euler(0f, -90f, 0f);
            float t = leftHandBusy ? 0f : Mathf.SmoothStep(0f, 1f, raise);
            if (t <= 0.001f)
            {
                position = hip;
                rotation = hipRotation;
                return true;
            }

            Vector3 hand = Palm(leftHand, leftPalm) - root.right * (0.02f * scale);
            Quaternion handRotation = root.rotation * Quaternion.Euler(-15f, 20f, 0f);
            position = Vector3.Lerp(hip, hand, t);
            rotation = Quaternion.Slerp(hipRotation, handRotation, t);
            return true;
        }
    }
}
