using System.Collections.Generic;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Shows a load's damage on the load itself and breaks it apart at max damage (every peer, visual only).
    ///
    /// Model style (a crate model such as the low-poly pack's SM_Crate, placed by Human Crane → Art → Use Low Poly
    /// Rigging Props): the model stays as it is and darkens with wear (see Load); boards hit hard show cracks, harder
    /// hits knock boards out (they fly off and leave a dark gap), and at 100% the crate bursts into boards, frame,
    /// braces and corner caps in the pack's colours.
    /// Otherwise crates (Balanced Crate loads) are rebuilt at runtime as a wooden crate the size of their mesh: a frame,
    /// boards on every side, diagonal braces and a dark hollow inside. Each hit (sent by the host with its point and
    /// strength) loosens and dents the boards around it, cracks them in two, and knocks them off on hard hits, with
    /// splinters flying. At 100% the whole crate bursts into its boards.
    /// Other loads keep their own mesh: it darkens as it is damaged (see Load) and shatters into chunks at 100%.
    /// Assembled style (e.g. the glass cabinet built by Human Crane → Balcony Job → Build Graybox Scene): the load is
    /// made of several child meshes. Meshes with "Glass" in their name crack where the load is hit, and at 100% every
    /// part flies off on its own while the glass shatters into shards.
    ///
    /// Pieces are local physics objects: they tumble onto the ground, never push players or the load, are never
    /// ground to stand on or an edge for a rope, and sink away after a while.
    /// Added automatically by Load. Add it to the load yourself only to change the values below.
    /// </summary>
    [DisallowMultipleComponent]
    public class LoadDamageVisuals : MonoBehaviour
    {
        public enum Style { Automatic, WoodenCrate, OriginalMesh, Model, Assembled }

        [Tooltip("Automatic: Model if a model is set, else a wooden crate for Balanced Crate loads and the load's own mesh " +
                 "for the others. Assembled: a load made of several child meshes (\"Glass\" ones crack and shatter).")]
        [SerializeField] Style style = Style.Automatic;
        [Tooltip("Model style: the crate model (child of the load) that stays on screen while damage shows on top of it.")]
        [SerializeField] Transform model;
        [Tooltip("The placeholder mesh the model replaced (re-enabled by Remove Low Poly Rigging Props).")]
        [SerializeField] Renderer replacedRenderer;

        // Low-poly rigging pack palette (sRGB), for pieces and damage marks on the model crate.
        static readonly Color WoodLight = new Color(0.800f, 0.604f, 0.369f);
        static readonly Color WoodMid = new Color(0.678f, 0.467f, 0.247f);
        static readonly Color WoodMid2 = new Color(0.596f, 0.388f, 0.200f);
        static readonly Color MetalDark = new Color(0.227f, 0.243f, 0.267f);
        static readonly Color CrackColor = new Color(0.16f, 0.10f, 0.06f);
        static readonly Color GapColor = new Color(0.07f, 0.05f, 0.035f);

        public Transform Model => model;
        public Renderer ReplacedRenderer => replacedRenderer;

        [Header("Wooden crate (built at runtime, same size as the load's mesh)")]
        [SerializeField] Color plankColor = new Color(0.66f, 0.47f, 0.27f);
        [SerializeField] Color frameColor = new Color(0.42f, 0.27f, 0.14f);
        [SerializeField] Color insideColor = new Color(0.09f, 0.06f, 0.04f);
        [Tooltip("Rough width of one board (m).")]
        [SerializeField, Range(0.12f, 0.6f)] float plankWidth = 0.3f;

        [Header("Damage")]
        [Tooltip("How far (m) around the hit point one impact damages the crate.")]
        [SerializeField] float impactRadius = 0.65f;
        [Tooltip("How quickly boards give way. At 3, a board right at the hit point cracks when one hit takes ~20% of the " +
                 "load's health and falls off at ~33%. Hits add up.")]
        [SerializeField] float plankWeakness = 3f;

        [Header("Pieces")]
        [Tooltip("Seconds broken pieces lie around before they sink away.")]
        [SerializeField] float debrisLifetime = 15f;
        [Tooltip("Wood density (kg/m³) for the pieces' mass.")]
        [SerializeField] float woodDensity = 550f;
        [SerializeField] int maxPieces = 120;

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        const int PieceLayer = 2;           // Ignore Raycast: never ground, never a rope bend, never an aim target
        const float SplinterLifetime = 2.5f;
        const float SinkTime = 1.5f;
        const float MaxPieceSpeed = 12f;

        class Part
        {
            public Transform Main, Second;   // Second = the other half once a board cracks
            public Renderer MainRenderer, SecondRenderer;
            public Vector3 Position;         // whole pose, in the load's local space
            public Quaternion Rotation;
            public Vector3 Size;
            public Vector3 Outward;          // which way it faces (load-local)
            public int LongAxis;
            public Color Color;
            public bool Breakable;           // boards and braces crack and fall off; the frame only bends
            public bool Inside;
            public float SplitAt, BendAngle, TiltSign;
            public float Damage;
            public int Stage;                // 0 whole, 1 loosened, 2 cracked, 3 gone
            public bool Virtual;             // model style: no object of its own; its pose is used for marks and pieces
            public Transform Mark;           // model style: crack line, then the gap left by the board
        }

        struct Piece
        {
            public GameObject Go;
            public Rigidbody Body;
            public Collider Collider;
            public float Expires;
            public bool Sinking;
        }

        Load load;
        Style activeStyle;
        bool built, broken, hidden;
        float wear;
        Bounds localBox = new Bounds(Vector3.zero, Vector3.one);
        Renderer sourceRenderer;
        Transform modelRoot;
        Transform marksRoot;
        Material woodMaterial, chunkMaterial;
        MaterialPropertyBlock block;
        System.Random buildRandom;
        Vector3 lastPosition, velocity;
        readonly List<Part> parts = new List<Part>();
        readonly List<Piece> pieces = new List<Piece>();
        readonly List<Renderer> ownRenderers = new List<Renderer>();
        readonly List<bool> ownRendererStates = new List<bool>();
        readonly List<Collider> ownColliders = new List<Collider>();
        readonly List<Collider> ignoredColliders = new List<Collider>();

        // Assembled style
        struct AssembledPart
        {
            public Renderer Renderer;
            public bool Glass;
        }
        readonly List<AssembledPart> assembled = new List<AssembledPart>();
        readonly List<Transform> cracks = new List<Transform>();
        Material crackMaterial, glassMaterial;
        Color glassColor = new Color(0.8f, 0.9f, 1f, 0.5f);
        const int MaxCracks = 60;

        /// <summary>Middle of the load's mesh, in the load's local space.</summary>
        public Vector3 LocalCenter
        {
            get
            {
                EnsureBuilt();
                return localBox.center;
            }
        }

        void Awake()
        {
            load = GetComponent<Load>();
            block = new MaterialPropertyBlock();
            lastPosition = transform.position;
        }

        void Start() => EnsureBuilt();

        void OnDestroy()
        {
            ClearPieces();
            if (woodMaterial != null) Destroy(woodMaterial);
            if (chunkMaterial != null) Destroy(chunkMaterial);
            if (crackMaterial != null) Destroy(crackMaterial);
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (dt > 0f)
            {
                // The load's motion (works on clients too, where its body is driven by the network).
                Vector3 position = transform.position;
                Vector3 frameVelocity = (position - lastPosition) / dt;
                lastPosition = position;
                if (frameVelocity.sqrMagnitude < 30f * 30f) velocity = Vector3.Lerp(velocity, frameVelocity, 1f - Mathf.Exp(-dt * 10f));
            }
            UpdatePieces(dt);
        }

        // ================================================================== called by Load

        /// <summary>A hit sent by the host (point in the load's local space, damage in Load units).</summary>
        public void ApplyHit(Vector3 localPoint, float amount) => ApplyDamage(localPoint, amount, true);

        /// <summary>Joining mid-session: spread the damage the load already took over a few hits (no pieces fly).</summary>
        public void ApplyEarlierDamage(float damage)
        {
            EnsureBuilt();
            var random = new System.Random(4242);
            int hits = Mathf.Clamp(Mathf.CeilToInt(damage / 12f), 1, 10);
            for (int i = 0; i < hits; i++)
            {
                Vector3 point = localBox.center;
                int face = random.Next(3);
                float sign = random.NextDouble() < 0.5 ? -1f : 1f;
                for (int k = 0; k < 3; k++)
                {
                    point[k] += k == face ? sign * localBox.extents[k] : ((float)random.NextDouble() * 2f - 1f) * localBox.extents[k];
                }
                ApplyDamage(point, damage / hits, false);
            }
        }

        /// <summary>Max damage: hide the load and (when it happens in front of us) burst it into pieces.</summary>
        public void Break(Vector3 localPoint, Vector3 breakVelocity, bool withPieces)
        {
            EnsureBuilt();
            if (broken) return;
            broken = true;

            if (withPieces)
            {
                CollectIgnoredColliders();
                Vector3 baseVelocity = Vector3.ClampMagnitude(breakVelocity.sqrMagnitude > 0f ? breakVelocity : velocity, MaxPieceSpeed);
                Vector3 hit = transform.TransformPoint(localPoint);
                if (activeStyle == Style.Model) BurstModel(hit, baseVelocity);
                else if (activeStyle == Style.WoodenCrate) BurstCrate(hit, baseVelocity);
                else if (activeStyle == Style.Assembled) BurstAssembled(hit, baseVelocity);
                else ShatterMesh(hit, baseVelocity);
                SpawnSplinters(localPoint, 8);

                bool glass = activeStyle == Style.Assembled && glassMaterial != null;
                FeedbackFX.Play(glass ? FeedbackType.GlassBroken : FeedbackType.LoadBroken, transform.TransformPoint(localBox.center));
                string loadName = load != null ? load.DisplayName : "The load";
                GameHUD.Toast(loadName + (glass ? " shattered!" : " broke apart!"), new Color(1f, 0.45f, 0.3f));
            }
            SetLoadVisible(false);
        }

        /// <summary>Restart: whole again, pieces cleared.</summary>
        public void Restore()
        {
            EnsureBuilt();
            ClearPieces();
            broken = false;
            wear = 0f;
            foreach (Transform crack in cracks)
            {
                if (crack != null) Destroy(crack.gameObject);
            }
            cracks.Clear();
            foreach (Part part in parts)
            {
                part.Damage = 0f;
                part.Stage = 0;
                if (part.Virtual)
                {
                    if (part.Mark != null) Destroy(part.Mark.gameObject);
                    part.Mark = null;
                    continue;
                }
                part.Main.gameObject.SetActive(true);
                ApplyPose(part);
            }
            SetLoadVisible(true);
        }

        // ================================================================== damage

        void ApplyDamage(Vector3 localPoint, float amount, bool effects)
        {
            EnsureBuilt();
            if (broken || amount <= 0f) return;

            float maxDamage = load != null && load.MaxDamage > 0f ? load.MaxDamage : 100f;
            float share = amount / maxDamage;
            wear = Mathf.Clamp01(wear + share);
            if (effects) CollectIgnoredColliders();

            if (activeStyle == Style.Model)
            {
                DamageModelBoards(localPoint, share, effects);
            }
            else if (activeStyle == Style.Assembled)
            {
                CrackGlass(localPoint, share);
            }
            else if (activeStyle == Style.WoodenCrate)
            {
                float radius = Mathf.Max(0.05f, impactRadius);
                foreach (Part part in parts)
                {
                    if (part.Inside || part.Stage >= 3) continue;

                    float weight = 1f - DistanceTo(part, localPoint) / radius;
                    if (weight > 0f)
                    {
                        part.Damage += share * weight * plankWeakness * (part.Breakable ? 1f : 0.55f);
                        int stage = part.Damage >= 1f ? 3 : part.Damage >= 0.6f ? 2 : part.Damage >= 0.25f ? 1 : 0;
                        if (!part.Breakable) stage = Mathf.Min(stage, 2);
                        if (stage >= 3)
                        {
                            if (effects) KnockOff(part);
                            else HidePart(part);
                            continue;
                        }
                        part.Stage = Mathf.Max(part.Stage, stage);
                    }
                    ApplyPose(part); // every board also darkens a little with overall wear
                }
            }

            if (effects && amount >= 1.5f) SpawnSplinters(localPoint, Mathf.Clamp(2 + Mathf.RoundToInt(amount / 5f), 2, 7));
        }

        static float DistanceTo(Part part, Vector3 point)
        {
            Vector3 local = Quaternion.Inverse(part.Rotation) * (point - part.Position);
            Vector3 half = part.Size * 0.5f;
            var outside = new Vector3(
                Mathf.Max(0f, Mathf.Abs(local.x) - half.x),
                Mathf.Max(0f, Mathf.Abs(local.y) - half.y),
                Mathf.Max(0f, Mathf.Abs(local.z) - half.z));
            return outside.magnitude;
        }

        void ApplyPose(Part part)
        {
            float shade = 1f - wear * 0.25f;
            if (part.Inside || part.Stage == 0 || part.Outward == Vector3.zero)
            {
                SetTransform(part.Main, part.Position, part.Rotation, part.Size);
                HideSecond(part);
                SetColor(part.MainRenderer, Shade(part.Color, part.Inside ? 1f : shade));
                return;
            }

            Vector3 longDir = part.Rotation * Axis(part.LongAxis);
            Vector3 n = part.Outward;
            float thickness = Mathf.Min(part.Size.x, Mathf.Min(part.Size.y, part.Size.z));

            if (part.Stage == 1 || !part.Breakable)
            {
                // Loosened and dented: pushed in a little and askew (the frame only gets this far).
                bool heavy = part.Stage >= 2;
                Vector3 tiltAxis = Vector3.Cross(longDir, n);
                if (tiltAxis.sqrMagnitude < 1e-4f) tiltAxis = Vector3.Cross(longDir, Vector3.up);
                if (tiltAxis.sqrMagnitude < 1e-4f) tiltAxis = Vector3.Cross(longDir, Vector3.right);
                Quaternion tilt = Quaternion.AngleAxis((heavy ? 5f : 2.5f) * part.TiltSign, tiltAxis.normalized);
                SetTransform(part.Main, part.Position - n * (thickness * (heavy ? 0.6f : 0.35f)), tilt * part.Rotation, part.Size);
                HideSecond(part);
                SetColor(part.MainRenderer, Shade(part.Color, shade * (heavy ? 0.72f : 0.86f)));
                return;
            }

            // Cracked in two: both halves bend inward at the crack, like a board that was hit hard.
            float length = part.Size[part.LongAxis];
            float lengthA = length * part.SplitAt;
            float lengthB = length - lengthA;
            float radians = part.BendAngle * Mathf.Deg2Rad;
            float tan = Mathf.Tan(radians);
            float sin = Mathf.Sin(radians);
            Quaternion tiltA = Quaternion.FromToRotation(longDir, (longDir - n * tan).normalized);
            Quaternion tiltB = Quaternion.FromToRotation(-longDir, (-longDir - n * tan).normalized);
            Vector3 centerA = part.Position - longDir * ((length - lengthA) * 0.5f);
            Vector3 centerB = part.Position + longDir * ((length - lengthB) * 0.5f);
            Vector3 sizeA = part.Size;
            Vector3 sizeB = part.Size;
            sizeA[part.LongAxis] = Mathf.Max(0.01f, lengthA - 0.012f);
            sizeB[part.LongAxis] = Mathf.Max(0.01f, lengthB - 0.012f);

            SetTransform(part.Main, centerA - n * (lengthA * 0.5f * sin), tiltA * part.Rotation, sizeA);
            EnsureSecond(part);
            SetTransform(part.Second, centerB - n * (lengthB * 0.5f * sin), tiltB * part.Rotation, sizeB);
            Color cracked = Shade(part.Color, shade * 0.66f);
            SetColor(part.MainRenderer, cracked);
            SetColor(part.SecondRenderer, cracked);
        }

        void KnockOff(Part part)
        {
            Vector3 push = transform.TransformDirection(part.Outward);
            Vector3 baseVelocity = Vector3.ClampMagnitude(velocity, MaxPieceSpeed);
            Color color = Shade(part.Color, (1f - wear * 0.25f) * 0.66f);
            ReleasePiece(part.Main, color, baseVelocity + push * Random.Range(1.2f, 2.6f) + Vector3.up * Random.Range(0.3f, 1.2f));
            if (part.Second != null && part.Second.gameObject.activeSelf)
            {
                ReleasePiece(part.Second, color, baseVelocity + push * Random.Range(1.2f, 2.6f) + Vector3.up * Random.Range(0.3f, 1.2f));
            }
            HidePart(part);
        }

        void HidePart(Part part)
        {
            part.Stage = 3;
            part.Main.gameObject.SetActive(false);
            HideSecond(part);
        }

        void ReleasePiece(Transform source, Color color, Vector3 startVelocity)
        {
            SpawnPiece(source.position, source.rotation, source.lossyScale, woodMaterial, color, startVelocity,
                debrisLifetime + Random.Range(0f, 3f));
        }

        // ================================================================== breaking apart

        void BurstCrate(Vector3 hit, Vector3 baseVelocity)
        {
            float shade = (1f - wear * 0.25f) * 0.8f;
            foreach (Part part in parts)
            {
                if (part.Inside || part.Stage >= 3) continue;
                BurstPiece(part.Main, Shade(part.Color, shade), hit, baseVelocity);
                if (part.Second != null && part.Second.gameObject.activeSelf)
                {
                    BurstPiece(part.Second, Shade(part.Color, shade * 0.9f), hit, baseVelocity);
                }
            }
        }

        void BurstPiece(Transform source, Color color, Vector3 hit, Vector3 baseVelocity)
        {
            Vector3 away = source.position - hit;
            away = away.sqrMagnitude > 1e-4f ? away.normalized : Random.onUnitSphere;
            ReleasePiece(source, color, baseVelocity + away * Random.Range(1.5f, 4f) + Vector3.up * Random.Range(0.5f, 2f));
        }

        /// <summary>Loads that keep their own mesh shatter into a grid of chunks with the same material.</summary>
        void ShatterMesh(Vector3 hit, Vector3 baseVelocity)
        {
            Material material = ChunkMaterial();
            Color color = SourceColor();
            Vector3 size = localBox.size;
            int nx = Mathf.Clamp(Mathf.RoundToInt(size.x / 0.4f), 1, 4);
            int ny = Mathf.Clamp(Mathf.RoundToInt(size.y / 0.4f), 1, 4);
            int nz = Mathf.Clamp(Mathf.RoundToInt(size.z / 0.4f), 1, 4);
            var cell = new Vector3(size.x / nx, size.y / ny, size.z / nz);
            Vector3 scale = Vector3.Scale(cell * 0.96f, transform.lossyScale);

            for (int x = 0; x < nx; x++)
            {
                for (int y = 0; y < ny; y++)
                {
                    for (int z = 0; z < nz; z++)
                    {
                        Vector3 local = localBox.min + Vector3.Scale(cell, new Vector3(x + 0.5f, y + 0.5f, z + 0.5f));
                        Vector3 world = transform.TransformPoint(local);
                        Vector3 away = world - hit;
                        away = away.sqrMagnitude > 1e-4f ? away.normalized : Random.onUnitSphere;
                        Vector3 startVelocity = baseVelocity + away * Random.Range(1f, 3.5f) + Vector3.up * Random.Range(0.5f, 1.5f);
                        SpawnPiece(world, transform.rotation, scale, material, Shade(color, Random.Range(0.8f, 1.05f)), startVelocity,
                            debrisLifetime + Random.Range(0f, 3f));
                    }
                }
            }
        }

        void SpawnSplinters(Vector3 localPoint, int count)
        {
            Vector3 world = transform.TransformPoint(localPoint);
            Vector3 spray = world - transform.TransformPoint(localBox.center);
            spray = spray.sqrMagnitude > 1e-4f ? spray.normalized : Vector3.up;
            spray.y = Mathf.Max(spray.y, 0.25f); // never into the floor
            spray.Normalize();

            bool wood = activeStyle == Style.WoodenCrate || activeStyle == Style.Model;
            bool glassy = activeStyle == Style.Assembled && glassMaterial != null;
            Material material = glassy ? glassMaterial : wood ? woodMaterial : ChunkMaterial();
            Color color = glassy ? glassColor : wood ? Shade(activeStyle == Style.Model ? WoodLight : plankColor, 1.1f) : SourceColor();
            Vector3 baseVelocity = Vector3.ClampMagnitude(velocity, MaxPieceSpeed);
            for (int i = 0; i < count; i++)
            {
                float s = Random.Range(0.025f, 0.07f);
                Vector3 scale = glassy ? new Vector3(s, s * 0.7f, 0.004f) : wood ? new Vector3(s * 0.35f, s * 0.35f, s * 2.2f) : Vector3.one * s;
                Vector3 startVelocity = baseVelocity + spray * Random.Range(1f, 2.6f) + Random.insideUnitSphere * 0.9f + Vector3.up * 0.6f;
                SpawnPiece(world + spray * 0.06f + Random.insideUnitSphere * 0.05f, Random.rotation, scale, material, color,
                    startVelocity, SplinterLifetime);
            }
        }

        // ================================================================== assembled style (e.g. the glass cabinet)

        void BuildAssembled()
        {
            bool first = true;
            float biggest = 0f;
            foreach (Renderer r in ownRenderers)
            {
                if (!(r is MeshRenderer) || r.GetComponentInParent<RigAttachPoint>() != null || r.GetComponent<RopeAttachPoint>() != null) continue;
                bool glass = r.name.IndexOf("glass", System.StringComparison.OrdinalIgnoreCase) >= 0;
                assembled.Add(new AssembledPart { Renderer = r, Glass = glass });

                Bounds b = LocalBoundsOf(transform, r);
                if (first) localBox = b;
                else localBox.Encapsulate(b);
                first = false;

                if (glass && glassMaterial == null)
                {
                    glassMaterial = r.sharedMaterial;
                    glassColor = MaterialColor(glassMaterial, glassColor);
                }
                Vector3 size = r.bounds.size;
                if (!glass && size.x * size.y * size.z > biggest)
                {
                    biggest = size.x * size.y * size.z;
                    sourceRenderer = r;
                }
            }
            crackMaterial = VisualUtil.CreateUnlitMaterial(new Color(0.95f, 0.97f, 1f));
            crackMaterial.name = "Glass Cracks (runtime)";
        }

        /// <summary>Panes near the hit get crack lines; the harder the hit, the more.</summary>
        void CrackGlass(Vector3 localPoint, float share)
        {
            Vector3 world = transform.TransformPoint(localPoint);
            float reach = Mathf.Max(0.1f, impactRadius * 1.6f);
            foreach (AssembledPart part in assembled)
            {
                if (!part.Glass || part.Renderer == null) continue;
                float distance = Mathf.Sqrt(part.Renderer.bounds.SqrDistance(world));
                if (distance > reach) continue;
                int count = Mathf.Clamp(Mathf.CeilToInt(share * 30f * (1f - distance / reach)), 1, 6);
                for (int i = 0; i < count; i++) AddCrack(part.Renderer.transform, world);
            }
        }

        void AddCrack(Transform pane, Vector3 worldHit)
        {
            if (cracks.Count >= MaxCracks) return;
            if (marksRoot == null)
            {
                marksRoot = new GameObject("[Damage Marks]").transform;
                marksRoot.SetParent(transform, false);
                marksRoot.gameObject.SetActive(!hidden);
            }

            // Panes are scaled cubes: the thinnest axis is the pane's normal.
            Vector3 scale = pane.lossyScale;
            int thin = ThinnestAxisIndex(scale);
            Vector3 normal = pane.rotation * Axis(thin);
            Vector3 local = pane.InverseTransformPoint(worldHit);
            for (int k = 0; k < 3; k++)
            {
                if (k != thin) local[k] = Mathf.Clamp(local[k] + Random.Range(-0.2f, 0.2f), -0.45f, 0.45f);
            }
            float side = Vector3.Dot(worldHit - pane.position, normal) >= 0f ? 1f : -1f; // the face that was hit
            local[thin] = 0.8f * side;

            var go = new GameObject("Crack");
            go.transform.SetParent(marksRoot, false);
            go.transform.SetPositionAndRotation(pane.TransformPoint(local),
                Quaternion.LookRotation(normal * side) * Quaternion.Euler(0f, 0f, Random.Range(0f, 180f)));
            Vector3 parentScale = marksRoot.lossyScale;
            var size = new Vector3(Random.Range(0.1f, 0.32f), 0.006f, 0.002f);
            go.transform.localScale = new Vector3(size.x / parentScale.x, size.y / parentScale.y, size.z / parentScale.z);
            go.AddComponent<MeshFilter>().sharedMesh = VisualUtil.CubeMesh;
            var meshRenderer = go.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = crackMaterial;
            meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            cracks.Add(go.transform);
        }

        /// <summary>Every part flies off on its own; the glass shatters into shards.</summary>
        void BurstAssembled(Vector3 hit, Vector3 baseVelocity)
        {
            foreach (AssembledPart part in assembled)
            {
                Renderer r = part.Renderer;
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                Transform t = r.transform;
                Material material = r.sharedMaterial;
                Color color = MaterialColor(material, Color.gray);
                if (part.Glass)
                {
                    ShatterPane(t, material, color, hit, baseVelocity);
                    continue;
                }
                Vector3 away = t.position - hit;
                away = away.sqrMagnitude > 1e-4f ? away.normalized : Random.onUnitSphere;
                SpawnPiece(t.position, t.rotation, t.lossyScale, material, color,
                    baseVelocity + away * Random.Range(1.2f, 3f) + Vector3.up * Random.Range(0.5f, 1.8f), debrisLifetime + Random.Range(0f, 3f));
            }
        }

        void ShatterPane(Transform pane, Material material, Color color, Vector3 hit, Vector3 baseVelocity)
        {
            Vector3 size = pane.lossyScale;
            int thin = ThinnestAxisIndex(size);
            int a = (thin + 1) % 3, b = (thin + 2) % 3;
            int na = Mathf.Clamp(Mathf.RoundToInt(size[a] / 0.2f), 1, 5);
            int nb = Mathf.Clamp(Mathf.RoundToInt(size[b] / 0.2f), 1, 6);
            for (int i = 0; i < na; i++)
            {
                for (int j = 0; j < nb; j++)
                {
                    Vector3 local = Vector3.zero;
                    local[a] = -0.5f + (i + 0.5f) / na;
                    local[b] = -0.5f + (j + 0.5f) / nb;
                    Vector3 world = pane.TransformPoint(local);
                    Vector3 shard = size;
                    shard[a] = size[a] / na * Random.Range(0.5f, 0.95f);
                    shard[b] = size[b] / nb * Random.Range(0.5f, 0.95f);
                    Quaternion rotation = pane.rotation * Quaternion.AngleAxis(Random.Range(-40f, 40f), Axis(thin));
                    Vector3 away = world - hit;
                    away = away.sqrMagnitude > 1e-4f ? away.normalized : Random.onUnitSphere;
                    SpawnPiece(world, rotation, shard, material, color,
                        baseVelocity + away * Random.Range(1f, 3.2f) + Vector3.up * Random.Range(0.3f, 1.5f), 6f + Random.Range(0f, 3f));
                }
            }
        }

        static Color MaterialColor(Material material, Color fallback)
        {
            if (material == null) return fallback;
            if (material.HasProperty(BaseColorId)) return material.GetColor(BaseColorId);
            if (material.HasProperty(ColorId)) return material.GetColor(ColorId);
            return fallback;
        }

        // ================================================================== pieces

        void CollectIgnoredColliders()
        {
            ignoredColliders.Clear();
            ignoredColliders.AddRange(ownColliders);
            foreach (PlayerController player in PlayerController.All)
            {
                if (player != null) ignoredColliders.AddRange(player.GetComponentsInChildren<Collider>());
            }
        }

        void SpawnPiece(Vector3 position, Quaternion rotation, Vector3 scale, Material material, Color color, Vector3 startVelocity, float lifetime)
        {
            if (material == null) return;
            if (pieces.Count >= maxPieces) RemovePiece(0);

            var go = new GameObject(name + " piece") { layer = PieceLayer };
            go.transform.SetPositionAndRotation(position, rotation);
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = VisualUtil.CubeMesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            SetColor(renderer, color);

            var collider = go.AddComponent<BoxCollider>();
            collider.size = Vector3.one * 0.92f; // a hair smaller, so touching pieces don't push each other apart
            foreach (Collider other in ignoredColliders)
            {
                // Pieces never push the players or the load around (they only exist on this screen).
                if (other != null && other.enabled && other.gameObject.activeInHierarchy) Physics.IgnoreCollision(collider, other);
            }

            var body = go.AddComponent<Rigidbody>();
            body.mass = Mathf.Clamp(scale.x * scale.y * scale.z * woodDensity, 0.02f, 30f);
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            body.linearVelocity = startVelocity;
            body.angularVelocity = Random.insideUnitSphere * 7f;

            pieces.Add(new Piece { Go = go, Body = body, Collider = collider, Expires = Time.time + lifetime });
        }

        void UpdatePieces(float dt)
        {
            float now = Time.time;
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                Piece piece = pieces[i];
                if (piece.Go == null)
                {
                    pieces.RemoveAt(i);
                    continue;
                }
                if (now < piece.Expires) continue;

                if (!piece.Sinking)
                {
                    piece.Sinking = true;
                    piece.Collider.enabled = false;
                    piece.Body.isKinematic = true;
                    pieces[i] = piece;
                }
                Transform t = piece.Go.transform;
                t.position += Vector3.down * (0.35f * dt);
                t.localScale *= Mathf.Max(0f, 1f - dt * 0.6f);
                if (now > piece.Expires + SinkTime) RemovePiece(i);
            }
        }

        void RemovePiece(int index)
        {
            if (pieces[index].Go != null) Destroy(pieces[index].Go);
            pieces.RemoveAt(index);
        }

        void ClearPieces()
        {
            for (int i = pieces.Count - 1; i >= 0; i--) RemovePiece(i);
        }

        // ================================================================== building the crate

        void EnsureBuilt()
        {
            if (built) return;
            built = true;
            if (load == null) load = GetComponent<Load>();
            if (block == null) block = new MaterialPropertyBlock();
            buildRandom = new System.Random(7331);

            GetComponentsInChildren(true, ownRenderers);
            GetComponentsInChildren(true, ownColliders);

            activeStyle = style;
            if (model != null && (style == Style.Automatic || style == Style.Model)) activeStyle = Style.Model;
            else if (activeStyle == Style.Model) activeStyle = Style.Automatic; // no model set
            if (activeStyle == Style.Model)
            {
                sourceRenderer = ModelBodyRenderer();
                if (sourceRenderer != null) localBox = LocalBoundsOf(transform, sourceRenderer);
                BuildModelParts();
                return;
            }
            if (activeStyle == Style.Assembled)
            {
                BuildAssembled();
                return;
            }

            sourceRenderer = FindMainRenderer();
            if (sourceRenderer != null) localBox = LocalBoundsOf(transform, sourceRenderer);
            if (activeStyle == Style.Automatic)
            {
                activeStyle = load != null && load.LooksLikeCrate ? Style.WoodenCrate : Style.OriginalMesh;
            }
            if (sourceRenderer == null) activeStyle = Style.OriginalMesh;

            if (activeStyle == Style.WoodenCrate)
            {
                BuildCrate();
                sourceRenderer.enabled = false; // the wooden crate replaces it
            }
        }

        /// <summary>The load's biggest mesh (not a rope socket).</summary>
        Renderer FindMainRenderer()
        {
            Renderer best = null;
            float bestVolume = 0f;
            foreach (Renderer r in ownRenderers)
            {
                if (!(r is MeshRenderer) || r.GetComponent<RopeAttachPoint>() != null) continue;
                if (model != null && r.transform.IsChildOf(model)) continue;
                Vector3 size = r.bounds.size;
                float volume = size.x * size.y * size.z;
                if (volume > bestVolume)
                {
                    bestVolume = volume;
                    best = r;
                }
            }
            return best;
        }

        /// <summary>A renderer's mesh box expressed in <paramref name="space"/>'s local coordinates.</summary>
        public static Bounds LocalBoundsOf(Transform space, Renderer r)
        {
            MeshFilter filter = r.GetComponent<MeshFilter>();
            Bounds mesh = filter != null && filter.sharedMesh != null ? filter.sharedMesh.bounds : new Bounds(Vector3.zero, Vector3.one);
            var result = new Bounds(space.InverseTransformPoint(r.transform.TransformPoint(mesh.center)), Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f);
                result.Encapsulate(space.InverseTransformPoint(r.transform.TransformPoint(mesh.center + Vector3.Scale(mesh.extents, corner))));
            }
            return result;
        }

        /// <summary>The crate body of the model (its own mesh, not the lifting sling).</summary>
        Renderer ModelBodyRenderer()
        {
            Renderer own = model.GetComponent<MeshRenderer>();
            if (own != null) return own;
            Renderer best = null;
            float bestVolume = 0f;
            foreach (MeshRenderer r in model.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.name.Contains("Sling")) continue;
                Vector3 size = r.bounds.size;
                if (size.x * size.y * size.z > bestVolume)
                {
                    bestVolume = size.x * size.y * size.z;
                    best = r;
                }
            }
            return best;
        }

        // ================================================================== model style (e.g. SM_Crate)

        /// <summary>
        /// The pieces the model crate is made of, in the pack's layout (1 m crate: 8.5 cm frame, 3.5 cm recessed panels
        /// of three boards each, diagonal braces on the sides, metal corner caps), scaled to the model. They have no objects
        /// of their own: boards get damage marks, and everything becomes a flying piece when the crate bursts.
        /// </summary>
        void BuildModelParts()
        {
            woodMaterial = VisualUtil.CreateLitMaterial(Color.white);
            woodMaterial.name = "Crate Damage (runtime)";
            if (woodMaterial.HasProperty("_Smoothness")) woodMaterial.SetFloat("_Smoothness", 0.15f);

            Vector3 size = localBox.size, center = localBox.center, half = localBox.extents;
            float s = Mathf.Min(size.x, Mathf.Min(size.y, size.z));
            float frame = 0.085f * s, recess = 0.035f * s, board = 0.04f * s, braceThickness = 0.024f * s, cap = 0.13f * s;

            for (int i = 0; i < 4; i++)
            {
                float s1 = (i & 1) == 0 ? -1f : 1f;
                float s2 = (i & 2) == 0 ? -1f : 1f;
                AddVirtual(center + new Vector3(0f, s1 * (half.y - frame * 0.5f), s2 * (half.z - frame * 0.5f)), Quaternion.identity,
                    new Vector3(size.x, frame, frame), new Vector3(0f, s1, s2).normalized, 0, WoodLight, false);
                AddVirtual(center + new Vector3(s1 * (half.x - frame * 0.5f), 0f, s2 * (half.z - frame * 0.5f)), Quaternion.identity,
                    new Vector3(frame, size.y - 2f * frame, frame), new Vector3(s1, 0f, s2).normalized, 1, WoodLight, false);
                AddVirtual(center + new Vector3(s1 * (half.x - frame * 0.5f), s2 * (half.y - frame * 0.5f), 0f), Quaternion.identity,
                    new Vector3(frame, frame, size.z - 2f * frame), new Vector3(s1, s2, 0f).normalized, 2, WoodLight, false);
            }

            for (int axis = 0; axis < 3; axis++)
            {
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    // Sides: boards run horizontally; top and bottom: along X (as in the model).
                    int along = axis == 0 ? 2 : 0;
                    int across = 3 - axis - along;
                    float length = size[along] - 2f * frame;
                    float width = size[across] - 2f * frame;
                    float boardWidth = width / 3f;
                    Vector3 outward = Vector3.zero;
                    outward[axis] = sign;
                    for (int i = 0; i < 3; i++)
                    {
                        Vector3 position = center;
                        position[axis] += sign * (half[axis] - recess - board * 0.5f);
                        position[across] += -width * 0.5f + boardWidth * (i + 0.5f);
                        Vector3 boardSize = Vector3.zero;
                        boardSize[axis] = board;
                        boardSize[along] = length;
                        boardSize[across] = boardWidth * 0.98f;
                        AddVirtual(position, Quaternion.identity, boardSize, outward, along, i == 1 ? WoodMid2 : WoodMid, true);
                    }

                    if (axis == 1) continue;
                    // Diagonal brace across the side, alternating direction like the model.
                    int u = (axis + 1) % 3, v = (axis + 2) % 3;
                    float lengthU = size[u] - 2f * frame, lengthV = size[v] - 2f * frame;
                    Vector3 uDir = Vector3.zero;
                    uDir[u] = 1f;
                    Vector3 vDir = Vector3.zero;
                    vDir[v] = sign;
                    Vector3 braceAlong = (uDir * lengthU + vDir * lengthV).normalized;
                    Vector3 braceAcross = Vector3.Cross(outward, braceAlong).normalized;
                    AddVirtual(center + outward * (half[axis] - recess + braceThickness * 0.5f), Quaternion.LookRotation(outward, braceAcross),
                        new Vector3(Mathf.Sqrt(lengthU * lengthU + lengthV * lengthV), frame * 0.8f, braceThickness), outward, 0, WoodLight, false);
                }
            }

            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f);
                Vector3 position = center + Vector3.Scale(half - Vector3.one * (cap * 0.5f), corner);
                AddVirtual(position, Quaternion.identity, Vector3.one * cap, corner.normalized, 0, MetalDark, false);
            }
        }

        void AddVirtual(Vector3 position, Quaternion rotation, Vector3 size, Vector3 outward, int longAxis, Color color, bool breakable)
        {
            parts.Add(new Part
            {
                Position = position,
                Rotation = rotation,
                Size = size,
                Outward = outward,
                LongAxis = longAxis,
                Color = color,
                Breakable = breakable,
                Virtual = true,
                SplitAt = 0.3f + 0.4f * (float)buildRandom.NextDouble(),
                BendAngle = 8f + 7f * (float)buildRandom.NextDouble(),
                TiltSign = buildRandom.NextDouble() < 0.5 ? -1f : 1f,
            });
        }

        void DamageModelBoards(Vector3 localPoint, float share, bool effects)
        {
            float radius = Mathf.Max(0.05f, impactRadius);
            foreach (Part part in parts)
            {
                if (!part.Virtual || !part.Breakable || part.Stage >= 3) continue;
                float weight = 1f - DistanceTo(part, localPoint) / radius;
                if (weight <= 0f) continue;

                part.Damage += share * weight * plankWeakness;
                if (part.Damage >= 1f)
                {
                    part.Stage = 3;
                    if (effects)
                    {
                        Vector3 push = transform.TransformDirection(part.Outward);
                        Vector3 baseVelocity = Vector3.ClampMagnitude(velocity, MaxPieceSpeed);
                        SpawnVirtualPiece(part, Shade(part.Color, 0.85f),
                            baseVelocity + push * Random.Range(1.2f, 2.6f) + Vector3.up * Random.Range(0.3f, 1.2f));
                    }
                    SetMark(part, true);
                }
                else if (part.Damage >= 0.5f && part.Stage < 2)
                {
                    part.Stage = 2;
                    SetMark(part, false);
                }
            }
        }

        /// <summary>A crack line across a board, or (once it is knocked out) the dark gap it leaves.</summary>
        void SetMark(Part part, bool gap)
        {
            if (marksRoot == null)
            {
                marksRoot = new GameObject("[Damage Marks]").transform;
                marksRoot.SetParent(transform, false);
                marksRoot.gameObject.SetActive(!hidden);
            }
            if (part.Mark == null)
            {
                var go = new GameObject("Mark");
                go.transform.SetParent(marksRoot, false);
                go.AddComponent<MeshFilter>().sharedMesh = VisualUtil.CubeMesh;
                var meshRenderer = go.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = woodMaterial;
                meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                part.Mark = go.transform;
            }

            int thin = ThinnestAxisIndex(part.Size);
            int across = 3 - thin - part.LongAxis;
            Vector3 n = part.Outward;
            const float markThickness = 0.003f;
            Vector3 surface = part.Position + n * (part.Size[thin] * 0.5f + 0.002f + markThickness * 0.5f);
            Vector3 size = part.Size;
            size[thin] = markThickness;
            Quaternion rotation = part.Rotation;

            if (gap)
            {
                size[part.LongAxis] *= 0.98f;
                size[across] *= 0.94f;
            }
            else
            {
                Vector3 longDir = part.Rotation * Axis(part.LongAxis);
                surface += longDir * ((part.SplitAt - 0.5f) * part.Size[part.LongAxis]);
                size[part.LongAxis] = Mathf.Max(0.012f, part.Size[across] * 0.08f);
                size[across] *= 0.95f;
                rotation = Quaternion.AngleAxis(part.TiltSign * (12f + part.BendAngle), n) * part.Rotation;
            }

            SetTransform(part.Mark, surface, rotation, size);
            SetColor(part.Mark.GetComponent<Renderer>(), gap ? GapColor : CrackColor);
        }

        static int ThinnestAxisIndex(Vector3 size)
        {
            if (size.x <= size.y && size.x <= size.z) return 0;
            return size.y <= size.z ? 1 : 2;
        }

        void SpawnVirtualPiece(Part part, Color color, Vector3 startVelocity)
        {
            SpawnPiece(transform.TransformPoint(part.Position), transform.rotation * part.Rotation,
                Vector3.Scale(part.Size, transform.lossyScale), woodMaterial, color, startVelocity, debrisLifetime + Random.Range(0f, 3f));
        }

        void BurstModel(Vector3 hit, Vector3 baseVelocity)
        {
            float shade = 1f - wear * 0.25f;
            foreach (Part part in parts)
            {
                if (!part.Virtual || part.Stage >= 3) continue;
                Vector3 position = transform.TransformPoint(part.Position);
                Vector3 away = position - hit;
                away = away.sqrMagnitude > 1e-4f ? away.normalized : Random.onUnitSphere;
                SpawnVirtualPiece(part, Shade(part.Color, shade),
                    baseVelocity + away * Random.Range(1.5f, 4f) + Vector3.up * Random.Range(0.5f, 2f));
            }
        }

        void BuildCrate()
        {
            modelRoot = new GameObject("[Crate Model]").transform;
            modelRoot.SetParent(transform, false);
            woodMaterial = VisualUtil.CreateLitMaterial(Color.white);
            woodMaterial.name = "Crate Wood (runtime)";
            if (woodMaterial.HasProperty("_Smoothness")) woodMaterial.SetFloat("_Smoothness", 0.15f);
            if (woodMaterial.HasProperty("_Glossiness")) woodMaterial.SetFloat("_Glossiness", 0.15f);

            Vector3 size = localBox.size, center = localBox.center, half = localBox.extents;
            float frame = Mathf.Clamp(Mathf.Min(size.x, Mathf.Min(size.y, size.z)) * 0.09f, 0.03f, 0.14f);
            float board = frame * 0.55f;   // board thickness
            float inset = frame * 0.3f;    // boards sit this far inside the frame's outer face
            float gap = Mathf.Clamp(frame * 0.15f, 0.004f, 0.02f);

            // Frame: the 12 edges. X edges run the full length; Y and Z edges fit between them.
            for (int i = 0; i < 4; i++)
            {
                float s1 = (i & 1) == 0 ? -1f : 1f;
                float s2 = (i & 2) == 0 ? -1f : 1f;
                AddPart(center + new Vector3(0f, s1 * (half.y - frame * 0.5f), s2 * (half.z - frame * 0.5f)), Quaternion.identity,
                    new Vector3(size.x, frame, frame), new Vector3(0f, s1, s2).normalized, 0, Vary(frameColor, 0.05f), false);
                AddPart(center + new Vector3(s1 * (half.x - frame * 0.5f), 0f, s2 * (half.z - frame * 0.5f)), Quaternion.identity,
                    new Vector3(frame, Mathf.Max(0.01f, size.y - 2f * frame), frame), new Vector3(s1, 0f, s2).normalized, 1,
                    Vary(frameColor, 0.05f), false);
                AddPart(center + new Vector3(s1 * (half.x - frame * 0.5f), s2 * (half.y - frame * 0.5f), 0f), Quaternion.identity,
                    new Vector3(frame, frame, Mathf.Max(0.01f, size.z - 2f * frame)), new Vector3(s1, s2, 0f).normalized, 2,
                    Vary(frameColor, 0.05f), false);
            }

            // Boards on all six sides, inside the frame; a diagonal brace across each upright side.
            for (int axis = 0; axis < 3; axis++)
            {
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    AddBoards(axis, sign, size, center, half, frame, board, inset, gap);
                    if (axis != 1) AddBrace(axis, sign, size, center, half, frame, inset);
                }
            }

            // Dark hollow inside, seen through the gaps and where boards are missing.
            Vector3 insideSize = size - Vector3.one * (2f * (inset + board) + 0.01f);
            if (insideSize.x > 0.02f && insideSize.y > 0.02f && insideSize.z > 0.02f)
            {
                AddPart(center, Quaternion.identity, insideSize, Vector3.zero, 0, insideColor, false, true);
            }
        }

        void AddBoards(int axis, int sign, Vector3 size, Vector3 center, Vector3 half, float frame, float board, float inset, float gap)
        {
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            int along = size[u] >= size[v] ? u : v;
            int across = along == u ? v : u;
            float length = size[along] - 2f * frame;
            float width = size[across] - 2f * frame;
            if (length <= 0.02f || width <= 0.02f) return;

            int count = Mathf.Clamp(Mathf.RoundToInt(width / plankWidth), 1, 8);
            float boardWidth = (width - gap * (count - 1)) / count;
            Vector3 outward = Vector3.zero;
            outward[axis] = sign;
            for (int i = 0; i < count; i++)
            {
                Vector3 position = center;
                position[axis] += sign * (half[axis] - inset - board * 0.5f);
                position[across] += -width * 0.5f + boardWidth * 0.5f + i * (boardWidth + gap);
                Vector3 boardSize = Vector3.zero;
                boardSize[axis] = board;
                boardSize[along] = length;
                boardSize[across] = boardWidth;
                AddPart(position, Quaternion.identity, boardSize, outward, along, Vary(plankColor, 0.08f), true);
            }
        }

        void AddBrace(int axis, int sign, Vector3 size, Vector3 center, Vector3 half, float frame, float inset)
        {
            int u = (axis + 1) % 3, v = (axis + 2) % 3;
            float lengthU = size[u] - 2f * frame, lengthV = size[v] - 2f * frame;
            if (lengthU <= 0.05f || lengthV <= 0.05f) return;

            Vector3 normal = Vector3.zero;
            normal[axis] = sign;
            Vector3 uDir = Vector3.zero;
            uDir[u] = 1f;
            Vector3 vDir = Vector3.zero;
            vDir[v] = sign; // opposite sides lean opposite ways
            Vector3 along = (uDir * lengthU + vDir * lengthV).normalized;
            Vector3 across = Vector3.Cross(normal, along).normalized;
            float length = Mathf.Sqrt(lengthU * lengthU + lengthV * lengthV) - frame * 0.5f;
            // Local X = along the brace, Y = across, Z = out of the face; flush with the frame's outer face.
            AddPart(center + normal * (half[axis] - inset + frame * 0.14f), Quaternion.LookRotation(normal, across),
                new Vector3(length, frame * 0.9f, frame * 0.28f), normal, 0, Vary(frameColor * 1.08f, 0.04f), true);
        }

        void AddPart(Vector3 position, Quaternion rotation, Vector3 size, Vector3 outward, int longAxis, Color color,
            bool breakable, bool inside = false)
        {
            var part = new Part
            {
                Position = position,
                Rotation = rotation,
                Size = size,
                Outward = outward,
                LongAxis = longAxis,
                Color = color,
                Breakable = breakable,
                Inside = inside,
                SplitAt = 0.35f + 0.3f * (float)buildRandom.NextDouble(),
                BendAngle = 8f + 7f * (float)buildRandom.NextDouble(),
                TiltSign = buildRandom.NextDouble() < 0.5 ? -1f : 1f,
            };
            part.Main = CreatePartObject("Part " + parts.Count, out part.MainRenderer);
            parts.Add(part);
            ApplyPose(part);
        }

        Transform CreatePartObject(string objectName, out Renderer renderer)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(modelRoot, false);
            go.AddComponent<MeshFilter>().sharedMesh = VisualUtil.CubeMesh;
            var meshRenderer = go.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = woodMaterial;
            renderer = meshRenderer;
            return go.transform;
        }

        void EnsureSecond(Part part)
        {
            if (part.Second == null) part.Second = CreatePartObject(part.Main.name + " (cracked)", out part.SecondRenderer);
            if (!part.Second.gameObject.activeSelf) part.Second.gameObject.SetActive(true);
        }

        static void HideSecond(Part part)
        {
            if (part.Second != null && part.Second.gameObject.activeSelf) part.Second.gameObject.SetActive(false);
        }

        // ================================================================== helpers

        void SetLoadVisible(bool visible)
        {
            if (visible == !hidden) return;
            hidden = !visible;
            if (modelRoot != null) modelRoot.gameObject.SetActive(visible);
            if (marksRoot != null) marksRoot.gameObject.SetActive(visible);

            if (!visible)
            {
                // Hide the load's own renderers too (rope sockets, any extra meshes), remembering what was on.
                ownRendererStates.Clear();
                foreach (Renderer r in ownRenderers)
                {
                    ownRendererStates.Add(r != null && r.enabled);
                    if (r != null) r.enabled = false;
                }
                return;
            }

            for (int i = 0; i < ownRenderers.Count && i < ownRendererStates.Count; i++)
            {
                if (ownRenderers[i] != null) ownRenderers[i].enabled = ownRendererStates[i];
            }
        }

        Material ChunkMaterial()
        {
            if (chunkMaterial == null)
            {
                chunkMaterial = sourceRenderer != null && sourceRenderer.sharedMaterial != null
                    ? new Material(sourceRenderer.sharedMaterial)
                    : VisualUtil.CreateLitMaterial(Color.gray);
            }
            return chunkMaterial;
        }

        Color SourceColor()
        {
            Material material = sourceRenderer != null ? sourceRenderer.sharedMaterial : null;
            if (material == null) return Color.gray;
            if (material.HasProperty(BaseColorId)) return material.GetColor(BaseColorId);
            if (material.HasProperty(ColorId)) return material.GetColor(ColorId);
            return Color.gray;
        }

        void SetColor(Renderer renderer, Color color)
        {
            if (renderer == null) return;
            if (block == null) block = new MaterialPropertyBlock();
            block.Clear();
            block.SetColor(BaseColorId, color);
            block.SetColor(ColorId, color);
            if (ToonStyle.IsToon(renderer.sharedMaterial)) ToonStyle.SetShadeColors(block, color); // shadow sides too
            renderer.SetPropertyBlock(block);
        }

        Color Vary(Color color, float amount)
        {
            float f = 1f + ((float)buildRandom.NextDouble() * 2f - 1f) * amount;
            return new Color(color.r * f, color.g * f, color.b * f, 1f);
        }

        static Color Shade(Color color, float f) => new Color(color.r * f, color.g * f, color.b * f, color.a);

        static Vector3 Axis(int index) => index == 0 ? Vector3.right : index == 1 ? Vector3.up : Vector3.forward;

        static void SetTransform(Transform t, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            t.localPosition = position;
            t.localRotation = rotation;
            t.localScale = scale;
        }
    }
}
