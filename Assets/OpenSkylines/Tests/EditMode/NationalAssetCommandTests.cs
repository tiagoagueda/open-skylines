using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The god-mode command that buys and sells national assets (issue #330). Unity only.</summary>
    public class NationalAssetCommandTests
    {
        GameSetup m_Setup;
        RoadCostRules m_Roads;

        [SetUp]
        public void SetUp()
        {
            m_Setup = GameSetup.Current;
            m_Roads = RoadCostRules.Current;
            RoadCostRules.Current = RoadCostRules.Default();
            NationalAssets.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            GameSetup.Current = m_Setup;
            RoadCostRules.Current = m_Roads;
            NationalAssets.Reset();
        }

        [Test]
        public void OutsideGodModeNothingIsSold()
        {
            GameSetup.Current = new GameSetup();
            using var world = new World("national assets");
            var sell = new TransferNationalAssetCommand("roads.motorway", AssetHolder.Municipality, 0);
            sell.Apply(world.EntityManager, 0);
            Assert.That(sell.Reason, Is.Not.Null);
            Assert.That(sell.Deal, Is.Null);
            Assert.That(RoadCostRules.Current.OwnerOf(RoadClass.Motorway), Is.EqualTo(TransportOwner.State));
        }

        [Test]
        public void GodModeSellsTheTrunkRoadsAtTheirBookValue()
        {
            GameSetup.Current = new GameSetup { Cheats = Cheats.GodModeGovernment };
            using var world = new World("national assets");
            EntityManager em = world.EntityManager;
            RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, 0), new float3(400, 0, 0)),
                RoadPresets.Get(RoadPresets.TrunkRoad), TerraformContext.ScenarioEditor, out _);

            long replacement = NationalAssetValuation.ReplacementCents(em, "roads.trunk");
            Assert.That(replacement, Is.GreaterThan(0), "the trunk road built counts");
            Assert.That(NationalAssetValuation.ReplacementCents(em, "roads.motorway"), Is.EqualTo(0), "no motorway built");

            var sell = new TransferNationalAssetCommand("roads.trunk", AssetHolder.Private);
            Assert.That(CommandPermissions.For(sell), Is.EqualTo(Permissions.StateRoads));
            sell.Apply(em, 0);
            Assert.That(sell.Reason, Is.Null);
            Assert.That(sell.Deal.PriceCents, Is.EqualTo(NationalAssets.BookValue(replacement)));
            Assert.That(RoadCostRules.Current.OwnerOf(RoadClass.Trunk), Is.EqualTo(TransportOwner.Private));

            var again = new TransferNationalAssetCommand("roads.trunk", AssetHolder.Municipality, 0);
            again.Apply(em, 0);
            Assert.That(again.Reason, Is.Not.Null, "the company holds it: the state is not a side");
            Assert.That(CommandPermissions.For(new TransferNationalAssetCommand("rail.heavy", AssetHolder.State)), Is.EqualTo(Permissions.StateRail));
        }
    }
}
