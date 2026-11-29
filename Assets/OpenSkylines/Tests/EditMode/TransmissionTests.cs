using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>The national grid's voltages (issue #249): 150, 220 and 400 kV lines and substations.</summary>
    public class TransmissionTests
    {
        [Test]
        public void TheGridHasLinesAt150220And400Kv()
        {
            foreach (ushort kv in new[] { Transmission.Kv150, Transmission.Kv220, Transmission.Kv400 })
            {
                LineType[] lines = UtilityCatalog.Lines.Where(l => l.Kind == UtilityKind.Power && l.Rating == kv).ToArray();
                Assert.That(lines.Any(l => l.Overhead), Is.True, $"an overhead line at {UtilityCatalog.Voltage(kv)}");
                foreach (LineType l in lines)
                {
                    Assert.That(l.Layer, Is.EqualTo(UtilityLayer.PowerTransmission), l.Id);
                    Assert.That(l.ServiceConnections, Is.False, $"{l.Id}: only substations take power off it");
                    Assert.That(l.CostCentsPerKm, Is.GreaterThan(0), l.Id);
                }
            }

            Assert.That(UtilityCatalog.Voltage(Transmission.Kv400), Is.EqualTo("400 kV"));
            long Overhead(ushort kv) => UtilityCatalog.Lines.First(l => l.Kind == UtilityKind.Power && l.Overhead && l.Rating == kv).Capacity;
            Assert.That(Overhead(Transmission.HighVoltage), Is.LessThan(Overhead(Transmission.Kv150)));
            Assert.That(Overhead(Transmission.Kv150), Is.LessThan(Overhead(Transmission.Kv220)));
            Assert.That(Overhead(Transmission.Kv220), Is.LessThan(Overhead(Transmission.Kv400)));
        }

        [Test]
        public void SubstationsJoinTwoLevelsThatLinesExistFor()
        {
            ushort[] lineRatings = UtilityCatalog.Lines.Where(l => l.Kind == UtilityKind.Power).Select(l => l.Rating).Distinct().ToArray();
            foreach (string id in new[] { "power.substation_150", "power.substation_220", "power.substation_400", "power.substation_400_220", "power.substation_400_150" })
            {
                FacilityType f = UtilityCatalog.Facility(id);
                Assert.That(f, Is.Not.Null, id);
                Assert.That(f.Role, Is.EqualTo(FacilityRole.Transformer), id);
                Assert.That(f.Layer, Is.EqualTo(UtilityLayer.PowerTransmission), id);
                Assert.That(f.Rating, Is.GreaterThan(f.LowRating), id);
                Assert.That(lineRatings, Has.Member(f.Rating), $"{id}: lines at its high side");
                Assert.That(lineRatings, Has.Member(f.LowRating), $"{id}: lines at its low side");
                Assert.That(f.CostCents, Is.GreaterThan(0), id);
            }

            foreach (string id in new[] { "power.grid_150", "power.grid_220", "power.grid_400" })
            {
                FacilityType f = UtilityCatalog.Facility(id);
                Assert.That(f.Role, Is.EqualTo(FacilityRole.OutsideConnection), id);
                Assert.That(lineRatings, Has.Member(f.Rating), id);
                Assert.That(UtilityCosts.SupplyLayer(f), Is.EqualTo(UtilityLayer.PowerHighVoltage), $"{id}: what it brings in reaches the town at 60 kV");
            }
        }

        [Test]
        public void PowerCrossesFrom400KvTo60KvThroughTheSubstation()
        {
            FacilityType sub = UtilityCatalog.Facility("power.substation_400");
            LineType vhv = UtilityCatalog.Line("power.vhv_400_overhead");
            LineType hv = UtilityCatalog.Line("power.hv_overhead");
            var g = new UtilityGraph(UtilityKind.Power);
            int grid = g.AddNode(0), high = g.AddNode(0), low = g.AddNode(0), town = g.AddNode(0);
            g.AddSource(grid, 1_500_000_000);
            g.AddLine(grid, high, vhv.Capacity, 20_000, vhv.LossMmPerKmAtCapacity);
            int t = g.AddTransformer(high, low, sub.Capacity);
            g.AddLine(low, town, hv.Capacity, 5_000, hv.LossMmPerKmAtCapacity);
            int c = g.AddConsumer(town, 50_000_000);

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.Consumer[c], Is.EqualTo(PowerService.On));
            Assert.That(r.LinkFlow[t], Is.EqualTo(50_000_000));

            // Past the substation's rating, it trips and the town goes dark.
            var g2 = new UtilityGraph(UtilityKind.Power);
            int a = g2.AddNode(0), b = g2.AddNode(0), d = g2.AddNode(0);
            g2.AddSource(a, 1_500_000_000);
            g2.AddLine(a, b, vhv.Capacity, 1_000, vhv.LossMmPerKmAtCapacity);
            int t2 = g2.AddTransformer(b, d, sub.Capacity);
            int c2 = g2.AddConsumer(d, sub.Capacity + 1_000_000);
            PowerResult r2 = PowerSolver.Solve(g2);
            Assert.That(r2.LinkTripped[t2], Is.True);
            Assert.That(r2.Consumer[c2], Is.EqualTo(PowerService.Tripped));
        }

        [Test]
        public void HigherVoltagesLoseLessCarryingTheSamePower()
        {
            Assert.That(Transmission.LossPpmPerKm(Transmission.LowVoltage), Is.GreaterThan(Transmission.LossPpmPerKm(Transmission.MediumVoltage)));
            Assert.That(Transmission.LossPpmPerKm(Transmission.MediumVoltage), Is.GreaterThan(Transmission.LossPpmPerKm(Transmission.HighVoltage)));
            Assert.That(Transmission.LossPpmPerKm(Transmission.HighVoltage), Is.GreaterThan(Transmission.LossPpmPerKm(Transmission.Kv150)));
            Assert.That(Transmission.LossPpmPerKm(Transmission.Kv150), Is.GreaterThan(Transmission.LossPpmPerKm(Transmission.Kv220)));
            Assert.That(Transmission.LossPpmPerKm(Transmission.Kv220), Is.GreaterThan(Transmission.LossPpmPerKm(Transmission.Kv400)));

            // 50 MW over 10 km: on a 60 kV line almost at its rating, on a 400 kV line at a thirtieth of it.
            LineType hv = UtilityCatalog.Line("power.hv_overhead");
            LineType vhv = UtilityCatalog.Line("power.vhv_400_overhead");
            Assert.That(hv.LossMmPerKmAtCapacity, Is.EqualTo(Transmission.LossPpmPerKm(hv.Rating)), "power lines carry their loss");
            var at60 = new UtilityGraphLink { Kind = UtilityLinkKind.Line, Capacity = hv.Capacity, LengthM = 10_000, LossMmPerKmAtCapacity = hv.LossMmPerKmAtCapacity };
            var at400 = new UtilityGraphLink { Kind = UtilityLinkKind.Line, Capacity = vhv.Capacity, LengthM = 10_000, LossMmPerKmAtCapacity = vhv.LossMmPerKmAtCapacity };
            long lost60 = Transmission.LinkLossWatts(at60, 50_000_000);
            long lost400 = Transmission.LinkLossWatts(at400, -50_000_000);
            // 50² / 60 MW × 1 500 ppm × 10 km = 625 kW; 50² / 1 500 MW × 200 ppm × 10 km ≈ 3.3 kW.
            Assert.That(lost60, Is.EqualTo(624_999).Within(2));
            Assert.That(lost400, Is.EqualTo(3_333).Within(2));
            Assert.That(Transmission.LinkLossWatts(at400, 1_500_000_000), Is.EqualTo(3_000_000), "at its rating: 0.02 %/km over 10 km");
            Assert.That(Transmission.LinkLossWatts(new UtilityGraphLink { Kind = UtilityLinkKind.Transformer, Capacity = 1, LossMmPerKmAtCapacity = 1 }, 1), Is.EqualTo(0));
        }

        [Test]
        public void TheLossesOfASolvedNetworkAddUp()
        {
            LineType vhv = UtilityCatalog.Line("power.vhv_220_overhead");
            var g = new UtilityGraph(UtilityKind.Power);
            int a = g.AddNode(0), b = g.AddNode(0);
            g.AddSource(a, vhv.Capacity);
            g.AddLine(a, b, vhv.Capacity, 30_000, vhv.LossMmPerKmAtCapacity);
            g.AddConsumer(b, 200_000_000);
            PowerResult r = PowerSolver.Solve(g);
            long once = Transmission.LossWatts(g, r);
            Assert.That(once, Is.EqualTo(Transmission.LinkLossWatts(g.Links[0], 200_000_000)));
            Assert.That(once, Is.GreaterThan(0));
            Assert.That(Transmission.LossWatts(g, PowerSolver.Solve(g)), Is.EqualTo(once), "the same every time");
        }

        [Test]
        public void TheStateBuildsItsOwnLayersOfTheGrid()
        {
            UtilityRules municipal = UtilityRules.Default();
            LineType vhv = UtilityCatalog.Line("power.vhv_400_overhead");
            Assert.That(Transmission.StateBuilds(municipal, vhv), Is.False, "a town that owns the whole grid builds it itself");

            UtilityRules rules = UtilityRules.FromOwners((network, part) => network == "power" && (part == "transmission" || part == "generation") ? UtilityOwner.State : UtilityOwner.Municipal);
            Assert.That(Transmission.StateBuilds(rules, vhv), Is.True);
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Facility("power.substation_220")), Is.True);
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Facility("power.grid_400")), Is.False, "connections are the player's requests");
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Facility("power.gas_ccgt")), Is.False, "the city may build its own plants");
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Line("power.hv_overhead")), Is.False, "60 kV is the town's here");
            Assert.That(Transmission.StateBuilds(rules, UtilityKind.Water, UtilityLayer.PowerTransmission), Is.False, "only the national grids");
        }

        [Test]
        public void TheStateBuildsTheGasTransmissionTooWhereTheRulesetGivesItIt()
        {
            // Issue #607: the 20 bar pipeline and the LNG regasification terminal go the same way as the power grid.
            UtilityRules rules = UtilityRules.FromOwners((network, part) => part == "transmission" ? UtilityOwner.State : UtilityOwner.Municipal);
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Line("gas.steel_300")), Is.True);
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Facility(Regasification.TypeId)), Is.True);
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Facility("gas.city_gate")), Is.False, "a city gate is the player's request");
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Line("gas.pipe_200")), Is.False, "the mains are the town's");
            Assert.That(Transmission.StateBuilds(UtilityRules.Default(), UtilityCatalog.Line("gas.steel_300")), Is.False, "a town that owns it builds it itself");

            UtilityRules distribution = UtilityRules.FromOwners((network, part) => network == "gas" ? UtilityOwner.State : UtilityOwner.Municipal);
            // France and Portugal give gas distribution to a private operator, which counts as the state: nobody
            // else would ever build the mains or the regulator, so they go the state's way too.
            Assert.That(Transmission.StateBuilds(distribution, UtilityCatalog.Line("gas.pipe_200")), Is.True);
            Assert.That(Transmission.StateBuilds(distribution, UtilityCatalog.Facility(GasPressure.RegulatorTypeId)), Is.True);
            Assert.That(Transmission.StateBuilds(rules, UtilityCatalog.Facility(GasPressure.RegulatorTypeId)), Is.False, "the town's where distribution is its own");
        }

        [Test]
        public void WhatTheTownMayNotBuildItMayNotTakeOutEither()
        {
            // Issue #818: removing goes by the same owners as building.
            UtilityRules rules = UtilityRules.FromOwners((network, part) =>
                part == "transmission" || part == "medium" || network == "water" ? UtilityOwner.State : UtilityOwner.Municipal);
            Assert.That(Transmission.StateOwns(rules, UtilityCatalog.Line("power.vhv_400_overhead")), Is.True);
            Assert.That(Transmission.StateOwns(rules, UtilityCatalog.Line("power.mv_cable")), Is.True);
            Assert.That(Transmission.StateOwns(rules, UtilityCatalog.Line("water.pipe_300")), Is.True, "every utility, not only the grids");
            Assert.That(Transmission.StateOwns(rules, UtilityCatalog.Line("power.lv_cable")), Is.False, "a town removes its own");
            Assert.That(Transmission.StateOwns(rules, UtilityCatalog.Facility("power.substation_400")), Is.True);
            Assert.That(Transmission.StateOwns(rules, UtilityCatalog.Facility("power.grid_400")), Is.False, "its own connection request");
            Assert.That(Transmission.StateOwns(rules, UtilityCatalog.Facility("water.well")), Is.False, "the town may build its own sources");
            Assert.That(Transmission.StateOwns(UtilityRules.Default(), UtilityCatalog.Line("power.vhv_400_overhead")), Is.False);
        }

        [Test]
        public void StateWorkNeedsThePlayerActingAsTheStateOutsideTheEditor()
        {
            UtilityRules rules = UtilityRules.FromOwners((network, part) => part == "transmission" ? UtilityOwner.State : UtilityOwner.Municipal);
            LineType vhv = UtilityCatalog.Line("power.vhv_400_overhead");
            Assert.That(Transmission.IsStateWork(rules, true, false, vhv), Is.True);
            Assert.That(Transmission.IsStateWork(rules, false, false, vhv), Is.False, "a normal game asks the state");
            Assert.That(Transmission.IsStateWork(rules, true, true, vhv), Is.False, "the editor's work is its own");
            Assert.That(Transmission.IsStateWork(rules, true, false, UtilityCatalog.Facility("power.substation_400")), Is.True);
            Assert.That(Transmission.IsStateWork(rules, true, false, UtilityCatalog.Facility("power.grid_400")), Is.False);
        }

        [Test]
        public void PylonsGrowWithTheVoltage()
        {
            ushort[] levels = { Transmission.HighVoltage, Transmission.Kv150, Transmission.Kv220, Transmission.Kv400 };
            for (int i = 1; i < levels.Length; i++)
            {
                Assert.That(OverheadSpans.SupportHeight(levels[i]), Is.GreaterThan(OverheadSpans.SupportHeight(levels[i - 1])));
                Assert.That(OverheadSpans.SupportSpacing(levels[i]), Is.GreaterThan(OverheadSpans.SupportSpacing(levels[i - 1])));
                Assert.That(OverheadSpans.PowerClearance(levels[i]), Is.GreaterThan(OverheadSpans.PowerClearance(levels[i - 1])));
                Assert.That(OverheadSpans.OnPylons(levels[i]), Is.True);
            }

            Assert.That(OverheadSpans.SupportHeight(Transmission.HighVoltage), Is.EqualTo(22f), "60 kV pylons as before");
            Assert.That(OverheadSpans.OnPylons(Transmission.MediumVoltage), Is.False);
        }
    }
}
