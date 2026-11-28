using System.Collections.Generic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// Power for road tunnels: lighting (bright by the portals, day and night
    /// inside), jet fans and shaft fans, drainage pumps and the safety systems.
    /// Each tunnelled segment with a load (<see cref="RoadTunnel.LoadKw"/>) is
    /// fed from the medium- or low-voltage network within <see cref="Reach"/>
    /// of either end, or from the lines the tunnel itself carries. Open roads
    /// draw nothing; a tunnel draws all the time. The utility system solves it
    /// with everything else and records whether each is fed
    /// (<see cref="IsPowered"/>): a tunnel without power is dark.
    /// </summary>
    public static class TunnelPower
    {
        /// <summary>How far from a tunnel's end a power line may be to feed it, metres.</summary>
        public const float Reach = 300f;

        /// <summary>In a shortage, tunnels are shed after homes, shops and traction, before water works and hospitals.</summary>
        public const int Priority = 4;

        static readonly Dictionary<Entity, bool> s_Powered = new Dictionary<Entity, bool>();

        /// <summary>Changes whenever a tunnel goes dark or comes back, so the view redraws.</summary>
        public static uint Version { get; private set; }

        /// <summary>Whether the tunnelled segment was fed at the last solve; true for segments that need no power.</summary>
        public static bool IsPowered(Entity segment) => !s_Powered.TryGetValue(segment, out bool on) || on;

        /// <summary>
        /// Like <see cref="IsPowered"/>, by the segment's entity index (an
        /// underground volume's owner): the tunnel's drainage pumps run on the
        /// tunnel's own supply (issue #572).
        /// </summary>
        public static bool IsPoweredIndex(int entityIndex) => !UnpoweredIndices().Contains(entityIndex);

        /// <summary>The entity indices of the tunnelled segments without power at the last solve.</summary>
        public static HashSet<int> UnpoweredIndices()
        {
            var dark = new HashSet<int>();
            foreach (KeyValuePair<Entity, bool> kv in s_Powered)
            {
                if (!kv.Value) dark.Add(kv.Key.Index);
            }

            return dark;
        }

        /// <summary>Whether the segment was part of the last solve (it draws power).</summary>
        public static bool Draws(Entity segment) => s_Powered.ContainsKey(segment);

        /// <summary>Tunnelled segments without power at the last solve.</summary>
        public static int Dark
        {
            get
            {
                int n = 0;
                foreach (bool on in s_Powered.Values) if (!on) n++;
                return n;
            }
        }

        /// <summary>Written by the utility system after each solve: every drawing segment and whether it is fed.</summary>
        public static void SetAll(List<(Entity segment, bool on)> states)
        {
            bool changed = states.Count != s_Powered.Count;
            if (!changed)
            {
                foreach ((Entity segment, bool on) in states)
                {
                    if (!s_Powered.TryGetValue(segment, out bool was) || was != on)
                    {
                        changed = true;
                        break;
                    }
                }
            }

            if (!changed)
            {
                return;
            }

            s_Powered.Clear();
            foreach ((Entity segment, bool on) in states)
            {
                s_Powered[segment] = on;
            }

            Version++;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Clear()
        {
            s_Powered.Clear();
            Version++;
        }
    }
}
