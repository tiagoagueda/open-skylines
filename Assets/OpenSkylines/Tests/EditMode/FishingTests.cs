using System.IO;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Fishing;
using OpenSkylines.Core.Shipping;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Tests
{
    /// <summary>Fish and fishing fleets (issue #218): grounds from the water, growth, catch and closure, landing places, the economy's view, saving, boats out and back, gales.</summary>
    public class FishingTests
    {
        // A 4096 m square map: land west of x = 1024, the sea east of it deepening 1 m every 20 m
        // (the shelf ends 50 m down at x = 2024), a lake on the land at x < 512, z >= 3072,
        // and a marine reserve over the sea north of z = 3584.
        static WaterSample Water(float x, float z)
        {
            if (x < 512f && z >= 3072f) return new WaterSample(6f, false, false);
            if (x < 1024f) return default;
            return new WaterSample((x - 1024f) / 20f + 0.5f, true, z >= 3584f);
        }

        static FishingGrounds Seeded()
        {
            var g = new FishingGrounds(0f, 0f, 4096f, 4096f);
            g.Sync(Water);
            return g;
        }

        static byte[] Bytes(FishingGrounds g)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) g.Write(w);
            return ms.ToArray();
        }

        static int Cell(float metres) => (int)(metres / FishingGrounds.CellMetres);

        [Test]
        public void TheGroundsFollowTheWater()
        {
            FishingGrounds g = Seeded();
            Assert.That(g.TryGet(Cell(600f), Cell(600f), out _), Is.False, "dry land");
            Assert.That(g.TryGet(Cell(1200f), Cell(1000f), out Ground coast), Is.True);
            Assert.That(coast.Kind, Is.EqualTo(GroundKind.Coastal));
            Assert.That(g.TryGet(Cell(3000f), Cell(1000f), out Ground deep), Is.True);
            Assert.That(deep.Kind, Is.EqualTo(GroundKind.Offshore));
            Assert.That(g.TryGet(Cell(100f), Cell(3200f), out Ground lake), Is.True);
            Assert.That(lake.Kind, Is.EqualTo(GroundKind.Inland));
            Assert.That(g.TryGet(Cell(3000f), Cell(3800f), out Ground reserve) && reserve.Reserve, Is.True);

            double full = FishingGrounds.CapacityPerSquareKm(GroundKind.Coastal) * FishingGrounds.CellSquareKm;
            Assert.That(coast.CapacityTonnes, Is.EqualTo(full).Within(1e-4));
            Assert.That(coast.StockTonnes, Is.EqualTo(full * FishingGrounds.StartShare).Within(1e-4), "the map's waters start fished but healthy");
            Assert.That(deep.CapacityTonnes, Is.LessThan(coast.CapacityTonnes), "the open sea holds fewer fish a km²");
            Assert.That(lake.CapacityTonnes, Is.LessThan(deep.CapacityTonnes));
        }

        [Test]
        public void NewWaterStartsNearlyEmptyAndDryLandLosesItsFish()
        {
            FishingGrounds g = Seeded();
            // A reservoir floods the land between x = 512 and 1024 in the south.
            g.Sync((x, z) => x >= 512f && x < 1024f && z < 1024f ? new WaterSample(10f, false, false) : Water(x, z));
            Assert.That(g.TryGet(Cell(700f), Cell(500f), out Ground flooded), Is.True);
            Assert.That(flooded.StockTonnes, Is.EqualTo(flooded.CapacityTonnes * FishingGrounds.NewWaterShare).Within(1e-4));

            // The lake is drained.
            g.Sync((x, z) => x < 512f ? default : Water(x, z));
            Assert.That(g.TryGet(Cell(100f), Cell(3200f), out _), Is.False);
        }

        [Test]
        public void StocksGrowBackByTheLogisticCurveUpToWhatTheWaterHolds()
        {
            FishingGrounds g = Seeded();
            int i = Cell(1200f), j = Cell(1000f);
            g.TryGet(i, j, out Ground before);
            g.StepDay(0);
            Assert.That(g.StepDay(6), Is.False, "every 7 days");
            Assert.That(g.StepDay(7), Is.True);
            g.TryGet(i, j, out Ground after);
            double b = before.StockTonnes, k = before.CapacityTonnes;
            double expected = b + FishingGrounds.GrowthPerYear(GroundKind.Coastal) * b * (1 - b / k) * (7 / 365.0);
            Assert.That(after.StockTonnes, Is.EqualTo(expected).Within(1e-4));

            for (long d = 14; d < 365 * 40; d += 7) g.StepDay(d);
            g.TryGet(i, j, out Ground later);
            Assert.That(later.StockTonnes, Is.LessThanOrEqualTo(later.CapacityTonnes));
            Assert.That(later.StockTonnes, Is.GreaterThan(later.CapacityTonnes * 0.99f), "left alone, a stock fills its water");
        }

        [Test]
        public void FleetsCatchTheFullestGroundsFirstButNeverBelowTheClosedShareNorInReserves()
        {
            FishingGrounds g = Seeded();
            double catchable = g.CatchableTonnes(1100f, 2000f, FishingGrounds.ReachMetres);
            Assert.That(catchable, Is.GreaterThan(0));
            g.Totals(out _, out double capacity, out double stock);
            Assert.That(catchable, Is.LessThan(stock - FishingGrounds.ClosedShare * capacity + 1e-3), "reserves are not catchable");

            Assert.That(g.Catch(1100f, 2000f, FishingGrounds.ReachMetres, 5), Is.EqualTo(5).Within(1e-6));
            Assert.That(g.LandedTonnes, Is.EqualTo(5).Within(1e-6));
            double got = g.Catch(1100f, 2000f, FishingGrounds.ReachMetres, 1e9);
            Assert.That(got, Is.EqualTo(catchable - 5).Within(1e-2), "everything above the closed share");
            Assert.That(g.CatchableTonnes(1100f, 2000f, FishingGrounds.ReachMetres), Is.EqualTo(0).Within(1e-6));

            g.TryGet(Cell(1200f), Cell(1000f), out Ground fished);
            Assert.That(fished.StockTonnes, Is.EqualTo(fished.CapacityTonnes * FishingGrounds.ClosedShare).Within(1e-3), "left to recover");
            g.TryGet(Cell(3000f), Cell(3800f), out Ground reserve);
            Assert.That(reserve.StockTonnes, Is.EqualTo(reserve.CapacityTonnes * FishingGrounds.StartShare).Within(1e-3), "the reserve is untouched");
        }

        [Test]
        public void FishingHarderThanTheStockGrowsRunsItDown()
        {
            // A fleet taking the stock's best yearly yield (r K / 4) a day at a time keeps landing;
            // one taking three times as much soon finds little left.
            FishingGrounds steady = Seeded(), hard = Seeded();
            steady.Totals(out _, out double k, out _);
            double best = FishingGrounds.GrowthPerYear(GroundKind.Coastal) * k / 4 / 365 * 0.5;
            double steadyLast = 0, hardLast = 0;
            for (long d = 0; d < 365 * 10; d++)
            {
                steady.StepDay(d);
                hard.StepDay(d);
                steadyLast = steady.Catch(2000f, 2000f, FishingGrounds.ReachMetres, best);
                hardLast = hard.Catch(2000f, 2000f, FishingGrounds.ReachMetres, best * 6);
            }

            Assert.That(steadyLast, Is.EqualTo(best).Within(1e-6), "within what the stock gives");
            Assert.That(hardLast, Is.LessThan(best * 3), "overfished: the catch falls to what grows back");
        }

        sealed class Port : IFishingHarbours
        {
            public bool TryNearestBerth(float x, float z, float radius, out float bx, out float bz)
            {
                bx = 1500f;
                bz = 500f;
                float dx = bx - x, dz = bz - z;
                return dx * dx + dz * dz <= radius * radius;
            }
        }

        [Test]
        public void FleetsLandAtTheShoreOrAPort()
        {
            FishingGrounds g = Seeded();
            Assert.That(g.TryLanding(null, 950f, 2000f, 400, out float lx, out _), Is.True, "premises on the shore");
            Assert.That(lx, Is.GreaterThan(1024f));
            g.TryGetAt(lx, 2000f, out Ground mooring);
            Assert.That(mooring.DepthMetres, Is.GreaterThanOrEqualTo(FishingGrounds.DraughtMetres), "deep enough for a trawler");
            Assert.That(g.TryLanding(null, 300f, 1000f, 400, out _, out _), Is.False, "inland");
            Assert.That(g.TryLanding(new Port(), 300f, 1000f, 400, out float px, out float pz), Is.True, "a fish market by the port");
            Assert.That(px, Is.EqualTo(1500f));
            Assert.That(pz, Is.EqualTo(500f));
        }

        sealed class Quarry : INaturalResources
        {
            public bool Reaches(string resource, MapPoint at, int floorAreaM2) => resource == "aggregates";
            public double RemainingTonnes(string resource, string good, MapPoint at, int floorAreaM2) => 42;
            public double Extract(string resource, string good, MapPoint at, int floorAreaM2, double tonnes) => tonnes / 2;
        }

        [Test]
        public void TheEconomyCatchesTheFishAndDigsTheRestAsBefore()
        {
            FishingGrounds g = Seeded();
            var r = new FishingResources(() => g, new Quarry());
            var shore = new MapPoint(950, 2000);
            Assert.That(r.Reaches("fish", shore, 400), Is.True);
            Assert.That(r.Reaches("fish", new MapPoint(300, 1000), 400), Is.False, "nowhere to land a catch");
            Assert.That(r.Reaches("aggregates", shore, 400), Is.True);
            Assert.That(r.RemainingTonnes("aggregates", "aggregates", shore, 400), Is.EqualTo(42));
            Assert.That(r.Extract("aggregates", "aggregates", shore, 400, 10), Is.EqualTo(5));
            double left = r.RemainingTonnes("fish", "fish", shore, 400);
            Assert.That(left, Is.GreaterThan(FishingGrounds.MinimumCatchableTonnes));
            Assert.That(r.Extract("fish", "fish", shore, 400, 3), Is.EqualTo(3).Within(1e-6));
            Assert.That(r.RemainingTonnes("fish", "fish", shore, 400), Is.EqualTo(left - 3).Within(1e-2));
            Assert.That(new FishingResources(() => null, null).Reaches("fish", shore, 400), Is.False);
            Assert.That(new FishingResources(() => g, null, () => new Port()).Reaches("fish", new MapPoint(300, 1000), 400), Is.True, "at the port");
        }

        [Test]
        public void TheGroundsSaveAndGrowOnAsBefore()
        {
            FishingGrounds g = Seeded();
            g.StepDay(0);
            g.Catch(2000f, 2000f, FishingGrounds.ReachMetres, 40);
            byte[] bytes = Bytes(g);
            FishingGrounds back;
            using (var r = new BinaryReader(new MemoryStream(bytes))) back = FishingGrounds.Read(r);
            Assert.That(Bytes(back), Is.EqualTo(bytes));
            Assert.That(back.Seeded && back.Count == g.Count && back.LandedTonnes == g.LandedTonnes, Is.True);
            g.StepDay(7);
            back.StepDay(7);
            Assert.That(Bytes(back), Is.EqualTo(Bytes(g)), "the same bits");
            Assert.That(back.CatchableTonnes(2000f, 2000f, 3000f), Is.EqualTo(g.CatchableTonnes(2000f, 2000f, 3000f)));
        }

        [Test]
        public void BoatsGoOutAndComeBackByClosingTime()
        {
            Assert.That(FishingTrips.BoatsFor(0), Is.EqualTo(0));
            Assert.That(FishingTrips.BoatsFor(4), Is.EqualTo(1));
            Assert.That(FishingTrips.BoatsFor(13), Is.EqualTo(3));

            var hours = new OpeningHours(4 * 60, 16 * 60, OpeningHours.MondayToSaturday);
            FishingTrip t = FishingTrips.Plan(hours, 0, true, 1, 1100f, 2000f, 1100f + 9000f, 2000f);
            Assert.That(t.SailMinute, Is.EqualTo(4 * 60 + FishingTrips.StaggerMinutes));
            Assert.That(t.BackMinute, Is.EqualTo(16 * 60 - FishingTrips.StaggerMinutes));
            Assert.That(t.ArriveMinute - t.SailMinute, Is.EqualTo(30), "9 km at 18 km/h");
            Assert.That(t.BackMinute - t.HaulMinute, Is.EqualTo(30));

            Assert.That(FishingTrips.At(t, 1, 3 * 60).Phase, Is.EqualTo(TripPhase.InPort));
            BoatPosition outbound = FishingTrips.At(t, 1, t.SailMinute + 15);
            Assert.That(outbound.Phase, Is.EqualTo(TripPhase.Out));
            Assert.That(outbound.X, Is.EqualTo(1100f + 4500f).Within(1f), "half way out");
            BoatPosition arrived = FishingTrips.At(t, 1, t.ArriveMinute);
            Assert.That(arrived.Phase, Is.EqualTo(TripPhase.Fishing));
            Assert.That(arrived.X, Is.EqualTo(t.SpotX).Within(0.5f), "the net goes out where it arrives");
            Assert.That(arrived.Z, Is.EqualTo(t.SpotZ).Within(0.5f));
            Assert.That(arrived.HeadingX, Is.EqualTo(1f).Within(1e-3f), "heading on");
            Assert.That(FishingTrips.At(t, 1, t.HaulMinute + 15).Phase, Is.EqualTo(TripPhase.Back));
            BoatPosition home = FishingTrips.At(t, 1, t.BackMinute - 0.001);
            Assert.That(home.X, Is.EqualTo(1100f).Within(5f));
            Assert.That(FishingTrips.At(t, 1, t.BackMinute).Phase, Is.EqualTo(TripPhase.InPort));

            Assert.That(FishingTrips.Plan(hours, 6, true, 0, 0f, 0f, 9000f, 0f).Sails, Is.False, "Sunday off");
            Assert.That(FishingTrips.Plan(hours, 0, false, 0, 0f, 0f, 9000f, 0f).Sails, Is.False, "a gale");
            FishingTrip far = FishingTrips.Plan(hours, 0, true, 0, 0f, 0f, 500_000f, 0f);
            Assert.That(far.ArriveMinute, Is.EqualTo(far.HaulMinute), "too far: it turns for home half way through the day");
        }

        // Open sea 20 m deep with a headland (land at 1800 < x < 2200, z < 3000) between a harbour and the grounds.
        static float Headland(float x, float z) => x > 1800f && x < 2200f && z < 3000f ? 0f : 20f;

        [Test]
        public void BoatsGoRoundAHeadlandAlongTheWaterways()
        {
            WaterwayNetwork network = WaterwayBuilder.Build(new Vector2(0f, 0f), new Vector2(4096f, 4096f), Headland);
            Vector2[] course = FishingTrips.Course(network, null, 1000f, 500f, 3000f, 500f);
            Assert.That(course[0], Is.EqualTo(new Vector2(1000f, 500f)), "from the landing place");
            Assert.That(course[course.Length - 1], Is.EqualTo(new Vector2(3000f, 500f)), "to the ground");
            float length = FishingTrips.LengthOf(course);
            Assert.That(length, Is.GreaterThan(5000f), "round the headland's end (3 km out), not across it (2 km)");
            for (int i = 1; i < course.Length; i++)
            {
                float l = Vector2.Distance(course[i - 1], course[i]);
                for (float a = 0f; a <= l; a += 10f)
                {
                    Vector2 p = course[i - 1] + (course[i] - course[i - 1]) * (l > 0f ? a / l : 0f);
                    Assert.That(Headland(p.X, p.Y), Is.GreaterThan(0f), $"afloat at {p}");
                }
            }

            var hours = new OpeningHours(4 * 60, 16 * 60, OpeningHours.MondayToSaturday);
            FishingTrip t = FishingTrips.Plan(hours, 0, true, 0, course);
            Assert.That(t.ArriveMinute - t.SailMinute, Is.EqualTo((int)System.Math.Ceiling(length / 300f)), "steaming the whole course");
            BoatPosition halfway = FishingTrips.At(t, 0, (t.SailMinute + t.ArriveMinute) / 2.0);
            Assert.That(Headland(halfway.X, halfway.Z), Is.GreaterThan(0f));
            Assert.That(halfway.Z, Is.GreaterThan(1000f), "out round the point");
            for (double m = t.HaulMinute; m < t.BackMinute; m += 1)
            {
                BoatPosition p = FishingTrips.At(t, 0, m);
                Assert.That(Headland(p.X, p.Z), Is.GreaterThan(0f), $"afloat on the way home at minute {m}");
            }

            Assert.That(FishingTrips.Course(null, null, 1000f, 500f, 3000f, 500f).Length, Is.EqualTo(2), "no network: a straight line");
        }

        [Test]
        public void GalesKeepTheBoatsIn()
        {
            var calm = new WeatherState { WindSpeed = 4f, Visibility = 20_000f };
            var breeze = new WeatherState { WindSpeed = 12f, Visibility = 20_000f };
            var gale = new WeatherState { WindSpeed = 19f, Visibility = 20_000f };
            Assert.That(WeatherEffects.SeaWorkPermille(calm), Is.EqualTo(1000));
            Assert.That(WeatherEffects.SeaWorkPermille(breeze), Is.EqualTo(800));
            Assert.That(WeatherEffects.SeaWorkPermille(gale), Is.EqualTo(0));
            Assert.That(FishingTrips.BoatsAtSea(5, 1000), Is.EqualTo(5));
            Assert.That(FishingTrips.BoatsAtSea(5, 400), Is.EqualTo(2));
            Assert.That(FishingTrips.BoatsAtSea(5, 0), Is.EqualTo(0));
        }
    }
}
