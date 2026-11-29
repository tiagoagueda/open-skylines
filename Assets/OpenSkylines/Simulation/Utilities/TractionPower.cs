using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Power for the wires of trams and trolleybuses. Each depot of an electric
    /// line feeds its lines' wires through a traction substation at the depot:
    /// the transport system says what each draws (<see cref="SetLoad"/>), the
    /// utility system connects each to the medium- or low-voltage network
    /// within reach of the depot, shedding it like any consumer, and says
    /// whether it is fed (<see cref="IsPowered"/>). A depot not connected, or
    /// shed in a shortage, leaves its wires dead: trams stand, trolleybuses go
    /// on their batteries.
    /// </summary>
    public static class TractionPower
    {
        /// <summary>How far from a depot's centre a power line may be to feed it, metres.</summary>
        public const float Reach = 150f;

        /// <summary>A depot's own draw (lights, workshop, charging) when no vehicle runs, watts.</summary>
        public const long StandbyWatts = 20_000;

        /// <summary>In a shortage, traction is shed after homes and shops, before hospitals and pumps.</summary>
        public const int Priority = 3;

        static readonly Dictionary<Entity, (float3 at, long watts)> s_Loads = new Dictionary<Entity, (float3, long)>();
        static readonly Dictionary<Entity, bool> s_Powered = new Dictionary<Entity, bool>();

        /// <summary>Changes when a depot starts or stops needing power, so the utility system solves again at once.</summary>
        public static uint Version { get; private set; }

        /// <summary>
        /// The depots that draw power and what each draws, in a stable order: by persistent id, which a
        /// load keeps (entity indices it does not, issue #538), then by entity for any without one.
        /// </summary>
        public static List<(Entity depot, float3 at, long watts)> Loads(EntityManager em)
        {
            var keyed = new List<(ulong id, Entity depot, float3 at, long watts)>(s_Loads.Count);
            foreach (KeyValuePair<Entity, (float3 at, long watts)> kv in s_Loads)
            {
                keyed.Add((PersistentIds.Of(em, kv.Key), kv.Key, kv.Value.at, kv.Value.watts));
            }

            keyed.Sort((a, b) => a.id != b.id ? a.id.CompareTo(b.id)
                : a.depot.Index != b.depot.Index ? a.depot.Index.CompareTo(b.depot.Index) : a.depot.Version.CompareTo(b.depot.Version));
            var list = new List<(Entity, float3, long)>(keyed.Count);
            foreach ((ulong _, Entity depot, float3 at, long watts) in keyed) list.Add((depot, at, watts));
            return list;
        }

        /// <summary>Replaces every depot's load (watts, at least <see cref="StandbyWatts"/>).</summary>
        public static void SetLoads(IEnumerable<(Entity depot, float3 at, long watts)> loads)
        {
            var before = new HashSet<Entity>(s_Loads.Keys);
            s_Loads.Clear();
            foreach ((Entity depot, float3 at, long watts) in loads)
            {
                s_Loads[depot] = (at, math.max(StandbyWatts, watts));
            }

            if (!before.SetEquals(s_Loads.Keys))
            {
                Version++;
            }
        }

        /// <summary>Whether the depot's feed had power at the last solve.</summary>
        public static bool IsPowered(Entity depot) => s_Powered.TryGetValue(depot, out bool on) && on;

        /// <summary>Whether the depot draws anything now (an electric line, a charger, its workshops).</summary>
        public static bool Draws(Entity depot) => s_Loads.ContainsKey(depot);

        /// <summary>Written by the utility system after each solve.</summary>
        public static void SetPowered(Entity depot, bool on) => s_Powered[depot] = on;

        public static void ClearPowered() => s_Powered.Clear();

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Clear()
        {
            s_Loads.Clear();
            s_Powered.Clear();
            Version++;
        }
    }
}
