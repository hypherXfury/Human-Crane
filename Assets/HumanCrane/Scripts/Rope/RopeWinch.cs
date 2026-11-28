using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Operable winch (GDD 5.2 "Operate pulley: shorten / pay out rope", 5.4 "controlled winch value").
    /// Sits on the same GameObject as a RopeAttachPoint (kind = Winch). Tie a rope to it, then a player
    /// presses Interact on it (with empty hands) to operate: W reels in, S pays out, E or Jump stops.
    /// The winch stalls when rope tension exceeds <see cref="maxReelForce"/> (its mechanical advantage).
    /// </summary>
    [RequireComponent(typeof(RopeAttachPoint))]
    public class RopeWinch : NetworkBehaviour
    {
        public const ulong NoOperator = ulong.MaxValue;
        public static readonly List<RopeWinch> All = new List<RopeWinch>();

        [SerializeField] float reelSpeed = 1.2f;
        [Tooltip("Above this rope tension (N) the winch cannot reel in any further.")]
        [SerializeField] float maxReelForce = 2600f;
        [SerializeField] float operateRange = 3f;
        [Tooltip("Optional visual (e.g. a crank handle) rotated while reeling.")]
        [SerializeField] Transform crank;

        public NetworkVariable<ulong> OperatorClientId = new NetworkVariable<ulong>(NoOperator);
        public NetworkVariable<bool> Stalled = new NetworkVariable<bool>(false);

        public RopeAttachPoint Point { get; private set; }
        public bool HasOperator => OperatorClientId.Value != NoOperator;
        public float MaxReelForce => maxReelForce;

        void Awake()
        {
            Point = GetComponent<RopeAttachPoint>();
        }

        void OnEnable() => All.Add(this);
        void OnDisable() => All.Remove(this);

        public static RopeWinch FindOperatedBy(ulong clientId)
        {
            foreach (RopeWinch winch in All)
            {
                if (winch.IsSpawned && winch.OperatorClientId.Value == clientId) return winch;
            }
            return null;
        }

        public void ServerSetOperator(ulong clientId)
        {
            if (!IsServer) return;
            OperatorClientId.Value = clientId;
            Stalled.Value = false;
        }

        public void ServerClearOperator()
        {
            if (!IsServer) return;
            OperatorClientId.Value = NoOperator;
            Stalled.Value = false;
        }

        void FixedUpdate()
        {
            if (!IsSpawned || !IsServer || !HasOperator) return;

            PlayerController op = PlayerController.FindByClientId(OperatorClientId.Value);
            Rope rope = Point.Occupant;
            if (op == null || rope == null || Vector3.Distance(op.transform.position, transform.position) > operateRange + 0.5f)
            {
                ServerClearOperator();
                return;
            }

            float input = op.InputState.Value.Winch;
            if (Mathf.Abs(input) < 0.1f)
            {
                if (Stalled.Value) Stalled.Value = false;
                return;
            }

            float dt = Time.fixedDeltaTime;
            if (input > 0f && rope.Tension.Value > maxReelForce)
            {
                // Too heavy: the winch slips instead of shortening the rope.
                if (!Stalled.Value) Stalled.Value = true;
                return;
            }

            if (Stalled.Value) Stalled.Value = false;
            rope.ServerSetMaxLength(rope.MaxLength.Value - reelSpeed * input * dt);
        }

        void Update()
        {
            if (crank == null || !IsSpawned || !HasOperator) return;
            PlayerController op = PlayerController.FindByClientId(OperatorClientId.Value);
            if (op == null || Stalled.Value) return;
            crank.Rotate(Vector3.right, op.InputState.Value.Winch * 360f * Time.deltaTime, Space.Self);
        }

        void OnDrawGizmos()
        {
            Gizmos.color = Color.magenta;
            Gizmos.DrawWireCube(transform.position, Vector3.one * 0.5f);
        }
    }
}
