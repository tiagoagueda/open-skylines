using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Lua;
using OpenSkylines.Core.Zoning;
using PlanClass = OpenSkylines.Core.Terrain.Layers.LandUse;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Reads the full planning rules of a land-use class (see docs/RULESETS.md):
    /// <code>
    /// icon = "house", colour = "#9be07a",              -- pictogram (Lucide name) and map colour
    /// plan = { "residential", "commercial" },          -- land-use plan classes it may be painted on
    /// max_site_coverage = 0.4,                          -- share of the plot the building may cover
    /// setbacks_m = { front = 5, side = 3, rear = 6 },   -- or front_setback_m = 5
    /// plot_m = { min_frontage = 12, max_frontage = 20, min_depth = 25, max_depth = 40 },
    /// main_use = "housing",
    /// uses = { housing = { min = 0.85, max = 1 }, shops = 0.15 },  -- or other_use_share = 0.15
    /// parking = { per_home = 1.5, per_100m2_shops = 2 },             -- or parking_per_100m2 = 1
    /// </code>
    /// Every key is optional; what is missing follows the class's group.
    /// </summary>
    internal static class ZoneRulesReader
    {
        static readonly string[] s_UseKeys = { "housing", "shops", "offices", "industry", "farming" };

        public static ZoneRules Read(LuaTableReader c, LandUseClass luc, int index)
        {
            string group = luc.Group.ToString().ToLowerInvariant();
            var z = new ZoneRules
            {
                Index = index,
                Id = luc.Id,
                Name = luc.Name,
                Group = group,
                Icon = c.String("icon", null),
                Colour = ReadColour(c, group),
                MaxHeight = luc.MaxHeightCm / 100f,
                MaxFloorAreaRatio = luc.MaxFloorAreaRatioMilli / 1000f,
                MaxPollutionClass = luc.MaxPollutionClass,
                MaxSiteCoverage = c.Fixed("max_site_coverage", 1000, DefaultCoverageMilli(group), 0, 1000) / 1000f,
            };
            z.ApplyGroupPlotDefaults(group);

            List<string> plan = c.Strings("plan");
            if (plan.Count == 0)
            {
                z.PlanClasses = ZoneRules.DefaultPlanClasses(group, luc.MaxPollutionClass);
            }
            else
            {
                var classes = new List<PlanClass>();
                foreach (string name in plan)
                {
                    PlanClass use = c.ParseEnum<PlanClass>(name, "plan");
                    if (use == PlanClass.Unplanned)
                    {
                        throw c.Error("'plan' cannot list unplanned land");
                    }

                    if (!classes.Contains(use)) classes.Add(use);
                }

                z.PlanClasses = classes.ToArray();
            }

            LuaTableReader setbacks = c.Table("setbacks_m");
            z.FrontSetback = luc.FrontSetbackCm / 100f;
            z.RearSetback = DefaultRearSetback(group);
            if (setbacks != null)
            {
                z.FrontSetback = setbacks.Fixed("front", 100, luc.FrontSetbackCm, 0, 100_00) / 100f;
                z.SideSetback = setbacks.Fixed("side", 100, 0, 0, 100_00) / 100f;
                z.RearSetback = setbacks.Fixed("rear", 100, (long)Math.Round(z.RearSetback * 100.0), 0, 100_00) / 100f;
            }

            LuaTableReader plot = c.Table("plot_m");
            if (plot != null)
            {
                z.MinFrontage = plot.Fixed("min_frontage", 100, Cm(z.MinFrontage), 400, 500_00) / 100f;
                z.MaxFrontage = plot.Fixed("max_frontage", 100, Math.Max(Cm(z.MinFrontage), Cm(z.MaxFrontage)), Cm(z.MinFrontage), 500_00) / 100f;
                z.MinDepth = plot.Fixed("min_depth", 100, Cm(z.MinDepth), 400, 500_00) / 100f;
                z.MaxDepth = plot.Fixed("max_depth", 100, Math.Max(Cm(z.MinDepth), Cm(z.MaxDepth)), Cm(z.MinDepth), 500_00) / 100f;
            }

            z.Uses = ReadUses(c, group, luc.OtherUseShareBp);

            LuaTableReader parking = c.Table("parking");
            if (parking != null)
            {
                z.ParkingPerHome = parking.Fixed("per_home", 100, 0, 0, 10_00) / 100f;
                z.ParkingPer100m2Housing = parking.Fixed("per_100m2_housing", 100, 0, 0, 20_00) / 100f;
                z.ParkingPer100m2Shops = parking.Fixed("per_100m2_shops", 100, 0, 0, 20_00) / 100f;
                z.ParkingPer100m2Offices = parking.Fixed("per_100m2_offices", 100, 0, 0, 20_00) / 100f;
                z.ParkingPer100m2Industry = parking.Fixed("per_100m2_industry", 100, 0, 0, 20_00) / 100f;
            }
            else
            {
                // The short form: the same number of spaces per 100 m² of any floor area.
                float per100 = luc.ParkingPer100M2Milli / 1000f;
                z.ParkingPer100m2Housing = z.ParkingPer100m2Shops = z.ParkingPer100m2Offices = z.ParkingPer100m2Industry = per100;
            }

            return z;
        }

        static UseShare[] ReadUses(LuaTableReader c, string group, int otherShareBp)
        {
            LuaTableReader uses = c.Table("uses");
            List<UseShare> shares;
            if (uses == null)
            {
                // The short form: the group's uses, the main one taking all but other_use_share.
                shares = ZoneRules.DefaultUses(group).ToList();
                if (shares.Count == 0) return Array.Empty<UseShare>();
                int other = otherShareBp / 10;
                for (int k = 0; k < shares.Count; k++)
                {
                    UseShare s = shares[k];
                    shares[k] = k == 0
                        ? new UseShare(s.Use, s.MinMilli == 1000 ? 1000 - other : s.MinMilli, 1000)
                        : new UseShare(s.Use, 0, other > 0 ? Math.Min(s.MaxMilli, other) : s.MaxMilli);
                }

                if (shares.Count == 1 && other > 0)
                {
                    // A single-use group: the other uses are the usual neighbours of that use.
                    BuildingUse extra = shares[0].Use == BuildingUse.Housing ? BuildingUse.Shops : BuildingUse.Offices;
                    shares.Add(new UseShare(extra, 0, other));
                }
            }
            else
            {
                shares = new List<UseShare>();
                for (int u = 0; u < s_UseKeys.Length; u++)
                {
                    if (!uses.Has(s_UseKeys[u])) continue;
                    long min, max;
                    if (uses.Raw(s_UseKeys[u]).TryRead(out Lua.LuaTable _))
                    {
                        LuaTableReader range = uses.Table(s_UseKeys[u]);
                        min = range.Fixed("min", 1000, 0, 0, 1000);
                        max = range.Fixed("max", 1000, 1000, min, 1000);
                    }
                    else
                    {
                        min = 0;
                        max = uses.Fixed(s_UseKeys[u], 1000, 0, 0, 1000);
                    }

                    shares.Add(new UseShare((BuildingUse)u, (int)min, (int)max));
                }
            }

            string mainUse = c.String("main_use", null);
            int main = shares.Count == 0 ? -1
                : mainUse == null ? shares.FindIndex(s => s.MaxMilli == shares.Max(x => x.MaxMilli))
                : shares.FindIndex(s => s.Use.ToString().Equals(mainUse, StringComparison.OrdinalIgnoreCase));
            if (main < 0 && mainUse != null)
            {
                throw c.Error("'main_use' must be one of the listed uses");
            }

            if (main > 0)
            {
                UseShare first = shares[main];
                shares.RemoveAt(main);
                shares.Insert(0, first);
            }

            string problem = ZoneRules.CheckShares(shares);
            if (problem != null)
            {
                throw c.Error("uses: " + problem);
            }

            return shares.ToArray();
        }

        /// <summary>How long building takes (<c>construction</c>), or the defaults.</summary>
        public static ConstructionRules ReadConstruction(LuaTableReader root)
        {
            var rules = new ConstructionRules();
            LuaTableReader build = root.Table("construction");
            if (build != null)
            {
                rules.BaseDays = build.Fixed("base_days", 1, 120, 0, 3650);
                rules.DaysPerBasementLevel = build.Fixed("days_per_basement_level", 1, 25, 0, 365);
                rules.DaysPerFloor = build.Fixed("days_per_floor", 1, 30, 0, 365);
                rules.DaysPer100m2 = build.Fixed("days_per_100m2", 1000, 1000, 0, 100_000) / 1000f;
                rules.DemolitionBaseDays = build.Fixed("demolition_base_days", 1, 7, 0, 3650);
                rules.DemolitionDaysPerFloor = build.Fixed("demolition_days_per_floor", 1, 4, 0, 365);
                rules.DemolitionDaysPerBasementLevel = build.Fixed("demolition_days_per_basement_level", 1, 6, 0, 365);
                rules.DemolitionDaysPer100m2 = build.Fixed("demolition_days_per_100m2", 1000, 300, 0, 100_000) / 1000f;
            }

            rules.Permits = ReadPermits(root);
            return rules;
        }

        /// <summary>
        /// Building permits (<c>building_permits</c>, issue #323), or none:
        /// <c>days</c> is a number for every building or a list of bands
        /// <c>{ up_to_m2 = 300, days = 120 }</c> (the last without <c>up_to_m2</c>);
        /// <c>fee_per_m2</c> and <c>min_fee</c> are in euros.
        /// </summary>
        public static BuildingPermitRules ReadPermits(LuaTableReader root)
        {
            LuaTableReader permits = root.Table("building_permits");
            if (permits == null)
            {
                return BuildingPermitRules.None;
            }

            var tiers = new List<PermitTier>();
            LuaValue days = permits.Raw("days");
            if (days.Type == LuaValueType.Table)
            {
                foreach (LuaTableReader band in permits.List("days"))
                {
                    int upTo = band.Has("up_to_m2") ? (int)band.Integer("up_to_m2", 0, 1, int.MaxValue - 1) : int.MaxValue;
                    tiers.Add(new PermitTier(upTo, (int)band.Integer("days", 0, 0, 3650)));
                }
            }
            else if (permits.Has("days"))
            {
                tiers.Add(new PermitTier(int.MaxValue, (int)permits.Integer("days", 0, 0, 3650)));
            }

            long fee = permits.Fixed("fee_per_m2", 10_000, 0, 0, 100_000_000);
            long min = permits.Fixed("min_fee", 100, 0, 0, 1L << 40);
            try
            {
                return new BuildingPermitRules(tiers, fee, min);
            }
            catch (ArgumentException e)
            {
                throw permits.Error(e.Message);
            }
        }

        static long Cm(float metres) => (long)Math.Round(metres * 100.0);

        static long DefaultCoverageMilli(string group) => group switch
        {
            "residential" => 500,
            "mixed" => 800,
            "commercial" => 700,
            "industrial" => 600,
            "agricultural" => 50,
            _ => 1000,
        };

        static float DefaultRearSetback(string group) => group switch
        {
            "residential" => 5f,
            "mixed" => 3f,
            "commercial" => 3f,
            "industrial" => 5f,
            "agricultural" => 10f,
            _ => 0f,
        };

        /// <summary>A colour "#rrggbb", or the group's colour.</summary>
        static uint ReadColour(LuaTableReader c, string group)
        {
            string text = c.String("colour", null);
            if (text == null)
            {
                return group switch
                {
                    "residential" => 0x6EC85Au,
                    "commercial" => 0x5082E6u,
                    "mixed" => 0xC878D2u,
                    "industrial" => 0xE6C83Cu,
                    "agricultural" => 0xCDBE78u,
                    "natural" => 0x28783Cu,
                    _ => 0x963CAAu,
                };
            }

            if (text.Length != 7 || text[0] != '#' || !uint.TryParse(text.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                throw c.Error("'colour' must look like \"#6ec85a\"");
            }

            return rgb;
        }
    }
}
