using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Fixed pulley: a rope path point that changes the rope's direction (GDD 5.4 MVP: "a rope path point").
    /// A player holding a rope routes it over the pulley by pressing Interact at the pulley's interact point.
    /// Needs a NetworkObject on this GameObject (or a parent).
    /// </summary>
    public class RopePulley : NetworkBehaviour
    {
        public static readonly List<RopePulley> All = new List<RopePulley>();

        [Tooltip("Where the rope passes over (the wheel). Defaults to this transform. Can be high up.")]
        [SerializeField] Transform wheel;
        [Tooltip("Where players stand to use the pulley (e.g. bottom of the post). Defaults to this transform.")]
        [SerializeField] Transform interactPoint;
        [SerializeField, Min(1)] int maxRopes = 2;
        [Tooltip("Optional renderer that pulses when the local player targets this pulley.")]
        [SerializeField] Renderer indicator;
        [SerializeField] Color idleColor = new Color(0.95f, 0.95f, 0.95f);

        public Vector3 PathPoint => wheel != null ? wheel.position : transform.position;
        public Vector3 InteractPosition => interactPoint != null ? interactPoint.position : transform.position;
        public int MaxRopes => maxRopes;

        public int RopeCount
        {
            get
            {
                int count = 0;
                foreach (Rope rope in Rope.All)
                {
                    if (rope.Pulley == this) count++;
                }
                return count;
            }
        }

        Material indicatorMaterial;
        Vector3 indicatorBaseScale = Vector3.one;
        bool canPulseScale;

        void Awake()
        {
            if (indicator == null) indicator = GetComponent<Renderer>();
            if (indicator != null)
            {
                indicatorMaterial = indicator.material;
                indicatorBaseScale = indicator.transform.localScale;
                canPulseScale = indicator.GetComponent<Collider>() == null; // never rescale colliders
            }
        }

        void OnEnable() => All.Add(this);
        void OnDisable() => All.Remove(this);

        void LateUpdate()
        {
            if (indicator == null) return;
            bool targeted = PlayerInteraction.LocalTarget == this;
            float pulse = targeted ? 0.5f + 0.5f * Mathf.Sin(Time.time * 10f) : 0f;
            if (canPulseScale) indicator.transform.localScale = indicatorBaseScale * (1f + 0.2f * pulse);
            VisualUtil.SetColor(indicatorMaterial, targeted ? Color.Lerp(idleColor, Color.yellow, pulse) : idleColor);
        }

        void OnDrawGizmos()
        {
            Gizmos.color = new Color(1f, 0.6f, 0f);
            Gizmos.DrawWireSphere(PathPoint, 0.25f);
            Gizmos.DrawLine(PathPoint, InteractPosition);
            Gizmos.DrawWireCube(InteractPosition, Vector3.one * 0.3f);
        }
    }
}
