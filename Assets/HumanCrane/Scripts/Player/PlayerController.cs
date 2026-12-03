using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.Serialization;

namespace HumanCrane
{
    /// <summary>
    /// Host-authoritative worker character.
    /// - The owning client only writes <see cref="InputState"/> (movement intent).
    /// - The host simulates the Rigidbody with force-limited movement so ropes can pull players around,
    ///   and so a player's pulling strength is a real, readable number (GDD 5.2 Pull / Brace).
    /// - NetworkTransform (Server authority) replicates the result to everyone.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    [DefaultExecutionOrder(-50)] // runs before RopeSystem so rope constraints see this frame's movement
    public class PlayerController : NetworkBehaviour
    {
        public static readonly List<PlayerController> All = new List<PlayerController>();
        public static PlayerController Local { get; private set; }

        [Header("Movement (simulated on the host)")]
        [Tooltip("Walking speed (m/s), the default.")]
        [SerializeField] float walkSpeed = 1.9f;
        [Tooltip("Running speed (m/s) while Left Shift is held (gamepad: click the left stick).")]
        [SerializeField, FormerlySerializedAs("moveSpeed")] float runSpeed = 4.5f;
        [Tooltip("Max horizontal force (N) while walking. This is also how hard one player can pull a rope.")]
        [SerializeField] float moveForce = 900f;
        [Tooltip("Max force (N) while bracing or operating a winch. Bracing holds you in place against rope pull.")]
        [SerializeField] float braceForce = 1900f;
        [Tooltip("Max horizontal force (N) while airborne.")]
        [SerializeField] float airForce = 120f;
        [SerializeField] float jumpSpeed = 4.2f;
        [SerializeField] float turnSpeed = 540f;

        [Header("Hauling (walk away from a taut rope in your hands)")]
        [Tooltip("Max force (N) a worker pulls a rope with by walking away from it: leaning back with legs and body weight, " +
                 "e.g. hauling a load up over a pulley as a human winch. At 1500 one worker slowly lifts the 120 kg crate " +
                 "(1177 N); two lift it easily. Set it below 1177 to require two workers.")]
        [SerializeField] float haulForce = 1500f;
        [Tooltip("A hauling worker's power (W). The harder the rope pulls back, the slower they walk: speed = power / tension " +
                 "(1500 W: lifting the crate ≈ 1.3 m/s, dragging it on concrete ≈ 2.5 m/s).")]
        [SerializeField] float haulPower = 1500f;

        [Header("Hand winding (hold Right Mouse + W/S with a rope in hand)")]
        [Tooltip("How fast (m/s) slack rope is wound in by hand.")]
        [SerializeField] float slackWindSpeed = 3f;
        [Tooltip("How fast (m/s) a taut, loaded rope is hauled in by hand.")]
        [SerializeField] float haulSpeed = 0.8f;
        [Tooltip("How fast (m/s) rope is paid out by hand.")]
        [SerializeField] float payOutSpeed = 1.5f;
        [Tooltip("Above this rope tension (N) one worker can't haul any more rope in (the haul stalls, the rope is still held). " +
                 "Keep it at or below Move Force so a single worker still can't lift a heavy load alone.")]
        [SerializeField] float handHaulForce = 900f;

        [Header("Crane hook (hanging on the crane rig's rope)")]
        [Tooltip("Force (N) WASD pushes the swing with while hanging. Without input the swing keeps going.")]
        [SerializeField] float hookSwingForce = 320f;
        [Tooltip("WASD stops adding to a swing that is already this fast (m/s) in that direction.")]
        [SerializeField] float hookSwingSpeed = 4f;
        [Tooltip("Space next to a wall while hanging pushes you off it this fast (m/s).")]
        [SerializeField] float hookPushOffSpeed = 4.5f;
        [Tooltip("How close (m, from the body's middle) a wall must be to push off it.")]
        [SerializeField] float hookWallReach = 0.75f;

