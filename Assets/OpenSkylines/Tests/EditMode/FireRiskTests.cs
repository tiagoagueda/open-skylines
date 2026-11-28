using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Fire spread risk (issue #125): fuel from greenery, density from roofs, firebreaks, the weather's danger, and what building fires take from it.</summary>
    public class FireRiskTests
    {
        // A 2000 m square map with 8 m terrain cells, its minimum corner at the origin.
        static NumberLayerSet Set() => new NumberLayerSet(0f, 0f, 2000f, 2000f, 8f);

        /// <summary>Woods west of x = 600, grassland from 600 to 1000, bare ground east of 1000.</summary>
        static NumberLayerSet Countryside()
        {
            NumberLayerSet set = Set();
            GreenCover.TreeCover(set).Fill((x, z) => x < 600f ? 0.5f : 0f);
            GreenCover.GreenSpace(set).Fill((x, z) => x < 600f ? 0.9f : x < 1000f ? 0.8f : 0f);
            return set;
        }

        static void Build(NumberLayerSet set, IReadOnlyList<HeatIsland.Surface> roofs = null, IReadOnlyList<HeatIsland.Surface> breaks = null,
            System.Func<float, float, bool> isWater = null, System.Func<float, float, float> fuelLeft = null)
        {
            FireRisk.Rebuild(FireRisk.Layer(set), FireRisk.Fuel(set), GreenCover.TreeCover(set), GreenCover.GreenSpace(set), roofs, breaks, isWater, fuelLeft);
        }

        [Test]
        public void LayersHaveTheDocumentedNamesSizesAndRange()
        {
            NumberLayerSet set = Set();
            NumberLayer risk = FireRisk.Layer(set);
            NumberLayer fuel = FireRisk.Fuel(set);
            Assert.That(risk.Name, Is.EqualTo("fire-risk"));
            Assert.That(fuel.Name, Is.EqualTo("fire-fuel"));
            Assert.That(risk.CellSize, Is.EqualTo(16f));
            Assert.That(fuel.CellSize, Is.EqualTo(16f));
            Assert.That(risk.Kind, Is.EqualTo(NumberLayerKind.Derived));
            Assert.That(risk.Max, Is.EqualTo(1f));
            Assert.That(FireRisk.Layer(set), Is.SameAs(risk));
        }

        [Test]
        public void AnEmptyMapHasNoRisk()
        {
            NumberLayerSet set = Set();
            Build(set);
            Assert.That(FireRisk.Layer(set).IsEmpty);
            Assert.That(FireRisk.Fuel(set).IsEmpty);
        }

        [Test]
        public void WoodsBurnMoreThanGrassAndBareGroundNotAtAll()
        {
            NumberLayerSet set = Countryside();
            Build(set);
            NumberLayer fuel = FireRisk.Fuel(set);
            float wood = fuel.Sample(300f, 1000f), grass = fuel.Sample(800f, 1000f), bare = fuel.Sample(1500f, 1000f);
            Assert.That(wood, Is.EqualTo(FireRisk.FuelOf(0.5f, 0.9f)).Within(1e-4));
            Assert.That(wood, Is.EqualTo(0.5f + 0.6f * 0.4f).Within(1e-4), "canopy counts whole, the green under it as grass");
            Assert.That(grass, Is.EqualTo(0.6f * 0.8f).Within(1e-4));
            Assert.That(wood, Is.GreaterThan(grass));
            Assert.That(bare, Is.EqualTo(0f));
            Assert.That(FireRisk.Layer(set).Sample(300f, 1000f), Is.EqualTo(wood).Within(1e-4), "no buildings: the risk is the fuel");
        }

        [Test]
        public void WaterHoldsNoFuelAndRoadsAreFirebreaks()
        {
            NumberLayerSet set = Countryside();
            // A 12 m wide road north to south through the wood, along cell centres x = 400.
            var road = new[] { HeatIsland.Surface.Strip(400f, 0f, 400f, 2000f, 6f) };
            Build(set, null, road, (x, z) => z > 1600f);
            NumberLayer fuel = FireRisk.Fuel(set);
            Assert.That(fuel.Sample(400f, 800f), Is.LessThan(fuel.Sample(300f, 800f) * 0.5f), "most of the cell is asphalt");
            Assert.That(fuel.Sample(300f, 1800f), Is.EqualTo(0f), "a lake");
            Assert.That(FireRisk.Layer(set).Sample(300f, 1800f), Is.EqualTo(0f));
        }

        [Test]
        public void BuildingsWallToWallCarryFireWithoutAnyGreenery()
        {
            NumberLayerSet set = Set();
            var roofs = new List<HeatIsland.Surface>();
            // A terrace block: 10 m wide houses, wall to wall, 12 m deep, from x = 1400 to 1600.
            for (int k = 0; k < 20; k++) roofs.Add(new HeatIsland.Surface(1405f + k * 10f, 1000f, 0f, 1f, 5f, 12f, 1f));
            Build(set, roofs);
            NumberLayer risk = FireRisk.Layer(set);
            float block = risk.Sample(1504f, 1000f);
            Assert.That(block, Is.GreaterThan(0.4f).And.AtMost(FireRisk.DensityWeight + 1e-4f));
            Assert.That(risk.Sample(1504f, 1200f), Is.EqualTo(0f), "away from the block");
            Assert.That(FireRisk.Fuel(set).IsEmpty, "roofs are no vegetation");

            // Greenery round the houses adds to it.
            NumberLayerSet leafy = Set();
            GreenCover.TreeCover(leafy).Fill((x, z) => 0.3f);
            GreenCover.GreenSpace(leafy).Fill((x, z) => 0.6f);
            Build(leafy, roofs);
            Assert.That(FireRisk.Layer(leafy).Sample(1504f, 1000f), Is.GreaterThan(block));
        }

        [Test]
        public void CombineIsEitherCarryingFire()
        {
            Assert.That(FireRisk.Combine(0f, 0f), Is.EqualTo(0f));
            Assert.That(FireRisk.Combine(0.5f, 0f), Is.EqualTo(0.5f).Within(1e-6));
            Assert.That(FireRisk.Combine(0f, FireRisk.DenseRoofShare), Is.EqualTo(FireRisk.DensityWeight).Within(1e-6));
            Assert.That(FireRisk.Combine(0f, 1f), Is.EqualTo(FireRisk.DensityWeight).Within(1e-6), "denser than wall to wall counts as wall to wall");
            Assert.That(FireRisk.Combine(0.5f, FireRisk.DenseRoofShare), Is.EqualTo(1f - 0.5f * (1f - FireRisk.DensityWeight)).Within(1e-6));
            Assert.That(FireRisk.Combine(1f, 1f), Is.EqualTo(1f));
        }

        [Test]
        public void BurntGroundLowersTheRiskButNotTheFuelLayer()
        {
            NumberLayerSet set = Countryside();
            Build(set, fuelLeft: (x, z) => x < 300f ? 0f : 1f);
            Assert.That(FireRisk.Layer(set).Sample(150f, 1000f), Is.EqualTo(0f), "burnt to the ground");
            Assert.That(FireRisk.Fuel(set).Sample(150f, 1000f), Is.GreaterThan(0.5f), "the fuel layer is the vegetation as it grows; the wildfire counts its own scars");
            Assert.That(FireRisk.Layer(set).Sample(450f, 1000f), Is.GreaterThan(0.5f));
        }

        [Test]
        public void RebuildingTwiceGivesTheSameBitsWhateverTheOrderOfRoofs()
        {
            var roofs = new List<HeatIsland.Surface>();
            for (int k = 0; k < 30; k++) roofs.Add(new HeatIsland.Surface(500f + k * 13.7f, 700f + (k % 5) * 9.1f, 0.6f, 0.8f, 6f, 4f, 1f));
            var reversed = new List<HeatIsland.Surface>(roofs);
            reversed.Reverse();
            NumberLayerSet a = Countryside(), b = Countryside();
            Build(a, roofs);
            Build(b, reversed);
            Assert.That(Bytes(FireRisk.Layer(a)), Is.EqualTo(Bytes(FireRisk.Layer(b))));
            Assert.That(Bytes(FireRisk.Fuel(a)), Is.EqualTo(Bytes(FireRisk.Fuel(b))));
        }

        static byte[] Bytes(NumberLayer layer)
        {
            using var s = new MemoryStream();
            using (var w = new BinaryWriter(s)) layer.Write(w);
            return s.ToArray();
        }

        [Test]
        public void TheWeatherMakesTheDanger()
        {
            float summer = FireRisk.Danger(36f, 0.15f, 12f, 0f, 0f, 0f, 0f, 0f);
            float spring = FireRisk.Danger(18f, 0.6f, 3f, 0.2f, 1f, 0f, 0f, 0f);
            float soaked = FireRisk.Danger(18f, 0.6f, 3f, 1f, 15f, 0f, 0f, 0f);
            Assert.That(summer, Is.GreaterThan(0.8f), "a hot, dry, windy day");
            Assert.That(FireRisk.ClassOf(summer), Is.EqualTo(FireDanger.Extreme));
            Assert.That(spring, Is.InRange(0.1f, 0.4f));
            Assert.That(soaked, Is.LessThan(spring * 0.2f), "wet ground after a day's rain");
            Assert.That(FireRisk.Danger(36f, 0.15f, 12f, 0f, 0f, 3f, 0f, 0f), Is.LessThan(summer * 0.2f), "it is raining");
            Assert.That(FireRisk.Danger(36f, 0.15f, 12f, 0f, 0f, 0f, 20f, 0f), Is.EqualTo(0f), "snow lies on the ground");
            Assert.That(FireRisk.Danger(18f, 0.6f, 3f, 0.2f, 1f, 0f, 0f, 1f), Is.GreaterThan(spring + 0.3f), "an extreme drought dries the fuel");

            var w = new WeatherState { Temperature = 36f, Humidity = 0.15f, WindSpeed = 12f, PrecipitationKind = PrecipitationKind.Snow, PrecipitationRate = 3f };
            Assert.That(FireRisk.Danger(w, 0f), Is.EqualTo(summer).Within(1e-6), "falling snow is not counted as rain (it lies, then it counts)");
        }

        [Test]
        public void DangerClassesFollowTheThresholds()
        {
            Assert.That(FireRisk.ClassOf(0f), Is.EqualTo(FireDanger.Low));
            Assert.That(FireRisk.ClassOf(0.2f), Is.EqualTo(FireDanger.Moderate));
            Assert.That(FireRisk.ClassOf(0.45f), Is.EqualTo(FireDanger.High));
            Assert.That(FireRisk.ClassOf(0.6f), Is.EqualTo(FireDanger.VeryHigh));
            Assert.That(FireRisk.ClassOf(0.99f), Is.EqualTo(FireDanger.Extreme));
        }

        [Test]
        public void BuildingFiresSpreadSoonerWhereTheRiskIsHigh()
        {
            Assert.That(FireRisk.SpreadExtraPercent(0f), Is.EqualTo(0));
            Assert.That(FireRisk.SpreadExtraPercent(0.5f), Is.EqualTo(50));
            Assert.That(FireRisk.SpreadExtraPercent(2f), Is.EqualTo(100));

            int sooner = 0, later = 0;
            for (uint seed = 1; seed <= 30; seed++)
            {
                ulong plain = FirstSpread(seed, 0), risky = FirstSpread(seed, 100);
                Assert.That(risky, Is.LessThanOrEqualTo(plain), "the same rolls against a doubled chance");
                if (risky < plain) sooner++;
                else later++;
            }

            Assert.That(sooner, Is.GreaterThan(0));
        }

        /// <summary>The tick a fire in house 1, unfought, first spreads to house 2 next door (ulong.MaxValue if not within an hour).</summary>
        static ulong FirstSpread(uint seed, int extra)
        {
            var fires = new CityFires { Seed = seed };
            fires.Ignite(1, 0f, 0f, 300, null, 1);
            var sites = new[]
            {
                new FireSite { Id = 1, X = 0f, Z = 0f, Radius = 5f, FightSeconds = 300 },
                new FireSite { Id = 2, X = 16f, Z = 0f, Radius = 5f, FightSeconds = 300, SpreadExtraPercent = extra },
            };
            var events = new List<FireEvent>();
            for (ulong t = 1; t <= 3600UL * SimConstants.TicksPerSecond; t++)
            {
                fires.Step(t, null, () => sites, events);
                foreach (FireEvent e in events)
                {
                    if (e.Kind == FireEventKind.Spread && e.Building == 2) return t;
                }

                events.Clear();
                if (fires.Count == 0) break;
            }

            return ulong.MaxValue;
        }
    }
}
