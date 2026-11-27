using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Tests
{
    /// <summary>Snow on the roads and the winter service (<see cref="RoadSnow"/>). Pure: runs in .NET too.</summary>
    public sealed class RoadSnowTests
    {
        static WeatherState Snowing(float mmPerHour = 1f, float temperature = -3f) => new WeatherState
        {
            Temperature = temperature,
            PrecipitationRate = mmPerHour,
            PrecipitationKind = PrecipitationKind.Snow,
            Condition = WeatherCondition.Snow,
            CloudCover = 1f,
            Visibility = 2000f,
            SnowWater = 5f,
        };

        static WeatherState Dry(float temperature) => new WeatherState
        {
            Temperature = temperature,
            CloudCover = 0.2f,
            Visibility = 30000f,
            Condition = WeatherCondition.Clear,
        };

        static RoadSnowRoad Road(RoadClass roadClass, float laneKm = 1f, int users = 0) =>
            new RoadSnowRoad { Class = roadClass, LaneKm = laneKm, Lanes = 2f, Users = users };

        [Test]
        public void Snow_piles_up_and_slows_more_than_the_city_wide_factor()
        {
            var cell = new RoadSnowCell();
            WeatherState w = Snowing(1f);
            for (int h = 0; h < 6; h++)
            {
                RoadSnow.Weather(ref cell, w, 0f, Road(RoadClass.Local));
            }

            Assert.That(cell.Snow, Is.EqualTo(6f).Within(0.01f), "every mm that falls below freezing stays");
            Assert.That(RoadSnow.SpeedFactor(cell, w), Is.LessThan(0.6f), "deep snow on an unploughed road is worse than the city-wide 0.6");
            Assert.That(RoadSnow.SpeedFactor(new RoadSnowCell(), Dry(10f)), Is.EqualTo(1f), "a clear, dry road is not slowed");
        }

        [Test]
        public void City_wide_factor_leaves_lying_snow_to_the_roads()
        {
            WeatherState lying = Dry(-2f);
            lying.SnowWater = 4f;
            Assert.That(WeatherEffects.TrafficSpeedFactor(lying), Is.EqualTo(0.6f).Within(1e-6f));
            Assert.That(WeatherEffects.TrafficSpeedFactor(lying, snowPerRoad: true), Is.EqualTo(1f));
            Assert.That(WeatherEffects.TrafficHeadwayFactor(lying, snowPerRoad: true), Is.EqualTo(1f));
            Assert.That(WeatherEffects.TrafficSpeedFactor(Snowing(), snowPerRoad: true), Is.LessThan(1f), "falling snow still slows everyone");
        }

        [Test]
        public void Warmth_and_sun_melt_it()
        {
            var warm = new RoadSnowCell { Snow = 2f };
            RoadSnow.Weather(ref warm, Dry(4f), 0f, Road(RoadClass.Local));
            Assert.That(warm.Snow, Is.EqualTo(2f - 0.6f).Within(0.01f));

            var shade = new RoadSnowCell { Snow = 2f };
            var sunny = new RoadSnowCell { Snow = 2f };
            RoadSnow.Weather(ref shade, Dry(-2f), 0f, Road(RoadClass.Local));
            RoadSnow.Weather(ref sunny, Dry(-2f), 500f, Road(RoadClass.Local));
            Assert.That(shade.Snow, Is.EqualTo(2f), "no melt below freezing in the dark");
            Assert.That(sunny.Snow, Is.LessThan(shade.Snow), "the sun melts snow on asphalt a little below freezing");

            var gone = new RoadSnowCell { Snow = 0.5f, Packed = 0.5f };
            RoadSnow.Weather(ref gone, Dry(10f), 0f, Road(RoadClass.Local));
            Assert.That(gone.IsClear, Is.True);
        }

        [Test]
        public void Traffic_packs_the_snow()
        {
            var quiet = new RoadSnowCell { Snow = 3f };
            var busy = new RoadSnowCell { Snow = 3f };
            RoadSnow.Weather(ref quiet, Dry(-3f), 0f, Road(RoadClass.Local));
            RoadSnow.Weather(ref busy, Dry(-3f), 0f, Road(RoadClass.Arterial, users: 20));
            Assert.That(quiet.Packed, Is.EqualTo(0f));
            Assert.That(busy.Packed, Is.GreaterThan(0f));
            Assert.That(busy.Snow + busy.Packed, Is.EqualTo(3f).Within(0.001f), "packing moves snow, it does not melt it");
            Assert.That(RoadSnow.SpeedFactor(busy, Dry(-3f)), Is.LessThan(RoadSnow.SpeedFactor(quiet, Dry(-3f))), "packed snow and ice are slipperier");
        }

        [Test]
        public void Service_ploughs_motorways_before_local_streets()
        {
            // Two trucks: 30 lane-km an hour. The local street comes first in segment order but last in priority.
            var cells = new[] { new RoadSnowCell { Snow = 3f }, new RoadSnowCell { Snow = 3f }, new RoadSnowCell { Snow = 3f } };
            var roads = new[] { Road(RoadClass.Local, 20f), Road(RoadClass.Motorway, 20f), Road(RoadClass.Collector, 20f) };
            WinterWork work = RoadSnow.Service(cells, roads, 3, Dry(-1f), WinterServiceLevel.Basic);

            Assert.That(cells[1].Snow, Is.LessThanOrEqualTo(0.1f), "motorway ploughed");
            Assert.That(cells[2].Snow, Is.LessThanOrEqualTo(0.1f), "collector ploughed next");
            Assert.That(cells[0].Snow, Is.EqualTo(3f), "the fleet ran out before the local street");
            Assert.That(cells[1].GritHours, Is.EqualTo(RoadSnow.GritLasts), "ploughed and gritted below freezing");
            Assert.That(work.Ploughed, Is.EqualTo(2));
            Assert.That(work.TruckHours, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(work.CostCents, Is.EqualTo(2 * RoadSnow.CentsPerTruckHour));
        }

        [Test]
        public void No_service_no_work_and_footways_are_left()
        {
            var cells = new[] { new RoadSnowCell { Snow = 3f }, new RoadSnowCell { Snow = 3f } };
            var roads = new[] { Road(RoadClass.Motorway), Road(RoadClass.Footway) };
            WinterWork off = RoadSnow.Service(cells, roads, 2, Dry(-1f), WinterServiceLevel.Off);
            Assert.That(off.Ploughed + off.Gritted, Is.EqualTo(0));
            Assert.That(off.CostCents, Is.EqualTo(0));
            Assert.That(RoadSnow.FleetMonthlyCents(WinterServiceLevel.Off), Is.EqualTo(0));

            RoadSnow.Service(cells, roads, 2, Dry(-1f), WinterServiceLevel.Full);
            Assert.That(cells[0].Snow, Is.LessThanOrEqualTo(0.1f));
            Assert.That(cells[1].Snow, Is.EqualTo(3f), "trucks do not plough footways");
        }

        [Test]
        public void Grit_stops_black_ice()
        {
            WeatherState freezingWet = Dry(-2f);
            freezingWet.GroundWetness = 0.6f;
            var bare = new RoadSnowCell();
            Assert.That(RoadSnow.Icy(bare, freezingWet), Is.True);
            Assert.That(RoadSnow.SpeedFactor(bare, freezingWet), Is.EqualTo(RoadSnow.IceSpeedFactor).Within(1e-6f));
            Assert.That(RoadSnow.NeedsGrit(bare, freezingWet), Is.True);

            var cells = new[] { bare };
            WinterWork work = RoadSnow.Service(cells, new[] { Road(RoadClass.Trunk) }, 1, freezingWet, WinterServiceLevel.Basic);
            Assert.That(work.Gritted, Is.EqualTo(1));
            Assert.That(work.Ploughed, Is.EqualTo(0));
            Assert.That(RoadSnow.Icy(cells[0], freezingWet), Is.False);
            Assert.That(RoadSnow.SpeedFactor(cells[0], freezingWet), Is.EqualTo(1f));

            // Salt wears off.
            for (int h = 0; h < RoadSnow.GritLasts; h++)
            {
                RoadSnow.Weather(ref cells[0], freezingWet, 0f, Road(RoadClass.Trunk));
            }

            Assert.That(cells[0].GritHours, Is.EqualTo(0));
        }

        [Test]
        public void Salted_roads_gather_less_snow()
        {
            var salted = new RoadSnowCell { GritHours = RoadSnow.GritLasts };
            var bare = new RoadSnowCell();
            RoadSnow.Weather(ref salted, Snowing(1f), 0f, Road(RoadClass.Local));
            RoadSnow.Weather(ref bare, Snowing(1f), 0f, Road(RoadClass.Local));
            Assert.That(salted.Snow, Is.LessThan(bare.Snow));
        }

        [Test]
        public void Same_weather_same_roads()
        {
            RoadSnowCell[] Run()
            {
                var cells = new RoadSnowCell[4];
                var roads = new[] { Road(RoadClass.Local, 3f, 4), Road(RoadClass.Motorway, 5f, 30), Road(RoadClass.Collector, 2f, 10), Road(RoadClass.Footway, 1f) };
                for (int h = 0; h < 48; h++)
                {
                    WeatherState w = h % 12 < 6 ? Snowing(0.8f, -4f + h * 0.1f) : Dry(-2f + h * 0.15f);
                    RoadSnow.Step(cells, roads, 4, w, h % 24 > 8 && h % 24 < 16 ? 300f : 0f, WinterServiceLevel.Standard);
                }

                return cells;
            }

            RoadSnowCell[] a = Run(), b = Run();
            for (int i = 0; i < a.Length; i++)
            {
                Assert.That(a[i].Snow, Is.EqualTo(b[i].Snow));
                Assert.That(a[i].Packed, Is.EqualTo(b[i].Packed));
                Assert.That(a[i].GritHours, Is.EqualTo(b[i].GritHours));
            }
        }

        [Test]
        public void Nothing_to_do_on_a_mild_dry_day()
        {
            Assert.That(RoadSnow.Matters(Dry(12f), anyLying: false), Is.False);
            Assert.That(RoadSnow.Matters(Snowing(), anyLying: false), Is.True);
            Assert.That(RoadSnow.Matters(Dry(12f), anyLying: true), Is.True);
        }
    }
}
