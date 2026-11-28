using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>River flow from the rain over each catchment, passed downstream (issue #393).</summary>
    public class RiverFlowTests
    {
        const float Side = 4000f;

        // A valley along z = 2000 falling towards +x.
        static float Ground(float x, float z) => 0.01f * (Side - x) + 0.02f * Math.Abs(z - 2000f) + 1f;

        static RiverLine Line(float width, float x0, float z0, float x1, float z1)
        {
            float length = (float)Math.Sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0));
            int points = Math.Max(2, (int)(length / 100f) + 1);
            var xs = new float[points];
            var zs = new float[points];
            for (int p = 0; p < points; p++)
            {
                float t = p / (float)(points - 1);
                xs[p] = x0 + (x1 - x0) * t;
                zs[p] = z0 + (z1 - z0) * t;
            }

            return new RiverLine(width, xs, zs);
        }

        // A main river rising on the map, and a stream joining it from the side.
        static RiverFlow Valley(float mainStartX = 400f) => new RiverFlow(
            new List<RiverLine> { Line(25f, mainStartX, 2000f, Side, 2000f), Line(3f, 2000f, 3800f, 2000f, 2000f) },
            0f, 0f, Side, Side, -100f, Ground);

        static RiverWeather Weather(double hours, double mmPerHour, double temperatureC)
        {
            var w = new RiverWeather();
            w.Add(hours, mmPerHour, temperatureC);
            return w;
        }

        static void Run(RiverFlow flow, int steps, double mmPerHour, double temperatureC, IReadOnlyList<RiverExchange> exchanges = null)
        {
            for (int i = 0; i < steps; i++)
            {
                flow.Step(Weather(3d, mmPerHour, temperatureC), 1000, exchanges, 2030);
            }
        }

        [Test]
        public void TheNetworkFollowsTheLinesAndSharesOutTheLand()
        {
            RiverFlow flow = Valley();
            Assert.That(flow.Count, Is.EqualTo(3), "the main river in two stretches, the stream in one");
            RiverReach main0 = flow.Reach(0), main1 = flow.Reach(1), stream = flow.Reach(2);
            Assert.That(main0.Down, Is.EqualTo(1));
            Assert.That(main1.Down, Is.EqualTo(-1), "leaves the map");
            Assert.That(stream.Down, Is.EqualTo(0), "joins the stretch it ends on");
            var order = new List<int>(flow.UpstreamFirst);
            Assert.That(order.IndexOf(2), Is.LessThan(order.IndexOf(0)));
            Assert.That(order.IndexOf(0), Is.LessThan(order.IndexOf(1)));

            double total = 0d;
            foreach (RiverReach r in flow.Reaches)
            {
                Assert.That(r.CatchmentM2, Is.GreaterThan(0d));
                total += r.CatchmentM2;
            }

            Assert.That(total, Is.LessThanOrEqualTo(Side * Side * 1.01));
            Assert.That(main1.UpstreamM2, Is.EqualTo(total).Within(1e-6).Percent, "the last stretch drains everything");
            Assert.That(flow.DrainsTo(2000f, 3000f), Is.EqualTo(2).Or.EqualTo(0), "the slope by the stream drains to the stream or the river it joins");
            Assert.That(main0.EdgeMeanM3s, Is.EqualTo(0d), "rises on the map");
        }

        [Test]
        public void FlowsAddUpDownstream()
        {
            RiverFlow flow = Valley();
            Run(flow, 80, 0.2, 10);
            RiverReach main0 = flow.Reach(0), main1 = flow.Reach(1), stream = flow.Reach(2);
            Assert.That(stream.FlowM3s, Is.GreaterThan(0d));
            Assert.That(main0.InflowM3s, Is.GreaterThanOrEqualTo(stream.FlowM3s));
            Assert.That(main1.FlowM3s, Is.GreaterThan(main0.FlowM3s * 0.99));
            Assert.That(main1.FlowM3s, Is.GreaterThan(stream.FlowM3s));
        }

        [Test]
        public void RainRaisesTheFlowLaterAndItFallsBackSlowly()
        {
            RiverFlow flow = Valley();
            Run(flow, 40, 0, 12);
            RiverReach last = flow.Reach(1);
            double before = last.FlowM3s;

            flow.Step(Weather(6d, 8d, 12d), 1000, null, 2030);
            double during = last.FlowM3s;
            Run(flow, 2, 0, 12);
            double after = last.FlowM3s;
            Run(flow, 40, 0, 12);
            double later = last.FlowM3s;

            Assert.That(during, Is.GreaterThan(before));
            Assert.That(Math.Max(during, after), Is.GreaterThan(before * 1.5), "a storm shows in the river");
            Assert.That(later, Is.LessThan(Math.Max(during, after)), "and passes");
            Assert.That(later, Is.GreaterThan(before * 0.5), "groundwater keeps it up");
        }

        [Test]
        public void GroundwaterKeepsRiversRunningInADrySpell()
        {
            RiverFlow flow = Valley();
            double start = flow.Reach(1).FlowM3s;
            Run(flow, 8 * 90, 0, 25);
            Assert.That(flow.Reach(1).FlowM3s, Is.GreaterThan(0d));
            Assert.That(flow.Reach(1).FlowM3s, Is.LessThan(start));
            Assert.That(flow.Reach(1).LowestM3s, Is.LessThanOrEqualTo(flow.Reach(1).FlowM3s));
        }

        [Test]
        public void ARiverFromBeyondTheMapBringsItsFlow()
        {
            RiverFlow wide = Valley(mainStartX: 0f);
            Assert.That(wide.Reach(0).EdgeMeanM3s, Is.EqualTo(RiverFlow.EdgeMeanFromWidth(25f)));
            Assert.That(RiverFlow.EdgeMeanFromWidth(25f), Is.EqualTo(30.9).Within(0.1));
            Assert.That(RiverFlow.EdgeMeanFromWidth(3f), Is.LessThan(1d));
            Assert.That(wide.Reach(2).EdgeMeanM3s, Is.EqualTo(0d), "the stream rises on the map");

            Run(wide, 10, 0, 10);
            Assert.That(wide.Reach(0).FlowM3s, Is.GreaterThan(RiverFlow.EdgeMeanFromWidth(25f) * 0.99));

            wide.SetEdgeMean(0, 100d);
            Run(wide, 10, 0, 10);
            Assert.That(wide.Reach(1).FlowM3s, Is.GreaterThan(100d));
        }

        [Test]
        public void IntakesTakeOutAndOutfallsPutIn()
        {
            RiverFlow a = Valley(), b = Valley();
            Run(a, 20, 0.1, 10);
            Run(b, 20, 0.1, 10, new[] { new RiverExchange(0, -0.01) });
            Assert.That(b.Reach(1).FlowM3s, Is.LessThan(a.Reach(1).FlowM3s));
            Assert.That(b.Reach(0).TakenM3s, Is.EqualTo(0.01).Within(1e-9));

            RiverFlow c = Valley();
            Run(c, 20, 0, 10, new[] { new RiverExchange(0, -1000d) });
            Assert.That(c.Reach(0).FlowM3s, Is.EqualTo(0d).Within(1e-9), "no more than there is");
            Assert.That(c.Reach(0).TakenM3s, Is.LessThan(1000d));

            RiverFlow d = Valley();
            Run(d, 20, 0.1, 10, new[] { new RiverExchange(2, 0.5) });
            Assert.That(d.Reach(1).FlowM3s, Is.GreaterThan(a.Reach(1).FlowM3s + 0.4));
        }

        [Test]
        public void ADamSetsWhatAStretchLetsOut()
        {
            RiverFlow flow = Valley();
            flow.SetRelease(0, 0.123);
            Run(flow, 4, 0.5, 10);
            Assert.That(flow.Reach(0).Regulated, Is.True);
            Assert.That(flow.Reach(0).FlowM3s, Is.EqualTo(0.123));
            Assert.That(flow.Reach(0).InflowM3s, Is.GreaterThan(0d), "what reaches the reservoir");
            Assert.That(flow.Reach(1).InflowM3s, Is.GreaterThanOrEqualTo(0.123));

            flow.ClearRelease(0);
            Run(flow, 1, 0.5, 10);
            Assert.That(flow.Reach(0).Regulated, Is.False);
        }

        [Test]
        public void SealedGroundRunsOffMore()
        {
            RiverFlow green = Valley(), paved = Valley();
            green.RefreshCover((x, z) => (0f, 1f));
            paved.RefreshCover((x, z) => (1f, 0f));
            Assert.That(paved.Reach(1).SealedShare, Is.EqualTo(1f));
            paved.Step(Weather(6d, 6d, 12d), 1000, null, 2030);
            green.Step(Weather(6d, 6d, 12d), 1000, null, 2030);
            Assert.That(paved.Reach(1).FlowM3s, Is.GreaterThan(green.Reach(1).FlowM3s * 1.5));
        }

        [Test]
        public void SavedRiversCarryOnExactly()
        {
            RiverFlow a = Valley();
            for (int i = 0; i < 30; i++) a.Step(Weather(3d, i % 7 == 0 ? 4d : 0d, 8 + i % 5), 900, null, 2030 + i / 20);

            var stream = new MemoryStream();
            a.Write(new BinaryWriter(stream));
            byte[] saved = stream.ToArray();

            RiverFlow b = Valley();
            Assert.That(b.Read(new BinaryReader(new MemoryStream(saved))), Is.True);
            for (int i = 0; i < 10; i++)
            {
                a.Step(Weather(3d, i % 3, 10), 800, null, 2031);
                b.Step(Weather(3d, i % 3, 10), 800, null, 2031);
            }

            for (int r = 0; r < a.Count; r++)
            {
                Assert.That(b.Reach(r).FlowM3s, Is.EqualTo(a.Reach(r).FlowM3s));
                Assert.That(b.Reach(r).YearlyMeanM3s, Is.EqualTo(a.Reach(r).YearlyMeanM3s));
            }

            // Other rivers: not read, and the data is passed over.
            var other = new RiverFlow(new List<RiverLine> { Line(10f, 100f, 1000f, 3900f, 1000f) }, 0f, 0f, Side, Side, -100f, Ground);
            var reader = new BinaryReader(new MemoryStream(saved));
            Assert.That(other.Read(reader), Is.False);
            Assert.That(reader.BaseStream.Position, Is.EqualTo(saved.Length));

            var skipper = new BinaryReader(new MemoryStream(saved));
            RiverFlow.Skip(skipper);
            Assert.That(skipper.BaseStream.Position, Is.EqualTo(saved.Length));
        }

        [Test]
        public void TheSameWeatherGivesTheSameRivers()
        {
            byte[] Once()
            {
                RiverFlow f = Valley();
                f.RefreshCover((x, z) => (x > 2000f ? 0.5f : 0f, 0.2f));
                for (int i = 0; i < 50; i++) f.Step(Weather(3d, i % 4 == 0 ? 3d : 0d, 15), 700, new[] { new RiverExchange(0, -0.001) }, 2030);
                var s = new MemoryStream();
                f.Write(new BinaryWriter(s));
                return s.ToArray();
            }

            Assert.That(Once(), Is.EqualTo(Once()));
        }

        [Test]
        public void AYearOfLisbonWeatherRunsOffASensibleShare()
        {
            RiverFlow flow = Valley();
            long start = GameCalendar.ToMilliseconds(2030, 1, 1);
            double rain = 0d, runoff = 0d, area = 0d;
            foreach (RiverReach r in flow.Reaches) area += r.CatchmentM2;
            double february = 0d, august = 0d;
            for (int step = 0; step < 365 * 8; step++)
            {
                var w = new RiverWeather();
                for (int h = 0; h < 3; h++)
                {
                    WeatherSample s = StandInClimate.Sample(7u, start + (step * 3 + h) * GameCalendar.MsPerHour);
                    w.Add(1d, s.RainMmPerHour, s.TemperatureC);
                }

                flow.Step(w, 1000, null, 2030);
                rain += w.WaterMm;
                foreach (RiverReach r in flow.Reaches) runoff += r.LocalM3s * 3d * 3600d;
                int month = GameCalendar.ToDate(start + step * 3 * GameCalendar.MsPerHour).Month;
                if (month == 2) february += flow.Reach(1).FlowM3s;
                if (month == 8) august += flow.Reach(1).FlowM3s;
            }

            double ratio = runoff / (rain / 1000d * area);
            Assert.That(rain, Is.GreaterThan(400d), "a year of Lisbon rain");
            Assert.That(ratio, Is.InRange(0.08, 0.6));
            Assert.That(august, Is.LessThan(february / 2), "low in late summer");
        }

        [Test]
        public void AStreamCannotSupplyWhatARiverDoes()
        {
            FacilityType works = UtilityCatalog.Facility("water.river_works");
            FacilityType hydro = UtilityCatalog.Facility("power.small_hydro");
            Assert.That(RiverIntakes.FullAtM3s(works), Is.EqualTo(0.2 / RiverIntakes.WaterTakeShare).Within(1e-9));
            Assert.That(RiverIntakes.Permille(works, 30d), Is.EqualTo(1000));
            Assert.That(RiverIntakes.Permille(works, 0.2), Is.EqualTo(300));
            Assert.That(RiverIntakes.Permille(works, 0d), Is.EqualTo(0));
            Assert.That(RiverIntakes.Permille(hydro, 30d), Is.EqualTo(1000));
            Assert.That(RiverIntakes.Permille(hydro, 1d), Is.LessThan(100));
        }
    }
}
