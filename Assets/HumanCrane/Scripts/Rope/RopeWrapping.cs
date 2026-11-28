using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// The points where a rope bends around walls, edges and posts, in path order from end A to end B.
    /// Replicated, so every peer draws the rope around the same corners. If the rope runs over a pulley,
    /// the pulley comes after the first <see cref="PulleySlot"/> points.
    /// </summary>
    public struct RopeWraps : INetworkSerializable, IEquatable<RopeWraps>
    {
        public const int Capacity = 8;

        public byte Count;
        public byte PulleySlot;
        Vector3 p0, p1, p2, p3, p4, p5, p6, p7;

        public Vector3 this[int index]
        {
            get
            {
                switch (index)
                {
                    case 0: return p0;
                    case 1: return p1;
                    case 2: return p2;
                    case 3: return p3;
                    case 4: return p4;
                    case 5: return p5;
                    case 6: return p6;
                    default: return p7;
                }
            }
            set
            {
                switch (index)
                {
                    case 0: p0 = value; break;
                    case 1: p1 = value; break;
                    case 2: p2 = value; break;
                    case 3: p3 = value; break;
                    case 4: p4 = value; break;
                    case 5: p5 = value; break;
                    case 6: p6 = value; break;
                    default: p7 = value; break;
                }
            }
        }

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Count);
            serializer.SerializeValue(ref PulleySlot);
            if (Count > Capacity) Count = Capacity;
            for (int i = 0; i < Count; i++)
            {
                Vector3 point = this[i];
                serializer.SerializeValue(ref point);
                this[i] = point;
            }
        }

        public bool ApproximatelyEquals(RopeWraps other, float tolerance)
        {
            if (Count != other.Count || PulleySlot != other.PulleySlot) return false;
            float sqrTolerance = tolerance * tolerance;
            for (int i = 0; i < Count; i++)
            {
                if ((this[i] - other[i]).sqrMagnitude > sqrTolerance) return false;
            }
            return true;
        }

        public bool Equals(RopeWraps other)
        {
            if (Count != other.Count || PulleySlot != other.PulleySlot) return false;
            for (int i = 0; i < Count; i++)
            {
                Vector3 a = this[i], b = other[i];
                if (a.x != b.x || a.y != b.y || a.z != b.z) return false;
            }
            return true;
        }

        public override bool Equals(object obj) => obj is RopeWraps other && Equals(other);
        public override int GetHashCode() => Count * 31 + PulleySlot;
    }

    /// <summary>
    /// Host only. Makes one rope bend around the level (walls, edges, posts, the lip of a trench) instead of passing
    /// through it:
    /// - Every physics step each straight piece of the rope is checked against the level. If a piece that was clear
    ///   last step is blocked now, the step is replayed in small fractions to find the moment it first touched, and a
    ///   bend point is placed on that edge (just outside it).
    /// - A bend point lets go when the rope straightens away from its edge and the shortcut is clear.
    /// - Bend points slide along straight edges, so a rope over a wall follows a player walking along the wall.
    /// Only static colliders count (no Rigidbody, or a kinematic one): loads, players and debris never bend a rope.
    /// The rope stays frictionless at a bend, like a pulley.
    /// </summary>
    public class RopeWrapper
    {
        /// <summary>Bend points sit this far (m) out from the edge (about the rope's thickness).</summary>
        public const float Margin = 0.06f;
        const float MovingEndClearance = 0.12f;  // hits this close to a player / load end or a bend point don't count
        const float FixedEndClearance = 0.35f;   // anchors, winches and pulley wheels sit on or inside their own posts
        const int SearchSteps = 10;
        const float MaxSlidePerStep = 0.3f;
        const float ReleaseBend = 0.02f;
        const float MinSpacing = 0.05f;
        const float PublishTolerance = 0.01f;

        enum NodeKind : byte { End, Wrap, Pulley, Temporary }

        struct Node
        {
            public NodeKind Kind;
            public Vector3 Prev, Cur;  // position at the start / end of this step
            public float Clearance;
            public Transform Owner;    // anchor / winch / pulley the rope is fixed to: its own colliders never bend the rope
            public Vector3 Normal;     // bend points: outward direction at the edge
            public Vector3 Edge;       // bend points: direction of a straight edge (zero = can't slide)
        }

        readonly List<Node> wraps = new List<Node>();
        readonly List<Node> nodes = new List<Node>();
        int pulleySlot;
        bool initialized;
        RopePulley lastPulley;
        Vector3 lastPulleyPoint, prevA, prevB;

        static readonly RaycastHit[] Hits = new RaycastHit[32];
        static readonly Collider[] Overlaps = new Collider[16];

        /// <summary>Drops every bend point (rope bending switched off).</summary>
        public void Clear(Rope rope)
        {
            wraps.Clear();
            pulleySlot = 0;
            initialized = false;
            Publish(rope);
        }

        public void Step(Rope rope)
        {
            RopeAttachPoint a = rope.A, b = rope.B;
            if (a == null || b == null) return;

            RopePulley pulley = rope.Pulley;
            Vector3 curA = a.PhysicsPosition, curB = b.PhysicsPosition;
            if (!initialized)
            {
                initialized = true;
                prevA = curA;
                prevB = curB;
                lastPulley = pulley;
                lastPulleyPoint = pulley != null ? pulley.PathPoint : Vector3.zero;
                pulleySlot = 0;
            }

            float clearanceA = a.Body == null ? FixedEndClearance : MovingEndClearance;
            float clearanceB = b.Body == null ? FixedEndClearance : MovingEndClearance;
            Transform ownerA = a.Body == null ? a.transform : null;
            Transform ownerB = b.Body == null ? b.transform : null;
            bool besideA = rope.ServerPulleyBesideA;

            // ---- this step's path: A, bends, [pulley], bends, B
            bool hasPulleyNode = false;
            Node pulleyNode = default;
            if (pulley != lastPulley)
            {
                if (lastPulley != null)
                {
                    // Off the old wheel: the rope between it and the hands is gone.
                    if (besideA) wraps.RemoveRange(0, Mathf.Clamp(pulleySlot, 0, wraps.Count));
                    else if (pulleySlot < wraps.Count) wraps.RemoveRange(pulleySlot, wraps.Count - pulleySlot);
                }
                pulleySlot = besideA ? 0 : wraps.Count;

                Vector3 holderPrev = besideA ? prevA : prevB;
                Vector3 holderCur = besideA ? curA : curB;
                pulleyNode = pulley != null
                    // Lifted onto the wheel: the rope moves there from the hands (or from the old wheel).
                    ? new Node
                    {
                        Kind = NodeKind.Pulley, Prev = lastPulley != null ? lastPulleyPoint : holderPrev, Cur = pulley.PathPoint,
                        Clearance = FixedEndClearance, Owner = pulley.transform,
                    }
                    // Taken off the wheel: the rope drops from the wheel into the hands.
                    : new Node
                    {
                        Kind = NodeKind.Temporary, Prev = lastPulleyPoint, Cur = holderCur,
                        Clearance = FixedEndClearance, Owner = lastPulley != null ? lastPulley.transform : null,
                    };
                hasPulleyNode = true;
            }
            else if (pulley != null)
            {
                Vector3 wheel = pulley.PathPoint;
                pulleyNode = new Node { Kind = NodeKind.Pulley, Prev = wheel, Cur = wheel, Clearance = FixedEndClearance, Owner = pulley.transform };
                hasPulleyNode = true;
            }

            nodes.Clear();
            nodes.Add(new Node { Kind = NodeKind.End, Prev = prevA, Cur = curA, Clearance = clearanceA, Owner = ownerA });
            int slot = Mathf.Clamp(pulleySlot, 0, wraps.Count);
            for (int i = 0; i < slot; i++) nodes.Add(wraps[i]);
            if (hasPulleyNode) nodes.Add(pulleyNode);
            for (int i = slot; i < wraps.Count; i++) nodes.Add(wraps[i]);
            nodes.Add(new Node { Kind = NodeKind.End, Prev = prevB, Cur = curB, Clearance = clearanceB, Owner = ownerB });

            ReleaseStraightened();
            CatchNewEdges();
            for (int i = nodes.Count - 2; i > 0; i--)
            {
                if (nodes[i].Kind == NodeKind.Temporary) nodes.RemoveAt(i);
            }
            SlideAlongEdges();

            // ---- back to the bend list
            wraps.Clear();
            pulleySlot = 0;
            bool pulleySeen = false;
            for (int i = 1; i < nodes.Count - 1; i++)
            {
                Node node = nodes[i];
                if (node.Kind == NodeKind.Pulley)
                {
                    pulleySeen = true;
                    continue;
                }
                wraps.Add(node);
                if (!pulleySeen) pulleySlot++;
            }
            Publish(rope);

            prevA = curA;
            prevB = curB;
            lastPulley = pulley;
            if (pulley != null) lastPulleyPoint = pulley.PathPoint;
        }

        void Publish(Rope rope)
        {
            var data = new RopeWraps
            {
                Count = (byte)Mathf.Min(wraps.Count, RopeWraps.Capacity),
            };
            data.PulleySlot = (byte)Mathf.Clamp(pulleySlot, 0, data.Count);
            for (int i = 0; i < data.Count; i++) data[i] = wraps[i].Cur;
            if (!data.ApproximatelyEquals(rope.Wraps.Value, PublishTolerance)) rope.Wraps.Value = data;
        }

        // ------------------------------------------------------------------ release

        /// <summary>Lets go of bend points whose rope now straightens away from the edge (with a clear shortcut).</summary>
        void ReleaseStraightened()
        {
            for (int i = 1; i < nodes.Count - 1; i++)
            {
                Node wrap = nodes[i];
                if (wrap.Kind != NodeKind.Wrap) continue;

                Node before = nodes[i - 1], after = nodes[i + 1];
                Vector3 toBefore = before.Cur - wrap.Cur, toAfter = after.Cur - wrap.Cur;
                bool degenerate = toBefore.sqrMagnitude < 1e-6f || toAfter.sqrMagnitude < 1e-6f;
                // While the rope presses on the edge, it pulls the bend point into the obstacle.
                if (!degenerate && Vector3.Dot(toBefore.normalized + toAfter.normalized, wrap.Normal) <= ReleaseBend) continue;
                if (!IsClear(before, before.Cur, after, after.Cur)) continue;

                nodes.RemoveAt(i);
                i = Mathf.Max(0, i - 2); // the bend point before this one has a new neighbour: check it again
            }
        }

        // ------------------------------------------------------------------ catch

        void CatchNewEdges()
        {
            int wrapCount = 0;
            foreach (Node node in nodes)
            {
                if (node.Kind == NodeKind.Wrap) wrapCount++;
            }
            for (int i = 0; i < nodes.Count - 1; i++)
            {
                i += Sweep(i, 0f, ref wrapCount);
            }
        }

        static Vector3 At(in Node node, float t) => Vector3.LerpUnclamped(node.Prev, node.Cur, t);

        /// <summary>
        /// Checks the piece between nodes[i] and nodes[i+1] from time <paramref name="start"/> (clear) to the end of the step.
        /// Returns how many bend points were inserted after index i.
        /// </summary>
        int Sweep(int i, float start, ref int wrapCount)
        {
            Node from = nodes[i], to = nodes[i + 1];
            if (IsClear(from, from.Cur, to, to.Cur)) return 0;
            if (wrapCount >= RopeWraps.Capacity) return 0;
            // Already blocked at the start (e.g. a rope that was just rerouted): nothing to replay from.
            // It passes through until it is clear again.
            if (!IsClear(from, At(from, start), to, At(to, start))) return 0;

            float clear = start, blocked = 1f;
            for (int s = 0; s < SearchSteps; s++)
            {
                float mid = (clear + blocked) * 0.5f;
                if (IsClear(from, At(from, mid), to, At(to, mid))) clear = mid;
                else blocked = mid;
            }

            Vector3 p = At(from, blocked), q = At(to, blocked);
            if (!TryMakeWrap(from, p, to, q, out Node wrap)) return 0;
            float minSqr = MinSpacing * MinSpacing;
            if ((wrap.Cur - p).sqrMagnitude < minSqr || (wrap.Cur - q).sqrMagnitude < minSqr) return 0;

            nodes.Insert(i + 1, wrap);
            wrapCount++;
            int left = Sweep(i, clear, ref wrapCount);
            int right = Sweep(i + 1 + left, clear, ref wrapCount);
            return 1 + left + right;
        }

        /// <summary>The rope p→q just touched something: put a bend point on that edge.</summary>
        static bool TryMakeWrap(in Node from, Vector3 p, in Node to, Vector3 q, out Node wrap)
        {
            wrap = default;
            if (!FirstHit(from, p, to, q, out RaycastHit enter)) return false;
            if (!FirstHit(to, q, from, p, out RaycastHit exit)) return false;
            // At the first touch the rope only grazes the edge, so it enters and leaves within millimetres.
            if ((enter.point - exit.point).sqrMagnitude > 0.25f * 0.25f) return false;

            Vector3 sum = enter.normal + exit.normal;
            if (sum.sqrMagnitude < 0.04f) return false; // went straight through a thin slab: no edge to bend around
            Vector3 normal = sum.normalized;
            Vector3 edge = Vector3.Cross(enter.normal, exit.normal);
            Vector3 position = (enter.point + exit.point) * 0.5f + normal * Margin;

            wrap = new Node
            {
                Kind = NodeKind.Wrap,
                Prev = position,
                Cur = position,
                Clearance = MovingEndClearance,
                Normal = normal,
                Edge = edge.sqrMagnitude > 0.02f ? edge.normalized : Vector3.zero,
            };
            return true;
        }

        // ------------------------------------------------------------------ slide

        /// <summary>Moves bend points along their straight edge to where the rope is shortest (as a real rope slides).</summary>
        void SlideAlongEdges()
        {
            for (int i = 1; i < nodes.Count - 1; i++)
            {
                Node wrap = nodes[i];
                if (wrap.Kind != NodeKind.Wrap || wrap.Edge == Vector3.zero) continue;

                Node before = nodes[i - 1], after = nodes[i + 1];
                Vector3 edgePoint = wrap.Cur - wrap.Normal * Margin;
                Vector3 e = wrap.Edge;
                float sp = Vector3.Dot(before.Cur - edgePoint, e);
                float sn = Vector3.Dot(after.Cur - edgePoint, e);
                float dp = (before.Cur - edgePoint - e * sp).magnitude;
                float dn = (after.Cur - edgePoint - e * sn).magnitude;
                if (dp + dn < 1e-4f) continue;

                // Shortest path over a straight edge: unfold both sides into one plane.
                float s = Mathf.Clamp((sp * dn + sn * dp) / (dp + dn), -MaxSlidePerStep, MaxSlidePerStep);
                for (int attempt = 0; attempt < 4 && Mathf.Abs(s) > 0.005f; attempt++, s *= 0.5f)
                {
                    Vector3 candidateEdge = edgePoint + e * s;
                    if (!TouchesLevel(candidateEdge)) continue; // the edge ends before that
                    Vector3 candidate = candidateEdge + wrap.Normal * Margin;
                    if (!IsClear(before, before.Cur, wrap, candidate)) continue;
                    if (!IsClear(wrap, candidate, after, after.Cur)) continue;

                    wrap.Prev = candidate;
                    wrap.Cur = candidate;
                    nodes[i] = wrap;
                    break;
                }
            }
        }

        // ------------------------------------------------------------------ queries

        static bool Blocks(Collider collider)
        {
            if (collider == null) return false;
            Rigidbody body = collider.attachedRigidbody;
            return body == null || body.isKinematic;
        }

        static bool IsOwnedBy(Collider collider, Transform owner) => owner != null && collider.transform.IsChildOf(owner);

        /// <summary>Is the rope piece from <paramref name="p"/> (node <paramref name="from"/>) to <paramref name="q"/> (node <paramref name="to"/>) free?</summary>
        static bool IsClear(in Node from, Vector3 p, in Node to, Vector3 q) => !FirstHit(from, p, to, q, out _);

        /// <summary>
        /// First static collider between the two points, ignoring hits right at either end and the colliders of the
        /// anchor / winch / pulley the rope is fixed to.
        /// </summary>
        static bool FirstHit(in Node from, Vector3 p, in Node to, Vector3 q, out RaycastHit hit)
        {
            hit = default;
            Vector3 delta = q - p;
            float distance = delta.magnitude;
            if (distance <= from.Clearance + to.Clearance) return false;

            int count = Physics.RaycastNonAlloc(p, delta / distance, Hits, distance, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            int best = -1;
            for (int i = 0; i < count; i++)
            {
                RaycastHit candidate = Hits[i];
                if (candidate.distance < from.Clearance || candidate.distance > distance - to.Clearance) continue;
                if (!Blocks(candidate.collider)) continue;
                if (IsOwnedBy(candidate.collider, from.Owner) || IsOwnedBy(candidate.collider, to.Owner)) continue;
                if (best < 0 || candidate.distance < Hits[best].distance) best = i;
            }
            if (best < 0) return false;
            hit = Hits[best];
            return true;
        }

        static bool TouchesLevel(Vector3 point)
        {
            int count = Physics.OverlapSphereNonAlloc(point, 0.03f, Overlaps, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (Blocks(Overlaps[i])) return true;
            }
            return false;
        }
    }
}
