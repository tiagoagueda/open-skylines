using System.Collections.Generic;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The water standing on each street and in each junction, written by the
    /// utility system after every solve (<see cref="StreetFlooding"/>) and read
    /// by traffic, which slows and closes the lanes and turns under it. Saved
    /// with the sanitation section.
    /// </summary>
    public static class StreetWater
    {
        static readonly Dictionary<Entity, long> s_DepthUm = new Dictionary<Entity, long>();

        /// <summary>Changes whenever any street's water changes.</summary>
        public static uint Revision { get; private set; }

        /// <summary>Wet streets and their water, micrometres.</summary>
        public static IReadOnlyDictionary<Entity, long> DepthsUm => s_DepthUm;

        public static int Count => s_DepthUm.Count;

        /// <summary>Millimetres of water on a road segment (0 when dry).</summary>
        public static int DepthMmOf(Entity segment) =>
            segment != Entity.Null && s_DepthUm.TryGetValue(segment, out long um) ? (int)(um / 1000) : 0;

        public static long DepthUmOf(Entity segment) => s_DepthUm.TryGetValue(segment, out long um) ? um : 0;

        static readonly Dictionary<Entity, long> s_JunctionUm = new Dictionary<Entity, long>();

        /// <summary>Wet junctions (road nodes) and the water standing in them, micrometres (see <see cref="StreetFlooding.JunctionDepthsUm"/>).</summary>
        public static IReadOnlyDictionary<Entity, long> JunctionDepthsUm => s_JunctionUm;

        /// <summary>Millimetres of water standing in a junction (0 when dry).</summary>
        public static int JunctionDepthMmOf(Entity node) =>
            node != Entity.Null && s_JunctionUm.TryGetValue(node, out long um) ? (int)(um / 1000) : 0;

        /// <summary>Replaces every street's water (dry streets left out), and the junctions' when given.</summary>
        public static void Set(Dictionary<Entity, long> depthsUm, Dictionary<Entity, long> junctionsUm = null)
        {
            // Traffic only cares about whole millimetres, so sub-millimetre changes do not wake it.
            bool changed = Replace(s_DepthUm, depthsUm);
            if (Replace(s_JunctionUm, junctionsUm ?? new Dictionary<Entity, long>()))
            {
                changed = true;
            }

            if (changed)
            {
                Revision++;
            }
        }

        static bool Replace(Dictionary<Entity, long> into, Dictionary<Entity, long> depthsUm)
        {
            int wet = 0;
            bool changed = false;
            foreach (KeyValuePair<Entity, long> kv in depthsUm)
            {
                if (kv.Value > 0)
                {
                    wet++;
                    if (!into.TryGetValue(kv.Key, out long before) || before / 1000 != kv.Value / 1000)
                    {
                        changed = true;
                    }
                }
            }

            changed |= wet != into.Count;
            into.Clear();
            foreach (KeyValuePair<Entity, long> kv in depthsUm)
            {
                if (kv.Value > 0)
                {
                    into[kv.Key] = kv.Value;
                }
            }

            return changed;
        }

        public static void Reset()
        {
            s_DepthUm.Clear();
            s_JunctionUm.Clear();
            Revision++;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// The sanitation field of the game in progress (see <see cref="SanitationField"/>):
    /// stepped by the utility system, read by households through
    /// <see cref="CityMarkets.Hazards"/> and by business premises for their
    /// value. Starts clean on a new map.
    /// </summary>
    public static class SanitationSession
    {
        static SanitationField s_Field;
        static TerrainMap s_Map;

        /// <summary>Reads households' hazards from the field.</summary>
        public static readonly IHomeHazards Hazards = new FieldHazards();

        public static SanitationField Field
        {
            get
            {
                TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
                if (s_Field == null || s_Map != map)
                {
                    s_Field = new SanitationField();
                    s_Map = map;
                    StreetWater.Reset();
                }

                return s_Field;
            }
        }

        /// <summary>A clean field and dry streets (a new game, a save without the section, tests).</summary>
        public static void Reset()
        {
            s_Field = null;
            s_Map = null;
            StreetWater.Reset();
        }

        /// <summary>What a place is worth against the same place clean and dry, thousandths.</summary>
        public static int LandValuePermille(float3 position) =>
            s_Field == null ? 1000 : s_Field.HazardsAt(position.x, position.z).LandValuePermille;

        sealed class FieldHazards : IHomeHazards
        {
            public HomeHazards At(float3 home) => s_Field == null ? HomeHazards.None : s_Field.HazardsAt(home.x, home.z);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }
}