        [Header("Ground check")]
        [SerializeField] float groundProbeRadius = 0.28f;
        [SerializeField] float groundProbeDistance = 0.2f;
        [SerializeField] float maxGroundAngle = 55f;

        [Header("References")]
        [Tooltip("The RopeAttachPoint (kind = PlayerHarness) on a child of this player.")]
        [SerializeField] RopeAttachPoint harness;

        /// <summary>Written by the owner, read by the host.</summary>
        public NetworkVariable<PlayerInputState> InputState = new NetworkVariable<PlayerInputState>(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        /// <summary>0..3, decides color and spawn point. Assigned by the host.</summary>
        public NetworkVariable<int> PlayerIndex = new NetworkVariable<int>(-1);

        /// <summary>The name typed on the main menu, cleaned up and made unique by the host. Empty = no name sent.</summary>
        public NetworkVariable<FixedString64Bytes> PlayerName = new NetworkVariable<FixedString64Bytes>();

        public NetworkVariable<bool> Grounded = new NetworkVariable<bool>(true);

        public RopeAttachPoint Harness => harness;
        public Rigidbody Body { get; private set; }
        /// <summary>The animated character, if the Player prefab has one (null for the capsule worker).</summary>
        public WorkerAnimator Worker { get; private set; }
        public Color PlayerColor => PlayerColors.Get(PlayerIndex.Value);

        /// <summary>Name for name tags, menus and the HUD (valid on every peer).</summary>
        public string DisplayName
        {
            get
            {
                FixedString64Bytes name = PlayerName.Value;
                if (name.IsEmpty) return PlayerProfile.FallbackName(PlayerIndex.Value);
                if (shownNameText == null || name != shownName)
                {
                    shownName = name;
                    shownNameText = name.ToString();
                }
                return shownNameText;
            }
        }
        public float MoveForce => moveForce;
        public float BraceForce => braceForce;
        public float HaulForce => haulForce;

        /// <summary>True while walking away from a taut rope in hand (valid on every peer).</summary>
        public bool IsHauling => IsHaulingAway(new Vector3(InputState.Value.Move.x, 0f, InputState.Value.Move.y), Grounded.Value, out _);

        /// <summary>True while hauling but the rope pulls back harder than one worker can (valid on every peer).</summary>
        public bool IsHaulStalled => IsHaulingAway(new Vector3(InputState.Value.Move.x, 0f, InputState.Value.Move.y), Grounded.Value,
            out float tension) && tension >= haulForce * 0.97f;
        public bool IsBracing => InputState.Value.Brace && Grounded.Value && RigPart == RigPart.None;

        /// <summary>The crane part this player took (None off the rig, or in scenes without a crane). Every peer.</summary>
        public RigPart RigPart
        {
            get
            {
                CraneRig rig = CraneRig.Instance;
                return rig != null ? rig.SeatOf(OwnerClientId) : RigPart.None;
            }
        }
        public float HandHaulForce => handHaulForce;

        /// <summary>The rope attached to this player's harness (the rope "in hand"), or null.</summary>
        public Rope HeldRope => harness != null ? Rope.FindAttachedTo(harness) : null;

        /// <summary>+1 winding in, -1 paying out, 0 idle (valid on every peer).</summary>
        public float HandWindInput => IsHandWinding ? InputState.Value.Winch : 0f;

        /// <summary>True while this worker braces and winds the rope in their hands (valid on every peer).</summary>
        public bool IsHandWinding => IsBracing && Mathf.Abs(InputState.Value.Winch) >= 0.1f && HeldRope != null;

        /// <summary>True while hauling in but the rope pulls harder than one worker can haul (valid on every peer).</summary>
        public bool IsHandWindStalled
        {
            get
            {
                if (!IsHandWinding || InputState.Value.Winch <= 0f) return false;
                Rope rope = HeldRope;
                return rope != null && rope.Tension.Value >= handHaulForce;
            }
        }

        NetworkTransform networkTransform;
        FixedString64Bytes shownName;
        string shownNameText;
        Collider[] ownColliders;
        readonly RaycastHit[] probeHits = new RaycastHit[8];
        readonly Collider[] wallHits = new Collider[12];
        byte lastJumpCounter;
        float nextJumpTime;
        float launchedUntil;  // host: thrown by a crane tip-over, flying freely (no air control) until landing or then
        bool facingRope;      // host: keep facing the rope in hand while it pulls
        float ropeSlackTime;

        // ---- respawn after falling off the map (host only)
        const float DefaultRespawnHeight = -10f; // used when there is no challenge (otherwise its Kill Height)
        const float SafeSpotInterval = 0.25f;
        const int SafeSpotCapacity = 5;          // ~1.25 s of history
        // Matches the Player prefab capsule (radius 0.35, height 1.8, pivot at the feet), a little thinner and lifted
        // off the floor so the ground itself doesn't count as "in the way".
        const float SpotCheckRadius = 0.3f;
        static readonly Vector3 SpotCheckBottom = new Vector3(0f, 0.45f, 0f);
        static readonly Vector3 SpotCheckTop = new Vector3(0f, 1.45f, 0f);
        static readonly Vector3[] SupportOffsets =
        {
            Vector3.zero, new Vector3(0.3f, 0f, 0f), new Vector3(-0.3f, 0f, 0f), new Vector3(0f, 0f, 0.3f), new Vector3(0f, 0f, -0.3f),
        };
        static readonly float[] SpawnSideSteps = { 1.2f, -1.2f, 2.4f, -2.4f }; // metres along the spawn point's right
        readonly Vector3[] safeSpots = new Vector3[SafeSpotCapacity];
        readonly float[] safeSpotYaws = new float[SafeSpotCapacity];
        int safeSpotCount;
        int safeSpotNext;
        float nextSafeSpotTime;
        Vector3 firstSpawnPosition;
        Quaternion firstSpawnRotation = Quaternion.identity;

        void Awake()
        {
            Body = GetComponent<Rigidbody>();
            Body.constraints = RigidbodyConstraints.FreezeRotation; // upright; yaw is driven by MoveRotation
            networkTransform = GetComponent<NetworkTransform>();
            ownColliders = GetComponentsInChildren<Collider>(true);
            Worker = GetComponentInChildren<WorkerAnimator>(true);
            if (harness == null) harness = GetComponentInChildren<RopeAttachPoint>();
            if (harness == null) Debug.LogError("[PlayerController] The Player prefab needs a child with a RopeAttachPoint (the Harness).", this);
        }

        public override void OnNetworkSpawn()
        {
            All.Add(this);

            if (IsServer)
            {
                // Written inside OnNetworkSpawn so the values ship with the spawn message (no unnamed first frame).
                PlayerIndex.Value = LowestFreePlayerIndex(this);
                NetworkSessionManager session = NetworkSessionManager.Instance;
                string requested = session != null ? session.TakeRequestedName(OwnerClientId) : "";
                if (requested.Length > 0) PlayerName.Value = new FixedString64Bytes(MakeUniqueName(requested));
                lastJumpCounter = InputState.Value.JumpCounter;
                firstSpawnPosition = transform.position;
                firstSpawnRotation = transform.rotation;
            }

            if (IsOwner)
            {
                Local = this;
                LocalInput.Instance.SetGameplayEnabled(true);
            }
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);

            if (Local == this)
            {
                Local = null;
                if (LocalInput.Exists) LocalInput.Instance.SetGameplayEnabled(false);
            }

            if (IsServer && !NetworkManager.ShutdownInProgress)
            {
                // A player left: off the crane rig, free their winch and drop any rope they were holding.
                CraneRig rig = CraneRig.Instance;
                if (rig != null && rig.IsSpawned) rig.ServerRemoveFromRig(OwnerClientId, false, false);
                var winch = RopeWinch.FindOperatedBy(OwnerClientId);
                if (winch != null) winch.ServerClearOperator();
                if (RopeSystem.Instance != null && harness != null) RopeSystem.Instance.ServerRemoveRopesAttachedTo(harness);
            }
        }

