using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Everything the crane rig draws (every peer, from replicated state only):
    /// - the rope from the beam tip to the Hook player's hands (or the hook block), sagging when slack;
    /// - the winch cable from the drum up the post and along the beam to the tip;
    /// - the sling from the hook down to the load's attachment point;
    /// - the balance gauge on a mast above the pivot (green / yellow / red, the needle moves toward the heavy end);
    /// - the robot arm (yellow block) sliding on the back of the beam when nobody is the Counterweight;
    /// - the winch drum turning as rope runs on and off it;
    /// - in the spotter view: a drop line from the load straight down to where it would land (green over the zone).
    /// Added automatically by <see cref="CraneRig"/>.
    /// </summary>
    [RequireComponent(typeof(CraneRig))]
    [DefaultExecutionOrder(50)] // after WorkerAnimator (-20) has posed the Hook's hands
    public class RigVisuals : MonoBehaviour
    {
        const int RopePoints = 16;
        const float GaugeLength = 1.8f;

        static readonly Color RopeColor = new Color(0.62f, 0.5f, 0.32f);
        static readonly Color CableColor = new Color(0.18f, 0.18f, 0.2f);
        static readonly Color SlingColor = new Color(0.9f, 0.45f, 0.1f);
        static readonly Color Red = new Color(0.9f, 0.15f, 0.1f);
        static readonly Color Yellow = new Color(1f, 0.8f, 0.1f);
        static readonly Color Green = new Color(0.2f, 0.8f, 0.25f);

        CraneRig rig;
        LineRenderer rope, cable, sling, drop;
        readonly Vector3[] ropePoints = new Vector3[RopePoints];
        readonly Vector3[] cablePoints = new Vector3[4];
        readonly RaycastHit[] dropHits = new RaycastHit[16];
        Transform gauge, needle, robotArm, dropRing;
        Material needleMaterial, dropMaterial, dropRingMaterial;
        float shownGauge;
        float lastRopeLength = -1f;
        bool built;

        /// <summary>Spotter view: a load hangs on the hook and its drop line is shown (this frame).</summary>
        public bool HasDropMarker { get; private set; }
        /// <summary>The bottom of the load (top of the drop line).</summary>
        public Vector3 DropTop { get; private set; }
        /// <summary>How far (m) the load's bottom is above what it would land on.</summary>
        public float DropHeight { get; private set; }
        /// <summary>Would it land inside the current delivery zone?</summary>
        public bool DropInZone { get; private set; }

        void Awake()
        {
            rig = GetComponent<CraneRig>();
        }

        void Build()
        {
            built = true;
            rope = Line("Crane Rope", 0.045f, RopeColor, RopePoints);
            cable = Line("Winch Cable", 0.03f, CableColor, cablePoints.Length);
            sling = Line("Load Sling", 0.035f, SlingColor, 2);
            sling.enabled = false;
            drop = Line("Spotter Drop Line", 0.03f, Green, 2);
            dropMaterial = drop.sharedMaterial;
            drop.enabled = false;
            dropRing = Block(transform, "Spotter Drop Mark", Vector3.zero, new Vector3(0.6f, 0.02f, 0.6f), Green, true);
            dropRing.SetParent(null, true); // world space, unscaled
            dropRing.localScale = new Vector3(0.6f, 0.02f, 0.6f);
            dropRingMaterial = dropRing.GetComponent<Renderer>().sharedMaterial;
            dropRing.gameObject.SetActive(false);

            if (rig.BeamPivot != null)
            {
                // Gauge on a short mast above the pivot, in the beam's plane (readable from either side).
                gauge = new GameObject("Balance Gauge").transform;
                gauge.SetParent(rig.BeamPivot, false);
                gauge.localPosition = new Vector3(0f, 0.95f, 0.5f);
                Block(gauge, "Mast", new Vector3(0f, -0.45f, 0f), new Vector3(0.06f, 0.6f, 0.06f), CableColor, false);
                Block(gauge, "Board", Vector3.zero, new Vector3(0.05f, 0.34f, GaugeLength + 0.1f), CableColor, true);
                // -1..1 along the beam (z): red | yellow | green | yellow | red. Front heavy = toward the tip.
                Segment(-1f, -0.8f, Red);
                Segment(-0.8f, -0.5f, Yellow);
                Segment(-0.5f, 0.5f, Green);
                Segment(0.5f, 0.8f, Yellow);
                Segment(0.8f, 1f, Red);
                needle = Block(gauge, "Needle", Vector3.zero, new Vector3(0.1f, 0.44f, 0.06f), Color.white, true);
                needleMaterial = needle.GetComponent<Renderer>().sharedMaterial;

                // Robot arm: stands in for a missing Counterweight.
                robotArm = Block(rig.BeamPivot, "Robot Arm (AUTO)", Vector3.zero, new Vector3(0.5f, 0.5f, 0.5f), Yellow, false);
                Block(robotArm, "Stripe", new Vector3(0f, 0f, 0f), new Vector3(1.02f, 0.25f, 1.02f), CableColor, false, true);
                robotArm.gameObject.SetActive(false);
            }
        }

        void Segment(float from, float to, Color color)
        {
            float center = (from + to) * 0.5f * GaugeLength * 0.5f;
            float length = (to - from) * GaugeLength * 0.5f;
            Block(gauge, "Zone", new Vector3(0f, 0f, center), new Vector3(0.07f, 0.22f, length), color, true);
        }

        LineRenderer Line(string lineName, float width, Color color, int count)
        {
            var go = new GameObject(lineName);
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.positionCount = count;
            line.widthMultiplier = width;
            line.numCapVertices = 2;
            line.numCornerVertices = 2;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.sharedMaterial = VisualUtil.CreateUnlitMaterial(color);
            line.startColor = color;
            line.endColor = color;
            return line;
        }

        /// <summary>A cube without a collider. Local scale is relative to the parent unless <paramref name="relative"/> is false.</summary>
        static Transform Block(Transform parent, string blockName, Vector3 localPosition, Vector3 size, Color color, bool unlit, bool relative = false)
        {
            var go = new GameObject(blockName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localScale = size;
            go.AddComponent<MeshFilter>().sharedMesh = VisualUtil.CubeMesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = unlit ? VisualUtil.CreateUnlitMaterial(color) : VisualUtil.CreateLitMaterial(color);
            renderer.shadowCastingMode = unlit ? UnityEngine.Rendering.ShadowCastingMode.Off : UnityEngine.Rendering.ShadowCastingMode.On;
            if (!relative && parent != null)
            {
                // Undo the parent's scale so sizes are in metres (the gauge board is unscaled anyway).
                Vector3 parentScale = parent.lossyScale;
                go.transform.localScale = new Vector3(size.x / parentScale.x, size.y / parentScale.y, size.z / parentScale.z);
            }
            return go.transform;
        }

        void LateUpdate()
        {
            if (rig == null || !rig.IsSpawned || rig.Tip == null) return;
            if (!built) Build();
            float dt = Time.deltaTime;

            DrawRope();
            DrawCable();
            DrawSling();
            DrawDropLine();
            UpdateGauge(dt);
            UpdateRobotArm();
            SpinDrum();
        }

        void OnDestroy()
        {
            if (dropRing != null) Destroy(dropRing.gameObject);
        }

        /// <summary>Spotter view: a line straight down from the load to what it would land on.</summary>
        void DrawDropLine()
        {
            ThirdPersonCamera view = ThirdPersonCamera.Instance;
            Load load = rig.VisibleHeldLoad;
            bool show = view != null && view.InSpotterView && load != null && !load.IsBroken;
            HasDropMarker = false;
            if (show)
            {
                Vector3 top = load.BottomCenter;
                int count = Physics.RaycastNonAlloc(top + Vector3.up * 0.05f, Vector3.down, dropHits, 30f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);
                float best = float.MaxValue;
                Vector3 ground = top + Vector3.down * 30f;
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = dropHits[i];
                    if (hit.collider.GetComponentInParent<Load>() == load) continue;               // itself
                    if (hit.collider.GetComponentInParent<PlayerController>() != null) continue;    // the Hook player
                    if (hit.distance < best)
                    {
                        best = hit.distance;
                        ground = hit.point;
                    }
                }
                show = best < float.MaxValue;
                if (show)
                {
                    ChallengeManager manager = ChallengeManager.Instance;
                    DeliveryZone zone = manager != null ? manager.CurrentZone : null;
                    bool inZone = zone != null && zone.IsPointInside(ground + Vector3.up * 0.2f);
                    Color color = inZone ? Green : Red;
                    drop.SetPosition(0, top);
                    drop.SetPosition(1, ground);
                    VisualUtil.SetColor(dropMaterial, color);
                    drop.startColor = drop.endColor = color;
                    dropRing.position = ground + Vector3.up * 0.02f;
                    VisualUtil.SetColor(dropRingMaterial, color);
                    HasDropMarker = true;
                    DropTop = top;
                    DropHeight = Mathf.Max(0f, top.y - ground.y);
                    DropInZone = inZone;
                }
            }
            if (drop.enabled != show) drop.enabled = show;
            if (dropRing.gameObject.activeSelf != show) dropRing.gameObject.SetActive(show);
        }

        void DrawRope()
        {
            Vector3 top = rig.Tip.position;
            Vector3 bottom = rig.VisualHookRopePoint();
            Vector3 span = bottom - top;
            float distance = span.magnitude;
            float slack = Mathf.Max(0f, rig.RopeLength.Value - distance);

            // Parabolic sag: extra arc length ≈ 8h² / (3L)  =>  h = sqrt(3 L slack / 8)
            float sag = distance > 0.05f ? Mathf.Min(2.5f, Mathf.Sqrt(3f * distance * slack / 8f)) : 0f;
            Vector3 direction = distance > 1e-4f ? span / distance : Vector3.down;
            Vector3 sagDirection = Vector3.down - Vector3.Dot(Vector3.down, direction) * direction;
            float perpendicular = sagDirection.magnitude;
            sagDirection = perpendicular > 1e-4f ? sagDirection / perpendicular : Vector3.zero;
            sag *= perpendicular;

            for (int i = 0; i < RopePoints; i++)
            {
                float t = i / (float)(RopePoints - 1);
                ropePoints[i] = Vector3.Lerp(top, bottom, t) + sagDirection * (sag * 4f * t * (1f - t));
            }
            rope.SetPositions(ropePoints);
        }

        void DrawCable()
        {
            if (rig.WinchDrum == null || rig.Turntable == null || rig.BeamPivot == null) return;
            cablePoints[0] = rig.WinchDrum.position + Vector3.up * 0.3f;
            cablePoints[1] = rig.BeamPivot.position + rig.Turntable.forward * 0.3f - Vector3.up * 0.2f;
            cablePoints[2] = rig.BeamPivot.TransformPoint(new Vector3(0f, -0.2f, 1f));
            cablePoints[3] = rig.Tip.position;
            cable.SetPositions(cablePoints);
        }

        void DrawSling()
        {
            Load load = rig.VisibleHeldLoad;
            bool show = load != null && !load.IsBroken;
            if (sling.enabled != show) sling.enabled = show;
            if (!show) return;
            sling.SetPosition(0, rig.VisualSlingPoint());
            sling.SetPosition(1, CraneRig.RingPoint(load));
        }

        void UpdateGauge(float dt)
        {
            if (needle == null) return;
            float value = rig.Gauge.Value;
            shownGauge = Mathf.Lerp(shownGauge, Mathf.Clamp(value, -1.05f, 1.05f), 1f - Mathf.Exp(-dt * 10f));
            needle.localPosition = new Vector3(0f, 0f, shownGauge * GaugeLength * 0.5f);
            bool red = Mathf.Abs(value) > 0.8f;
            bool blink = red && Mathf.Repeat(Time.time * 4f, 1f) > 0.5f;
            VisualUtil.SetColor(needleMaterial, blink ? Red : Color.white);
        }

        void UpdateRobotArm()
        {
            if (robotArm == null) return;
            float distance = rig.AutoArm.Value;
            bool show = distance >= 0f;
            if (robotArm.gameObject.activeSelf != show) robotArm.gameObject.SetActive(show);
            if (!show) return;
            robotArm.localPosition = new Vector3(0f, rig.WalkwayHeight + 0.25f, -Mathf.Max(0.35f, distance));
        }

        void SpinDrum()
        {
            if (rig.WinchDrum == null) return;
            float length = rig.RopeLength.Value;
            if (lastRopeLength >= 0f)
            {
                float delta = length - lastRopeLength; // paid out (+) / reeled in (-)
                rig.WinchDrum.Rotate(Vector3.up, delta / 0.3f * Mathf.Rad2Deg, Space.Self); // the drum's axis is its local Y
            }
            lastRopeLength = length;
        }
    }
}
