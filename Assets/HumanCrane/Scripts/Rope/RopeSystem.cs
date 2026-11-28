using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Host-only rope simulation + rope lifecycle API.
    ///
    /// Rope model (GDD 5.1 / 10, "visual spline plus distance constraints"):
    /// every rope is a one-sided distance constraint "path length &lt;= MaxLength" between its two ends, optionally
    /// routed over a pulley and bent around walls and edges (<see cref="RopeWrapper"/>; each end is pulled toward
    /// its first bend). Each FixedUpdate the host solves all ropes together with sequential impulses
    /// (so several ropes on one load or one player cooperate correctly). The accumulated impulse gives the
    /// rope tension in Newtons, which drives the slack / taut / overloaded / snap states.
    ///
    /// Clients never run this; they only see the replicated endpoints, length and tension.
    /// </summary>
    [DefaultExecutionOrder(100)] // after players have applied their movement for this step
    public class RopeSystem : MonoBehaviour
    {
        public static RopeSystem Instance { get; private set; }

        [Header("Prefab (NetworkObject + Rope + LineRenderer, registered in the Network Prefabs list)")]
        [SerializeField] NetworkObject ropePrefab;

        [Header("Rope")]
        [Tooltip("Used when the current challenge does not override it.")]
        [SerializeField] float defaultRopeLength = 10f;
        [Tooltip("A rope can never be reeled/tied shorter than this much free rope.")]
        [SerializeField] float minFreeLength = 0.6f;
        [Tooltip("Tension (N) above which the rope starts its break countdown.")]
        [SerializeField] float breakForce = 2400f;
        [Tooltip("Tension above this fraction of breakForce shows the overload warning.")]
        [SerializeField, Range(0.3f, 1f)] float overloadWarningFraction = 0.8f;
        [Tooltip("Seconds a rope may stay above breakForce before it snaps (warning window).")]
        [SerializeField] float breakWarningTime = 1.5f;
        [Tooltip("A rope within this distance (m) of its max length counts as taut.")]
        [SerializeField] float tautTolerance = 0.05f;
        [Tooltip("How much farther (m) than the current rope length you may tie off / route (the rope pays out).")]
        [SerializeField] float rigTolerance = 0.3f;
        [Tooltip("Ropes bend over walls, edges and posts instead of passing through them. Only static colliders count " +
                 "(loads and players don't). Off = straight ropes that pass through everything.")]
        [SerializeField] bool bendAroundWalls = true;

        [Header("Look")]
        [Tooltip("Optional: the hook on both ends of every rope (SM_Hook from the low-poly rigging pack, set by Human Crane → " +
                 "Art → Use Low Poly Rigging Props). On a load it goes through the eye of a hook-shaped socket (or over a plain " +
                 "one), on an anchor round the post, and in a worker's hands it dangles from the loose end. Empty = no hooks.")]
        [SerializeField] GameObject socketHookModel;

        [Header("Solver")]
        [SerializeField, Range(1, 30)] int iterations = 10;
        [Tooltip("Fraction of rope stretch corrected per physics step.")]
        [SerializeField, Range(0.05f, 1f)] float stiffness = 0.25f;
        [SerializeField] float slop = 0.01f;
        [SerializeField] float maxCorrectionSpeed = 3f;

        public float MinFreeLength => minFreeLength;
        public float BreakForce => breakForce;
        public float OverloadWarningFraction => overloadWarningFraction;
        public float BreakWarningTime => breakWarningTime;
        public float TautTolerance => tautTolerance;
        public GameObject SocketHookModel => socketHookModel;

        /// <summary>Full length of a fresh rope in the current challenge.</summary>
        public float RopeLength
        {
            get
            {
                ChallengeManager manager = ChallengeManager.Instance;
                Challenge challenge = manager != null ? manager.Current : null;
                return challenge != null && challenge.RopeLength > 0f ? challenge.RopeLength : defaultRopeLength;
            }
        }

        /// <summary>Maximum simultaneous ropes for the current challenge (GDD: 2–4 active ropes).</summary>
        public int RopeBudget
        {
            get
            {
                ChallengeManager manager = ChallengeManager.Instance;
                return manager != null ? manager.CurrentRopeBudget : 4;
            }
        }

        public int ActiveRopeCount => Rope.All.Count;

        static bool IsServerRunning
        {
            get
            {
                NetworkManager nm = NetworkManager.Singleton;
                return nm != null && nm.IsServer && nm.IsListening && !nm.ShutdownInProgress;
            }
        }

        void Awake()
        {
            Instance = this;
            if (ropePrefab == null) Debug.LogError("[RopeSystem] Assign the Rope prefab.", this);
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // ================================================================== host API

        public bool ServerCanCreateRope() => Rope.All.Count < RopeBudget;

        public Rope ServerCreateRope(RopeAttachPoint a, RopeAttachPoint b, int colorIndex)
        {
            if (!IsServerRunning || ropePrefab == null || a == null || b == null) return null;
            NetworkObject instance = Instantiate(ropePrefab);
            Rope rope = instance.GetComponent<Rope>();
            rope.ServerPrepare(a, b, RopeLength, colorIndex);
            instance.Spawn(true);
            return rope;
        }

        public void ServerRemoveRope(Rope rope)
        {
            if (rope == null || !rope.IsSpawned) return;

            // Anyone operating a winch this rope was tied to stops operating.
            foreach (RopeWinch winch in RopeWinch.All)
            {
                if (winch.IsSpawned && winch.HasOperator && (rope.A == winch.Point || rope.B == winch.Point))
                {
                    winch.ServerClearOperator();
                }
            }
            rope.NetworkObject.Despawn(true);
        }

        public void ServerRemoveRopesAttachedTo(RopeAttachPoint point)
        {
            var doomed = new List<Rope>();
            foreach (Rope rope in Rope.All)
            {
                if (rope.A == point || rope.B == point) doomed.Add(rope);
            }
            foreach (Rope rope in doomed) ServerRemoveRope(rope);
        }

        public void ServerRemoveRopesOnLoad(Load load)
        {
            var doomed = new List<Rope>();
            foreach (Rope rope in Rope.All)
            {
                RopeAttachPoint a = rope.A, b = rope.B;
                if ((a != null && a.Load == load) || (b != null && b.Load == load)) doomed.Add(rope);
            }
            foreach (Rope rope in doomed) ServerRemoveRope(rope);
        }

        public void ServerRemoveAllRopes()
        {
            var doomed = new List<Rope>(Rope.All);
            foreach (Rope rope in doomed) ServerRemoveRope(rope);
        }

        /// <summary>
        /// Moves one rope end from <paramref name="from"/> to <paramref name="to"/>.
        /// tighten = true (tie-off): the slack is taken in so the load stays where it is.
        /// tighten = false (pick-up): the rope never gets shorter, so nothing is yanked.
        /// Returns false when the rope is too short to reach.
        /// </summary>
        public bool ServerMoveEndpoint(Rope rope, RopeAttachPoint from, RopeAttachPoint to, bool tighten)
        {
            RopeAttachPoint a = rope.A, b = rope.B;
            bool isA = a == from;
            if (!isA && b != from) return false;

            float newLength = rope.PathLengthWithEnd(isA, to.PhysicsPosition);
            float current = rope.MaxLength.Value;

            if (tighten)
            {
                if (newLength > current + rigTolerance) return false;
                rope.ServerSetEndpoint(isA, to);
                rope.ServerSetMaxLength(Mathf.Min(current, newLength + 0.02f));
            }
            else
            {
                if (newLength > RopeLength + rigTolerance) return false;
                rope.ServerSetEndpoint(isA, to);
                rope.ServerSetMaxLength(Mathf.Max(current, newLength));
            }
            return true;
        }

        /// <summary>
        /// Routes the rope over a pulley next to <paramref name="holder"/>'s end (or takes it off with null).
        /// Returns false if the rope is too short.
        /// </summary>
        public bool ServerSetPulley(Rope rope, RopePulley pulley, RopeAttachPoint holder)
        {
            bool besideA = holder != null && rope.A == holder;
            if (pulley == null)
            {
                rope.ServerSetPulley(null, besideA); // a path without the pulley is never longer, so nothing is yanked
                return true;
            }

            float newLength = rope.PathLengthWithPulley(pulley, besideA);
            if (newLength > RopeLength + rigTolerance) return false;
            rope.ServerSetPulley(pulley, besideA);
            rope.ServerSetMaxLength(Mathf.Max(rope.MaxLength.Value, newLength));
            return true;
        }

        // ================================================================== solver (host only)

        struct BodyState
        {
            public Rigidbody Body;
            public Vector3 LinearVelocity;
            public Vector3 AngularVelocity;
            public Vector3 CenterOfMass;
            public float InverseMass;
            public Matrix4x4 InverseInertia; // world space
            public bool CanRotate;
            public bool Touched;
        }

        struct Constraint
        {
            public Rope Rope;
            public int BodyA, BodyB;   // index into bodies, -1 = static / kinematic
            public Vector3 ArmA, ArmB; // center of mass -> attach point
            public Vector3 DirA, DirB; // d(path length)/d(end position)
            public float EffectiveMass;
            public float Bias;
            public float Impulse;      // accumulated this step (N*s), >= 0
            public float Stretch;      // path length - max length
        }

        readonly List<BodyState> bodies = new List<BodyState>();
        readonly Dictionary<Rigidbody, int> bodyIndex = new Dictionary<Rigidbody, int>();
        readonly List<Constraint> constraints = new List<Constraint>();
        readonly List<Vector3> path = new List<Vector3>(4);
        readonly List<Rope> unresolved = new List<Rope>();
        readonly List<Rope> snapped = new List<Rope>();

        void FixedUpdate()
        {
            if (!IsServerRunning) return;
            float dt = Time.fixedDeltaTime;

            BuildConstraints(dt);
            SolveConstraints();
            WriteBackVelocities();
            ReportTensionAndBreaks(dt);
        }

        void BuildConstraints(float dt)
        {
            bodies.Clear();
            bodyIndex.Clear();
            constraints.Clear();
            unresolved.Clear();
            snapped.Clear();

            foreach (Rope rope in Rope.All)
            {
                if (!rope.IsSpawned) continue;

                RopeAttachPoint a = rope.A, b = rope.B;
                if (a != null && b != null) rope.ServerUpdateWraps(bendAroundWalls);
                if (a == null || b == null || !rope.TryGetPath(path, true))
                {
                    if (rope.ServerTickUnresolved(dt)) unresolved.Add(rope);
                    continue;
                }

                float length = Rope.PathLength(path);
                var c = new Constraint
                {
                    Rope = rope,
                    Stretch = length - rope.MaxLength.Value,
                    BodyA = GetBody(a.Body),
                    BodyB = GetBody(b.Body),
                };

                Vector3 pA = path[0];
                Vector3 pB = path[path.Count - 1];
                c.DirA = SafeDirection(pA - path[1]);
                c.DirB = SafeDirection(pB - path[path.Count - 2]);

                float k = 0f;
                if (c.BodyA >= 0)
                {
                    c.ArmA = pA - bodies[c.BodyA].CenterOfMass;
                    k += InverseMassAlong(bodies[c.BodyA], c.ArmA, c.DirA);
                }
                if (c.BodyB >= 0)
                {
                    c.ArmB = pB - bodies[c.BodyB].CenterOfMass;
                    k += InverseMassAlong(bodies[c.BodyB], c.ArmB, c.DirB);
                }
                c.EffectiveMass = k > 1e-8f ? 1f / k : 0f;

                // Slack rope: speculative bias only stops the ends from overshooting the full length this step.
                // Stretched rope: Baumgarte bias pulls it back, capped so it can never explode.
                c.Bias = c.Stretch < 0f
                    ? c.Stretch / dt
                    : Mathf.Min(stiffness * Mathf.Max(0f, c.Stretch - slop) / dt, maxCorrectionSpeed);

                constraints.Add(c);
            }
        }

        int GetBody(Rigidbody rb)
        {
            if (rb == null || rb.isKinematic) return -1;
            if (bodyIndex.TryGetValue(rb, out int index)) return index;

            var state = new BodyState
            {
                Body = rb,
                LinearVelocity = rb.linearVelocity,
                AngularVelocity = rb.angularVelocity,
                CenterOfMass = rb.worldCenterOfMass,
                InverseMass = rb.mass > 0f ? 1f / rb.mass : 0f,
                CanRotate = (rb.constraints & RigidbodyConstraints.FreezeRotation) == 0,
            };

            if (state.CanRotate)
            {
                Vector3 inertia = rb.inertiaTensor;
                Matrix4x4 rotation = Matrix4x4.Rotate(rb.rotation * rb.inertiaTensorRotation);
                Matrix4x4 inverseDiagonal = Matrix4x4.Scale(new Vector3(Inverse(inertia.x), Inverse(inertia.y), Inverse(inertia.z)));
                state.InverseInertia = rotation * inverseDiagonal * rotation.transpose;
            }

            index = bodies.Count;
            bodies.Add(state);
            bodyIndex.Add(rb, index);
            return index;
        }

        static float Inverse(float value) => value > 1e-6f ? 1f / value : 0f;

        static Vector3 SafeDirection(Vector3 v)
        {
            float magnitude = v.magnitude;
            return magnitude > 1e-4f ? v / magnitude : Vector3.down;
        }

        static float InverseMassAlong(in BodyState body, Vector3 arm, Vector3 direction)
        {
            float k = body.InverseMass;
            if (body.CanRotate)
            {
                Vector3 rn = Vector3.Cross(arm, direction);
                k += Vector3.Dot(rn, body.InverseInertia.MultiplyVector(rn));
            }
            return k;
        }

        void SolveConstraints()
        {
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                for (int i = 0; i < constraints.Count; i++)
                {
                    Constraint c = constraints[i];
                    if (c.EffectiveMass <= 0f) continue;

                    // Rate at which the rope path is getting longer.
                    float lengthRate = 0f;
                    if (c.BodyA >= 0) lengthRate += Vector3.Dot(c.DirA, PointVelocity(c.BodyA, c.ArmA));
                    if (c.BodyB >= 0) lengthRate += Vector3.Dot(c.DirB, PointVelocity(c.BodyB, c.ArmB));

                    float lambda = (lengthRate + c.Bias) * c.EffectiveMass;
                    float previous = c.Impulse;
                    c.Impulse = Mathf.Max(0f, previous + lambda); // a rope can only pull, never push
                    lambda = c.Impulse - previous;

                    if (Mathf.Abs(lambda) > 1e-7f)
                    {
                        // Pull each end toward its neighbour point on the path.
                        if (c.BodyA >= 0) ApplyImpulse(c.BodyA, c.ArmA, -lambda * c.DirA);
                        if (c.BodyB >= 0) ApplyImpulse(c.BodyB, c.ArmB, -lambda * c.DirB);
                    }
                    constraints[i] = c;
                }
            }
        }

        Vector3 PointVelocity(int index, Vector3 arm)
        {
            BodyState body = bodies[index];
            return body.CanRotate ? body.LinearVelocity + Vector3.Cross(body.AngularVelocity, arm) : body.LinearVelocity;
        }

        void ApplyImpulse(int index, Vector3 arm, Vector3 impulse)
        {
            BodyState body = bodies[index];
            body.LinearVelocity += impulse * body.InverseMass;
            if (body.CanRotate) body.AngularVelocity += body.InverseInertia.MultiplyVector(Vector3.Cross(arm, impulse));
            body.Touched = true;
            bodies[index] = body;
        }

        void WriteBackVelocities()
        {
            for (int i = 0; i < bodies.Count; i++)
            {
                BodyState body = bodies[i];
                if (!body.Touched) continue;
                body.Body.linearVelocity = body.LinearVelocity;
                if (body.CanRotate) body.Body.angularVelocity = body.AngularVelocity;
            }
        }

        void ReportTensionAndBreaks(float dt)
        {
            for (int i = 0; i < constraints.Count; i++)
            {
                Constraint c = constraints[i];
                if (c.Rope.ServerUpdateTension(c.Impulse / dt, c.Stretch, dt, this)) snapped.Add(c.Rope);
            }

            ChallengeManager manager = ChallengeManager.Instance;
            foreach (Rope rope in snapped)
            {
                if (manager != null) manager.ServerOnRopeSnapped(rope);
                ServerRemoveRope(rope);
            }
            foreach (Rope rope in unresolved) ServerRemoveRope(rope);
        }
    }
}
