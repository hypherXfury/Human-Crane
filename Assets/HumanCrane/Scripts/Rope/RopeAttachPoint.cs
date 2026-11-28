using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// A point a rope end can attach to (GDD 5.1: "predefined sockets on objects, anchor points or player harness points").
    /// Must live on a GameObject that has a NetworkObject on itself or a parent:
    ///  - Load sockets: child of the Load (which has the NetworkObject).
    ///  - Anchors / winches: give the anchor GameObject its own NetworkObject.
    ///  - Player harness: child of the Player prefab.
    /// The kind is detected automatically from where the component sits. At most one rope end per point.
    /// </summary>
    public class RopeAttachPoint : NetworkBehaviour
    {
        public static readonly List<RopeAttachPoint> All = new List<RopeAttachPoint>();

        [Tooltip("Optional renderer that shows the socket state (free = yellow, used = rope color, targeted = pulsing). " +
                 "Defaults to a Renderer on this GameObject.")]
        [SerializeField] Renderer indicator;
        [SerializeField] Color freeColor = new Color(1f, 0.85f, 0.1f);

        /// <summary>Winch (has a RopeWinch) > PlayerHarness (under a Player) > LoadSocket (under a Load) > Anchor.</summary>
        public AttachPointKind Kind { get; private set; }
        /// <summary>Players can aim at it: not a harness, and not a socket on a load that broke apart.</summary>
        public bool IsTargetable => Kind != AttachPointKind.PlayerHarness && (Load == null || !Load.IsBroken);

        static AttachPointKind DetectKind(Component c)
        {
            if (c.GetComponent<RopeWinch>() != null) return AttachPointKind.Winch;
            if (c.GetComponentInParent<PlayerController>() != null) return AttachPointKind.PlayerHarness;
            if (c.GetComponentInParent<Load>() != null) return AttachPointKind.LoadSocket;
            return AttachPointKind.Anchor;
        }

        /// <summary>Rigidbody this point is fixed to (null for static anchors).</summary>
        public Rigidbody Body { get; private set; }
        public Load Load { get; private set; }
        public PlayerController Player { get; private set; }
        public RopeWinch Winch { get; private set; }

        /// <summary>Rendered (interpolated) position. Use for visuals and interaction range checks.</summary>
        public Vector3 WorldPosition => VisualAnchor != null ? VisualAnchor.position : transform.position;

        /// <summary>
        /// Optional: where ropes are drawn to instead of this transform (a worker's hands, set by <see cref="WorkerAnimator"/>).
        /// Visual only: the physics always uses <see cref="PhysicsPosition"/>.
        /// </summary>
        public Transform VisualAnchor { get; set; }

        /// <summary>
        /// Position derived from the Rigidbody pose (what the physics solver uses on the host).
        /// Avoids the one-frame offset of interpolated transforms.
        /// </summary>
        public Vector3 PhysicsPosition
        {
            get
            {
                if (Body == null || Body.isKinematic) return transform.position;
                return Body.position + Body.rotation * Vector3.Scale(Body.transform.lossyScale, bodyLocalOffset);
            }
        }

        /// <summary>The rope attached here, or null.</summary>
        public Rope Occupant => Rope.FindAttachedTo(this);

        Vector3 bodyLocalOffset;
        Material indicatorMaterial;
        Vector3 indicatorBaseScale = Vector3.one;
        bool canPulseScale;
        bool indicatorIsModel; // a real model (e.g. SM_Hook) rather than a marker sphere: keep its own colours
        Color indicatorOwnColor = Color.white;
        Color lastIndicatorColor = new Color(-1f, -1f, -1f, -1f);

        void Awake()
        {
            Body = GetComponentInParent<Rigidbody>();
            Load = GetComponentInParent<Load>();
            Player = GetComponentInParent<PlayerController>();
            Winch = GetComponent<RopeWinch>();
            Kind = DetectKind(this);

            if (Body != null) bodyLocalOffset = Body.transform.InverseTransformPoint(transform.position);

            if (indicator == null) indicator = GetComponent<Renderer>();
            if (indicator != null)
            {
                indicatorMaterial = indicator.material;
                indicatorBaseScale = indicator.transform.localScale;
                // Never rescale something that has a collider (it would disturb physics); tint only.
                canPulseScale = indicator.GetComponent<Collider>() == null;
                MeshFilter filter = indicator.GetComponent<MeshFilter>();
                indicatorIsModel = filter != null && filter.sharedMesh != null && !IsMarkerMesh(filter.sharedMesh.name);
                if (indicatorMaterial != null)
                {
                    if (indicatorMaterial.HasProperty("_BaseColor")) indicatorOwnColor = indicatorMaterial.GetColor("_BaseColor");
                    else if (indicatorMaterial.HasProperty("_Color")) indicatorOwnColor = indicatorMaterial.GetColor("_Color");
                }
            }
        }

        /// <summary>Unity's built-in primitives, used as plain marker shapes.</summary>
        static bool IsMarkerMesh(string meshName)
        {
            switch (meshName)
            {
                case "Sphere":
                case "Cube":
                case "Cylinder":
                case "Capsule":
                    return true;
                default:
                    return false;
            }
        }

        void OnEnable() => All.Add(this);
        void OnDisable() => All.Remove(this);

        void LateUpdate()
        {
            if (indicator == null) return;

            Rope occupant = IsSpawned ? Occupant : null;
            bool targeted = PlayerInteraction.LocalTarget == this;

            if (indicatorIsModel)
            {
                // A real model (a lifting hook...): keep its own look; only a pulse toward white while you aim at it.
                // (Whether it's in use shows by the rope's own hook hanging in it.)
                Color tint = indicatorOwnColor;
                float pulseScale = 1f;
                if (targeted)
                {
                    float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 10f);
                    tint = Color.Lerp(indicatorOwnColor, Color.white, 0.35f + 0.4f * pulse);
                    pulseScale = 1.08f + 0.1f * pulse;
                }
                if (canPulseScale) indicator.transform.localScale = indicatorBaseScale * pulseScale;
                if (tint != lastIndicatorColor)
                {
                    lastIndicatorColor = tint;
                    VisualUtil.SetColor(indicatorMaterial, tint);
                }
                return;
            }

            Color color = occupant != null ? occupant.BaseColor : freeColor;
            float scale = 1f;

            if (targeted)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 10f);
                color = Color.Lerp(color, Color.white, 0.35f + 0.35f * pulse);
                scale = 1.15f + 0.2f * pulse;
            }

            if (canPulseScale) indicator.transform.localScale = indicatorBaseScale * scale;
            if (color != lastIndicatorColor)
            {
                lastIndicatorColor = color;
                VisualUtil.SetColor(indicatorMaterial, color);
                VisualUtil.SetEmission(indicatorMaterial, color * 0.6f);
            }
        }

        void OnDrawGizmos()
        {
            switch (DetectKind(this))
            {
                case AttachPointKind.LoadSocket: Gizmos.color = Color.yellow; break;
                case AttachPointKind.Anchor: Gizmos.color = Color.cyan; break;
                case AttachPointKind.Winch: Gizmos.color = Color.magenta; break;
                default: Gizmos.color = Color.white; break;
            }
            Gizmos.DrawWireSphere(transform.position, 0.15f);
        }
    }
}