        // ------------------------------------------------------------------ owner: send intent

        void Update()
        {
            if (!IsSpawned || !IsOwner) return;

            var input = LocalInput.Instance;
            Vector2 raw = input.Move;
            var cam = ThirdPersonCamera.Instance;
            float yaw = cam != null ? cam.Yaw : transform.eulerAngles.y;

            // Camera-relative movement converted to a world direction.
            Vector3 world = Quaternion.Euler(0f, yaw, 0f) * new Vector3(raw.x, 0f, raw.y);
            var worldMove = new Vector2(PlayerInputState.Quantize(world.x, 0.02f), PlayerInputState.Quantize(world.z, 0.02f));
            PlayerInputState state = InputState.Value;

            CraneRig rig = CraneRig.Instance;
            RigPart part = rig != null ? rig.SeatOf(OwnerClientId) : RigPart.None;
            if (part != RigPart.None)
            {
                // On the crane: Counterweight / Pivot / Winch don't walk (W/S and A/D drive their part, read from RawMove);
                // the Hook walks and swings. The winch runs from the drum (W/S, wheel, triggers) or, merged into the
                // Hook, from the wheel / triggers.
                bool rider = part != RigPart.Hook;
                state.Move = rider ? Vector2.zero : worldMove;
                float lever = input.WinchLever;
                if (part == RigPart.Winch) lever = Mathf.Clamp(lever + raw.y, -1f, 1f);
                state.Winch = rig.Controls(OwnerClientId, RigPart.Winch) ? PlayerInputState.Quantize(lever, 0.1f) : 0f;
            }
            else
            {
                bool operatingWinch = RopeWinch.FindOperatedBy(OwnerClientId) != null;
                // Hand winding: brace with a rope in hand, then W / S (left stick) winds it in / pays it out.
                bool handWinding = !operatingWinch && input.BraceHeld && HeldRope != null;
                bool reeling = operatingWinch || handWinding;
                state.Move = reeling ? Vector2.zero : worldMove;
                state.Winch = reeling ? PlayerInputState.Quantize(raw.y, 0.1f) : 0f;
            }
            state.RawMove = new Vector2(PlayerInputState.Quantize(raw.x, 0.05f), PlayerInputState.Quantize(raw.y, 0.05f));
            state.Crouch = input.CrouchHeld;
            state.Yaw = PlayerInputState.Quantize(Mathf.Repeat(yaw, 360f), 2f);
            state.Brace = input.BraceHeld;
            state.Run = input.RunHeld;
            if (input.JumpPressed) state.JumpCounter++;

            InputState.Value = state; // only sent when it actually changed
        }

