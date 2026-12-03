using System;
using Unity.Netcode;

namespace HumanCrane
{
    /// <summary>
    /// A part of the human crane a player can play (new GDD, "The crane parts"):
    /// Counterweight walks the back of the beam, Pivot turns the rig at the post, Hook hangs from the rope,
    /// Winch raises and lowers the rope. Pivot and Winch nobody plays are merged into a teammate's part (see
    /// <see cref="CraneRig.ControllerIdOf"/>). The Counterweight is never automated: it is always a player.
    /// </summary>
    public enum RigPart : byte
    {
        None,
        Counterweight,
        Pivot,
        Hook,
        Winch
    }

    /// <summary>Host answer to a rig request, shown as a HUD toast on the requesting client.</summary>
    public enum RigNotice : byte
    {
        Mounted,
        Dismounted,
        Occupied,
        TooFar,
        HookOutOfReach,
        LoadGrabbed,
        LoadReleased,
        NothingInReach,
        RigDown,       // the crane is lying on its side after a tip-over
        Swapped,       // the crew swapped parts: you now play this part
        SwapNotNow,    // swapping is only allowed between lifts
        Reseated,      // back on your part after a tip-over
        HookBlockNotOnLoad // no Hook player: the hook block isn't on a load's orange ring
    }

    /// <summary>
    /// Who was standing where when the crane went over (new GDD: "The results screen shows who was standing where
    /// when it went over"). Players are stored by PlayerIndex: -1 = nobody.
    /// </summary>
    public struct TipOverRecord : INetworkSerializable, IEquatable<TipOverRecord>
    {
        public const sbyte Nobody = -1;

        public float Seconds;              // on the job clock
        public sbyte Side;                 // +1 front heavy (the tip went down), -1 back heavy
        public byte Lift;                  // 0-based lift of the job
        public bool LoadOnHook;
        public sbyte Counterweight, Pivot, Hook, Winch; // PlayerIndex of whoever drove each part
        public byte MergedMask;            // bit (1 << part) set when that part was merged into a teammate's
        public float CounterweightDistance; // m behind the pivot
        public bool Crouched;
        public bool Hopping;
        public float HookHeight;           // m the Hook player was above the ground

        public sbyte Get(RigPart part)
        {
            switch (part)
            {
                case RigPart.Counterweight: return Counterweight;
                case RigPart.Pivot: return Pivot;
                case RigPart.Hook: return Hook;
                case RigPart.Winch: return Winch;
                default: return Nobody;
            }
        }

        public bool IsMerged(RigPart part) => (MergedMask & (1 << (int)part)) != 0;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Seconds);
            serializer.SerializeValue(ref Side);
            serializer.SerializeValue(ref Lift);
            serializer.SerializeValue(ref LoadOnHook);
            serializer.SerializeValue(ref Counterweight);
            serializer.SerializeValue(ref Pivot);
            serializer.SerializeValue(ref Hook);
            serializer.SerializeValue(ref Winch);
            serializer.SerializeValue(ref MergedMask);
            serializer.SerializeValue(ref CounterweightDistance);
            serializer.SerializeValue(ref Crouched);
            serializer.SerializeValue(ref Hopping);
            serializer.SerializeValue(ref HookHeight);
        }

        public bool Equals(TipOverRecord o)
        {
            return Seconds == o.Seconds && Side == o.Side && Lift == o.Lift && LoadOnHook == o.LoadOnHook
                   && Counterweight == o.Counterweight && Pivot == o.Pivot && Hook == o.Hook && Winch == o.Winch
                   && MergedMask == o.MergedMask && CounterweightDistance == o.CounterweightDistance
                   && Crouched == o.Crouched && Hopping == o.Hopping && HookHeight == o.HookHeight;
        }

        public override bool Equals(object obj) => obj is TipOverRecord other && Equals(other);
        public override int GetHashCode() => Seconds.GetHashCode() ^ (Side << 8) ^ (Lift << 16);
    }

    /// <summary>The tip-overs of the current job (the first <see cref="Capacity"/> are kept).</summary>
    public struct TipOverLog : INetworkSerializable, IEquatable<TipOverLog>
    {
        public const int Capacity = 5;

        public byte Count;
        TipOverRecord r0, r1, r2, r3, r4;

        public TipOverRecord this[int index]
        {
            get
            {
                switch (index)
                {
                    case 0: return r0;
                    case 1: return r1;
                    case 2: return r2;
                    case 3: return r3;
                    case 4: return r4;
                    default: return default;
                }
            }
        }

        /// <summary>A copy of this log with <paramref name="record"/> added (dropped when the log is full).</summary>
        public TipOverLog With(TipOverRecord record)
        {
            TipOverLog log = this;
            switch (log.Count)
            {
                case 0: log.r0 = record; break;
                case 1: log.r1 = record; break;
                case 2: log.r2 = record; break;
                case 3: log.r3 = record; break;
                case 4: log.r4 = record; break;
                default: return log;
            }
            log.Count++;
            return log;
        }

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Count);
            serializer.SerializeValue(ref r0);
            serializer.SerializeValue(ref r1);
            serializer.SerializeValue(ref r2);
            serializer.SerializeValue(ref r3);
            serializer.SerializeValue(ref r4);
        }

        public bool Equals(TipOverLog o)
        {
            return Count == o.Count && r0.Equals(o.r0) && r1.Equals(o.r1) && r2.Equals(o.r2) && r3.Equals(o.r3) && r4.Equals(o.r4);
        }

        public override bool Equals(object obj) => obj is TipOverLog other && Equals(other);
        public override int GetHashCode() => Count ^ r0.GetHashCode();
    }
}
