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

        /// <summary>
        /// Whether land the plan says nothing about takes any zone: in a
        /// sandbox game (issue #631), so a new generated or empty map can be
        /// zoned at once. In a scenario only planned land is zoned. Read from
        /// the game's setup, which is saved and the same on every machine.
        /// </summary>
        public static bool UnplannedIsOpen => Setup.GameSetup.Current?.Mode == Setup.GameMode.Sandbox;

        static bool PlanAllows(TerrainMap map, ZoneRules zone, float2 xz)
        {
            var use = (LandUse)map.LandUsePlan.At(xz);
            return zone.AllowedOn(use) || (use == LandUse.Unplanned && UnplannedIsOpen);
        }

        /// <summary>
        /// Whether a zone may be painted at a point under the current land-use
        /// plan (unplanned land: <see cref="UnplannedIsOpen"/>) and protected
        /// areas (<see cref="ProtectedAreas"/>; the scenario editor too:
        /// protection is the rule its zoning must follow).
        /// </summary>
        public static bool Allowed(TerrainMap map, ZoneRules zone, float2 xz) =>
            zone == null || (PlanAllows(map, zone, xz) && ProtectedAreas.ZoneRefusal(map, zone.Group, xz) == null);

        /// <summary>
        /// Why a zone may not be painted at a point (English, marked for
        /// translation), or null when it may: the protected areas' reason
        /// first, then the land-use plan's.
        /// </summary>
        public static string Refusal(TerrainMap map, ZoneRules zone, float2 xz)
        {
            if (zone == null) return null;
            string protectedReason = ProtectedAreas.ZoneRefusal(map, zone.Group, xz);
            if (protectedReason != null) return protectedReason;
            return PlanAllows(map, zone, xz) ? null : Localization.Translations.Mark("The land-use plan does not allow this zone here.");
        }

        /// <summary>
        /// Paints a zone (or removes zoning, with null) within a radius, only on
        /// cells where the land-use plan allows it and, outside the scenario
        /// editor, only inside the governed municipality (see
        /// <see cref="TerritoryLayer"/>). Returns the cells changed.
        /// </summary>
        public static int Paint(TerrainMap map, float2 centre, float radius, ZoneRules zone, bool inScenarioEditor = false)
        {
            byte value = zone == null ? NotZoned : (byte)(zone.Index + 1);
            return map.Zoning.Paint(centre, radius, value, p => Allowed(map, zone, p) && TerritoryLayer.MayPlan(map, p, inScenarioEditor));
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

        /// <summary>
        /// A player's request (the land-use plan tool). In a game it goes through
        /// politics first (decision kind <c>land_use_plan_change</c>) and changes
        /// the plan as <see cref="Politics"/> once decided; in the scenario
        /// editor it is the editor's.
        /// </summary>
        Player = 2,
    }

    /// <summary>One plan cell (level 0) and a class: what a change sets, or what it found there before.</summary>
    public readonly struct PlanCell
    {
        public readonly int2 Cell;
        public readonly LandUse Use;

        public PlanCell(int2 cell, LandUse use)
        {
            Cell = cell;
            Use = use;
        }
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
            int changed = isScenarioEditor
                ? map.LandUsePlan.Paint(centre, radius, (byte)use)
                : map.LandUsePlan.Paint(centre, radius, (byte)use, p => TerritoryLayer.IsGoverned(map, p));
            if (changed > 0)
            {
                ZoningMap.ClearDisallowed(map, new float4(centre - radius, centre + radius));
            }

            return changed;
        }

        /// <summary>
        /// The plan cells within <paramref name="radius"/> of any of the centres
        /// (a brush stroke) that are not of <paramref name="use"/> yet, each once.
        /// With <paramref name="governedOnly"/>, only those inside the governed
        /// municipality: a game's plan covers only its own territory.
        /// </summary>
        public static List<PlanCell> CellsToChange(TerrainMap map, IReadOnlyList<float2> centres, float radius, LandUse use, bool governedOnly = false)
        {
            CategoryLayer plan = map.LandUsePlan;
            var seen = new HashSet<int2>();
            var cells = new List<PlanCell>();
            int2 last = new int2(plan.CellsX(0) - 1, plan.CellsZ(0) - 1);
            foreach (float2 centre in centres)
            {
                int2 lo = math.max((int2)math.floor((centre - radius - map.Definition.Min) / plan.CellSize), 0);
                int2 hi = math.min((int2)math.ceil((centre + radius - map.Definition.Min) / plan.CellSize), last);
                for (int j = lo.y; j <= hi.y; j++)
                {
                    for (int i = lo.x; i <= hi.x; i++)
                    {
                        var cell = new int2(i, j);
                        float2 position = plan.CellPosition(0, i, j);
                        if (math.distance(position, centre) > radius || plan.Get(0, i, j) == (byte)use ||
                            (governedOnly && !TerritoryLayer.IsGoverned(map, position)) || !seen.Add(cell))
                        {
                            continue;
                        }

                        cells.Add(new PlanCell(cell, use));
                    }
                }
            }

            return cells;
        }

        /// <summary>
        /// Paints a class along a brush stroke (circles of one radius), as
        /// <see cref="Change(TerrainMap, float2, float, LandUse, PlanAuthority, bool)"/>
        /// does for one, and adds what each changed cell was to
        /// <paramref name="before"/> (for undo). Returns the cells changed, or -1.
        /// </summary>
        public static int Change(TerrainMap map, IReadOnlyList<float2> centres, float radius, LandUse use, PlanAuthority authority, bool isScenarioEditor,
            List<PlanCell> before = null)
        {
            if (!MayChange(authority, isScenarioEditor)) return -1;
            return Set(map, CellsToChange(map, centres, radius, use, governedOnly: !isScenarioEditor), before);
        }

        /// <summary>
        /// Sets plan cells back to what they were (undo), then clears zoning the
        /// plan no longer allows. Zoning a change cleared does not come back.
        /// Returns the cells changed, or -1 when the authority may not change the plan.
        /// </summary>
        public static int Restore(TerrainMap map, IReadOnlyList<PlanCell> cells, PlanAuthority authority, bool isScenarioEditor, List<PlanCell> before = null)
        {
            if (!MayChange(authority, isScenarioEditor)) return -1;
            return Set(map, cells, before);
        }

        static int Set(TerrainMap map, IReadOnlyList<PlanCell> cells, List<PlanCell> before)
        {
            CategoryLayer plan = map.LandUsePlan;
            var byUse = new Dictionary<LandUse, List<int2>>();
            int2 lo = new int2(int.MaxValue), hi = new int2(int.MinValue);
            foreach (PlanCell c in cells)
            {
                if (c.Cell.x < 0 || c.Cell.y < 0 || c.Cell.x >= plan.CellsX(0) || c.Cell.y >= plan.CellsZ(0))
                {
                    continue;
                }

                LandUse now = (LandUse)plan.Get(0, c.Cell.x, c.Cell.y);
                if (now == c.Use)
                {
                    continue;
                }

                before?.Add(new PlanCell(c.Cell, now));
                if (!byUse.TryGetValue(c.Use, out List<int2> list))
                {
                    byUse[c.Use] = list = new List<int2>();
                }

                list.Add(c.Cell);
                lo = math.min(lo, c.Cell);
                hi = math.max(hi, c.Cell);
            }

            int changed = 0;
            foreach (KeyValuePair<LandUse, List<int2>> pair in byUse)
            {
                changed += plan.SetCells(pair.Value, (byte)pair.Key);
            }

            if (changed > 0)
            {
                float2 min = plan.CellPosition(0, lo.x, lo.y) - plan.CellSize;
                float2 max = plan.CellPosition(0, hi.x, hi.y) + plan.CellSize;
                ZoningMap.ClearDisallowed(map, new float4(min, max));
            }

            return changed;
        }
    }
}