        // ------------------------------------------------------------------ host: simulate

        void FixedUpdate()
        {
            if (!IsSpawned || !IsServer) return;
            Simulate(Time.fixedDeltaTime);
        }

        void Simulate(float dt)
        {
            PlayerInputState input = InputState.Value;

            if (Body.position.y < RespawnHeight)
            {
                lastJumpCounter = input.JumpCounter; // a jump pressed while falling shouldn't fire after the respawn
                ServerRespawn();
                return;
            }

            bool jumpPressed = input.JumpCounter != lastJumpCounter;
            lastJumpCounter = input.JumpCounter;

            // Crane rig: the Counterweight, Pivot and Winch ride it (the rig places them); the Hook moves on its own.
            CraneRig rig = CraneRig.Instance;
            if (rig != null && rig.ServerDriveRider(this, input, jumpPressed, dt)) return;
            bool onHook = rig != null && rig.IsSpawned && rig.HookRider.Value == OwnerClientId;
            if (!Body.useGravity) Body.useGravity = true; // just got off the rig

            bool grounded = ProbeGround();
            if (Grounded.Value != grounded) Grounded.Value = grounded;
            if (grounded) TrackSafeSpot();

            // Thrown off the crane: a free, ballistic flight (no braking in the air) until they land.
            if (Time.time < launchedUntil)
            {
                if (!grounded || Time.time < launchedUntil - 1.6f) return; // the first moment they may still touch the beam
                launchedUntil = 0f;
            }

            RopeWinch winch = RopeWinch.FindOperatedBy(OwnerClientId);

            // Jumping is the "get off the winch" button.
            if (winch != null && jumpPressed)
            {
                winch.ServerClearOperator();
                winch = null;
                jumpPressed = false;
            }

            bool operating = winch != null;
            bool bracing = input.Brace && grounded && !operating && !onHook;

            Vector3 desired = new Vector3(input.Move.x, 0f, input.Move.y);
            if (desired.sqrMagnitude > 1f) desired.Normalize();
            if (bracing || operating) desired = Vector3.zero;

            Vector3 velocity = Body.linearVelocity;
            Vector3 horizontal = new Vector3(velocity.x, 0f, velocity.z);
            if (onHook && !grounded)
            {
                // Hanging from the crane rope: WASD pumps the swing (nothing brakes it), Space pushes off a wall.
                if (desired.sqrMagnitude > 0.01f && Vector3.Dot(horizontal, desired.normalized) < hookSwingSpeed)
                {
                    velocity += desired * (hookSwingForce * dt / Body.mass);
                }
                if (jumpPressed && Time.time >= nextJumpTime && TryFindPushWall(rig, out Vector3 away))
                {
                    velocity += away * hookPushOffSpeed + Vector3.up * 0.8f;
                    nextJumpTime = Time.time + 0.5f;
                }
            }
            else
            {
                float maxForce = grounded ? (bracing || operating ? braceForce : moveForce) : airForce;
                float speed = input.Run ? runSpeed : walkSpeed;
                if (!bracing && !operating && IsHaulingAway(desired, grounded, out float tension))
                {
                    // Human winch: leaning into the rope pulls harder than walking, but a heavy rope slows you down.
                    maxForce = haulForce;
                    if (tension > 1f) speed = Mathf.Min(speed, haulPower / tension);
                }
                Vector3 desiredVelocity = desired * speed;

                // Force-limited velocity controller: the player can only push/pull with a finite force,
                // so heavy loads need teammates and a strong rope pull can drag a player.
                Vector3 force = Vector3.ClampMagnitude((desiredVelocity - horizontal) * (Body.mass / dt), maxForce);
                velocity += force * (dt / Body.mass);

                if (jumpPressed && grounded && !bracing && Time.time >= nextJumpTime)
                {
                    velocity.y = jumpSpeed;
                    nextJumpTime = Time.time + 0.35f;
                }
            }

            Body.linearVelocity = velocity;
            if (bracing) ServerHandWind(input.Winch, dt);
            UpdateFacing(desired, bracing, winch, dt);
        }

