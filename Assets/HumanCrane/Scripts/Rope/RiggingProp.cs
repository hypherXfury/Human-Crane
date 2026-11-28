using System.Collections.Generic;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Brings a low-poly rigging model to life on a winch or pulley (every peer, visual only). Set up by
    /// Human Crane → Art → Use Low Poly Rigging Props, which places the model, hides the placeholder and fills in the
    /// fields below.
    /// - Winch: the drum turns as cable is reeled in or paid out, the motor pinion turns the other way, and ropes are
    ///   drawn out of the cable fairlead.
    /// - Pulley: each sheave turns as its rope runs over it, and the block turns to line up with the rope. The old
    ///   wheel marker only appears (pulsing) while you aim at the pulley.
    /// </summary>
    public class RiggingProp : MonoBehaviour
    {
        public enum PropKind { Winch, Pulley }

        [SerializeField] PropKind kind;
        [Tooltip("The model placed by the installer (child of this object).")]
        [SerializeField] Transform model;
        [Tooltip("Winch: drum, then pinion. Pulley: one sheave per rope.")]
        [SerializeField] Transform[] spinners;
        [Tooltip("Winch: where the cable leaves the winch. Ropes are drawn from here.")]
        [SerializeField] Transform cableExit;
        [Tooltip("Pulley: the old wheel sphere, shown only while a player aims at this pulley.")]
        [SerializeField] Renderer aimHighlight;
        [Tooltip("Radius (m) of the drum / sheave groove, for how fast it turns.")]
        [SerializeField] float ropeRadius = 0.15f;
        [Tooltip("How quickly a pulley block turns to line up with its rope.")]
        [SerializeField] float alignSharpness = 4f;

        [Header("Undo info (used by Remove Low Poly Rigging Props)")]
        [SerializeField] Renderer[] replacedRenderers;
        [SerializeField] GameObject[] createdObjects;
        [SerializeField] Renderer originalIndicator;

        public PropKind Kind => kind;
        public Transform Model => model;
        public IReadOnlyList<Renderer> ReplacedRenderers => replacedRenderers ?? System.Array.Empty<Renderer>();
        public IReadOnlyList<GameObject> CreatedObjects => createdObjects ?? System.Array.Empty<GameObject>();
        public Renderer OriginalIndicator => originalIndicator;

        RopeAttachPoint point;
        RopePulley pulley;
        Vector3[] spinAxes;
        Rope trackedWinchRope;
        float lastWinchLength;
        readonly Rope[] sheaveRopes = new Rope[4];
        readonly float[] sheaveLastSegment = new float[4];
        readonly List<Vector3> path = new List<Vector3>(8);
        Quaternion targetRotation;   // where the pulley block is turning to (local)
        Vector3 modelPlaneDirection; // horizontal direction (in the model's space) the sheaves roll along

        /// <summary>Installer: fills in the fields (editor only).</summary>
        public void Configure(PropKind propKind, Transform propModel, Transform[] propSpinners, Transform propCableExit,
            Renderer highlight, float radius, Renderer[] replaced, GameObject[] created, Renderer indicator)
        {
            kind = propKind;
            model = propModel;
            spinners = propSpinners;
            cableExit = propCableExit;
            aimHighlight = highlight;
            ropeRadius = radius;
            replacedRenderers = replaced;
            createdObjects = created;
            originalIndicator = indicator;
        }

        void Awake()
        {
            point = GetComponent<RopeAttachPoint>();
            pulley = GetComponent<RopePulley>();
            if (point != null && cableExit != null) point.VisualAnchor = cableExit;

            // Spin axes: the winch drum/pinion turn about their local X; a sheave about its thinnest side (its axle).
            spinAxes = new Vector3[spinners != null ? spinners.Length : 0];
            for (int i = 0; i < spinAxes.Length; i++)
            {
                spinAxes[i] = kind == PropKind.Winch ? Vector3.right : ThinnestAxis(spinners[i]);
            }

            if (model != null && kind == PropKind.Pulley)
            {
                targetRotation = model.localRotation;
                Vector3 axle = spinners != null && spinners.Length > 0 && spinners[0] != null
                    ? model.InverseTransformDirection(spinners[0].TransformDirection(spinAxes[0]))
                    : Vector3.forward;
                // Rolling direction of the sheaves in the model's own space, flattened to horizontal.
                Vector3 roll = Vector3.Cross(Vector3.up, axle);
                modelPlaneDirection = roll.sqrMagnitude > 1e-4f ? roll.normalized : Vector3.right;
            }
        }

        void OnDestroy()
        {
            if (point != null && point.VisualAnchor == cableExit) point.VisualAnchor = null;
        }

        static Vector3 ThinnestAxis(Transform t)
        {
            MeshFilter filter = t != null ? t.GetComponent<MeshFilter>() : null;
            if (filter == null || filter.sharedMesh == null) return Vector3.forward;
            Vector3 size = filter.sharedMesh.bounds.size;
            if (size.x <= size.y && size.x <= size.z) return Vector3.right;
            return size.y <= size.z ? Vector3.up : Vector3.forward;
        }

        void LateUpdate()
        {
            if (kind == PropKind.Winch) UpdateWinch();
            else UpdatePulley(Time.deltaTime);
        }

        // ------------------------------------------------------------------ winch

        void UpdateWinch()
        {
            if (point == null || spinners == null || spinners.Length == 0) return;
            Rope rope = point.Occupant;
            if (rope != trackedWinchRope)
            {
                trackedWinchRope = rope;
                lastWinchLength = rope != null ? rope.MaxLength.Value : 0f;
                return;
            }
            if (rope == null) return;

            float length = rope.MaxLength.Value;
            float wound = lastWinchLength - length; // + reeling in
            lastWinchLength = length;
            if (Mathf.Abs(wound) < 1e-5f || Mathf.Abs(wound) > 1f) return; // nothing, or a re-rig jump

            float degrees = wound / Mathf.Max(0.02f, ropeRadius) * Mathf.Rad2Deg;
            Spin(0, degrees);
            Spin(1, -degrees * 16f / 6f); // motor pinion: 6 teeth driving the 16-tooth drum gear
        }

        void Spin(int index, float degrees)
        {
            if (index >= spinners.Length || spinners[index] == null) return;
            spinners[index].Rotate(spinAxes[index], degrees, Space.Self);
        }

        // ------------------------------------------------------------------ pulley

        void UpdatePulley(float dt)
        {
            if (pulley == null) return;
            if (aimHighlight != null)
            {
                bool aimed = PlayerInteraction.LocalTarget == pulley;
                if (aimHighlight.enabled != aimed) aimHighlight.enabled = aimed;
            }

            // Ropes over this pulley, one per sheave (in spawn order, the same on every machine).
            int slot = 0;
            Vector3 rollDirection = Vector3.zero;
            foreach (Rope rope in Rope.All)
            {
                if (rope.Pulley != pulley || slot >= sheaveRopes.Length) continue;
                if (!TryGetSegmentToPulley(rope, out float segment, out Vector3 before, out Vector3 after)) continue;

                if (sheaveRopes[slot] != rope)
                {
                    sheaveRopes[slot] = rope;
                    sheaveLastSegment[slot] = segment;
                }
                else
                {
                    float moved = segment - sheaveLastSegment[slot];
                    sheaveLastSegment[slot] = segment;
                    int sheave = spinners != null && spinners.Length > 0 ? Mathf.Min(slot, spinners.Length - 1) : -1;
                    if (sheave >= 0 && Mathf.Abs(moved) < 1f) Spin(sheave, moved / Mathf.Max(0.02f, ropeRadius) * Mathf.Rad2Deg);
                }

                if (slot == 0)
                {
                    // The rope runs over the sheave in the plane of its two strands (a strand hanging straight down
                    // says nothing about the direction, so each counts by how sideways it runs).
                    Vector3 wheel = pulley.PathPoint;
                    rollDirection = Flat((after - wheel).normalized) - Flat((before - wheel).normalized);
                }
                slot++;
            }
            for (int i = slot; i < sheaveRopes.Length; i++) sheaveRopes[i] = null;

            AlignBlock(rollDirection, dt);
        }

        /// <summary>Length of the rope piece leading onto the pulley, and the points on both sides of it.</summary>
        bool TryGetSegmentToPulley(Rope rope, out float segment, out Vector3 before, out Vector3 after)
        {
            segment = 0f;
            before = after = default;
            if (!rope.TryGetPath(path, false)) return false;

            Vector3 wheel = pulley.PathPoint;
            for (int i = 1; i < path.Count - 1; i++)
            {
                if ((path[i] - wheel).sqrMagnitude > 1e-6f) continue;
                before = path[i - 1];
                after = path[i + 1];
                segment = Vector3.Distance(before, wheel);
                return true;
            }
            return false;
        }

        void AlignBlock(Vector3 rollDirection, float dt)
        {
            if (model == null) return;
            Vector3 wanted = Flat(rollDirection);
            if (wanted.sqrMagnitude > 0.01f)
            {
                // Turn the block about the vertical so its sheaves roll along the rope.
                Vector3 current = Flat(transform.TransformDirection(targetRotation * modelPlaneDirection));
                if (current.sqrMagnitude > 1e-4f)
                {
                    if (Vector3.Dot(current, wanted) < 0f) wanted = -wanted; // a sheave works either way round
                    float angle = Vector3.SignedAngle(current, wanted, Vector3.up);
                    targetRotation = Quaternion.AngleAxis(angle, transform.InverseTransformDirection(Vector3.up)) * targetRotation;
                }
            }

            if (Quaternion.Angle(model.localRotation, targetRotation) < 0.05f) return;
            // Turn about the sheave centre (the rope's path point), not the hanging eye, so the rope stays on the wheel.
            Vector3 wheel = pulley.PathPoint;
            Quaternion before = model.rotation;
            model.localRotation = Quaternion.Slerp(model.localRotation, targetRotation, 1f - Mathf.Exp(-alignSharpness * dt));
            Quaternion delta = model.rotation * Quaternion.Inverse(before);
            model.position = wheel + delta * (model.position - wheel);
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
    }
}
