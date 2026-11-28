using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Hazard trigger (GDD 6 / 7): damages loads that touch it, or resets them (pits, water).
    /// Works with any collider shape; the collider is set to trigger automatically.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class HazardVolume : MonoBehaviour
    {
        [SerializeField] float damageOnEnter = 15f;
        [SerializeField] float damagePerSecond = 10f;
        [Tooltip("Reset the load to its checkpoint as soon as it touches this volume (pits, water...).")]
        [SerializeField] bool resetLoadOnEnter;

        readonly Dictionary<Load, int> overlapCounts = new Dictionary<Load, int>();
        readonly List<Load> scratch = new List<Load>();

        static bool IsServer
        {
            get
            {
                NetworkManager nm = NetworkManager.Singleton;
                return nm != null && nm.IsServer;
            }
        }

        void Awake()
        {
            GetComponent<Collider>().isTrigger = true;
        }

        void OnTriggerEnter(Collider other)
        {
            if (!IsServer) return;
            Load load = other.GetComponentInParent<Load>();
            if (load == null) return;

            overlapCounts.TryGetValue(load, out int count);
            overlapCounts[load] = count + 1;
            if (count > 0) return; // another collider of the same load is already inside

            if (resetLoadOnEnter)
            {
                ChallengeManager manager = ChallengeManager.Instance;
                if (manager != null && manager.CurrentLoad == load) manager.ServerResetLoad(true);
                return;
            }

            load.ServerApplyDamage(damageOnEnter, other.ClosestPoint(transform.position));
        }

        void OnTriggerExit(Collider other)
        {
            Load load = other.GetComponentInParent<Load>();
            if (load == null || !overlapCounts.TryGetValue(load, out int count)) return;
            if (count <= 1) overlapCounts.Remove(load);
            else overlapCounts[load] = count - 1;
        }

        void FixedUpdate()
        {
            if (!IsServer || resetLoadOnEnter || damagePerSecond <= 0f || overlapCounts.Count == 0) return;

            scratch.Clear();
            scratch.AddRange(overlapCounts.Keys);
            foreach (Load load in scratch)
            {
                if (load == null)
                {
                    overlapCounts.Remove(load);
                    continue;
                }
                load.ServerApplyDamage(damagePerSecond * Time.fixedDeltaTime, load.BottomCenter); // spikes chew the underside
            }
        }

        void OnDrawGizmos()
        {
            var box = GetComponent<BoxCollider>();
            if (box != null) BoxVolume.DrawGizmo(box, resetLoadOnEnter ? new Color(0.6f, 0f, 1f) : Color.red);
        }
    }
}
