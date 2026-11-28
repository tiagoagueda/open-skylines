using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Flight corridors over the dense town (issue #425): a helicopter line goes
    /// round dense built-up cells along a river or a main road, and where none
    /// does the rules refuse it or have it fly higher at a cost; its noise falls
    /// under the way it flies, and the route is saved with the line.
    /// </summary>
    public class HeliCorridorsTests
    {
        static readonly long Y2035 = GameCalendar.ToMilliseconds(2035, 3, 1, 8);

        static readonly HeliPad West = new HeliPad { Id = 1, X = 200, Z = 2_000, Passengers = true };
        static readonly HeliPad East = new HeliPad { Id = 2, X = 3_800, Z = 2_000, Passengers = true };

        /// <summary>A town 4 km a side with a dense band (40 m blocks) from x 1 600 to 2 400 right across it, and a river along z 400 to 600 when asked.</summary>
        static HeliAirspace Town(bool river)
        {
            var space = new HeliAirspace(0, 0, 4_000, 4_000);
            for (float z = 100; z < 4_000; z += HeliAirspace.CellMetres)
            {
                for (float x = 1_700; x < 2_400; x += HeliAirspace.CellMetres) space.AddBuilding(x, z, 50_000, 40);
            }

            if (river)
            {
                for (float x = 0; x < 4_000; x += 50) space.AddCorridor(x, 500);
            }

            space.Finish(1.0f);
            return space;
        }

        static HelicopterServiceType Shuttle() => new HelicopterServiceType
        {
            Id = "t.heli", Seats = 6, CruiseSpeedMs = 60f, FlagFallCents = 5_000, PerKmCents = 1_000, CostPerFlightHourCents = 150_000, RangeKm = 600f,
        };

        [Test]
        public void ADenseBlockIsDenseAndTheOpenTownIsNot()
        {
            HeliAirspace space = Town(false);
            Assert.That(space.Cell(2_000, 2_000, out int cx, out int cz), Is.True);
            Assert.That(space.Dense(cx, cz), Is.True);
            Assert.That(space.Tallest(cx, cz), Is.EqualTo(40f));
            space.Cell(500, 2_000, out cx, out cz);
            Assert.That(space.Dense(cx, cz), Is.False);
            Assert.That(space.DenseCells, Is.EqualTo(4 * 20), "four columns of cells, twenty rows");
        }

        [Test]
        public void ALineOverOpenGroundFliesStraight()
        {
            var north = new HeliPad { Id = 3, X = 200, Z = 3_900, Passengers = true };
            var south = new HeliPad { Id = 4, X = 200, Z = 100, Passengers = true };
            HeliRoute r = HeliCorridors.Plan(Town(false), north, south, new HelicopterRules());
            Assert.That(r.Ok, Is.True);
            Assert.That(r.Points.Count, Is.EqualTo(2));
            Assert.That(r.ViaCorridor || r.High, Is.False);
            Assert.That(r.Km, Is.EqualTo(3.8).Within(1e-6));
        }

        [Test]
        public void ALineGoesRoundTheDenseTownAlongTheRiver()
        {
            HeliRoute r = HeliCorridors.Plan(Town(true), West, East, new HelicopterRules());
            Assert.That(r.Ok, Is.True, r.Refusal);
            Assert.That(r.ViaCorridor, Is.True);
            Assert.That(r.High, Is.False);
            Assert.That(r.Km, Is.GreaterThan(3.6), "longer than the straight line");
            Assert.That(r.Km, Is.LessThanOrEqualTo(3.6 * 1.6 + 1e-9), "within the detour allowed");
            Assert.That(r.Points[0], Is.EqualTo((West.X, West.Z)));
            Assert.That(r.Points[r.Points.Count - 1], Is.EqualTo((East.X, East.Z)));
            // Where it crosses the dense band it is over the river.
            bool crossed = false;
            for (int i = 1; i < r.Points.Count; i++)
            {
                (float ax, float az) = r.Points[i - 1];
                (float bx, float bz) = r.Points[i];
                if (ax <= 2_000 && bx >= 2_000)
                {
                    float z = az + (bz - az) * (2_000 - ax) / (bx - ax);
                    Assert.That(z, Is.InRange(400f, 600f), "over the river through the dense band");
                    crossed = true;
                }
            }

            Assert.That(crossed, Is.True);

            // Halfway along, on the way and heading somewhere.
            (float mx, float mz, float _) = r.At(0.5);
            Assert.That(mx, Is.InRange(200f, 3_800f));
            Assert.That(mz, Is.InRange(0f, 2_000f));
        }

        [Test]
        public void WithoutACorridorTheRulesRefuseOrFlyHigher()
        {
            HeliAirspace town = Town(false);
            HeliRoute refused = HeliCorridors.Plan(town, West, East, new HelicopterRules { NoCorridor = HeliOverflight.Refuse });
            Assert.That(refused.Ok, Is.False);
            Assert.That(refused.Refusal, Is.Not.Null);
            var set = new HeliLineSet();
            Assert.That(set.Add("t.heli", West, East, Shuttle(), out string why, refused), Is.EqualTo(0));
            Assert.That(why, Is.EqualTo(refused.Refusal));

            HeliRoute high = HeliCorridors.Plan(town, West, East, new HelicopterRules { NoCorridor = HeliOverflight.FlyHigh, MinClearanceM = 300f, ClimbRateMs = 5f });
            Assert.That(high.Ok, Is.True);
            Assert.That(high.High, Is.True);
            Assert.That(high.Points.Count, Is.EqualTo(2), "straight over");
            Assert.That(high.CruiseM, Is.EqualTo(340f), "300 m over the 40 m blocks");
            Assert.That(high.DenseKm, Is.EqualTo(0.8).Within(0.06), "the band is 800 m wide");
            Assert.That(high.ExtraMinutes, Is.EqualTo(2f * 40f / 5f / 60f).Within(1e-4), "40 m more up and down at 5 m/s");

            // Flying high costs more flight hours than the same hop straight at the usual height.
            HeliShuttleDay low = HeliShuttles.Day(Shuttle(), West, East, 60f, 500_000, 0);
            HeliShuttleDay higher = HeliShuttles.Day(Shuttle(), West, East, 60f, 500_000, 0, high);
            Assert.That(higher.FlightHours, Is.GreaterThan(low.FlightHours));
            Assert.That(higher.Departures, Is.EqualTo(low.Departures));

            // A detour longer than the rules allow is no corridor.
            HeliRoute tight = HeliCorridors.Plan(Town(true), West, East, new HelicopterRules { NoCorridor = HeliOverflight.Refuse, MaxDetour = 1.05f });
            Assert.That(tight.Ok, Is.False);
        }

        [Test]
        public void ACorridorThePlayerDrawsTakesALineRoundTheDenseTown()
        {
            var set = new HeliLineSet();
            Assert.That(set.Corridors.Add(new List<(float, float)> { (0f, 0f) }, out string why), Is.EqualTo(0));
            Assert.That(why, Is.Not.Null, "one point is no corridor");
            Assert.That(set.Corridors.Add(new List<(float, float)> { (0f, 0f), (100f, 0f) }, out why), Is.EqualTo(0), "too short");
            // Along z 3 500, across the dense band, and down to the pads' row at both ends.
            var line = new List<(float, float)> { (1_000f, 3_500f), (3_000f, 3_500f) };
            int n = set.Corridors.Add(line, out why);
            Assert.That(n, Is.EqualTo(1), why);
            Assert.That(set.Corridors.Nearest(2_000f, 3_530f, 100f), Is.EqualTo(n));
            Assert.That(set.Corridors.Nearest(2_000f, 3_000f, 100f), Is.EqualTo(0));

            HeliAirspace town = Town(false);
            var rules = new HelicopterRules { NoCorridor = HeliOverflight.Refuse };
            Assert.That(HeliCorridors.Plan(town, West, East, rules).Ok, Is.False, "no corridor yet");
            set.Corridors.AddTo(town);
            HeliRoute r = HeliCorridors.Plan(town, West, East, rules);
            Assert.That(r.Ok, Is.True, r.Refusal);
            Assert.That(r.ViaCorridor, Is.True);

            var ms = new MemoryStream();
            set.Write(new BinaryWriter(ms));
            var back = new HeliLineSet();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            Assert.That(back.Corridors.Line(n), Is.EqualTo(line));
            Assert.That(back.Corridors.Remove(n), Is.True);
            Assert.That(back.Corridors.Count, Is.EqualTo(0));
            back.Clear();
            Assert.That(back.Corridors.Count, Is.EqualTo(0));
        }

        [Test]
        public void TheNoiseFallsUnderTheWayItFlies()
        {
            HeliRoute r = HeliCorridors.Plan(Town(true), West, East, new HelicopterRules());
            List<Core.Traffic.NoiseLine> busy = HeliCorridors.PathNoise(r, 30, 85f, 60f, (x, z) => 10f);
            Assert.That(busy.Count, Is.EqualTo(r.Points.Count - 1), "a line source a leg");
            Assert.That(busy[0].HasHeights, Is.True);
            Assert.That(busy[0].Y0, Is.EqualTo(10f + r.CruiseM));
            Assert.That(busy[0].X0, Is.EqualTo(West.X));
            List<Core.Traffic.NoiseLine> quiet = HeliCorridors.PathNoise(r, 3, 85f, 60f, null);
            Assert.That(busy[0].PowerDb - quiet[0].PowerDb, Is.EqualTo(10f).Within(1e-3), "ten times the flights, ten decibels");
            Assert.That(HeliCorridors.PathNoise(r, 0, 85f, 60f, null), Is.Empty);
        }

        [Test]
        public void ALineReplansEachDayAndKeepsItsRouteInTheSave()
        {
            HelicopterServiceType heli = Shuttle();
            var set = new HeliLineSet();
            HeliAirspace town = Town(true);
            var rules = new HelicopterRules { NoCorridor = HeliOverflight.Refuse };
            HeliRoute route = HeliCorridors.Plan(town, West, East, rules);
            int line = set.Add("t.heli", West, East, heli, out string why, route);
            Assert.That(line, Is.EqualTo(1), why);
            var pads = new Dictionary<long, HeliPad> { [1] = West, [2] = East };
            HeliPad? Pad(long id) => pads.TryGetValue(id, out HeliPad p) ? p : (HeliPad?)null;
            HelicopterServiceType Type(string id) => id == "t.heli" ? heli : null;
            const long day = 24 * 3_600_000L;
            set.Update(Y2035, Pad, (a, b) => 90f, 300_000, 0, Type, (a, b) => HeliCorridors.Plan(town, a, b, rules));
            set.Update(Y2035 + day, Pad, (a, b) => 90f, 300_000, 0, Type, (a, b) => HeliCorridors.Plan(town, a, b, rules));
            HeliLine l = set.Line(line);
            Assert.That(l.Flying, Is.True);
            Assert.That(l.Route.ViaCorridor, Is.True);
            Assert.That(l.FlightKm(West, East), Is.EqualTo(l.Route.Km));

            var ms = new MemoryStream();
            set.Write(new BinaryWriter(ms));
            var back = new HeliLineSet();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            Assert.That(back.Line(line).Route.Points, Is.EqualTo(l.Route.Points));
            var again = new MemoryStream();
            back.Write(new BinaryWriter(again));
            Assert.That(again.ToArray(), Is.EqualTo(ms.ToArray()));

            // The river is built over and nothing goes round: under the refusing rules the line stops flying.
            HeliAirspace builtOver = Town(false);
            set.Update(Y2035 + 2 * day, Pad, (a, b) => 90f, 300_000, 0, Type, (a, b) => HeliCorridors.Plan(builtOver, a, b, rules));
            Assert.That(l.Flying, Is.False);
            Assert.That(l.Route.Ok, Is.False);
        }
    }
}
