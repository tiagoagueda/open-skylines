using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Tests
{
    public class ZoningTests
    {
        static SimClock Clock() => SimClock.Create(1234u, GameCalendar.DefaultStartMs);

        static Ruleset LoadDefault()
        {
            using ModPackage package = ModPackage.Open(Path.Combine(Application.streamingAssetsPath, "Packages", "core.rules"));
            ModResolution resolution = ModResolver.Resolve(new[] { package }, new[] { new ModRequest("core.rules") });
            List<Ruleset> rulesets = Ruleset.LoadAll(resolution.LoadOrder, Clock());
            return Rules.Choose(rulesets, null, null, out _);
        }

        static ZoneRules Houses(int index = 0) => new ZoneRules
        {
            Index = index,
            Id = "houses",
            Name = "Houses",
            Group = "residential",
            PlanClasses = new[] { LandUse.Residential },
            MaxHeight = 10f,
            MaxFloorAreaRatio = 0.6f,
            MaxSiteCoverage = 0.4f,
            FrontSetback = 5f,
            SideSetback = 3f,
            RearSetback = 6f,
            MinFrontage = 12f,
            MaxFrontage = 20f,
            MinDepth = 25f,
            MaxDepth = 40f,
            Uses = new[] { new UseShare(BuildingUse.Housing, 850, 1000), new UseShare(BuildingUse.Shops, 0, 150) },
            ParkingPerHome = 1.5f,
            ParkingPer100m2Shops = 2f,
        };

        static ZoneRules Blocks(int index = 1) => new ZoneRules
        {
            Index = index,
            Id = "blocks",
            Name = "Blocks",
            Group = "mixed",
            PlanClasses = new[] { LandUse.Residential, LandUse.Commercial },
            MaxHeight = 35f,
            MaxFloorAreaRatio = 3f,
            MaxSiteCoverage = 0.8f,
            FrontSetback = 0f,
            SideSetback = 0f,
            RearSetback = 4f,
            MinFrontage = 12f,
            MaxFrontage = 20f,
            MinDepth = 20f,
            MaxDepth = 35f,
            Uses = new[] { new UseShare(BuildingUse.Housing, 0, 900), new UseShare(BuildingUse.Shops, 0, 600), new UseShare(BuildingUse.Offices, 0, 600) },
            ParkingPerHome = 1f,
            ParkingPer100m2Shops = 2f,
            ParkingPer100m2Offices = 1.5f,
        };

        static TerrainMap FlatMap() => new TerrainMap(MapDefinition.Create(2048f, 2048f, 8f), new FlatHeightSource(10f));

        [TearDown]
        public void TearDown()
        {
            ZoneCatalog.Clear();
            PlotService.Clear();
            Rules.Clear();
            CommandQueue.Clear();
            MapSession.Close();
            GameSetup.Current = new GameSetup();
        }

        // ------------------------------------------------------------------ rules

        [Test]
        public void DefaultRulesetCarriesRealZoneRules()
        {
            Ruleset rules = LoadDefault();
            try
            {
                Assert.That(rules.Zones.Count, Is.EqualTo(rules.LandUseClasses.Count));
                ZoneRules houses = rules.LandUse("residential_low").Rules;
                Assert.That(houses.MaxHeight, Is.EqualTo(10f));
                Assert.That(houses.MaxSiteCoverage, Is.EqualTo(0.4f).Within(1e-6f));
                Assert.That(houses.FrontSetback, Is.EqualTo(5f));
                Assert.That(houses.MainUse, Is.EqualTo(BuildingUse.Housing));
                Assert.That(houses.Share(BuildingUse.Shops)?.MaxMilli, Is.EqualTo(150), "residential zones may hold small shops");
                Assert.That(houses.ParkingPerHome, Is.EqualTo(1.5f));
                Assert.That(houses.AllowedOn(LandUse.Residential), Is.True);
                Assert.That(houses.AllowedOn(LandUse.IndustrialHeavy), Is.False);

                ZoneRules centre = rules.LandUse("mixed_centre").Rules;
                Assert.That(centre.AllowedOn(LandUse.Commercial) && centre.AllowedOn(LandUse.Residential), Is.True);
                Assert.That(rules.LandUse("commercial").Rules.Share(BuildingUse.Housing)?.MaxMilli, Is.EqualTo(200), "commercial zones may hold some homes");
                Assert.That(rules.LandUse("industrial_heavy").Rules.AllowedOn(LandUse.IndustrialLight), Is.False);
                Assert.That(rules.LandUse("protected").Rules.AllowsBuildings, Is.False);
                Assert.That(rules.Construction.DaysPerFloor, Is.EqualTo(30f));
                foreach (ZoneRules z in rules.Zones)
                {
                    Assert.That(ZoneRules.CheckShares(z.Uses), Is.Null, z.Id);
                    Assert.That(z.PlanClasses, Is.Not.Empty, z.Id);
                }

                Rules.Activate(rules, false);
                Assert.That(ZoneCatalog.Find("residential_low"), Is.SameAs(houses));
                Assert.That(ZoneCatalog.FromValue((byte)(houses.Index + 1)), Is.SameAs(houses));
            }
            finally
            {
                if (Rules.Current != rules) rules.Dispose();
            }
        }

        [TestCase("uses = { housing = { min = 0.8 }, shops = { min = 0.4 } }", "more than 100")]
        [TestCase("uses = { housing = 0.5, shops = 0.3 }", "less than 100")]
        [TestCase("plan = { 'castle' }", "'plan'")]
        [TestCase("setbacks_m = 5", "setbacks_m")]
        [TestCase("uses = { housing = 1 }, main_use = 'shops'", "main_use")]
        public void BadZoneRulesAreRejected(string fields, string expected)
        {
            string source = "return { id = 'x', land_use_classes = { { id = 'a', group = 'residential', max_height_m = 10, max_floor_area_ratio = 1, " + fields + " } } }";
            var e = Assert.Throws<ScriptException>(() => Ruleset.FromSource("test", source, "x.lua", Clock()).Dispose());
            Assert.That(e.Message, Does.Contain(expected));
        }

        [Test]
        public void ZoneRulesDefaultFromTheGroup()
        {
            using Ruleset rules = Ruleset.FromSource("test", "return { id = 'x', land_use_classes = { { id = 'a', group = 'mixed', max_height_m = 20, max_floor_area_ratio = 2, plan = { 'residential', 'industrial_light' } } } }", "x.lua", Clock());
            ZoneRules a = rules.Zones[0];
            Assert.That(a.PlanClasses, Is.EquivalentTo(new[] { LandUse.Residential, LandUse.IndustrialLight }));
            Assert.That(a.Uses.Select(u => u.Use), Is.EquivalentTo(new[] { BuildingUse.Housing, BuildingUse.Shops, BuildingUse.Offices }));
            Assert.That(rules.Construction.BaseDays, Is.EqualTo(120f));
            Assert.That(rules.Construction.Permits, Is.SameAs(BuildingPermitRules.None), "no building_permits: no permit step");
        }

        [Test]
        public void BuildingPermitsAreReadFromTheRuleset()
        {
            const string Zones = "land_use_classes = { { id = 'a', group = 'residential', max_height_m = 10, max_floor_area_ratio = 1 } }";
            using (Ruleset banded = Ruleset.FromSource("test", "return { id = 'x', " + Zones +
                ", building_permits = { days = { { up_to_m2 = 300, days = 120 }, { days = 200 } }, fee_per_m2 = 2.5, min_fee = 50 } }", "x.lua", Clock()))
            {
                BuildingPermitRules p = banded.Construction.Permits;
                Assert.That((p.Days(300), p.Days(301)), Is.EqualTo((120, 200)));
                Assert.That(p.FeeCents(1_000), Is.EqualTo(2_500_00L));
                Assert.That(p.FeeCents(1), Is.EqualTo(50_00L));
            }

            using (Ruleset flat = Ruleset.FromSource("test", "return { id = 'x', " + Zones + ", building_permits = { days = 45 } }", "x.lua", Clock()))
            {
                Assert.That(flat.Construction.Permits.Days(50_000), Is.EqualTo(45));
                Assert.That(flat.Construction.Permits.FeeCents(1_000), Is.EqualTo(0L));
            }

            var e = Assert.Throws<ScriptException>(() => Ruleset.FromSource("test", "return { id = 'x', " + Zones +
                ", building_permits = { days = { { up_to_m2 = 300, days = 120 } } } }", "x.lua", Clock()).Dispose());
            Assert.That(e.Message, Does.Contain("building_permits"));
        }

        [Test]
        public void ShortFormZoneRulesStillWork()
        {
            using Ruleset rules = Ruleset.FromSource("test", "return { id = 'x', land_use_classes = { { id = 'h', group = 'residential', max_height_m = 16, max_floor_area_ratio = 1.6, other_use_share = 0.2, front_setback_m = 3, parking_per_100m2 = 1 } } }", "x.lua", Clock());
            ZoneRules h = rules.Zones[0];
            Assert.That(h.FrontSetback, Is.EqualTo(3f));
            Assert.That(h.MainUse, Is.EqualTo(BuildingUse.Housing));
            Assert.That(h.Uses[0].MinMilli, Is.EqualTo(800));
            Assert.That(h.Share(BuildingUse.Shops)?.MaxMilli, Is.EqualTo(200));
            Assert.That(h.ParkingPer100m2Housing, Is.EqualTo(1f));
            Assert.That(h.MinFrontage, Is.GreaterThan(0f));
            Assert.That(h.Group, Is.EqualTo("residential"));
        }

        // ---------------------------------------------------------------- zoning

        [Test]
        public void ZonesArePaintedOnlyWhereThePlanAllows()
        {
            ZoneCatalog.Set(new[] { Houses(0), Blocks(1) }, null);
            GameSetup.Current = new GameSetup { Mode = GameMode.Scenario };
            using TerrainMap map = FlatMap();
            map.LandUsePlan.Paint(new float2(-200f, 0f), 120f, (byte)LandUse.Residential);
            map.LandUsePlan.Paint(new float2(200f, 0f), 120f, (byte)LandUse.IndustrialHeavy);

            Assert.That(ZoningMap.Paint(map, new float2(0f, 0f), 400f, ZoneCatalog.Find("houses")), Is.GreaterThan(0));
            Assert.That(ZoningMap.ZoneAt(map, new float2(-200f, 0f))?.Id, Is.EqualTo("houses"));
            Assert.That(ZoningMap.ZoneAt(map, new float2(200f, 0f)), Is.Null, "the plan says heavy industry there");
            Assert.That(ZoningMap.ZoneAt(map, new float2(0f, 300f)), Is.Null, "unplanned land cannot be zoned");

            Assert.That(ZoningMap.Paint(map, new float2(-200f, 0f), 30f, null), Is.GreaterThan(0));
            Assert.That(ZoningMap.ZoneAt(map, new float2(-200f, 0f)), Is.Null);
        }

        [Test]
        public void InSandboxUnplannedLandTakesAnyZoneButPlannedLandKeepsItsRule()
        {
            ZoneCatalog.Set(new[] { Houses(0) }, null);
            GameSetup.Current = new GameSetup { Mode = GameMode.Sandbox };
            using TerrainMap map = FlatMap();
            map.LandUsePlan.Paint(new float2(200f, 0f), 120f, (byte)LandUse.IndustrialHeavy);
            ZoneRules houses = ZoneCatalog.Find("houses");

            Assert.That(ZoningMap.Paint(map, new float2(0f, 300f), 60f, houses), Is.GreaterThan(0), "a new map has no plan yet");
            Assert.That(ZoningMap.ZoneAt(map, new float2(0f, 300f))?.Id, Is.EqualTo("houses"));
            Assert.That(ZoningMap.Paint(map, new float2(200f, 0f), 30f, houses), Is.EqualTo(0), "the plan says heavy industry there");
            Assert.That(ZoningMap.Refusal(map, houses, new float2(200f, 0f)), Is.Not.Null);

            GameSetup.Current = new GameSetup { Mode = GameMode.Scenario };
            Assert.That(ZoningMap.Refusal(map, houses, new float2(0f, -300f)), Is.Not.Null, "a scenario zones planned land only");
        }

        [Test]
        public void ThePlanChangesInAGameOnlyThroughPolitics()
        {
            ZoneCatalog.Set(new[] { Houses(0) }, null);
            using TerrainMap map = FlatMap();
            map.LandUsePlan.Paint(float2.zero, 200f, (byte)LandUse.Residential);
            ZoningMap.Paint(map, float2.zero, 100f, ZoneCatalog.Find("houses"));

            Assert.That(LandUsePlanning.Change(map, float2.zero, 50f, LandUse.Commercial, PlanAuthority.ScenarioEditor, isScenarioEditor: false), Is.EqualTo(-1));
            Assert.That((LandUse)map.LandUsePlan.At(float2.zero), Is.EqualTo(LandUse.Residential));

            Assert.That(LandUsePlanning.Change(map, float2.zero, 50f, LandUse.Commercial, PlanAuthority.Politics, isScenarioEditor: false), Is.GreaterThan(0));
            Assert.That((LandUse)map.LandUsePlan.At(float2.zero), Is.EqualTo(LandUse.Commercial));
            Assert.That(ZoningMap.ZoneAt(map, float2.zero), Is.Null, "houses are not allowed on commercial land, so the zoning goes");
            Assert.That(ZoningMap.ZoneAt(map, new float2(80f, 0f))?.Id, Is.EqualTo("houses"), "zoning outside the change stays");

            Assert.That(LandUsePlanning.Change(map, new float2(150f, 0f), 30f, LandUse.Park, PlanAuthority.ScenarioEditor, isScenarioEditor: true), Is.GreaterThan(0));
        }

        [Test]
        public void APlanStrokeKeepsWhatItChangedSoItCanBeUndone()
        {
            ZoneCatalog.Set(new[] { Houses(0) }, null);
            using TerrainMap map = FlatMap();
            map.LandUsePlan.Paint(new float2(-100f, 0f), 60f, (byte)LandUse.Residential);
            var stroke = new[] { new float2(-100f, 0f), new float2(-60f, 0f), new float2(-20f, 0f) };

            List<PlanCell> toChange = LandUsePlanning.CellsToChange(map, stroke, 40f, LandUse.Park);
            Assert.That(toChange.Select(c => c.Cell).Distinct().Count(), Is.EqualTo(toChange.Count), "overlapping circles count each cell once");

            Assert.That(LandUsePlanning.Change(map, stroke, 40f, LandUse.Park, PlanAuthority.Player, isScenarioEditor: false), Is.EqualTo(-1),
                "a player's request is never carried out as it is in a game: politics decides first");
            Assert.That(LandUsePlanning.Change(map, stroke, 40f, LandUse.Park, PlanAuthority.Player, isScenarioEditor: true, new List<PlanCell>()), Is.EqualTo(toChange.Count),
                "in the scenario editor the player is the editor");
            Assert.That((LandUse)map.LandUsePlan.At(new float2(-60f, 0f)), Is.EqualTo(LandUse.Park));

            // Paint again over part of it, keeping what was there, then undo both, newest first.
            using TerrainMap fresh = FlatMap();
            fresh.LandUsePlan.Paint(new float2(-100f, 0f), 60f, (byte)LandUse.Residential);
            var first = new List<PlanCell>();
            var second = new List<PlanCell>();
            Assert.That(LandUsePlanning.Change(fresh, stroke, 40f, LandUse.Park, PlanAuthority.ScenarioEditor, true, first), Is.EqualTo(first.Count));
            Assert.That(LandUsePlanning.Change(fresh, new[] { new float2(-100f, 0f) }, 30f, LandUse.Commercial, PlanAuthority.ScenarioEditor, true, second), Is.GreaterThan(0));
            Assert.That(first.Any(c => c.Use == LandUse.Residential) && first.Any(c => c.Use == LandUse.Unplanned), Is.True, "each cell keeps its own class");

            Assert.That(LandUsePlanning.Restore(fresh, second, PlanAuthority.ScenarioEditor, false), Is.EqualTo(-1), "an undo is a plan change: not outside politics in a game");
            Assert.That(LandUsePlanning.Restore(fresh, second, PlanAuthority.ScenarioEditor, true), Is.EqualTo(second.Count));
            Assert.That((LandUse)fresh.LandUsePlan.At(new float2(-100f, 0f)), Is.EqualTo(LandUse.Park));
            Assert.That(LandUsePlanning.Restore(fresh, first, PlanAuthority.Politics, false), Is.EqualTo(first.Count));
            Assert.That((LandUse)fresh.LandUsePlan.At(new float2(-100f, 0f)), Is.EqualTo(LandUse.Residential));
            Assert.That((LandUse)fresh.LandUsePlan.At(new float2(-20f, 0f)), Is.EqualTo(LandUse.Unplanned));
        }

        // ----------------------------------------------------------------- plots

        static PlotLayout LayOut(TerrainMap map, RoadEdgeList roads, uint seed = 7u)
        {
            var layout = new PlotLayout();
            MapDefinition d = map.Definition;
            layout.Build(roads, p => map.Zoning.At(p), ZoneCatalog.FromValue, null, new float4(d.Min, d.Max), seed);
            return layout;
        }

        static TerrainMap ZonedMap(ZoneRules zone)
        {
            TerrainMap map = FlatMap();
            map.LandUsePlan.Paint(float2.zero, 600f, (byte)LandUse.Residential);
            ZoningMap.Paint(map, float2.zero, 600f, zone);
            return map;
        }

        [Test]
        public void TerracePlotsAreCutToTheHousesSoTheyTouchAndRowsEndWithEndHouses()
        {
            ZoneCatalog.Set(new[] { Blocks(0) }, null);
            using TerrainMap map = ZonedMap(ZoneCatalog.Zones[0]);
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-100f, 10f, 0f), new float3(100f, 10f, 0f));
            var widths = new PlotWidths { Any = new[] { 5.5f }, EndLeft = new[] { 6.5f }, EndRight = new[] { 6.5f } };
            var layout = new PlotLayout();
            MapDefinition d = map.Definition;
            layout.Build(roads, p => map.Zoning.At(p), ZoneCatalog.FromValue, null, new float4(d.Min, d.Max), 7u, _ => widths);

            foreach (float side in new[] { 1f, -1f })
            {
                List<Plot> row = layout.Plots.Where(p => math.sign(p.Area.Centre.y) == side).OrderBy(p => p.Area.Centre.x).ToList();
                Assert.That(row.Count, Is.GreaterThan(20));
                for (int i = 1; i < row.Count; i++)
                {
                    float gap = (row[i].Area.Centre.x - row[i].Frontage * 0.5f) - (row[i - 1].Area.Centre.x + row[i - 1].Frontage * 0.5f);
                    Assert.That(gap, Is.EqualTo(0f).Within(0.02f), "terrace plots touch");
                }

                for (int i = 1; i + 1 < row.Count; i++)
                {
                    Assert.That(row[i].Frontage, Is.EqualTo(5.5f).Within(0.01f), "a house's own width, under the zone's 12 m minimum");
                    Assert.That(row[i].Ends, Is.EqualTo(PlotEnds.None), "neighbours on both sides");
                }

                Assert.That(row[0].Frontage, Is.EqualTo(6.5f).Within(0.01f), "the row starts with an end house");
                Assert.That(row[row.Count - 1].Frontage, Is.EqualTo(6.5f).Within(0.01f), "and ends with one");
                // Seen from the street, north of the road (facing south) west is on the left.
                PlotEnds west = side > 0 ? PlotEnds.OpenLeft : PlotEnds.OpenRight, east = side > 0 ? PlotEnds.OpenRight : PlotEnds.OpenLeft;
                Assert.That(row[0].Ends & (west | east), Is.EqualTo(west), "open on its outer side only");
                Assert.That(row[row.Count - 1].Ends & (west | east), Is.EqualTo(east));
            }
        }

        [Test]
        public void PlotsBesideACrossStreetAreCornerPlots()
        {
            ZoneCatalog.Set(new[] { Blocks(0) }, null);
            using TerrainMap map = ZonedMap(ZoneCatalog.Zones[0]);
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-150f, 10f, 0f), new float3(150f, 10f, 0f));
            roads.AddStraight(new float3(0f, 10f, -150f), new float3(0f, 10f, 150f));
            PlotLayout layout = LayOut(map, roads);

            List<Plot> corners = layout.Plots.Where(p => (p.Ends & (PlotEnds.CornerLeft | PlotEnds.CornerRight)) != 0).ToList();
            Assert.That(corners.Count, Is.GreaterThanOrEqualTo(4), "plots at the crossing");
            foreach (Plot p in corners)
            {
                Assert.That(math.min(math.abs(p.Area.Centre.x), math.abs(p.Area.Centre.y)), Is.LessThan(30f), "only beside the other street");
                bool left = (p.Ends & PlotEnds.CornerLeft) != 0;
                Assert.That(p.Ends & (left ? PlotEnds.OpenLeft : PlotEnds.OpenRight), Is.Not.EqualTo(PlotEnds.None), "a corner is an open side");
            }

            Assert.That(layout.Plots.Any(p => p.Ends == PlotEnds.None), Is.True, "the plots between are not");
        }

        [Test]
        public void ModelsGoWhereInARowTheyWereMadeFor()
        {
            Assert.That(PackBuildings.Rank("", PlotEnds.None, attached: true), Is.EqualTo(1), "anywhere");
            Assert.That(PackBuildings.Rank("middle", PlotEnds.None, true), Is.EqualTo(0), "between neighbours");
            Assert.That(PackBuildings.Rank("middle", PlotEnds.OpenLeft, true), Is.EqualTo(2), "a party wall showing: only if nothing else");
            Assert.That(PackBuildings.Rank("end-left", PlotEnds.OpenLeft, true), Is.EqualTo(0));
            Assert.That(PackBuildings.Rank("end-left", PlotEnds.OpenRight, true), Is.EqualTo(-1), "its gable would face the neighbour");
            Assert.That(PackBuildings.Rank("corner-right", PlotEnds.OpenRight | PlotEnds.CornerRight, true), Is.EqualTo(0));
            Assert.That(PackBuildings.Rank("corner-right", PlotEnds.OpenRight, true), Is.EqualTo(-1), "an end without a street");
            Assert.That(PackBuildings.Rank("end-left", PlotEnds.OpenLeft, attached: false), Is.EqualTo(-1), "detached zones take free-standing models only");
            Assert.That(PackBuildings.Rank("", PlotEnds.OpenLeft, attached: false), Is.EqualTo(1));
        }

        [Test]
        public void PlotsLineBothSidesOfAStraightRoad()
        {
            ZoneCatalog.Set(new[] { Houses(0) }, null);
            using TerrainMap map = ZonedMap(ZoneCatalog.Zones[0]);
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));

            PlotLayout layout = LayOut(map, roads);
            List<Plot> plots = layout.Plots.ToList();
            int north = plots.Count(p => p.Area.Centre.y > 0f), south = plots.Count(p => p.Area.Centre.y < 0f);
            Assert.That(north, Is.GreaterThanOrEqualTo(18), "about 400 m / 16 m per side");
            Assert.That(south, Is.GreaterThanOrEqualTo(18));
            foreach (Plot p in plots)
            {
                Assert.That(p.Frontage, Is.InRange(12f, 20f));
                Assert.That(p.Depth, Is.InRange(25f, 40f));
                // Faces the road: the street side is at the pavement's edge.
                Assert.That(math.abs(p.FrontMiddle.y), Is.EqualTo(RoadSpec.HalfWidth).Within(0.01f));
                Assert.That(math.dot(p.Area.Forward, -math.sign(p.Area.Centre.y) * new float2(0f, 1f)), Is.EqualTo(1f).Within(1e-4f));
            }

            for (int i = 0; i < plots.Count; i++)
            {
                for (int j = i + 1; j < plots.Count; j++)
                {
                    Assert.That(Rect2.Overlap(plots[i].Area, plots[j].Area), Is.False, $"plots {i} and {j} overlap");
                }
            }

            // Same seed, same plots.
            List<Plot> again = LayOut(map, roads).Plots.ToList();
            Assert.That(again.Select(p => p.Key), Is.EqualTo(plots.Select(p => p.Key)));
            Assert.That(again.Select(p => p.Area.Centre), Is.EqualTo(plots.Select(p => p.Area.Centre)));
        }

        [Test]
        public void PlotsKeepClearOfCrossingRoadsAndUnzonedLand()
        {
            ZoneCatalog.Set(new[] { Houses(0) }, null);
            using TerrainMap map = FlatMap();
            map.LandUsePlan.Paint(float2.zero, 600f, (byte)LandUse.Residential);
            ZoningMap.Paint(map, new float2(-150f, 0f), 150f, ZoneCatalog.Zones[0]);

            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-300f, 10f, 0f), new float3(300f, 10f, 0f));
            roads.AddStraight(new float3(-150f, 10f, -300f), new float3(-150f, 10f, 300f));

            PlotLayout layout = LayOut(map, roads);
            Assert.That(layout.Plots.Count, Is.GreaterThan(10));
            foreach (Plot p in layout.Plots)
            {
                Assert.That(Rect2.Overlap(p.Area, new Rect2(new float2(-150f, 0f), new float2(0f, 1f), new float2(RoadSpec.HalfWidth - 0.3f, 300f))), Is.False, "a plot covers the crossing road");
                Assert.That(math.distance(p.Area.Centre, new float2(-150f, 0f)), Is.LessThan(160f), "plots stay on zoned land");
            }
        }

        struct Span4
        {
            public float2[] Points;
        }

        static Span4 Corners(Rect2 r)
        {
            var points = new float2[4];
            r.Corners(points);
            return new Span4 { Points = points };
        }

        // ------------------------------------------------------------- buildings

        static Plot PlotOf(float frontage, float depth, byte zone) => new Plot
        {
            Area = new Rect2(new float2(0f, -depth * 0.5f), new float2(0f, 1f), new float2(frontage * 0.5f, depth * 0.5f)),
            Zone = zone,
            Key = 99,
        };

        [Test]
        public void HousesFollowTheirZoneRules()
        {
            ZoneRules zone = Houses();
            var construction = new ConstructionRules();
            for (uint seed = 1; seed < 40; seed++)
            {
                var random = new Unity.Mathematics.Random(seed);
                Plot plot = PlotOf(16f, 32f, 1);
                Assert.That(BuildingGenerator.TryGenerate(plot, zone, construction, ref random, out Building b), Is.True);

                Assert.That(b.Height, Is.LessThanOrEqualTo(zone.MaxHeight + 1e-3f));
                Assert.That(b.FloorArea, Is.LessThanOrEqualTo(zone.MaxFloorAreaRatio * plot.Area.Area + 0.5f));
                Assert.That(b.Footprint.Area, Is.LessThanOrEqualTo(zone.MaxSiteCoverage * plot.Area.Area + 0.5f));
                Assert.That(b.BasementLevels, Is.GreaterThanOrEqualTo(1), "every building has a basement");
                Assert.That(b.ParkingSurface + b.ParkingUnderground, Is.GreaterThanOrEqualTo(b.ParkingRequired));
                Assert.That(b.HousingArea / b.FloorArea, Is.GreaterThanOrEqualTo(0.85f - 1e-3f));
                Assert.That(b.ShopsArea / b.FloorArea, Is.LessThanOrEqualTo(0.15f + 1e-3f));
                Assert.That(b.Homes, Is.EqualTo(1));
                Assert.That(b.Floors, Is.InRange(1, 3));

                // Inside the setbacks.
                Span4 corners = Corners(b.Footprint);
                foreach (float2 c in corners.Points)
                {
                    Assert.That(c.y, Is.LessThanOrEqualTo(-zone.FrontSetback + 0.01f));
                    Assert.That(c.y, Is.GreaterThanOrEqualTo(-32f + zone.RearSetback - 0.01f));
                    Assert.That(math.abs(c.x), Is.LessThanOrEqualTo(8f - zone.SideSetback + 0.01f));
                }

                // About half a year to most of a year.
                Assert.That(b.BuildDays, Is.InRange(150, 330));
            }
        }

        [Test]
        public void BlocksMixUsesAndDigForParking()
        {
            ZoneRules zone = Blocks();
            var construction = new ConstructionRules();
            int mixed = 0, deep = 0, withHomes = 0;
            for (uint seed = 1; seed < 40; seed++)
            {
                var random = new Unity.Mathematics.Random(seed);
                Plot plot = PlotOf(20f, 30f, 2);
                Assert.That(BuildingGenerator.TryGenerate(plot, zone, construction, ref random, out Building b), Is.True);
                Assert.That(b.Height, Is.LessThanOrEqualTo(35f + 1e-3f));
                Assert.That(b.FloorArea, Is.LessThanOrEqualTo(3f * 600f + 0.5f));
                Assert.That(b.HousingArea / b.FloorArea, Is.LessThanOrEqualTo(0.9f + 1e-3f), "a share of the block is not homes");
                Assert.That(b.ParkingSurface + b.ParkingUnderground, Is.GreaterThanOrEqualTo(b.ParkingRequired));
                Assert.That(b.BasementLevels, Is.InRange(1, BuildingGenerator.MaxBasementLevels));
                Assert.That(b.Jobs, Is.GreaterThan(0), "at least a tenth of the block is not homes");
                if (b.Homes > 0) withHomes++;
                Assert.That(b.Roof, Is.EqualTo(RoofKind.Flat));
                if (b.ShopsArea > 0f && b.OfficesArea > 0f) mixed++;
                if (b.BasementLevels > 1) deep++;
                // The best part of a year to three years.
                Assert.That(b.BuildDays, Is.InRange(250, 1100));
            }

            Assert.That(mixed, Is.GreaterThan(0));
            Assert.That(withHomes, Is.GreaterThan(20));
            Assert.That(deep, Is.GreaterThan(0), "parking for tens of flats needs more than one basement level");
        }

        [Test]
        public void SomeBuildingsAreLShapedWithTheirNumbersScaled()
        {
            ZoneRules zone = Blocks();
            var construction = new ConstructionRules();
            int shaped = 0;
            for (uint seed = 1; seed < 60; seed++)
            {
                var random = new Unity.Mathematics.Random(seed);
                Plot plot = PlotOf(20f, 30f, 2);
                Assert.That(BuildingGenerator.TryGenerate(plot, zone, construction, ref random, out Building b), Is.True);
                Building before = b;
                FootprintOutline outline = BuildingGenerator.Shape(ref b, plot, zone, construction);
                if (outline == null)
                {
                    Assert.That(b.FloorArea, Is.EqualTo(before.FloorArea), "a rectangle stays as it was");
                    continue;
                }

                shaped++;
                Assert.That(outline.HasHoles, Is.False, "no room for a courtyard on this plot");
                Assert.That(outline.Area, Is.LessThan(before.Footprint.Area));
                Assert.That(b.FloorArea, Is.EqualTo(before.FloorArea * outline.Area / before.Footprint.Area).Within(0.5f));
                Assert.That(b.ParkingSurface + b.ParkingUnderground, Is.GreaterThanOrEqualTo(b.ParkingRequired));
                Assert.That(b.BasementArea, Is.EqualTo(outline.Area * b.BasementLevels).Within(0.5f));
                float[] ring = outline.Ring(0);
                for (int i = 0; i + 1 < ring.Length; i += 2)
                {
                    Assert.That(b.Footprint.Contains(new float2(ring[i], ring[i + 1]), 0.01f), Is.True, "the outline stays in its footprint");
                }

                // The same building gets the same shape every time.
                FootprintOutline again = BuildingGenerator.Shape(ref before, plot, zone, construction);
                Assert.That(again.Area, Is.EqualTo(outline.Area));
            }

            Assert.That(shaped, Is.InRange(5, 40), "about a third are Ls");
        }

        [Test]
        public void BigBlocksOnDeepPlotsGoRoundACourtyard()
        {
            ZoneRules zone = Blocks();
            var construction = new ConstructionRules();
            int yards = 0;
            for (uint seed = 1; seed < 40; seed++)
            {
                var random = new Unity.Mathematics.Random(seed);
                Plot plot = PlotOf(50f, 50f, 2);
                if (!BuildingGenerator.TryGenerate(plot, zone, construction, ref random, out Building b)) continue;
                FootprintOutline outline = BuildingGenerator.Shape(ref b, plot, zone, construction);
                if (outline == null || !outline.HasHoles) continue;
                yards++;
                Assert.That(outline.Contains(b.Footprint.Centre.x, b.Footprint.Centre.y), Is.False, "the yard is open");
                Assert.That(b.Footprint.HalfSize.y * 2f, Is.EqualTo(50f - zone.FrontSetback - zone.RearSetback).Within(0.01f), "back to the rear setback");
                Assert.That(outline.Area, Is.LessThanOrEqualTo(zone.MaxSiteCoverage * plot.Area.Area + 0.5f));
                Assert.That(b.FloorArea, Is.LessThanOrEqualTo(zone.MaxFloorAreaRatio * plot.Area.Area + 0.5f));
                Assert.That(b.ParkingSurface + b.ParkingUnderground, Is.GreaterThanOrEqualTo(b.ParkingRequired));
            }

            Assert.That(yards, Is.GreaterThan(0));
        }

        [Test]
        public void OutlinesAreSavedWithTheirBuildings()
        {
            FootprintOutline yard = FootprintOutline.Courtyard(100f, 50f, 0f, 1f, 20f, 15f, 8f, 5f);
            List<Core.Saving.SaveChunk> chunks;
            using (var a = new World("Zoning test"))
            {
                EntityManager em = a.EntityManager;
                Entity plain = em.CreateEntity(typeof(Building));
                em.SetComponentData(plain, new Building { Footprint = new Rect2(new float2(0f, 0f), new float2(0f, 1f), new float2(5f, 5f)), Floors = 1 });
                Entity shaped = em.CreateEntity(typeof(Building));
                em.SetComponentData(shaped, new Building { Footprint = new Rect2(new float2(100f, 50f), new float2(0f, 1f), new float2(20f, 15f)), Floors = 4 });
                BuildingOutlines.Attach(em, shaped, yard);
                chunks = Core.Saving.WorldSaver.Capture(em, new Core.Saving.SaveSection[] { new BuildingSaveSection() }, new List<string>());
            }

            using var b = new World("Zoning test");
            Core.Saving.WorldSaver.Restore(b.EntityManager, chunks, new Core.Saving.SaveSection[] { new BuildingSaveSection() }, new List<string>());
            using EntityQuery query = b.EntityManager.CreateEntityQuery(typeof(Building));
            using NativeArray<Entity> loaded = query.ToEntityArray(Allocator.Temp);
            Assert.That(loaded.Length, Is.EqualTo(2));
            int withOutline = 0;
            foreach (Entity e in loaded)
            {
                FootprintOutline outline = BuildingOutlines.Of(b.EntityManager, e);
                if (outline == null) continue;
                withOutline++;
                Assert.That(outline.RingCount, Is.EqualTo(2));
                Assert.That(outline.IsHole(1), Is.True);
                Assert.That(outline.Area, Is.EqualTo(yard.Area));
            }

            Assert.That(withOutline, Is.EqualTo(1), "a rectangle has no outline");
        }

        [Test]
        public void NothingIsBuiltWhereTheZoneForbidsIt()
        {
            var random = new Unity.Mathematics.Random(3);
            var reserve = new ZoneRules { Id = "reserve", PlanClasses = new[] { LandUse.Protected } };
            Assert.That(BuildingGenerator.TryGenerate(PlotOf(30f, 30f, 1), reserve, new ConstructionRules(), ref random, out _), Is.False);
            Assert.That(BuildingGenerator.TryGenerate(PlotOf(8f, 12f, 1), Houses(), new ConstructionRules(), ref random, out _), Is.False, "too small after setbacks");
        }

        // ------------------------------------------------------------ simulation

        [Test]
        public void AreaCommandsFillABlockZoneAStripAndARectangle()
        {
            using var world = new World("Zoning areas");
            EntityManager em = world.EntityManager;
            ZoneCatalog.Set(new[] { Houses(0) }, new ConstructionRules());
            TerrainMap map = FlatMap();
            map.LandUsePlan.Paint(float2.zero, 900f, (byte)LandUse.Residential);
            MapSession.Open(map, "test");
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-80f, 10f, -80f), new float3(80f, 10f, -80f));
            roads.AddStraight(new float3(80f, 10f, -80f), new float3(80f, 10f, 80f));
            roads.AddStraight(new float3(80f, 10f, 80f), new float3(-80f, 10f, 80f));
            roads.AddStraight(new float3(-80f, 10f, 80f), new float3(-80f, 10f, -80f));
            PlotService.RoadsOverride = roads;
            byte houses = 1;
            var zone = ZoneCatalog.Find("houses");

            // The scenario editor's flag: the test map has no territory to govern.
            var fill = new ZoneAreaCommand(ZoneShape.Fill, float2.zero, float2.zero, 40f, zone.Id, true);
            Assert.That(fill.Validate(), Is.Null);
            fill.Apply(em, 0);
            Assert.That(fill.Reason, Is.Null);
            Assert.That(fill.CellsChanged, Is.GreaterThan(300), "a 160 m block of 8 m cells");
            Assert.That(map.Zoning.At(new float2(64f, -64f)), Is.EqualTo(houses));
            Assert.That(map.Zoning.At(new float2(120f, 0f)), Is.EqualTo(ZoningMap.NotZoned), "nothing across the road");

            var outside = new ZoneAreaCommand(ZoneShape.Fill, new float2(300f, 300f), float2.zero, 40f, zone.Id, true);
            outside.Apply(em, 0);
            Assert.That(outside.CellsChanged, Is.EqualTo(0));
            Assert.That(outside.Reason, Is.Not.Null, "land that is not closed in says so");

            var strip = new ZoneAreaCommand(ZoneShape.Strip, new float2(100f, 0f), float2.zero, 24f, zone.Id, true);
            strip.Apply(em, 0);
            Assert.That(strip.CellsChanged, Is.GreaterThan(0));
            Assert.That(map.Zoning.At(new float2(104f, 0f)), Is.EqualTo(houses), "the side clicked");
            Assert.That(map.Zoning.At(new float2(144f, 0f)), Is.EqualTo(ZoningMap.NotZoned), "no deeper than asked");

            var erase = new ZoneAreaCommand(ZoneShape.Rectangle, new float2(-90f, -90f), new float2(0f, 90f), 40f, null, true);
            erase.Apply(em, 0);
            Assert.That(erase.CellsChanged, Is.GreaterThan(0));
            Assert.That(map.Zoning.At(new float2(-40f, 0f)), Is.EqualTo(ZoningMap.NotZoned));
            Assert.That(map.Zoning.At(new float2(40f, 0f)), Is.EqualTo(houses));

            Assert.That(new ZoneAreaCommand(ZoneShape.Brush, float2.zero, float2.zero, 40f, null, true).Validate(), Is.Not.Null);
        }

        [Test]
        public void PlacingIsInstantAndBuildingTakesRealTime()
        {
            using var world = new World("Zoning test");
            EntityManager em = world.EntityManager;
            ZoneCatalog.Set(new[] { Houses(0) }, new ConstructionRules());
            MapSession.Open(ZonedMap(ZoneCatalog.Zones[0]), "test");
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
            PlotService.RoadsOverride = roads;

            SystemHandle clockSystem = world.CreateSystem<SimClockSystem>();
            var apply = world.CreateSystemManaged<ApplyCommandsSystem>();
            var construction = world.CreateSystemManaged<ConstructionSystem>();
            using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));

            PlotLayout layout = PlotService.Get(em, MapSession.Current);
            Plot target = layout.Plots[0];
            var place = new PlaceBuildingCommand(target.Area.Centre);
            CommandQueue.Enqueue(place);
            apply.Update();
            Assert.That(place.Placed, Is.Not.EqualTo(Entity.Null));
            Assert.That(em.HasComponent<UnderConstruction>(place.Placed), Is.True);
            Building b = em.GetComponentData<Building>(place.Placed);
            Assert.That(b.GroundLevel, Is.EqualTo(10f).Within(0.01f));

            // The plot is now taken: placing again there does nothing.
            var again = new PlaceBuildingCommand(target.Area.Centre);
            CommandQueue.Enqueue(again);
            apply.Update();
            Assert.That(again.Placed, Is.EqualTo(Entity.Null));
            Assert.That(PlotService.Get(em, MapSession.Current).PlotAt(target.Area.Centre), Is.LessThan(PlotService.OccupiedCount));

            // Jump the calendar to the day before the end, then past it.
            UnderConstruction site = em.GetComponentData<UnderConstruction>(place.Placed);
            SetCalendar(clockQuery, em, site.EndMs - GameCalendar.MsPerDay);
            construction.Update();
            Assert.That(em.HasComponent<UnderConstruction>(place.Placed), Is.True);
            Assert.That(site.Progress(site.EndMs - GameCalendar.MsPerDay), Is.InRange(0.98f, 1f));

            SetCalendar(clockQuery, em, site.EndMs);
            construction.Update();
            Assert.That(em.HasComponent<UnderConstruction>(place.Placed), Is.False, "finished");
            clockSystem.Update(world.Unmanaged);

            // Demolition is ordered at once and takes real time too; the plot stays taken until the site is clear.
            var demolish = new DemolishBuildingCommand(target.Area.Centre);
            CommandQueue.Enqueue(demolish);
            apply.Update();
            Assert.That(demolish.Removed, Is.True);
            Assert.That(em.Exists(place.Placed), Is.True);
            Assert.That(em.HasComponent<UnderDemolition>(place.Placed), Is.True);
            UnderDemolition work = em.GetComponentData<UnderDemolition>(place.Placed);
            long days = (work.EndMs - work.StartMs) / GameCalendar.MsPerDay;
            Assert.That(days, Is.EqualTo(ZoneCatalog.Construction.DemolitionDays(b.Floors, b.BasementLevels, b.FloorArea + b.BasementArea)));
            Assert.That(days, Is.InRange(7, 60), "a house comes down in weeks, not at once");
            Assert.That(work.StandingHeight, Is.EqualTo(b.WallHeight).Within(0.01f));

            var twice = new DemolishBuildingCommand(target.Area.Centre);
            CommandQueue.Enqueue(twice);
            apply.Update();
            Assert.That(twice.Removed, Is.False, "already coming down");

            SetCalendar(clockQuery, em, work.EndMs - GameCalendar.MsPerDay);
            construction.Update();
            Assert.That(em.Exists(place.Placed), Is.True);
            SetCalendar(clockQuery, em, work.EndMs);
            construction.Update();
            Assert.That(em.Exists(place.Placed), Is.False, "site cleared, plot free");
        }

        [Test]
        public void APartBuiltSiteIsClearedQuickerThanAFinishedBuildingComesDown()
        {
            GameSetup.Current = new GameSetup();
            using var world = new World("Zoning test");
            EntityManager em = world.EntityManager;
            ZoneCatalog.Set(new[] { Houses(0) }, new ConstructionRules());
            MapSession.Open(ZonedMap(ZoneCatalog.Zones[0]), "test");
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
            PlotService.RoadsOverride = roads;
            world.CreateSystem<SimClockSystem>();
            using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
            SimClock clock = clockQuery.GetSingleton<SimClock>();

            PlotLayout layout = PlotService.Get(em, MapSession.Current);
            Entity site = BuildingPlacement.Place(em, layout.Plots[0], clock, MapSession.Current);
            Assert.That(site, Is.Not.EqualTo(Entity.Null));
            Building b = em.GetComponentData<Building>(site);
            Assert.That(BuildingPlacement.Demolish(em, b.Plot.Centre), Is.True);
            Assert.That(em.HasComponent<UnderConstruction>(site), Is.False);
            UnderDemolition work = em.GetComponentData<UnderDemolition>(site);
            Assert.That(work.StandingHeight, Is.EqualTo(0f), "nothing stood yet");
            long days = (work.EndMs - work.StartMs) / GameCalendar.MsPerDay;
            Assert.That(days, Is.LessThan(ZoneCatalog.Construction.DemolitionDays(b.Floors, b.BasementLevels, b.FloorArea + b.BasementArea)));
            Assert.That(days, Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public void BuildingsGrowOnlyUnderTheHeightLimits()
        {
            // Issue #119: a protected view whose sight line passes 18 m over the flat ground (10 m) of the whole zone.
            using var world = new World("Zoning test");
            EntityManager em = world.EntityManager;
            ZoneCatalog.Set(new[] { Blocks(0) }, new ConstructionRules());
            MapSession.Open(ZonedMap(ZoneCatalog.Zones[0]), "test");
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
            PlotService.RoadsOverride = roads;
            world.CreateSystem<SimClockSystem>();
            using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
            SimClock clock = clockQuery.GetSingleton<SimClock>();
            Core.Terrain.Layers.HeightLimitSet limits = MapSession.Current.HeightLimits;
            int view = limits.AddView("test", -600f, 0f, 28f, 600f, 0f, 28f, 500f, 500f);

            PlotLayout layout = PlotService.Get(em, MapSession.Current);
            Assert.That(layout.Plots.Count, Is.GreaterThan(1));
            Entity site = BuildingPlacement.Place(em, layout.Plots[0], clock, MapSession.Current);
            Assert.That(site, Is.Not.EqualTo(Entity.Null), "18 m is room enough for a block");
            Building b = em.GetComponentData<Building>(site);
            Assert.That(b.GroundLevel + b.Height, Is.LessThanOrEqualTo(28f + Core.Terrain.Layers.HeightLimits.Tolerance), "under the sight line, not the zone's 35 m");

            // A limit a metre over the ground leaves no room for anything.
            limits.RemoveView(view);
            limits.AddView("low", -600f, 0f, 11f, 600f, 0f, 11f, 500f, 500f);
            Assert.That(BuildingPlacement.Place(em, layout.Plots[1], clock, MapSession.Current), Is.EqualTo(Entity.Null));
        }

        [Test]
        public void TheInstantConstructionCheatBuildsAndDemolishesAtOnce()
        {
            using var world = new World("Zoning test");
            EntityManager em = world.EntityManager;
            ZoneCatalog.Set(new[] { Houses(0) }, new ConstructionRules());
            MapSession.Open(ZonedMap(ZoneCatalog.Zones[0]), "test");
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
            PlotService.RoadsOverride = roads;
            world.CreateSystem<SimClockSystem>();
            using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
            SimClock clock = clockQuery.GetSingleton<SimClock>();
            GameSetup saved = GameSetup.Current;
            try
            {
                GameSetup.Current = new GameSetup { Cheats = Cheats.InstantConstruction };
                PlotLayout layout = PlotService.Get(em, MapSession.Current);
                Entity e = BuildingPlacement.Place(em, layout.Plots[0], clock, MapSession.Current);
                UnderConstruction site = em.GetComponentData<UnderConstruction>(e);
                Assert.That(site.EndMs, Is.EqualTo(site.StartMs), "finishes on the next check");
                Assert.That(BuildingPlacement.Demolish(em, em.GetComponentData<Building>(e).Plot.Centre), Is.True);
                Assert.That(em.Exists(e), Is.False, "gone at once");
            }
            finally
            {
                GameSetup.Current = saved;
            }
        }

        [Test]
        public void FirmsFindFinishedPremisesInTheRightZone()
        {
            using var world = new World("Zoning test");
            EntityManager em = world.EntityManager;
            ZoneCatalog.Set(new[] { Blocks(0) }, new ConstructionRules());
            MapSession.Open(ZonedMap(ZoneCatalog.Zones[0]), "test");
            var roads = new RoadEdgeList();
            roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
            PlotService.RoadsOverride = roads;
            world.CreateSystem<SimClockSystem>();
            using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
            SimClock clock = clockQuery.GetSingleton<SimClock>();

            PlotLayout layout = PlotService.Get(em, MapSession.Current);
            var placed = new List<Entity>();
            for (int i = 0; i < 6; i++) placed.Add(BuildingPlacement.Place(em, layout.Plots[i], clock, MapSession.Current));
            var sites = new FirmSites(em);
            Assert.That(sites.TryFindSite("commercial", 0, 10, null, new MapPoint(0, 0), out _), Is.False, "building sites cannot take firms yet");

            foreach (Entity e in placed) if (e != Entity.Null) em.RemoveComponent<UnderConstruction>(e);
            Assert.That(sites.TryFindSite("commercial", 0, 10, null, new MapPoint(0, 0), out FirmSite site), Is.True, "a town centre has shops and offices");
            Assert.That(site.FloorAreaM2, Is.GreaterThanOrEqualTo(10));
            Assert.That(site.MonthlyRentCents, Is.GreaterThan(0));
            Assert.That(site.LandUse, Is.EqualTo("mixed"));
            Assert.That(sites.TryFindSite("industrial", 0, 10, null, new MapPoint(0, 0), out _), Is.False);
            Assert.That(sites.TryFindSite("commercial", 2, 10, null, new MapPoint(0, 0), out _), Is.False, "no polluting firms in a town centre");
            Assert.That(sites.TryFindSite("commercial", 0, 10, "aggregates", new MapPoint(0, 0), out _), Is.False);

            sites.Occupy(site.Id, 42);
            Assert.That(sites.TryFindSite("commercial", 0, 10, null, new MapPoint(0, 0), out FirmSite other), Is.True);
            Assert.That(other.Id, Is.Not.EqualTo(site.Id), "an occupied site is not offered again");
            Assert.That(sites.TryGetSite(site.Id, out FirmSite again) && again.Position.Equals(site.Position), Is.True);
            sites.Vacate(site.Id);
        }

        static void SetCalendar(EntityQuery clockQuery, EntityManager em, long ms)
        {
            Entity e = clockQuery.GetSingletonEntity();
            SimClock c = em.GetComponentData<SimClock>(e);
            c.PreviousCalendarMs = ms - GameCalendar.MsPerDay;
            c.CalendarMs = ms;
            em.SetComponentData(e, c);
        }

        [Test]
        public void DevelopersBuildOnZonedPlotsTheSameWayEveryTime()
        {
            int[] Run()
            {
                using var world = new World("Zoning test");
                EntityManager em = world.EntityManager;
                ZoneCatalog.Set(new[] { Houses(0) }, new ConstructionRules());
                MapSession.Open(ZonedMap(ZoneCatalog.Zones[0]), "test");
                var roads = new RoadEdgeList();
                roads.AddStraight(new float3(-200f, 10f, 0f), new float3(200f, 10f, 0f));
                PlotService.Clear();
                PlotService.RoadsOverride = roads;
                world.CreateSystem<SimClockSystem>();
                using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
                SimClock clock = clockQuery.GetSingleton<SimClock>();
                var started = new List<int>();
                for (int day = 0; day < 30; day++)
                {
                    clock.Tick += 1000;
                    started.Add(DevelopmentSystem.Run(em, clock, MapSession.Current));
                }

                using EntityQuery buildings = em.CreateEntityQuery(typeof(Building));
                started.Add(buildings.CalculateEntityCount());
                return started.ToArray();
            }

            int[] first = Run();
            int[] second = Run();
            Assert.That(first.Last(), Is.GreaterThan(0));
            Assert.That(second, Is.EqualTo(first));
        }
    }
}
