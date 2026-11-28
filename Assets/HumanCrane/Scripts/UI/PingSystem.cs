using System.Collections.Generic;
using UnityEngine;

namespace HumanCrane
{
    /// <summary>Local list of active pings (GDD 5.2 "Ping: mark an anchor, route or destination"). Drawn by GameHUD.</summary>
    public static class PingSystem
    {
        public struct Ping
        {
            public Vector3 Position;
            public int PlayerIndex;
            public float StartTime;
        }

        public const float Lifetime = 4f;
        static readonly List<Ping> pings = new List<Ping>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => pings.Clear();

        public static IReadOnlyList<Ping> Active
        {
            get
            {
                pings.RemoveAll(p => Time.time - p.StartTime > Lifetime);
                return pings;
            }
        }

        public static void Add(Vector3 position, int playerIndex)
        {
            pings.RemoveAll(p => p.PlayerIndex == playerIndex); // one ping per player
            pings.Add(new Ping { Position = position, PlayerIndex = playerIndex, StartTime = Time.time });
        }
    }
}
