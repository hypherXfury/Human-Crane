using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Something on the job site that must not be hit (new GDD, suburban street: "cars and fences are protected").
    /// A load touching it (any of its child colliders) costs points and shows a message to everyone, and the object
    /// flashes red. Only counts while a job is running, at most once per <see cref="cooldown"/>.
    /// Put it on the root of the object (e.g. "Parked Car (protected)"); its children keep their own colliders.
    /// </summary>
    public class ProtectedObject : MonoBehaviour
    {
        public static readonly List<ProtectedObject> All = new List<ProtectedObject>();

        [Tooltip("Shown in the message: \"You hit the client's car!\"")]
        [SerializeField] string displayName = "the client's car";
        [Tooltip("Points lost per hit.")]
        [SerializeField] int penalty = 150;
        [Tooltip("Slower touches (m/s) don't count (a load gently resting against it).")]
        [SerializeField] float minImpactSpeed = 0.6f;
        [Tooltip("Seconds before another hit counts (one crash = one penalty).")]
        [SerializeField] float cooldown = 2f;

        public string DisplayName => displayName;
        public int Penalty => penalty;

        float lastHitTime = -100f;
        float flashUntil;
        Renderer[] renderers;
        MaterialPropertyBlock block;
        bool flashing;

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");

        void OnEnable() => All.Add(this);
        void OnDisable() => All.Remove(this);

        void Awake()
        {
            renderers = GetComponentsInChildren<Renderer>(true);
            block = new MaterialPropertyBlock();
        }

        /// <summary>Host: a load hit one of this object's colliders (called by <see cref="Load"/>).</summary>
        public void ServerReportHit(Load load, float speed, Vector3 point)
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer || load == null || speed < minImpactSpeed) return;
            if (Time.time - lastHitTime < cooldown) return;
            ChallengeManager manager = ChallengeManager.Instance;
            if (manager == null || !manager.ServerOnProtectedHit(this, point)) return;
            lastHitTime = Time.time;
        }

        /// <summary>Every peer: a short red flash (from the hit feedback).</summary>
        public void Flash()
        {
            flashUntil = Time.time + 0.6f;
        }

        /// <summary>The protected object nearest to <paramref name="point"/> (null if there are none).</summary>
        public static ProtectedObject Nearest(Vector3 point)
        {
            ProtectedObject best = null;
            float bestDistance = float.MaxValue;
            foreach (ProtectedObject candidate in All)
            {
                if (candidate == null) continue;
                float distance = (candidate.ClosestPoint(point) - point).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }
            return best;
        }

        Vector3 ClosestPoint(Vector3 point)
        {
            Vector3 best = transform.position;
            float bestDistance = float.MaxValue;
            foreach (Collider c in GetComponentsInChildren<Collider>())
            {
                if (c == null || !c.enabled) continue;
                Vector3 p = c.ClosestPointOnBounds(point);
                float d = (p - point).sqrMagnitude;
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = p;
                }
            }
            return best;
        }

        void Update()
        {
            bool flash = Time.time < flashUntil;
            if (!flash && !flashing) return;
            flashing = flash;
            float pulse = flash ? 0.5f + 0.5f * Mathf.Sin(Time.time * 30f) : 0f;
            foreach (Renderer r in renderers)
            {
                if (r == null) continue;
                if (!flash)
                {
                    r.SetPropertyBlock(null);
                    continue;
                }
                Material m = r.sharedMaterial;
                Color baseColor = m != null && m.HasProperty(BaseColorId) ? m.GetColor(BaseColorId)
                    : m != null && m.HasProperty(ColorId) ? m.color : Color.white;
                Color color = Color.Lerp(baseColor, new Color(1f, 0.1f, 0.05f, baseColor.a), pulse * 0.8f);
                block.Clear();
                block.SetColor(BaseColorId, color);
                block.SetColor(ColorId, color);
                if (ToonStyle.IsToon(m)) ToonStyle.SetShadeColors(block, color);
                r.SetPropertyBlock(block);
            }
        }
    }
}
