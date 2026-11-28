using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Where the crane hook takes hold of a load (new GDD: "the load hangs from the hook player's hands through an
    /// authored attachment point"; the orange ring on each load). Put it on a child of the Load, at the point the
    /// load should hang from. A load without one hangs from the top middle of its bounds.
    /// </summary>
    public class RigAttachPoint : MonoBehaviour
    {
        void OnDrawGizmos()
        {
            Gizmos.color = new Color(1f, 0.5f, 0.1f);
            Gizmos.DrawWireSphere(transform.position, 0.12f);
        }
    }
}
