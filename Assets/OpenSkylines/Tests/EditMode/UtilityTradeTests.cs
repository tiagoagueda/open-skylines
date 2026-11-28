using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Territory;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Trading electricity and water with the neighbours (issue #245): interconnectors, offers, contracts, dispatch, money and saving.</summary>
    public class UtilityTradeTests
    {
        static readonly RoadCostRules Prices = new RoadCostRules();

        static NeighbourMunicipality Town(byte number, int population) =>
            new NeighbourMunicipality { Number = number, Population = population };

        static TradeContract Contract(int id, byte neighbour, UtilityKind kind, TradeDirection direction, long capacity, long price = 9000,
            long start = 0, int months = 12) =>
            new TradeContract
            {
                Id = id, Neighbour = neighbour, Kind = kind, Direction = direction, Capacity = capacity,
                PriceMillicents = price, StartMonth = start, Months = months,
            };

        [Test]
        public void AnInterconnectorReachesTheNeighbourBeyondTheEdgeNearIt()
        {
            TerritorySet territory = TerritorySet.Default(4000, 4000);
            // The governed municipality is drawn over four wedges: north 2, east 3, south 4, west 5.
            Assert.That(UtilityTrade.NeighbourAt(territory, 1300, 0), Is.EqualTo(3), "near the east edge");
            Assert.That(UtilityTrade.NeighbourAt(territory, 0, 1300), Is.EqualTo(2), "near the north edge");
            Assert.That(UtilityTrade.NeighbourAt(territory, -1990, 10), Is.EqualTo(5), "on the west neighbour's land");
            Assert.That(UtilityTrade.NeighbourAt(TerritorySet.Whole(), 1500, 0), Is.EqualTo(0), "no neighbours, no trade");
        }

        [Test]
        public void AnImportedNeighbourIsTheOneWhoseBoundaryIsClosest()
        {
            var territory = new TerritorySet { Kind = TerritoryKind.Imported };
            var governed = new Municipality { Number = TerritorySet.Governed };
            governed.AddRing(new[] { new BoundaryPoint(-100, -100), new BoundaryPoint(100, -100), new BoundaryPoint(100, 100), new BoundaryPoint(-100, 100) });
            territory.Add(governed);
            var east = new Municipality { Number = 7 };
            east.AddRing(new[] { new BoundaryPoint(110, -1000), new BoundaryPoint(2000, -1000), new BoundaryPoint(2000, 1000), new BoundaryPoint(110, 1000) });
            territory.Add(east);
            var west = new Municipality { Number = 3 };
            west.AddRing(new[] { new BoundaryPoint(-2000, -50), new BoundaryPoint(-150, -50), new BoundaryPoint(-150, 50), new BoundaryPoint(-2000, 50) });
            territory.Add(west);

            // Its corners are far away, but its edge runs 15 m off.
            Assert.That(UtilityTrade.NeighbourAt(territory, 95, 0), Is.EqualTo(7));
            Assert.That(UtilityTrade.NeighbourAt(territory, -95, 0), Is.EqualTo(3));
        }

        [Test]
        public void NeighboursPayLessThanTheGridForWhatTheyBuyAndAskLessForWhatTheySell()
        {
            NeighbourMunicipality town = Town(2, 20_000);
            TradeOffer sell = UtilityTrade.Offer(town, UtilityKind.Power, TradeDirection.Export, 12, Prices, null, 0);
            TradeOffer buy = UtilityTrade.Offer(town, UtilityKind.Power, TradeDirection.Import, 12, Prices, null, 0);
            long bulk = UtilityTrade.BulkMillicents(UtilityKind.Power, Prices);
            Assert.That(sell.PriceMillicents, Is.LessThan(bulk));
            Assert.That(buy.PriceMillicents, Is.LessThan(bulk + bulk * UtilityTrade.NeighbourSpreadPermille / 1000 + 1));
            Assert.That(sell.PriceMillicents, Is.LessThan(buy.PriceMillicents), "the city sells for less than it buys");

            TradeOffer longSell = UtilityTrade.Offer(town, UtilityKind.Power, TradeDirection.Export, 60, Prices, null, 0);
            TradeOffer longBuy = UtilityTrade.Offer(town, UtilityKind.Power, TradeDirection.Import, 60, Prices, null, 0);
            Assert.That(longSell.PriceMillicents, Is.GreaterThan(sell.PriceMillicents), "a longer term pays better");
            Assert.That(longBuy.PriceMillicents, Is.LessThan(buy.PriceMillicents), "and costs less");

            Assert.That(sell.MaxCapacity, Is.EqualTo(20_000 * UtilityTrade.PowerWattsPerResident));
            TradeOffer water = UtilityTrade.Offer(town, UtilityKind.Water, TradeDirection.Export, 12, Prices, null, 0);
            Assert.That(water.MaxCapacity, Is.EqualTo(20_000 * UtilityTrade.WaterMlpsPerResident));
            Assert.That(UtilityTrade.Offer(town, UtilityKind.Gas, TradeDirection.Export, 12, Prices, null, 0).MaxCapacity, Is.Zero, "gas is not traded");
        }

        [Test]
        public void ContractsAreSignedWithinWhatTheNeighbourTakesAndRunOut()
        {
            NeighbourMunicipality town = Town(4, 10_000);
            var book = new UtilityTradeBook();
            TradeOffer offer = UtilityTrade.Offer(town, UtilityKind.Power, TradeDirection.Export, 12, Prices, book, 100);
            Assert.That(book.Sign(offer, offer.MaxCapacity + 1, 12, 100, out string reason), Is.Null);
            Assert.That(reason, Is.Not.Null);
            Assert.That(book.Sign(offer, 1000, 3, 100, out reason), Is.Null, "too short a term");
            Assert.That(book.Sign(offer, 0, 12, 100, out reason), Is.Null);

            TradeContract c = book.Sign(offer, 2_000_000, 12, 100, out reason);
            Assert.That(c, Is.Not.Null, reason);
            Assert.That(c.Id, Is.EqualTo(1));
            Assert.That(c.PriceMillicents, Is.EqualTo(offer.PriceMillicents), "the price is fixed when signed");
            Assert.That(UtilityTrade.Offer(town, UtilityKind.Power, TradeDirection.Export, 12, Prices, book, 100).MaxCapacity,
                Is.EqualTo(offer.MaxCapacity - 2_000_000), "what is contracted is taken off what it would take");

            int revision = book.Revision;
            Assert.That(book.Expire(111), Is.Empty, "still running in its twelfth month");
            Assert.That(book.Expire(112), Has.Member(c));
            Assert.That(book.Contracts, Is.Empty);
            Assert.That(book.Revision, Is.Not.EqualTo(revision));
            Assert.That(book.End(1), Is.False);
        }

        [Test]
        public void ImportsComeOutOfWhatCameInAndExportsOutOfWhatThePlantsCouldStillGive()
        {
            var contracts = new List<TradeContract>
            {
                Contract(1, 2, UtilityKind.Power, TradeDirection.Import, 3_000_000),
                Contract(2, 2, UtilityKind.Power, TradeDirection.Import, 3_000_000),
                Contract(3, 3, UtilityKind.Power, TradeDirection.Export, 5_000_000),
                Contract(4, 3, UtilityKind.Water, TradeDirection.Export, 50_000),
                Contract(5, 3, UtilityKind.Power, TradeDirection.Export, 5_000_000, start: 20),   // not yet running
                Contract(6, 4, UtilityKind.Power, TradeDirection.Export, 5_000_000),               // no interconnector towards 4
            };
            var links = new[]
            {
                new Interconnector { Neighbour = 2, Kind = UtilityKind.Power, Capacity = 10_000_000, Output = 4_000_000 },
                new Interconnector { Neighbour = 3, Kind = UtilityKind.Power, Capacity = 10_000_000, Output = 7_000_000 },
                new Interconnector { Neighbour = 3, Kind = UtilityKind.Water, Capacity = 300_000, Output = 0 },
            };

            long[] flows = UtilityTrade.Dispatch(contracts, links, 5, powerSpare: 8_000_000, waterSpare: 20_000);
            Assert.That(flows[0], Is.EqualTo(3_000_000), "the first import contract takes its fill");
            Assert.That(flows[1], Is.EqualTo(1_000_000), "the second what is left; the rest of the connection is bulk supply");
            Assert.That(flows[2], Is.EqualTo(3_000_000), "held to the room the interconnector has left");
            Assert.That(flows[3], Is.EqualTo(20_000), "held to what the works could still give");
            Assert.That(flows[4], Is.Zero);
            Assert.That(flows[5], Is.Zero);

            Assert.That(UtilityTrade.Dispatch(contracts, links, 5, 1_000_000, 0)[2], Is.EqualTo(1_000_000), "held to the plants' spare");
            Assert.That(UtilityTrade.Dispatch(contracts, links, 5, 8_000_000, 20_000), Is.EqualTo(flows), "the same every time");
        }

        [Test]
        public void AMonthOfTradeIsPricedByContract()
        {
            var contracts = new List<TradeContract>
            {
                Contract(1, 2, UtilityKind.Power, TradeDirection.Import, 1_000_000, price: 9_000),   // 9 cents a kWh
                Contract(2, 2, UtilityKind.Water, TradeDirection.Export, 10_000, price: 51_000),    // 51 cents a m³
            };
            UtilityTradeMonth m = UtilityTrade.Month(contracts, new long[] { 1_000_000, 10_000 }, Prices);
            Assert.That(m.PowerImportKwh, Is.EqualTo((long)(1000 * UtilityCosts.HoursPerMonth)));
            Assert.That(m.ImportCents, Is.EqualTo((long)(1000 * UtilityCosts.HoursPerMonth * 9)));
            Assert.That(m.DisplacedPowerCents, Is.EqualTo((long)(1000 * UtilityCosts.HoursPerMonth * Prices.BulkElectricityCentsPerKwh)),
                "the bulk supply it replaces");
            double m3 = 10.0 / 1000.0 * 3600.0 * UtilityCosts.HoursPerMonth;
            Assert.That(m.WaterExportM3, Is.EqualTo((long)System.Math.Round(m3)));
            Assert.That(m.ExportCents, Is.EqualTo((long)System.Math.Round(m3 * 51)));
            Assert.That(m.NetCents, Is.EqualTo(m.ExportCents - m.ImportCents));
        }

        [Test]
        public void OnlyWhatTheCityMakesItselfIsForSale()
        {
            Assert.That(UtilityTrade.Sells(UtilityCatalog.Facility("power.waste_to_energy")), Is.True);
            Assert.That(UtilityTrade.Sells(UtilityCatalog.Facility("water.treatment_works")), Is.True);
            Assert.That(UtilityTrade.Sells(UtilityCatalog.Facility("water.river_intake")), Is.False, "raw water goes through a works first");
            Assert.That(UtilityTrade.Sells(UtilityCatalog.Facility("power.grid_hv")), Is.False);
        }

        [Test]
        public void ContractsSurviveSaveAndLoad()
        {
            var book = new UtilityTradeBook();
            TradeOffer offer = UtilityTrade.Offer(Town(5, 30_000), UtilityKind.Water, TradeDirection.Import, 24, Prices, book, 7);
            book.Sign(offer, 15_000, 24, 7, out _);
            book.Sign(offer, 5_000, 6, 8, out _);
            book.End(1);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) book.Write(w);
            stream.Position = 0;
            UtilityTradeBook read;
            using (var r = new BinaryReader(stream)) read = UtilityTradeBook.Read(r);

            Assert.That(read.NextId, Is.EqualTo(3));
            Assert.That(read.Contracts.Count, Is.EqualTo(1));
            TradeContract c = read.Contracts[0];
            Assert.That((c.Id, c.Neighbour, c.Kind, c.Direction, c.Capacity, c.PriceMillicents, c.StartMonth, c.Months),
                Is.EqualTo((2, (byte)5, UtilityKind.Water, TradeDirection.Import, 5_000L, offer.PriceMillicents, 8L, 6)));
            Assert.Throws<InvalidDataException>(() => UtilityTradeBook.Read(new BinaryReader(new MemoryStream()), UtilityTrade.SaveVersion + 1));
        }
    }
}
