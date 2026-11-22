using System.Collections.Generic;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The water standing on each street, written by the utility system after
    /// every solve (<see cref="StreetFlooding"/>) and read by traffic, which
    /// slows and closes the lanes under it. Saved with the sanitation section.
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

        /// <summary>Replaces every street's water (dry streets left out).</summary>
        public static void Set(Dictionary<Entity, long> depthsUm)
        {
            bool changed = depthsUm.Count != s_DepthUm.Count;
            if (!changed)
            {
                foreach (KeyValuePair<Entity, long> kv in depthsUm)
                {
                    if (!s_DepthUm.TryGetValue(kv.Key, out long before) || before / 1000 != kv.Value / 1000)
                    {
                        changed = true;
                        break;
                    }
                }
            }

            s_DepthUm.Clear();
            foreach (KeyValuePair<Entity, long> kv in depthsUm)
            {
                if (kv.Value > 0)
                {
                    s_DepthUm[kv.Key] = kv.Value;
                }
            }

            // Traffic only cares about whole millimetres, so sub-millimetre changes do not wake it.
            if (changed)
            {
                Revision++;
            }
        }

        public static void Reset()
        {
            s_DepthUm.Clear();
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
