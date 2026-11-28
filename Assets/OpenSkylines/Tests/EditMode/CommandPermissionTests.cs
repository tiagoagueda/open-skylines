using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Networks.Parallel;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Every player command is checked against the issuer's offices, or is knowingly left open.</summary>
    public class CommandPermissionTests
    {
        static bool Governed(Type t) =>
            CommandPermissions.Table.Any(e => e.Key == t) ||
            typeof(IGovernedCommand).IsAssignableFrom(t) ||
            typeof(IWorldGovernedCommand).IsAssignableFrom(t) ||
            typeof(IMultiGovernedCommand).IsAssignableFrom(t);

        [Test]
        public void EveryCommandIsGovernedOrKnowinglyOpen()
        {
            var commands = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name.StartsWith("OpenSkylines", StringComparison.Ordinal) && !a.GetName().Name.Contains("Tests"))
                .SelectMany(a =>
                {
                    try { return a.GetTypes(); }
                    catch (System.Reflection.ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
                })
                .Where(t => typeof(ISimCommand).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface)
                .ToList();

            Assert.That(commands.Count, Is.GreaterThan(40), "the command types were found");
            var open = commands.Where(t => !Governed(t) && !CommandPermissions.Ungoverned.Contains(t.Name)).Select(t => t.Name).OrderBy(n => n).ToList();
            Assert.That(open, Is.Empty, "commands that need a permission in CommandPermissions, or a place in its Ungoverned list");
        }

        [Test]
        public void BusLineServiceNeedsTheLinesPermission()
        {
            Assert.That(CommandPermissions.For(new SetBusLineServiceCommand(1, peakMinutes: 5)), Is.EqualTo(Permissions.TransportLines));
        }

        [Test]
        public void TheStatesSayAndTaxesNeedTheStatesPermissions()
        {
            // Issue #329: state.oversight decides for the state; state.taxes sets the state's taxes.
            Assert.That(CommandPermissions.For(new DecideAsStateCommand(1, true)), Is.EqualTo(Permissions.StateOversight));
            Assert.That(CommandPermissions.For(new GiveStateOpinionCommand(1, false)), Is.EqualTo(Permissions.StateOversight));
            Assert.That(CommandPermissions.For(new DecideProposalCommand(1, true)), Is.EqualTo(Permissions.PoliticsDecide), "the mayor's decisions stay the mayor's");
            Assert.That(CommandPermissions.For(new SetTaxRateCommand("no_such_tax", 300, 0, 800)), Is.EqualTo(Permissions.FinanceTaxes),
                "a tax the state does not set is the municipality's");
        }

        [Test]
        public void JunctionsNeedTrafficAndTheStateOnStateRoads()
        {
            using var world = new World("junctions");
            EntityManager em = world.EntityManager;
            RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, 0), new float3(200, 0, 0)),
                RoadPresets.Get(RoadPresets.TrunkRoad), TerraformContext.ScenarioEditor, out _);
            RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, 300), new float3(200, 0, 300)),
                RoadPresets.Get(RoadPresets.LocalStreet), TerraformContext.ScenarioEditor, out _);

            var onTrunk = new float3(200, 0, 0);
            var onLocal = new float3(200, 0, 300);
            Assert.That(CommandPermissions.For(new ResetJunctionCommand(onLocal), em), Is.EqualTo(Permissions.RoadsTraffic));
            Assert.That(CommandPermissions.For(new ResetJunctionCommand(onTrunk), em), Is.EqualTo(Permissions.StateRoads));
            Assert.That(ToolPermissions.For("road.junction"), Is.EqualTo(Permissions.RoadsTraffic));
            Assert.That(Permissions.Covers("roads.*", Permissions.RoadsTraffic), Is.True);
        }

        [Test]
        public void AJunctionWithAnyStateArmIsTheStates()
        {
            // A local street joins a trunk road; the point picked is on the street, beside the junction.
            using var world = new World("state junction");
            EntityManager em = world.EntityManager;
            RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, 0), new float3(200, 0, 0)),
                RoadPresets.Get(RoadPresets.TrunkRoad), TerraformContext.ScenarioEditor, out _);
            RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(200, 0, 0), new float3(200, 0, 200)),
                RoadPresets.Get(RoadPresets.LocalStreet), TerraformContext.ScenarioEditor, out _);
            Entity node = RoadNetworkEditor.FindNode(em, new float3(200, 0, 0), 1f);
            Assert.That(node, Is.Not.EqualTo(Entity.Null));
            Assert.That(JunctionArms.AnyStateRoad(em, node), Is.True);

            var beside = new float3(200, 0, 10);
            var toll = JunctionSettings.Of(IntersectionControl.TollGantry);
            toll.TollCents = 150;
            Assert.That(CommandPermissions.For(new SetJunctionCommand(beside, JunctionSettings.Of(IntersectionControl.Signal)), em), Is.EqualTo(Permissions.StateRoads));
            Assert.That(CommandPermissions.For(new SetJunctionCommand(beside, toll), em), Is.EqualTo(Permissions.StateRoads));
            Assert.That(CommandPermissions.For(new SetJunctionArmCommand(beside, new float3(200, 0, 50), new ArmSettings { Crossing = CrossingRule.Marked }), em),
                Is.EqualTo(Permissions.StateRoads));
            Assert.That(CommandPermissions.For(new ResetJunctionCommand(beside), em), Is.EqualTo(Permissions.StateRoads));

            // Tolls and crossings along a road: the road decides.
            Assert.That(CommandPermissions.For(new SetJunctionCommand(new float3(100, 0, 0), toll, alongRoad: true), em), Is.EqualTo(Permissions.StateRoads));
            Assert.That(CommandPermissions.For(new SetJunctionCommand(new float3(200, 0, 120), toll, alongRoad: true), em), Is.EqualTo(Permissions.RoadsTraffic));
        }

        [Test]
        public void ParallelNetworksNeedEveryStrandsPermission()
        {
            var guide = new List<PlanarCubic>();
            var all = new ParallelTemplate("t", "t", new[]
            {
                ParallelStrand.Road(RoadPresets.LocalStreet, 0),
                ParallelStrand.Utility("power.mv", 10),
                ParallelStrand.Props("tree", -10, 8),
            });
            var cmd = new BuildParallelCommand(guide, all, RoadVerticalMode.FollowTerrain, TerraformContext.Game, false, false);
            Assert.That(CommandPermissions.AllFor(cmd, default).ToArray(),
                Is.EqualTo(new[] { Permissions.RoadsBuild, Permissions.UtilitiesBuild, Permissions.PropsPlace }));

            var railOnly = new ParallelTemplate("r", "r", new[] { ParallelStrand.Rail("rail.double", 0) });
            Assert.That(CommandPermissions.AllFor(new BuildParallelCommand(guide, railOnly, RoadVerticalMode.FollowTerrain, TerraformContext.Game, false, false), default),
                Is.Empty);
        }
    }
}
