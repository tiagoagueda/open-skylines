using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>God mode buys and sells national assets (issue #330): who holds them, and so who builds them and pays.</summary>
    public class NationalAssetsTests
    {
        RoadCostRules m_Roads;
        RailRules m_Rail;
        UtilityRules m_Utilities;
        ServiceOwnership m_Services;

        [SetUp]
        public void SetUp()
        {
            m_Roads = RoadCostRules.Current;
            m_Rail = RailRules.Current;
            m_Utilities = UtilityRules.Current;
            m_Services = ServiceOwnership.Current;
            NationalAssets.Reset();

            RoadCostRules.Current = RoadCostRules.Default(); // trunk roads and motorways are the state's
            RailRules rail = RailRules.Default();
            rail.SetOwner(RailKind.HighSpeed, TransportOwner.State);
            rail.SetOwner(RailKind.Metro, TransportOwner.Municipal);
            RailRules.Current = rail;
            UtilityRules.Current = UtilityRules.FromOwners((network, part) =>
                network == "power" && (part == "transmission" || part == "generation") ? UtilityOwner.State : UtilityOwner.Municipal);
            var services = new ServiceOwnership();
            services.Set("health", ServiceOwner.State);
            services.Set("fire", ServiceOwner.Municipality);
            services.Set("police", ServiceOwner.State, municipalOption: true);
            ServiceOwnership.Current = services;
        }

        [TearDown]
        public void TearDown()
        {
            NationalAssets.Reset();
            RoadCostRules.Current = m_Roads;
            RailRules.Current = m_Rail;
            UtilityRules.Current = m_Utilities;
            ServiceOwnership.Current = m_Services;
        }

        [Test]
        public void KeysAreReadFromWhatPlayersType()
        {
            Assert.That(NationalAssets.TryParse("roads.motorway", out string k, out NationalAssetGroup g, out _), Is.True);
            Assert.That(k, Is.EqualTo("roads.motorway"));
            Assert.That(g, Is.EqualTo(NationalAssetGroup.Roads));
            Assert.That(NationalAssets.TryParse("rail.hs", out k, out g, out _), Is.True);
            Assert.That(k, Is.EqualTo("rail.high_speed"));
            Assert.That(NationalAssets.TryParse("grid", out k, out g, out _), Is.True);
            Assert.That(k, Is.EqualTo("utilities.power.transmission"));
            Assert.That(g, Is.EqualTo(NationalAssetGroup.Utilities));
            Assert.That(NationalAssets.TryParse("services.health", out k, out g, out _), Is.True, "a category the ruleset names");
            Assert.That(NationalAssets.PermissionOf(NationalAssetGroup.Rail), Is.EqualTo(Permissions.StateRail));
            Assert.That(NationalAssets.PermissionOf(NationalAssetGroup.Utilities), Is.EqualTo(Permissions.StateGrid));
            Assert.That(NationalAssets.TryParse("roads.nowhere", out _, out _, out string reason), Is.False);
            Assert.That(reason, Is.Not.Null);
            Assert.That(NationalAssets.TryParse("ports.lisbon", out _, out _, out reason), Is.False, "no ports in the game yet");
            Assert.That(reason, Does.Contain("ports"));
        }

        [Test]
        public void OnlyGodModeTradesAndTheStateIsAlwaysOneSide()
        {
            Assert.That(NationalAssets.Check("roads.motorway", AssetHolder.Private, godMode: false), Is.Not.Null);
            Assert.That(NationalAssets.Check("roads.motorway", AssetHolder.Private, godMode: true), Is.Null);
            Assert.That(NationalAssets.Check("roads.motorway", AssetHolder.State, godMode: true), Is.Not.Null, "it is the state's already");
            Assert.That(NationalAssets.Check("roads.local", AssetHolder.Private, godMode: true), Is.Not.Null, "the municipality's streets: the state is not a side");
            Assert.That(NationalAssets.Check("roads.local", AssetHolder.State, godMode: true), Is.Null, "the state may take a road class over");
        }

        [Test]
        public void SellingTheMotorwaysMakesThemTheBuyers()
        {
            Assert.That(RoadCostRules.Current.OwnerOf(RoadClass.Motorway), Is.EqualTo(TransportOwner.State));
            AssetDeal deal = NationalAssets.Current.Transfer("roads.motorway", AssetHolder.Private, 50_000_00, 1000);
            Assert.That(deal.From, Is.EqualTo(AssetHolder.State));
            Assert.That(RoadCostRules.Current.OwnerOf(RoadClass.Motorway), Is.EqualTo(TransportOwner.Private));
            Assert.That(RoadCostRules.Current.IsState(RoadClass.Motorway), Is.False);
            Assert.That(RoadCostRules.Current.OwnerOf(RoadClass.Trunk), Is.EqualTo(TransportOwner.State), "only the class sold");
            Assert.That(NationalAssets.Current.StateProceedsCents, Is.EqualTo(50_000_00));
            Assert.That(NationalAssets.Current.CityProceedsCents, Is.EqualTo(0), "a company paid");

            // Bought back: the ruleset's owner again, nothing left in the register but the deals and the money.
            int stamp = NationalAssets.Stamp;
            NationalAssets.Current.Transfer("roads.motorway", AssetHolder.State, 40_000_00, 2000);
            Assert.That(NationalAssets.Stamp, Is.Not.EqualTo(stamp));
            Assert.That(RoadCostRules.Current.OwnerOf(RoadClass.Motorway), Is.EqualTo(TransportOwner.State));
            Assert.That(NationalAssets.Current.Holders, Is.Empty);
            Assert.That(NationalAssets.Current.Deals.Count, Is.EqualTo(2));
            Assert.That(NationalAssets.Current.StateProceedsCents, Is.EqualTo(10_000_00));
        }

        [Test]
        public void TheCityBuysARailwayAndTheGrid()
        {
            NationalAssets.Current.Transfer("rail.high_speed", AssetHolder.Municipality, 1_000_00, 0);
            Assert.That(RailRules.Current.OwnerOf(RailKind.HighSpeed), Is.EqualTo(TransportOwner.Municipal));
            Assert.That(NationalAssets.Current.CityProceedsCents, Is.EqualTo(-1_000_00));

            UtilityLayerRule grid = UtilityRules.Current.Layer(UtilityLayer.PowerTransmission);
            Assert.That(grid.PlayerMayBuild, Is.False);
            NationalAssets.Current.Transfer("grid", AssetHolder.Municipality, 0, 0);
            Assert.That(grid.Owner, Is.EqualTo(UtilityOwner.Municipal));
            Assert.That(grid.RulesetOwner, Is.EqualTo(UtilityOwner.State));
            Assert.That(grid.PlayerMayBuild, Is.True);
            Assert.That(NationalAssets.HolderOf("utilities.power.transmission"), Is.EqualTo(AssetHolder.Municipality));
            Assert.That(NationalAssets.Current.RulesetHolderOf("utilities.power.transmission"), Is.EqualTo(AssetHolder.State));

            // A company buying the generation stays outside supply, as the state's is.
            NationalAssets.Current.Transfer("utilities.power.generation", AssetHolder.Private, 0, 0);
            Assert.That(UtilityRules.Current.Layer(UtilityLayer.PowerGeneration).Owner, Is.EqualTo(UtilityOwner.State));
            Assert.That(NationalAssets.HolderOf("utilities.power.generation"), Is.EqualTo(AssetHolder.State));
        }

        [Test]
        public void ServicesChangeHandsWithTheirCostsAndPermissions()
        {
            Assert.That(ServiceOwnership.StateRun("health"), Is.True);
            Assert.That(ServiceOwnership.CityCost("health", 1000), Is.EqualTo(0));
            NationalAssets.Current.Transfer("services.health", AssetHolder.Municipality, 0, 0);
            Assert.That(ServiceOwnership.StateRun("health"), Is.False);
            Assert.That(ServiceOwnership.BuildPermission(new ServiceType { Id = "health.a", CategoryId = "health" }), Is.EqualTo(Permissions.ServicesBuild));
            Assert.That(ServiceOwnership.CityCost("health", 1000), Is.EqualTo(1000), "the city pays for its own hospitals now");

            NationalAssets.Current.Transfer("services.fire", AssetHolder.State, 0, 0);
            Assert.That(ServiceOwnership.StateRun("fire"), Is.True);
            Assert.That(ServiceOwnership.LevelPermission("fire"), Is.EqualTo(Permissions.StateServices));
            Assert.That(ServiceOwnership.CityCost("fire", 1000), Is.EqualTo(0));
            Assert.That(ServiceOwnership.Current.OwnerOf("fire"), Is.EqualTo(ServiceOwner.State));
        }

        [Test]
        public void ServicesTradeWithoutARulesetToo()
        {
            ServiceRegistry registry = ServiceRegistry.Current;
            try
            {
                // A category the packages declare, which no ruleset names.
                ServiceRegistry.Current = new ServiceRegistry();
                ServiceRegistry.Current.Register(new ServiceCategory("fire", "Fire"));
                ServiceOwnership.Current = null;
                Assert.That(ServiceOwnership.StateRun("fire"), Is.False);
                Assert.That(NationalAssets.Check("services.fire", AssetHolder.State, godMode: true), Is.Null);
                NationalAssets.Current.Transfer("services.fire", AssetHolder.State, 0, 0);
                Assert.That(ServiceOwnership.StateRun("fire"), Is.True);
                Assert.That(ServiceOwnership.CityCost("fire", 500), Is.EqualTo(0));
            }
            finally
            {
                ServiceRegistry.Current = registry;
            }
        }

        [Test]
        public void BookValueIsHalfTheReplacement() =>
            Assert.That(NationalAssets.BookValue(2_000_000), Is.EqualTo(2_000_000L * NationalAssets.BookValueBp / EconomyMath.BasisPoints));

        [Test]
        public void SavedAndReadBack()
        {
            NationalAssets.Current.Transfer("roads.trunk", AssetHolder.Region, 7_00, 86_400_000);
            NationalAssets.Current.Transfer("services.health", AssetHolder.Private, 9_00, 2 * 86_400_000L);
            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true)) NationalAssets.Current.Write(w);

            NationalAssets.Reset();
            Assert.That(RoadCostRules.Current.OwnerOf(RoadClass.Trunk), Is.EqualTo(TransportOwner.State));
            bytes.Position = 0;
            using (var r = new BinaryReader(bytes)) NationalAssets.Current = NationalAssets.Read(r);

            Assert.That(RoadCostRules.Current.OwnerOf(RoadClass.Trunk), Is.EqualTo(TransportOwner.Regional));
            Assert.That(ServiceOwnership.Current.OwnerOf("health"), Is.EqualTo(ServiceOwner.Private));
            Assert.That(NationalAssets.Current.StateProceedsCents, Is.EqualTo(16_00));
            Assert.That(NationalAssets.Current.Deals.Count, Is.EqualTo(2));
            Assert.That(NationalAssets.Current.Deals[1].Key, Is.EqualTo("services.health"));
            Assert.That(NationalAssets.Current.Deals[0].CalendarMs, Is.EqualTo(86_400_000));
        }
    }
}