        /// <summary>
        /// Walking (<paramref name="moveDirection"/>, world space) away from the rope in hand while it is taut.
        /// <paramref name="tension"/> is that rope's tension (N).
        /// </summary>
        bool IsHaulingAway(Vector3 moveDirection, bool grounded, out float tension)
        {
            tension = 0f;
            if (!grounded || moveDirection.sqrMagnitude < 0.01f) return false;

            Rope rope = HeldRope;
            if (rope == null || rope.State.Value == RopeState.Slack) return false;
            if (!rope.TryGetNeighborPoint(harness, true, out Vector3 next)) return false;

            Vector3 away = Body.position - next;
            away.y = 0f;
            if (away.sqrMagnitude < 0.0001f) return false;
            if (Vector3.Dot(moveDirection.normalized, away.normalized) < 0.3f) return false;

            tension = rope.Tension.Value;
            return true;
        }

        /// <summary>
        /// Hand winding (host). Bracing gives the worker footing; W takes rope in, S pays it out.
        /// Slack comes in quickly. Once the rope is taut the worker hauls slowly, and only while the rope pulls
        /// less than <see cref="handHaulForce"/>: above that the haul stalls but the braced worker keeps holding.
        /// Runs before RopeSystem (execution order), so the solver sees the new length this step.
        /// </summary>
        void ServerHandWind(float amount, float dt)
        {
            if (Mathf.Abs(amount) < 0.1f) return;
            Rope rope = HeldRope;
            if (rope == null) return;

            float length = rope.MaxLength.Value;
            if (amount < 0f)
            {
                rope.ServerSetMaxLength(length + payOutSpeed * -amount * dt);
                return;
            }

            if (rope.Tension.Value >= handHaulForce) return; // too heavy to haul alone: hold, don't gain rope

            // Fast while there is slack, but never more than one haul step past the current rope path,
            // so the moment the rope goes tight the load is not yanked.
            float pathLength = rope.CurrentPathLength;
            float fast = length - slackWindSpeed * amount * dt;
            float slow = Mathf.Min(length, pathLength) - haulSpeed * amount * dt;
            rope.ServerSetMaxLength(Mathf.Max(fast, slow));
        }

