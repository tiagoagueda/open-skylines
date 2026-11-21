using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// The zone types and construction rules of the ruleset in force. The
    /// scripting layer fills it when a ruleset is activated, so the simulation
    /// and the commands can read the rules without depending on Lua.
    /// </summary>
    public static class ZoneCatalog
    {
        static IReadOnlyList<ZoneRules> s_Zones = Array.Empty<ZoneRules>();

        public static IReadOnlyList<ZoneRules> Zones => s_Zones;
        public static ConstructionRules Construction { get; private set; } = new ConstructionRules();

        public static void Set(IReadOnlyList<ZoneRules> zones, ConstructionRules construction)
        {
            s_Zones = zones ?? Array.Empty<ZoneRules>();
            Construction = construction ?? new ConstructionRules();
        }

        public static void Clear() => Set(null, null);

        /// <summary>The zone with this id, or null.</summary>
        public static ZoneRules Find(string id)
        {
            foreach (ZoneRules z in s_Zones)
            {
                if (string.Equals(z.Id, id, StringComparison.OrdinalIgnoreCase)) return z;
            }

            return null;
        }

        /// <summary>The zone a zoning-layer value stands for (index + 1), or null for 0 or an unknown value.</summary>
        public static ZoneRules FromValue(byte value) => value > 0 && value <= s_Zones.Count ? s_Zones[value - 1] : null;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }

    /// <summary>
    /// The player's zoning, painted inside what the land-use plan allows. It is
    /// a category layer like the plan: one byte per cell, 0 for not zoned,
    /// otherwise the zone's index in the ruleset plus one. Kept as sparse
    /// overrides over an empty original, so a save holds only what was painted.
    /// </summary>
    public static class ZoningMap
    {
        public const string LayerName = "zoning";

        /// <summary>Zoning cells are as fine as the terrain (8 m on the default grid), finer than the plan.</summary>
        public const int CellFactor = 1;

        public const byte NotZoned = 0;

        /// <summary>The zone at a point, or null.</summary>
        public static ZoneRules ZoneAt(TerrainMap map, float2 xz) => ZoneCatalog.FromValue(map.Zoning.At(xz));

        /// <summary>Whether a zone may be painted at a point under the current land-use plan.</summary>
        public static bool Allowed(TerrainMap map, ZoneRules zone, float2 xz) =>
            zone == null || zone.AllowedOn((LandUse)map.LandUsePlan.At(xz));

        /// <summary>
        /// Paints a zone (or removes zoning, with null) within a radius, only on
        /// cells where the land-use plan allows it. Returns the cells changed.
        /// </summary>
        public static int Paint(TerrainMap map, float2 centre, float radius, ZoneRules zone)
        {
            byte value = zone == null ? NotZoned : (byte)(zone.Index + 1);
            return map.Zoning.Paint(centre, radius, value, p => Allowed(map, zone, p));
        }

        /// <summary>
        /// Clears zoning the plan no longer allows within a rectangle (min.xy,
        /// max.xy), after the plan changed there. Buildings already standing
        /// stay; only new ones follow the new plan.
        /// </summary>
        public static int ClearDisallowed(TerrainMap map, float4 area)
        {
            CategoryLayer zoning = map.Zoning;
            int2 lo = math.max((int2)math.floor((area.xy - map.Definition.Min) / zoning.CellSize) - 1, 0);
            int2 hi = math.min((int2)math.ceil((area.zw - map.Definition.Min) / zoning.CellSize) + 1, new int2(zoning.CellsX(0) - 1, zoning.CellsZ(0) - 1));
            var cleared = new List<int2>();
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    ZoneRules zone = ZoneCatalog.FromValue(zoning.Get(0, i, j));
                    if (zone != null && !Allowed(map, zone, zoning.CellPosition(0, i, j)))
                    {
                        cleared.Add(new int2(i, j));
                    }
                }
            }

            return zoning.SetCells(cleared, NotZoned);
        }
    }

    /// <summary>Who is changing the land-use plan.</summary>
    public enum PlanAuthority : byte
    {
        /// <summary>The scenario editor, which sets the plan a game starts with.</summary>
        ScenarioEditor = 0,

        /// <summary>A political decision in a game (a council vote on a plan revision).</summary>
        Politics = 1,
    }

    /// <summary>
    /// Changes to the land-use plan. The plan belongs to the scenario; in a
    /// game it changes only through politics, so every change says who makes it.
    /// </summary>
    public static class LandUsePlanning
    {
        /// <summary>Whether this authority may change the plan right now.</summary>
        public static bool MayChange(PlanAuthority authority, bool isScenarioEditor) =>
            authority == PlanAuthority.Politics || isScenarioEditor;

        /// <summary>
        /// Paints a plan class within a radius, then clears any zoning the new
        /// plan no longer allows there. Returns the plan cells changed, or -1
        /// when the authority may not change the plan.
        /// </summary>
        public static int Change(TerrainMap map, float2 centre, float radius, LandUse use, PlanAuthority authority, bool isScenarioEditor)
        {
            if (!MayChange(authority, isScenarioEditor)) return -1;
            int changed = map.LandUsePlan.Paint(centre, radius, (byte)use);
            if (changed > 0)
            {
                ZoningMap.ClearDisallowed(map, new float4(centre - radius, centre + radius));
            }

            return changed;
        }
    }
}
