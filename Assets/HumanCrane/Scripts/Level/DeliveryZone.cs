using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Destination volume (GDD 7: "load enters and remains in destination volume").
    /// Uses a BoxCollider (set as trigger automatically) only for its shape. The load counts as delivered when
    /// its center stays inside and nearly still for <see cref="RequiredHoldTime"/> seconds.
    /// A forgiving zone (the first lift of a job) doesn't start over when the load wobbles: while the load is inside
    /// but moving, the timer only runs back slowly.
    /// In a crane job with several lifts, a zone only shows while its lift is the current one.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public class DeliveryZone : MonoBehaviour
    {
        [SerializeField] float requiredHoldTime = 3f;
        [Tooltip("The load must be slower than this (m/s) to count as placed.")]
        [SerializeField] float maxSettleSpeed = 0.75f;
        [Tooltip("A wobble (the load still inside but moving) only slows the timer down instead of starting it over.")]
        [SerializeField] bool forgiving;
        [Tooltip("Optional translucent mesh showing the destination (the 'destination ghost'). Tinted by delivery progress.")]
        [SerializeField] Renderer ghostRenderer;
        [SerializeField] Color idleColor = new Color(0.2f, 0.9f, 0.3f, 0.25f);
        [SerializeField] Color activeColor = new Color(0.4f, 1f, 0.5f, 0.6f);

        BoxCollider box;
        Material ghostMaterial;

        public float RequiredHoldTime => requiredHoldTime;
        public bool Forgiving => forgiving;
        public Vector3 Center => BoxVolume.Center(box != null ? box : GetComponent<BoxCollider>());

        void Awake()
        {
            box = GetComponent<BoxCollider>();
            box.isTrigger = true;
            if (ghostRenderer == null) ghostRenderer = GetComponent<Renderer>(); // a cube is its own ghost
            if (ghostRenderer != null) ghostMaterial = ghostRenderer.material;
        }

        public bool IsLoadInside(Load load) => load != null && BoxVolume.Contains(box, load.VisualCenter);
        public bool IsLoadSettled(Load load) => load != null && load.Speed <= maxSettleSpeed;
        public bool IsPointInside(Vector3 point) => BoxVolume.Contains(box != null ? box : GetComponent<BoxCollider>(), point);

        void Update()
        {
            if (ghostRenderer == null) return;
            ChallengeManager manager = ChallengeManager.Instance;
            bool spawned = manager != null && manager.IsSpawned;
            bool isCurrent = spawned && manager.CurrentZone == this;

            // A job's other lifts' zones stay hidden until their lift comes up (and after it is done).
            Challenge job = manager != null ? manager.Current : null;
            bool hidden = spawned && job != null && job.HasLifts && job.UsesZone(this) && !isCurrent;
            if (ghostRenderer.enabled == hidden) ghostRenderer.enabled = !hidden;
            if (hidden || ghostMaterial == null) return;

            float progress = isCurrent ? manager.DeliveryProgress.Value : 0f;
            float pulse = progress > 0f ? 0.5f + 0.5f * Mathf.Sin(Time.time * 8f) : 0f;
            VisualUtil.SetColor(ghostMaterial, Color.Lerp(idleColor, activeColor, Mathf.Max(progress, pulse * 0.5f)));
        }

        void OnDrawGizmos()
        {
            BoxVolume.DrawGizmo(GetComponent<BoxCollider>(), Color.green);
        }
    }
}