        void UpdateFacing(Vector3 moveDirection, bool bracing, RopeWinch winch, float dt)
        {
            // Pulling a rope: keep facing it (hands on the rope in front, walking backward to haul). Released only after
            // the rope has been slack for a moment, so a rope hovering at the taut threshold doesn't spin the worker.
            Rope rope = HeldRope;
            if (rope == null)
            {
                facingRope = false;
            }
            else if (rope.State.Value != RopeState.Slack)
            {
                facingRope = true;
                ropeSlackTime = 0f;
            }
            else if ((ropeSlackTime += dt) > 0.5f)
            {
                facingRope = false;
            }

            Vector3 face = Vector3.zero;
            CraneRig rig = CraneRig.Instance;
            if (rig != null && rig.TryGetHookFacing(this, out Vector3 load))
            {
                // The crane's Hook holds the load in front of them: keep facing it while swinging.
                face = load;
            }
            else if (winch != null)
            {
                face = winch.transform.position - Body.position;
            }
            else if ((facingRope || bracing) && rope != null && rope.TryGetNeighborPoint(harness, true, out Vector3 next))
            {
                // Face the load (also while bracing: reads as "digging in" against the rope).
                face = next - Body.position;
            }
            else if (moveDirection.sqrMagnitude > 0.01f)
            {
                face = moveDirection;
            }

            face.y = 0f;
            if (face.sqrMagnitude < 0.0001f) return;

            Quaternion target = Quaternion.LookRotation(face.normalized, Vector3.up);
            Body.MoveRotation(Quaternion.RotateTowards(Body.rotation, target, turnSpeed * dt));
        }

        /// <summary>Host: the nearest wall (static or kinematic) within reach, and the way out from it (horizontal).</summary>
        bool TryFindPushWall(CraneRig rig, out Vector3 away)
        {
            away = Vector3.zero;
            Vector3 center = Body.position + Vector3.up * 0.9f;
            int count = Physics.OverlapSphereNonAlloc(center, hookWallReach, wallHits, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                Collider c = wallHits[i];
                if (IsOwnCollider(c) || (rig != null && rig.IgnoreAsGround(c))) continue;
                if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic) continue; // not players or loads
                Vector3 offset = center - c.ClosestPoint(center);
                offset.y = 0f;
                float distance = offset.magnitude;
                if (distance < 1e-3f || distance >= best) continue; // inside, or a concave mesh
                best = distance;
                away = offset / distance;
            }
            return best < float.MaxValue;
        }

        bool ProbeGround()
        {
            Vector3 origin = Body.position + Vector3.up * (groundProbeRadius + 0.05f);
            // Default raycast layers: broken pieces of a load (Ignore Raycast layer) are never ground.
            int count = Physics.SphereCastNonAlloc(origin, groundProbeRadius, Vector3.down, probeHits,
                groundProbeDistance + 0.05f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float minUp = Mathf.Cos(maxGroundAngle * Mathf.Deg2Rad);
            CraneRig rig = CraneRig.Instance;

            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = probeHits[i];
                if (IsOwnCollider(hit.collider)) continue;
                // The load hanging under the crane hook (and the hook block) is never ground for the Hook player.
                if (rig != null && rig.IgnoreAsGround(hit.collider)) continue;
                Vector3 normal = hit.distance <= 0f ? Vector3.up : hit.normal; // initial overlap reports no normal
                if (normal.y >= minUp) return true;
            }
            return false;
        }

