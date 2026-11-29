using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>What the floor area of a building is used for.</summary>
    public enum BuildingUse : byte
    {
        Housing = 0,
        /// <summary>Shops, cafés, restaurants, local services open to the street.</summary>
        Shops = 1,
        Offices = 2,
        /// <summary>Workshops, factories, warehouses.</summary>
        Industry = 3,
        /// <summary>Barns, sheds, farm buildings.</summary>
        Farming = 4,
    }

    /// <summary>The share of a building's floor area one use may (and must) take, in thousandths.</summary>
    public readonly struct UseShare
    {
        public readonly BuildingUse Use;
        public readonly int MinMilli;
        public readonly int MaxMilli;

        public UseShare(BuildingUse use, int minMilli, int maxMilli)
        {
            Use = use;
            MinMilli = minMilli;
            MaxMilli = maxMilli;
        }

        public override string ToString() => $"{Use} {MinMilli / 10.0}-{MaxMilli / 10.0} %";
    }

    /// <summary>
    /// The planning rules of one zone type, as the ruleset defines them: what
    /// may be built on a plot zoned this way. Lengths in metres, ratios as
    /// fractions. Built once from the ruleset's fixed-point numbers, so every
    /// machine reads the same values.
    /// </summary>
    public sealed class ZoneRules
    {
        public const int UseCount = 5;

        /// <summary>Position in the ruleset's list, from 0. The zoning layer stores Index + 1.</summary>
        public int Index;
        public string Id;
        public string Name;

        /// <summary>Family of the zone, as the ruleset names it: residential, commercial, industrial, mixed, agricultural, natural, protected.</summary>
        public string Group = string.Empty;

        /// <summary>Lucide name of the zone's pictogram (house, building, store, factory...). Unknown names fall back to a generic zoning pictogram.</summary>
        public string Icon;

        /// <summary>Colour of the zone on the map, as 0xRRGGBB.</summary>
        public uint Colour = 0x808080;

        /// <summary>Land-use plan classes on which this zone may be painted.</summary>
        public LandUse[] PlanClasses = Array.Empty<LandUse>();

        /// <summary>Tallest building, from the ground to the top of the roof. 0: nothing may be built.</summary>
        public float MaxHeight;

        /// <summary>Most floor area above ground per unit of plot area.</summary>
        public float MaxFloorAreaRatio;

        /// <summary>Most of the plot the building may cover (the French "emprise au sol").</summary>
        public float MaxSiteCoverage = 1f;

        /// <summary>Gaps between the building and the street, the side plot lines and the rear plot line.</summary>
        public float FrontSetback;
        public float SideSetback;
        public float RearSetback;

        /// <summary>Range of plot widths along the street, and of plot depths, for generated plots.</summary>
        public float MinFrontage = 10f;
        public float MaxFrontage = 20f;
        public float MinDepth = 20f;
        public float MaxDepth = 40f;

        /// <summary>Most polluting industry class allowed, 0 (none) to 3 (heavy).</summary>
        public int MaxPollutionClass;

        /// <summary>Uses allowed in the zone and their shares of floor area. The first is the main use.</summary>
        public UseShare[] Uses = Array.Empty<UseShare>();

        /// <summary>Parking spaces the building must provide: per home, and per 100 m² of floor of each use.</summary>
        public float ParkingPerHome;
        public float ParkingPer100m2Housing;
        public float ParkingPer100m2Shops;
        public float ParkingPer100m2Offices;
        public float ParkingPer100m2Industry;

        /// <summary>True when nothing may be built at all (natural areas, reserves).</summary>
        public bool AllowsBuildings => MaxHeight > 0f && MaxFloorAreaRatio > 0f && Uses.Length > 0;

        public bool AllowedOn(LandUse planClass) => Array.IndexOf(PlanClasses, planClass) >= 0;

        /// <summary>
        /// These rules with a lower height limit, for a plot with less room
        /// over it (under a bridge, issue #35); the same rules when the limit
        /// is no lower. The copy shares the arrays of these rules.
        /// </summary>
        public ZoneRules WithMaxHeight(float maxHeight)
        {
            if (maxHeight >= MaxHeight) return this;
            var c = (ZoneRules)MemberwiseClone();
            c.MaxHeight = Math.Max(0f, maxHeight);
            return c;
        }

        public BuildingUse MainUse => Uses.Length > 0 ? Uses[0].Use : BuildingUse.Housing;

        public UseShare? Share(BuildingUse use)
        {
            foreach (UseShare s in Uses)
            {
                if (s.Use == use) return s;
            }

            return null;
        }

        /// <summary>Plot sizes typical of a zone family, before the ruleset's own.</summary>
        public void ApplyGroupPlotDefaults(string group)
        {
            (MinFrontage, MaxFrontage, MinDepth, MaxDepth) = group switch
            {
                "residential" => (10f, 20f, 25f, 40f),
                "mixed" => (8f, 20f, 15f, 35f),
                "commercial" => (15f, 40f, 25f, 50f),
                "industrial" => (30f, 80f, 40f, 100f),
                "agricultural" => (40f, 100f, 80f, 200f),
                _ => (10f, 20f, 20f, 40f),
            };
        }

        /// <summary>
        /// The plan classes a zone may sit on when the ruleset does not say:
        /// the classes of the same family.
        /// </summary>
        public static LandUse[] DefaultPlanClasses(string group, int maxPollutionClass)
        {
            switch (group)
            {
                case "residential": return new[] { LandUse.Residential };
                case "commercial": return new[] { LandUse.Commercial };
                case "mixed": return new[] { LandUse.Residential, LandUse.Commercial };
                case "industrial":
                    return maxPollutionClass >= 2
                        ? new[] { LandUse.IndustrialHeavy }
                        : new[] { LandUse.IndustrialLight, LandUse.IndustrialHeavy };
                case "agricultural": return new[] { LandUse.Agricultural };
                case "natural": return new[] { LandUse.Natural, LandUse.Park };
                case "protected": return new[] { LandUse.Protected };
                default: return Array.Empty<LandUse>();
            }
        }

        /// <summary>The use a zone of this family is mainly for, when the ruleset lists no uses.</summary>
        public static UseShare[] DefaultUses(string group)
        {
            switch (group)
            {
                case "residential": return new[] { new UseShare(BuildingUse.Housing, 1000, 1000) };
                case "commercial": return new[] { new UseShare(BuildingUse.Shops, 0, 1000), new UseShare(BuildingUse.Offices, 0, 1000) };
                case "mixed": return new[] { new UseShare(BuildingUse.Housing, 0, 1000), new UseShare(BuildingUse.Shops, 0, 1000), new UseShare(BuildingUse.Offices, 0, 1000) };
                case "industrial": return new[] { new UseShare(BuildingUse.Industry, 1000, 1000) };
                case "agricultural": return new[] { new UseShare(BuildingUse.Farming, 1000, 1000) };
                default: return Array.Empty<UseShare>();
            }
        }

        /// <summary>
        /// Checks that the shares can add up to the whole building: the minimums
        /// fit in 100 % and the maximums reach it. Returns null when they do.
        /// </summary>
        public static string CheckShares(IReadOnlyList<UseShare> uses)
        {
            if (uses.Count == 0) return null;
            int min = 0, max = 0;
            var seen = new HashSet<BuildingUse>();
            foreach (UseShare s in uses)
            {
                if (!seen.Add(s.Use)) return $"use '{s.Use.ToString().ToLowerInvariant()}' is listed twice";
                if (s.MinMilli > s.MaxMilli) return $"use '{s.Use.ToString().ToLowerInvariant()}' has a minimum above its maximum";
                min += s.MinMilli;
                max += s.MaxMilli;
            }

            if (min > 1000) return "the minimum shares of the uses add up to more than 100 %";
            if (max < 1000) return "the maximum shares of the uses add up to less than 100 %";
            return null;
        }
    }

    /// <summary>
    /// How long building takes, from the ruleset. Real projects: a house takes
    /// about 7 months, a six-storey block a little over a year, a tower two to
    /// three years.
    /// </summary>
    public sealed class ConstructionRules
    {
        /// <summary>Site set-up and foundations (and the permit, where the ruleset has no <see cref="Permits"/>).</summary>
        public float BaseDays = 120f;

        /// <summary>
        /// The building permit a private site waits for before work starts, and
        /// its fee (issue #323, <c>building_permits</c>); <see cref="BuildingPermitRules.None"/>
        /// by default. Not part of <see cref="Days"/>: the wait comes first.
        /// </summary>
        public BuildingPermitRules Permits = BuildingPermitRules.None;

        /// <summary>Digging and building each basement level.</summary>
        public float DaysPerBasementLevel = 25f;

        /// <summary>Structure and envelope of each floor above ground.</summary>
        public float DaysPerFloor = 30f;

        /// <summary>Fit-out per 100 m² of floor area.</summary>
        public float DaysPer100m2 = 1f;

        /// <summary>The house the pace explanation times (#634): two floors, no basement, this much floor.</summary>
        public const int TypicalHouseM2 = 150;

        /// <summary>
        /// Days from the permit application to a finished house (<see cref="TypicalHouseM2"/>)
        /// at a construction speed (#633), weather and earthworks aside.
        /// </summary>
        public int TypicalHouseDays(Setup.ConstructionSpeed speed = Setup.ConstructionSpeed.Realistic) =>
            Setup.ConstructionSpeeds.Days(Permits.Days(TypicalHouseM2), speed) + Setup.ConstructionSpeeds.Days(Days(2, 0, TypicalHouseM2), speed);

        /// <summary>How long a building of this size takes, in whole days (at least one).</summary>
        public int Days(int floors, int basementLevels, float floorArea)
        {
            double days = BaseDays + DaysPerBasementLevel * basementLevels + DaysPerFloor * floors + DaysPer100m2 * floorArea / 100.0;
            return Math.Max(1, (int)Math.Round(days));
        }

        /// <summary>Demolition: setting up and stripping out the building.</summary>
        public float DemolitionBaseDays = 7f;

        /// <summary>Demolition: taking down each storey above ground.</summary>
        public float DemolitionDaysPerFloor = 4f;

        /// <summary>Demolition: breaking out each basement level and filling the pit.</summary>
        public float DemolitionDaysPerBasementLevel = 6f;

        /// <summary>Demolition: carting the rubble away, per 100 m² of floor.</summary>
        public float DemolitionDaysPer100m2 = 0.3f;

        /// <summary>How long taking a building of this size down takes, in whole days (at least one). A house takes two to three weeks, a tower half a year.</summary>
        public int DemolitionDays(int floors, int basementLevels, float floorArea) =>
            SiteStages.DemolitionDays(DemolitionBaseDays, DemolitionDaysPerFloor, DemolitionDaysPerBasementLevel, DemolitionDaysPer100m2, floors, basementLevels, floorArea);
    }
}
