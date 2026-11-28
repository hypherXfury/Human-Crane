using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// One rope between two attach points, optionally routed over a pulley.
    ///
    /// Networking (GDD 10): only the endpoints, pulley, length and tension state are replicated.
    /// No rope segments are sent; every peer draws the sagging line locally from the endpoint transforms.
    /// The host's <see cref="RopeSystem"/> runs the actual constraint and feeds tension back into this object.
    ///
    /// Spawned by the host from the Rope prefab (NetworkObject + Rope + LineRenderer).
    /// </summary>
    [RequireComponent(typeof(LineRenderer))]
    public class Rope : NetworkBehaviour
    {
        public static readonly List<Rope> All = new List<Rope>();
        static readonly NetworkBehaviourReference NullReference = new NetworkBehaviourReference(null);

        public NetworkVariable<NetworkBehaviourReference> EndA = new NetworkVariable<NetworkBehaviourReference>(NullReference);
        public NetworkVariable<NetworkBehaviourReference> EndB = new NetworkVariable<NetworkBehaviourReference>(NullReference);
        public NetworkVariable<NetworkBehaviourReference> PulleyRef = new NetworkVariable<NetworkBehaviourReference>(NullReference);
        /// <summary>Current usable rope length (m). Shortened by tie-offs and winches.</summary>
        public NetworkVariable<float> MaxLength = new NetworkVariable<float>(10f);
        /// <summary>Rope tension in Newtons (smoothed, 10 N steps).</summary>
        public NetworkVariable<float> Tension = new NetworkVariable<float>(0f);
        public NetworkVariable<RopeState> State = new NetworkVariable<RopeState>(RopeState.Slack);
        /// <summary>0..1 — how close an overloaded rope is to snapping.</summary>
        public NetworkVariable<float> OverloadProgress = new NetworkVariable<float>(0f);
        /// <summary>Index of the player who created the rope (decides its color).</summary>
        public NetworkVariable<int> ColorIndex = new NetworkVariable<int>(-1);
        /// <summary>Where the rope bends around walls and edges (written by the host's <see cref="RopeWrapper"/>).</summary>
        public NetworkVariable<RopeWraps> Wraps = new NetworkVariable<RopeWraps>();

        [Header("Visuals")]
        [SerializeField] float width = 0.07f;
        [SerializeField, Range(4, 32)] int pointsPerSegment = 14;
        [SerializeField] float maxSag = 2.5f;
        [Tooltip("Optional. If empty the LineRenderer's material is used; if that is empty too, an unlit material is created.")]
        [SerializeField] Material ropeMaterial;

        [Header("Audio")]
        [SerializeField] bool tensionCreak = true;

        public RopeAttachPoint A => Resolve<RopeAttachPoint>(EndA.Value);
        public RopeAttachPoint B => Resolve<RopeAttachPoint>(EndB.Value);
        public RopePulley Pulley => Resolve<RopePulley>(PulleyRef.Value);
        public Color BaseColor => PlayerColors.Get(ColorIndex.Value);

        LineRenderer line;
        Material lineMaterial;
        Vector3[] linePoints = new Vector3[0];
        readonly List<Vector3> pathBuffer = new List<Vector3>(4);
        Color lastColor = new Color(-1f, -1f, -1f, -1f);
        AudioSource creakSource;

        // ---- host-only state
        bool hasPendingInit;
        RopeAttachPoint pendingA, pendingB;
        float pendingLength;
        int pendingColor;
        float smoothedTension;
        float overloadTimer;
        float unresolvedTimer;
        RopeWrapper wrapper;

        // Hooks seated on load sockets at either end (visual only, every peer).
        Transform hookA, hookB;
        RopeAttachPoint hookedA, hookedB;
        Vector3 hookSeat;

        /// <summary>Host: true when the pulley sits next to end A (the rope was routed by the player holding end A).</summary>
        public bool ServerPulleyBesideA { get; private set; }

        T Resolve<T>(NetworkBehaviourReference reference) where T : NetworkBehaviour
        {
            if (!IsSpawned || NetworkManager == null || NetworkManager.SpawnManager == null) return null;
            return reference.TryGet(out T value, NetworkManager) ? value : null;
        }

        void Awake()
        {
            line = GetComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = 0;
            line.numCapVertices = 4;
            line.numCornerVertices = 2;
            line.enabled = false;

            Material source = ropeMaterial != null ? ropeMaterial : line.sharedMaterial;
            lineMaterial = source != null ? new Material(source) : VisualUtil.CreateUnlitMaterial(Color.white);
            line.material = lineMaterial;

            if (tensionCreak)
            {
                creakSource = gameObject.AddComponent<AudioSource>();
                creakSource.clip = FeedbackFX.CreakLoopClip;
                creakSource.loop = true;
                creakSource.playOnAwake = false;
                creakSource.spatialBlend = 1f;
                creakSource.minDistance = 3f;
                creakSource.maxDistance = 40f;
                creakSource.volume = 0f;
            }
        }

        public override void OnNetworkSpawn()
        {
            All.Add(this);

            if (IsServer && hasPendingInit)
            {
                // Written inside OnNetworkSpawn so the values ship with the spawn message.
                hasPendingInit = false;
                EndA.Value = new NetworkBehaviourReference(pendingA);
                EndB.Value = new NetworkBehaviourReference(pendingB);
                MaxLength.Value = pendingLength;
                ColorIndex.Value = pendingColor;
            }

            if (creakSource != null) creakSource.Play();
        }

        public override void OnNetworkDespawn()
        {
            All.Remove(this);
            if (line != null) line.enabled = false;
            if (creakSource != null) creakSource.Stop();
            ReleaseHooks();
        }

        public override void OnDestroy()
        {
            if (lineMaterial != null) Destroy(lineMaterial);
            ReleaseHooks();
            base.OnDestroy();
        }

        void ReleaseHooks()
        {
            ReleaseHook(ref hookA, ref hookedA);
            ReleaseHook(ref hookB, ref hookedB);
        }

        static void ReleaseHook(ref Transform hook, ref RopeAttachPoint hooked)
        {
            if (hooked != null && hooked.VisualAnchor == hook) hooked.VisualAnchor = null;
            hooked = null;
            if (hook != null) Destroy(hook.gameObject);
            hook = null;
        }

        // ------------------------------------------------------------------ hooks on the rope's ends

        /// <summary>The rope's end hooks are a little smaller than the lifting hooks on a load, so they fit through their eyes.</summary>
        const float EndHookScale = 0.8f;
        /// <summary>The SM_Hook eye: ring radius 4 cm, wire 1.1 cm. A hook through it rests on the ring's inner edge.</summary>
        const float HookEyeSeat = 0.03f;

        void UpdateHooks()
        {
            GameObject model = RopeSystem.Instance != null ? RopeSystem.Instance.SocketHookModel : null;
            UpdateHook(ref hookA, ref hookedA, A, model);
            UpdateHook(ref hookB, ref hookedB, B, model);
        }

        /// <summary>
        /// The hook on one end of the rope (visual only, every peer). Both ends get one:
        /// - on a load: through the eye of a hook-shaped socket, crossed like two chain links (or over a plain socket);
        /// - on an anchor: hooked round the post on the side the rope pulls from;
        /// - in a worker's hands: dangling from the loose end of the rope behind the hands;
        /// - none at a winch (the cable winds onto the drum).
        /// On loads and anchors the rope is drawn into the hook's eye.
        /// </summary>
        void UpdateHook(ref Transform hook, ref RopeAttachPoint hooked, RopeAttachPoint end, GameObject model)
        {
            if (hooked != null && hooked != end)
            {
                if (hooked.VisualAnchor == hook) hooked.VisualAnchor = null;
                hooked = null;
            }
            bool wanted = model != null && end != null && end.Kind != AttachPointKind.Winch &&
                          !(end.Kind == AttachPointKind.LoadSocket && end.Load.IsBroken);
            if (!wanted)
            {
                if (hook != null && hook.gameObject.activeSelf) hook.gameObject.SetActive(false);
                return;
            }

            if (hook == null) hook = CreateHook(model);
            if (!hook.gameObject.activeSelf) hook.gameObject.SetActive(true);
            hooked = end;

            if (end.Kind == AttachPointKind.PlayerHarness)
            {
                HangFromHands(hook, end); // the worker's hands own where the rope is drawn to
                return;
            }

            // Pull direction: from the attach point toward the next point along the rope.
            Vector3 point = end.transform.position;
            Vector3 up = Vector3.up;
            if (TryGetNeighborPoint(end, false, out Vector3 next) && (next - point).sqrMagnitude > 1e-4f) up = (next - point).normalized;

            Vector3 seat;
            Vector3 normal; // the rope hook's flat side
            if (end.Kind == AttachPointKind.Anchor)
            {
                seat = AnchorSeat(end, point, up);
                normal = Vector3.Cross(up, Vector3.up);
            }
            else if (IsHookShaped(end))
            {
                // Through the socket hook's eye (its origin), at right angles to it like two chain links,
                // resting on the side of the eye the rope pulls toward.
                Transform eye = end.transform;
                normal = Vector3.Cross(up, eye.forward);
                seat = point + up * (HookEyeSeat * eye.lossyScale.x);
            }
            else
            {
                normal = Vector3.Cross(up, Vector3.right);
                seat = point + up * SocketRadius(end); // over the top of a plain socket
            }
            if (normal.sqrMagnitude < 1e-4f) normal = Vector3.Cross(up, Vector3.forward);
            if (normal.sqrMagnitude < 1e-4f) normal = Vector3.Cross(up, Vector3.right);

            Quaternion rotation = Quaternion.LookRotation(normal.normalized, up); // hook plane = its local XY
            hook.SetPositionAndRotation(seat - rotation * (hookSeat * EndHookScale), rotation);
            end.VisualAnchor = hook; // the hook model's origin is its eye: the rope runs into it
        }

        /// <summary>Hangs straight down from the end of the loose rope behind the worker's hands.</summary>
        static void HangFromHands(Transform hook, RopeAttachPoint harness)
        {
            PlayerController player = harness.Player;
            WorkerAnimator worker = player != null ? player.Worker : null;
            if (worker == null || !worker.TryGetRopeTailEnd(out Vector3 eye)) eye = harness.transform.position - Vector3.up * 0.15f;

            Vector3 facing = player != null ? player.transform.right : Vector3.right;
            facing.y = 0f;
            if (facing.sqrMagnitude < 1e-4f) facing = Vector3.right;
            hook.SetPositionAndRotation(eye, Quaternion.LookRotation(facing.normalized, Vector3.up));
        }

        /// <summary>A socket whose mesh is a hook (e.g. SM_Hook): its origin is the hook's eye.</summary>
        static bool IsHookShaped(RopeAttachPoint point)
        {
            MeshFilter filter = point.GetComponent<MeshFilter>();
            return filter != null && filter.sharedMesh != null &&
                   filter.sharedMesh.name.IndexOf("Hook", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static float SocketRadius(RopeAttachPoint point)
        {
            Renderer r = point.GetComponent<Renderer>();
            if (r == null) return 0f;
            Vector3 e = r.bounds.extents;
            return Mathf.Min(e.x, Mathf.Min(e.y, e.z)) * 0.8f;
        }

        /// <summary>On the anchor post's surface facing the rope, so the hook catches round the post.</summary>
        static Vector3 AnchorSeat(RopeAttachPoint anchor, Vector3 point, Vector3 pull)
        {
            Collider post = anchor.GetComponent<Collider>();
            if (post == null || !post.enabled) return point;
            Vector3 toward = new Vector3(pull.x, 0f, pull.z);
            toward = toward.sqrMagnitude > 1e-4f ? toward.normalized : pull;
            Vector3 surface = post.ClosestPoint(point + toward * 3f);
            Vector3 inward = point - surface;
            return inward.sqrMagnitude > 1e-6f ? surface + inward.normalized * 0.015f : surface;
        }

        Transform CreateHook(GameObject model)
        {
            GameObject instance = Instantiate(model);
            instance.name = "Rope Hook";
            instance.transform.localScale = Vector3.one * EndHookScale;
            foreach (Collider c in instance.GetComponentsInChildren<Collider>()) Destroy(c);

            // Where a socket ring sits in the hook's bowl, from the mesh (origin = eye, bowl below it).
            MeshFilter filter = instance.GetComponentInChildren<MeshFilter>();
            if (filter != null && filter.sharedMesh != null)
            {
                Bounds b = filter.sharedMesh.bounds;
                hookSeat = new Vector3(b.center.x * 1.12f, b.min.y + 0.078f, b.center.z);
            }
            else
            {
                hookSeat = new Vector3(0f, -0.29f, 0f);
            }
            return instance.transform;
        }

        // ------------------------------------------------------------------ queries

        /// <summary>Fills <paramref name="points"/> with the rope path: A, [bends], [pulley], [bends], B.</summary>
        public bool TryGetPath(List<Vector3> points, bool usePhysicsPose)
        {
            points.Clear();
            RopeAttachPoint a = A, b = B;
            if (a == null || b == null) return false;

            RopeWraps wraps = Wraps.Value;
            RopePulley pulley = Pulley;
            int slot = pulley != null ? Mathf.Min(wraps.PulleySlot, wraps.Count) : wraps.Count;

            points.Add(usePhysicsPose ? a.PhysicsPosition : a.WorldPosition);
            for (int i = 0; i < slot; i++) points.Add(wraps[i]);
            if (pulley != null) points.Add(pulley.PathPoint);
            for (int i = slot; i < wraps.Count; i++) points.Add(wraps[i]);
            points.Add(usePhysicsPose ? b.PhysicsPosition : b.WorldPosition);
            return true;
        }

        public static float PathLength(List<Vector3> points)
        {
            float length = 0f;
            for (int i = 1; i < points.Count; i++) length += Vector3.Distance(points[i - 1], points[i]);
            return length;
        }

        /// <summary>Path length if end A (or B) were at <paramref name="position"/> instead (tie-offs, taking a rope end).</summary>
        public float PathLengthWithEnd(bool endA, Vector3 position)
        {
            if (!TryGetPath(pathBuffer, true)) return 0f;
            pathBuffer[endA ? 0 : pathBuffer.Count - 1] = position;
            return PathLength(pathBuffer);
        }

        /// <summary>Path length if the rope ran over <paramref name="pulley"/>, next to end A or end B (the holder's end).</summary>
        public float PathLengthWithPulley(RopePulley pulley, bool besideA)
        {
            RopeAttachPoint a = A, b = B;
            if (a == null || b == null) return 0f;

            RopeWraps wraps = Wraps.Value;
            pathBuffer.Clear();
            pathBuffer.Add(a.PhysicsPosition);
            if (pulley != null && besideA) pathBuffer.Add(pulley.PathPoint);
            for (int i = 0; i < wraps.Count; i++) pathBuffer.Add(wraps[i]);
            if (pulley != null && !besideA) pathBuffer.Add(pulley.PathPoint);
            pathBuffer.Add(b.PhysicsPosition);
            return PathLength(pathBuffer);
        }

        public float CurrentPathLength => TryGetPath(pathBuffer, true) ? PathLength(pathBuffer) : 0f;

        public RopeAttachPoint OtherEnd(RopeAttachPoint end)
        {
            RopeAttachPoint a = A, b = B;
            if (end == null) return null;
            if (a == end) return b;
            if (b == end) return a;
            return null;
        }

        /// <summary>The next point along the rope from <paramref name="end"/>: a bend, the pulley, or the other end.</summary>
        public bool TryGetNeighborPoint(RopeAttachPoint end, bool usePhysicsPose, out Vector3 point)
        {
            point = default;
            RopeAttachPoint a = A, b = B;
            if (end == null || a == null || b == null || (end != a && end != b)) return false;
            if (!TryGetPath(pathBuffer, usePhysicsPose)) return false;

            point = end == a ? pathBuffer[1] : pathBuffer[pathBuffer.Count - 2];
            return true;
        }

        /// <summary>Shortest allowed length: rope between two fixed points (anchors, bends, pulley) cannot shrink, plus some free rope.</summary>
        public float MinimumLength(float minFreeLength)
        {
            if (!TryGetPath(pathBuffer, true)) return minFreeLength;
            bool aFixed = A.Body == null;
            bool bFixed = B.Body == null;
            int last = pathBuffer.Count - 1;

            float fixedLength = 0f;
            for (int i = 0; i < last; i++)
            {
                bool startFixed = i > 0 || aFixed;
                bool endFixed = i + 1 < last || bFixed;
                if (startFixed && endFixed) fixedLength += Vector3.Distance(pathBuffer[i], pathBuffer[i + 1]);
            }
            return fixedLength + minFreeLength;
        }

        public static Rope FindAttachedTo(RopeAttachPoint point)
        {
            if (point == null) return null;
            for (int i = 0; i < All.Count; i++)
            {
                Rope rope = All[i];
                if (rope.A == point || rope.B == point) return rope;
            }
            return null;
        }

        // ------------------------------------------------------------------ host API

        /// <summary>Call before Spawn(); the values are applied in OnNetworkSpawn.</summary>
        public void ServerPrepare(RopeAttachPoint a, RopeAttachPoint b, float maxLength, int colorIndex)
        {
            pendingA = a;
            pendingB = b;
            pendingLength = maxLength;
            pendingColor = colorIndex;
            hasPendingInit = true;
        }

        public void ServerSetEndpoint(bool endA, RopeAttachPoint point)
        {
            var reference = new NetworkBehaviourReference(point);
            if (endA) EndA.Value = reference;
            else EndB.Value = reference;
        }

        /// <param name="besideA">The pulley sits next to end A (the end held by the player routing it).</param>
        public void ServerSetPulley(RopePulley pulley, bool besideA)
        {
            ServerPulleyBesideA = besideA;
            PulleyRef.Value = pulley != null ? new NetworkBehaviourReference(pulley) : NullReference;
        }

        /// <summary>Host, every physics step before solving: update where the rope bends around the level.</summary>
        public void ServerUpdateWraps(bool bendAroundWalls)
        {
            if (!IsServer) return;
            if (wrapper == null) wrapper = new RopeWrapper();
            if (bendAroundWalls) wrapper.Step(this);
            else if (Wraps.Value.Count > 0) wrapper.Clear(this);
        }

        public void ServerSetMaxLength(float length)
        {
            RopeSystem system = RopeSystem.Instance;
            float max = system != null ? system.RopeLength : 10f;
            float min = Mathf.Min(MinimumLength(system != null ? system.MinFreeLength : 0.5f), max);
            MaxLength.Value = Mathf.Clamp(length, min, max);
        }

        /// <summary>Called by RopeSystem after every solve. Returns true when the rope should snap.</summary>
        public bool ServerUpdateTension(float tension, float stretch, float dt, RopeSystem system)
        {
            unresolvedTimer = 0f;
            smoothedTension = Mathf.Lerp(smoothedTension, tension, 1f - Mathf.Exp(-dt * 12f));

            float breakForce = system.BreakForce;
            RopeState state;
            if (smoothedTension >= breakForce * system.OverloadWarningFraction) state = RopeState.Overloaded;
            else if (stretch > -system.TautTolerance || smoothedTension > 20f) state = RopeState.Taut;
            else state = RopeState.Slack;

            // Overload only breaks the rope after a warning window (GDD 5.1).
            if (smoothedTension >= breakForce) overloadTimer += dt;
            else overloadTimer = Mathf.Max(0f, overloadTimer - dt);
            float progress = system.BreakWarningTime > 0f ? overloadTimer / system.BreakWarningTime : (overloadTimer > 0f ? 1f : 0f);

            Tension.Value = Mathf.Round(smoothedTension / 10f) * 10f;
            State.Value = state;
            OverloadProgress.Value = Mathf.Round(Mathf.Clamp01(progress) * 20f) / 20f;
            return progress >= 1f;
        }

        /// <summary>True once an endpoint has been missing for a while (e.g. its player left).</summary>
        public bool ServerTickUnresolved(float dt)
        {
            unresolvedTimer += dt;
            return unresolvedTimer > 0.5f;
        }

        // ------------------------------------------------------------------ visuals (every peer)

        void LateUpdate()
        {
            if (IsSpawned) UpdateHooks();
            if (!IsSpawned || !TryGetPath(pathBuffer, false))
            {
                if (line.enabled) line.enabled = false;
                UpdateCreak(transform.position, false);
                return;
            }

            float pathLength = PathLength(pathBuffer);
            float slack = Mathf.Max(0f, MaxLength.Value - pathLength);
            int segments = pathBuffer.Count - 1;
            int count = segments * pointsPerSegment + 1;
            if (linePoints.Length != count) linePoints = new Vector3[count];

            int index = 0;
            for (int s = 0; s < segments; s++)
            {
                Vector3 p0 = pathBuffer[s];
                Vector3 p1 = pathBuffer[s + 1];
                float segmentLength = Vector3.Distance(p0, p1);
                float segmentSlack = pathLength > 0.001f ? slack * (segmentLength / pathLength) : 0f;

                // Parabolic sag: extra arc length ~= 8h^2 / (3L)  =>  h = sqrt(3 L slack / 8)
                float sag = Mathf.Min(maxSag, Mathf.Sqrt(3f * segmentLength * segmentSlack / 8f));
                Vector3 direction = segmentLength > 0.0001f ? (p1 - p0) / segmentLength : Vector3.forward;
                Vector3 sagDirection = Vector3.down - Vector3.Dot(Vector3.down, direction) * direction;
                float perpendicular = sagDirection.magnitude;
                sagDirection = perpendicular > 0.0001f ? sagDirection / perpendicular : Vector3.zero;
                sag *= perpendicular;

                for (int i = s == 0 ? 0 : 1; i <= pointsPerSegment; i++)
                {
                    float t = i / (float)pointsPerSegment;
                    linePoints[index++] = Vector3.Lerp(p0, p1, t) + sagDirection * (sag * 4f * t * (1f - t));
                }
            }

            line.positionCount = count;
            line.SetPositions(linePoints);
            line.enabled = true;

            // Tension readability (GDD 8): slack = pale, taut = thicker, overloaded = flashing red.
            Color color = BaseColor;
            float lineWidth = width;
            switch (State.Value)
            {
                case RopeState.Slack:
                    color = Color.Lerp(color, Color.white, 0.2f);
                    break;
                case RopeState.Taut:
                    lineWidth *= 1.15f;
                    break;
                case RopeState.Overloaded:
                    float speed = 8f + 22f * OverloadProgress.Value;
                    float blink = 0.5f + 0.5f * Mathf.Sin(Time.time * speed);
                    color = Color.Lerp(new Color(1f, 0.1f, 0.05f), Color.white, blink * 0.7f);
                    lineWidth *= 1.3f + 0.25f * blink;
                    break;
            }

            line.widthMultiplier = lineWidth;
            line.startColor = color;
            line.endColor = color;
            if (color != lastColor)
            {
                lastColor = color;
                VisualUtil.SetColor(lineMaterial, color);
            }

            UpdateCreak(Vector3.Lerp(pathBuffer[0], pathBuffer[pathBuffer.Count - 1], 0.5f), true);
        }

        void UpdateCreak(Vector3 position, bool active)
        {
            if (creakSource == null) return;
            RopeSystem system = RopeSystem.Instance;
            float breakForce = system != null ? system.BreakForce : 2400f;
            float t = active ? Mathf.Clamp01(Tension.Value / breakForce) : 0f;
            // Kept well under voice chat (was 0.05..0.6): a quiet strain that grows with tension.
            float targetVolume = t > 0.15f ? Mathf.Lerp(0.02f, 0.3f, t) * GameAudio.Level : 0f;

            transform.position = position; // the rope GameObject itself is not network-synced
            creakSource.volume = Mathf.Lerp(creakSource.volume, targetVolume, 1f - Mathf.Exp(-Time.deltaTime * 6f));
            creakSource.pitch = Mathf.Lerp(0.7f, 1.5f, t);
        }
    }
}
