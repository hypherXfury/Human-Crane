using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Checkpoint volume (GDD 7 Recovery). When the current challenge's load rests inside it, this becomes the
    /// load's reset point, so a reset never forces a full restart.
    /// </summary>
    [RequireComponent(typeof(BoxCollider))]
    public class LoadCheckpoint : MonoBehaviour
    {
        [Tooltip("Where the load is placed on reset (position + rotation). Defaults to this transform. Keep it above the floor.")]
        [SerializeField] Transform respawnPoint;
        [SerializeField] float settleTime = 0.75f;
        [SerializeField] float maxSettleSpeed = 0.75f;

        BoxCollider box;
        float insideTime;

        public Vector3 RespawnPosition => respawnPoint != null ? respawnPoint.position : transform.position;
        public Quaternion RespawnRotation => respawnPoint != null ? respawnPoint.rotation : transform.rotation;

        void Awake()
        {
            box = GetComponent<BoxCollider>();
            box.isTrigger = true;
        }

        void FixedUpdate()
        {
            NetworkManager nm = NetworkManager.Singleton;
            if (nm == null || !nm.IsServer) return;

            ChallengeManager manager = ChallengeManager.Instance;
            Load load = manager != null ? manager.CurrentLoad : null;
            if (load == null || !manager.IsSpawned || manager.Phase.Value != ChallengePhase.Running)
            {
                insideTime = 0f;
                return;
            }

            if (BoxVolume.Contains(box, load.VisualCenter) && load.Speed <= maxSettleSpeed)
            {
                insideTime += Time.fixedDeltaTime;
                if (insideTime >= settleTime) manager.ServerTryActivateCheckpoint(this, load);
            }
            else
            {
                insideTime = 0f;
            }
        }

        void OnDrawGizmos()
        {
            BoxVolume.DrawGizmo(GetComponent<BoxCollider>(), Color.cyan);
            Gizmos.color = Color.cyan;
            Vector3 p = respawnPoint != null ? respawnPoint.position : transform.position;
            Gizmos.DrawWireSphere(p, 0.3f);
        }
    }
}
