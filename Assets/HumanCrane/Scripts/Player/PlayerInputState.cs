using System;
using Unity.Netcode;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>
    /// Movement intent sent from the owning client to the host (GDD 10: "clients send movement intent").
    /// Values are quantized by the sender so the NetworkVariable only updates when the intent really changes.
    /// </summary>
    public struct PlayerInputState : INetworkSerializable, IEquatable<PlayerInputState>
    {
        /// <summary>Desired planar move direction in world space (x, z), magnitude 0..1.</summary>
        public Vector2 Move;
        /// <summary>Camera yaw in degrees (used for facing while idle).</summary>
        public float Yaw;
        /// <summary>
        /// Reel control: +1 reel in, -1 pay out. Used while operating a winch, and while bracing with a rope in hand
        /// (hand winding). Zero otherwise.
        /// </summary>
        public float Winch;
        /// <summary>Brace button held (right mouse / LT): hold position, and wind the rope in hand with W/S.</summary>
        public bool Brace;
        /// <summary>Run button held (Left Shift / left stick click).</summary>
        public bool Run;
        /// <summary>Incremented on every jump press so a press can never be missed.</summary>
        public byte JumpCounter;
        /// <summary>
        /// The stick / WASD as pressed (x = A/D, y = W/S), not turned by the camera. Crane parts use it:
        /// the Counterweight walks the beam with W/S, the Pivot turns the rig with A/D.
        /// </summary>
        public Vector2 RawMove;
        /// <summary>Crouch held (C / Left Ctrl / right stick click): the Counterweight is heavier.</summary>
        public bool Crouch;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Move);
            serializer.SerializeValue(ref Yaw);
            serializer.SerializeValue(ref Winch);
            serializer.SerializeValue(ref Brace);
            serializer.SerializeValue(ref Run);
            serializer.SerializeValue(ref JumpCounter);
            serializer.SerializeValue(ref RawMove);
            serializer.SerializeValue(ref Crouch);
        }

        public bool Equals(PlayerInputState other)
        {
            return Move.x == other.Move.x && Move.y == other.Move.y && Yaw == other.Yaw && Winch == other.Winch
                   && Brace == other.Brace && Run == other.Run && JumpCounter == other.JumpCounter
                   && RawMove.x == other.RawMove.x && RawMove.y == other.RawMove.y && Crouch == other.Crouch;
        }

        public override bool Equals(object obj) => obj is PlayerInputState other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = Move.GetHashCode();
                h = (h * 397) ^ Yaw.GetHashCode();
                h = (h * 397) ^ Winch.GetHashCode();
                h = (h * 397) ^ Brace.GetHashCode();
                h = (h * 397) ^ Run.GetHashCode();
                h = (h * 397) ^ JumpCounter;
                h = (h * 397) ^ RawMove.GetHashCode();
                h = (h * 397) ^ Crouch.GetHashCode();
                return h;
            }
        }

        public static float Quantize(float value, float step) => Mathf.Round(value / step) * step;
    }
}