        bool IsOwnCollider(Collider c)
        {
            for (int i = 0; i < ownColliders.Length; i++)
            {
                if (ownColliders[i] == c) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ host: falling off the map

        static float RespawnHeight
        {
            get
            {
                ChallengeManager manager = ChallengeManager.Instance;
                Challenge challenge = manager != null ? manager.Current : null;
                return challenge != null ? challenge.KillHeight : DefaultRespawnHeight;
            }
        }

        /// <summary>
        /// Host: puts a player who fell off the map back on solid ground: where they stood about a second before
        /// falling, or their spawn point if that spot is gone or blocked. Any rope in their hands is dropped first,
        /// because the teleport would otherwise stretch it across the map (snapping it or yanking the load).
        /// </summary>
        public void ServerRespawn()
        {
            if (!IsServer) return;

            CraneRig rig = CraneRig.Instance;
            if (rig != null && rig.IsSpawned) rig.ServerRemoveFromRig(OwnerClientId, false, false);
            RopeWinch winch = RopeWinch.FindOperatedBy(OwnerClientId);
            if (winch != null) winch.ServerClearOperator();
            if (RopeSystem.Instance != null && harness != null) RopeSystem.Instance.ServerRemoveRopesAttachedTo(harness);

            GetRespawnPose(out Vector3 position, out Quaternion rotation);
            ServerTeleport(position, rotation);

            ChallengeManager manager = ChallengeManager.Instance;
            if (manager != null) manager.ServerFeedback(FeedbackType.PlayerRespawn, position, PlayerIndex.Value);
        }

        /// <summary>Remembers where this player stands on solid, static ground (a few samples, oldest dropped).</summary>
        void TrackSafeSpot()
        {
            if (Time.time < nextSafeSpotTime) return;
            nextSafeSpotTime = Time.time + SafeSpotInterval;

            Vector3 feet = Body.position;
            float minUp = Mathf.Cos(maxGroundAngle * Mathf.Deg2Rad);
            // Centre and four points around it must all stand on static ground: never right at an edge,
            // never on the crate or another player.
            foreach (Vector3 offset in SupportOffsets)
            {
                if (!HasStaticGroundBelow(feet + offset, minUp)) return;
            }

            safeSpots[safeSpotNext] = feet;
            safeSpotYaws[safeSpotNext] = Body.rotation.eulerAngles.y;
            safeSpotNext = (safeSpotNext + 1) % SafeSpotCapacity;
            if (safeSpotCount < SafeSpotCapacity) safeSpotCount++;
        }

        bool HasStaticGroundBelow(Vector3 point, float minUp)
        {
            int count = Physics.RaycastNonAlloc(point + Vector3.up * 0.5f, Vector3.down, probeHits, 0.9f,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            int nearest = -1;
            for (int i = 0; i < count; i++)
            {
                if (IsOwnCollider(probeHits[i].collider)) continue;
                if (nearest < 0 || probeHits[i].distance < probeHits[nearest].distance) nearest = i;
            }
            if (nearest < 0) return false;

            RaycastHit hit = probeHits[nearest];
            Rigidbody body = hit.rigidbody;
            return (body == null || body.isKinematic) && hit.normal.y >= minUp;
        }

        void GetRespawnPose(out Vector3 position, out Quaternion rotation)
        {
            // 1) The oldest remembered safe spot (about a second before the fall), if nothing stands there now.
            for (int i = 0; i < safeSpotCount; i++)
            {
                int index = (safeSpotNext - safeSpotCount + i + SafeSpotCapacity) % SafeSpotCapacity;
                if (!IsSpotFree(safeSpots[index])) continue;
                position = safeSpots[index];
                rotation = Quaternion.Euler(0f, safeSpotYaws[index], 0f);
                return;
            }

            // 2) This player's spawn point in the current challenge (else where they first appeared),
            //    moved sideways if a teammate or the load is standing on it.
            ChallengeManager manager = ChallengeManager.Instance;
            if (manager == null || !manager.TryGetSpawnPose(PlayerIndex.Value, out position, out rotation))
            {
                position = firstSpawnPosition;
                rotation = firstSpawnRotation;
            }

            Vector3 side = rotation * Vector3.right;
            if (IsSpotFree(position)) return;
            foreach (float step in SpawnSideSteps)
            {
                Vector3 candidate = position + side * step;
                if (!IsSpotFree(candidate)) continue;
                position = candidate;
                return;
            }
            // Everything is crowded: use the spawn point anyway (physics pushes the bodies apart).
        }

        static bool IsSpotFree(Vector3 feet)
        {
            return !Physics.CheckCapsule(feet + SpotCheckBottom, feet + SpotCheckTop, SpotCheckRadius, ~0, QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// Host: throws the player (a crane tip-over). They fly without air control for up to
        /// <paramref name="seconds"/>, or until they land.
        /// </summary>
        public void ServerLaunch(Vector3 velocity, float seconds)
        {
            if (!IsServer) return;
            if (!Body.useGravity) Body.useGravity = true;
            Body.linearVelocity = velocity;
            launchedUntil = Time.time + seconds;
            if (Grounded.Value) Grounded.Value = false;
        }

        /// <summary>Host only: move the player instantly (challenge start / restart / respawn).</summary>
        public void ServerTeleport(Vector3 position, Quaternion rotation)
        {
            if (!IsServer) return;
            launchedUntil = 0f;
            safeSpotCount = 0; // spots from before the teleport no longer apply
            Body.position = position;
            Body.rotation = rotation;
            Body.linearVelocity = Vector3.zero;
            Body.angularVelocity = Vector3.zero;
            transform.SetPositionAndRotation(position, rotation);
            if (networkTransform != null && networkTransform.CanCommitToTransform)
            {
                networkTransform.Teleport(position, rotation, transform.localScale);
            }
        }

        // ------------------------------------------------------------------ lookups

        public static int LowestFreePlayerIndex(PlayerController exclude)
        {
            for (int i = 0; i < 16; i++)
            {
                bool used = false;
                foreach (PlayerController p in All)
                {
                    if (p != exclude && p.PlayerIndex.Value == i)
                    {
                        used = true;
                        break;
                    }
                }
                if (!used) return i;
            }
            return 0;
        }

        public static PlayerController FindByClientId(ulong clientId)
        {
            foreach (PlayerController p in All)
            {
                if (p.OwnerClientId == clientId) return p;
            }
            return null;
        }

        /// <summary>The player with this index (color / rope color), or null if nobody has it.</summary>
        public static PlayerController FindByIndex(int playerIndex)
        {
            foreach (PlayerController p in All)
            {
                if (p.PlayerIndex.Value == playerIndex) return p;
            }
            return null;
        }

        /// <summary>Name of the player with this index, or null if nobody has it (e.g. they left).</summary>
        public static string NameForIndex(int playerIndex)
        {
            PlayerController player = FindByIndex(playerIndex);
            return player != null ? player.DisplayName : null;
        }

        /// <summary>Host: "Sam" becomes "Sam 2" if another player is already called Sam (ignoring case).</summary>
        string MakeUniqueName(string name)
        {
            string candidate = name;
            for (int n = 2; IsNameTaken(candidate) && n < 100; n++)
            {
                string suffix = " " + n;
                string stem = name.Length + suffix.Length > PlayerProfile.MaxNameLength
                    ? name.Substring(0, PlayerProfile.MaxNameLength - suffix.Length).TrimEnd()
                    : name;
                candidate = stem + suffix;
            }
            return candidate;
        }

        bool IsNameTaken(string name)
        {
            foreach (PlayerController p in All)
            {
                if (p != this && string.Equals(p.DisplayName, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
