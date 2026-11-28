using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// The hook block on the end of the crane rope, for when nobody plays the Hook. A player clips in at it (E) to
    /// become the Hook: the block then rides hidden at their harness, and comes back on the rope (carrying the load,
    /// if there is one) when they unclip.
    ///
    /// Required on the same GameObject: NetworkObject, Rigidbody, a collider, NetworkTransform (server), NetworkRigidbody.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public class RigHook : NetworkBehaviour
    {
        [Tooltip("Where the rope ties on, in the block's own space.")]
        [SerializeField] Vector3 ropeOffset = new Vector3(0f, 0.22f, 0f);
        [Tooltip("Where a load's sling hangs from, in the block's own space.")]
        [SerializeField] Vector3 slingOffset = new Vector3(0f, -0.22f, 0f);

        public Rigidbody Body { get; private set; }
        public Collider[] Colliders { get; private set; }

        Renderer[] renderers;
        NetworkTransform networkTransform;
        bool shown = true;

        /// <summary>Rope end (host: physics pose).</summary>
        public Vector3 RopePoint => Body.position + Body.rotation * ropeOffset;
        /// <summary>Sling end (host: physics pose).</summary>
        public Vector3 SlingPoint => Body.position + Body.rotation * slingOffset;
        /// <summary>Rope end as rendered (every peer).</summary>
        public Vector3 VisualRopePoint => transform.TransformPoint(ropeOffset);
        /// <summary>Sling end as rendered (every peer).</summary>
        public Vector3 VisualSlingPoint => transform.TransformPoint(slingOffset);

        void Awake()
        {
            Body = GetComponent<Rigidbody>();
            Colliders = GetComponentsInChildren<Collider>(true);
            renderers = GetComponentsInChildren<Renderer>(true);
            networkTransform = GetComponent<NetworkTransform>();
        }

        /// <summary>Host: a player clipped in (the block rides along hidden) or unclipped (back on the rope).</summary>
        public void ServerSetClipped(bool clipped, Vector3 position, Vector3 velocity)
        {
            if (!IsServer) return;
            foreach (Collider c in Colliders) c.enabled = !clipped;
            if (clipped)
            {
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
                Body.isKinematic = true;
                ServerTeleport(position, Quaternion.identity);
            }
            else
            {
                Body.isKinematic = false;
                ServerTeleport(position, Quaternion.identity);
                Body.linearVelocity = velocity;
            }
        }

        /// <summary>Host: while clipped, follow the hook player's harness (so unclipping puts it in the right place).</summary>
        public void ServerFollow(Vector3 position)
        {
            if (IsServer && Body.isKinematic) Body.MovePosition(position);
        }

        public void ServerTeleport(Vector3 position, Quaternion rotation)
        {
            if (!IsServer) return;
            Body.position = position;
            Body.rotation = rotation;
            if (!Body.isKinematic)
            {
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
            }
            transform.SetPositionAndRotation(position, rotation);
            if (networkTransform != null && networkTransform.CanCommitToTransform)
            {
                networkTransform.Teleport(position, rotation, transform.localScale);
            }
        }

        void LateUpdate()
        {
            // Hidden on every peer while a player is the hook.
            CraneRig rig = CraneRig.Instance;
            bool show = rig == null || !rig.IsSpawned || rig.HookRider.Value == CraneRig.Nobody;
            if (show == shown) return;
            shown = show;
            foreach (Renderer r in renderers)
            {
                if (r != null) r.enabled = show;
            }
        }
    }
}
