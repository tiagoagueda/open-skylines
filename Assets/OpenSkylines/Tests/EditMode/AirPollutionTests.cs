using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Air pollution (issue #112): emission rates, drift with the wind, spreading, clearing, health, and the layer's Advect.</summary>
    public class AirPollutionTests
    {
        // A 4000 m by 4000 m map with 8 m cells, centred on the origin: 32 m air cells.
        const float OriginX = -2000f, OriginZ = -2000f, Size = 4000f, MapCell = 8f;

        static NumberLayerSet Set() => new NumberLayerSet(OriginX, OriginZ, Size, Size, MapCell);

        static double Total(NumberLayer layer)
        {
            double sum = 0;
            for (int j = 0; j < layer.CellsZ; j++)
            {
                for (int i = 0; i < layer.CellsX; i++)
                {
                    sum += layer.Get(i, j);
                }
            }

            return sum;
        }

        [Test]
        public void TheLayerIsSavedWith32MetreCells()
        {
            NumberLayer layer = AirPollution.Layer(Set());
            Assert.That(layer.Name, Is.EqualTo("air-pollution"));
            Assert.That(layer.Kind, Is.EqualTo(NumberLayerKind.Saved));
            Assert.That(layer.CellSize, Is.EqualTo(32f));
            Assert.That(layer.Min, Is.EqualTo(0f));
        }

        [Test]
        public void AdvectMovesAWholeCellAndKeepsTheTotal()
        {
            NumberLayer layer = AirPollution.Layer(Set());
            layer.Set(60, 60, 10f);
            layer.Advect(layer.CellSize, 0f);
            Assert.That(layer.Get(60, 60), Is.EqualTo(0f));
            Assert.That(layer.Get(61, 60), Is.EqualTo(10f));

            layer.Advect(-layer.CellSize * 0.5f, layer.CellSize * 0.5f);
            Assert.That(Total(layer), Is.EqualTo(10.0).Within(1e-4));
            Assert.That(layer.Get(61, 60), Is.EqualTo(2.5f).Within(1e-5f), "a quarter stays");
            Assert.That(layer.Get(60, 61), Is.EqualTo(2.5f).Within(1e-5f), "a quarter moves diagonally");
            Assert.Throws<ArgumentOutOfRangeException>(() => layer.Advect(layer.CellSize * 2f, 0f), "at most a cell a step");
        }

        [Test]
        public void AdvectCrossesTilesAndBlowsOffTheEdge()
        {
            NumberLayer layer = AirPollution.Layer(Set());
            layer.Set(63, 63, 4f); // the last cell of the first tile
            layer.Advect(layer.CellSize, layer.CellSize);
            Assert.That(layer.Get(64, 64), Is.EqualTo(4f), "into the diagonal tile");

            layer.Set(layer.CellsX - 1, 10, 7f);
            layer.Advect(layer.CellSize, 0f);
            Assert.That(layer.Get(layer.CellsX - 1, 10), Is.EqualTo(0f), "gone past the edge");
            Assert.That(Total(layer), Is.EqualTo(4.0).Within(1e-4));
        }

        [Test]
        public void TheWindCarriesSmogDownwind()
        {
            NumberLayer layer = AirPollution.Layer(Set());
            var sources = new List<AirSource> { new AirSource(0f, 0f, 100f, AirSourceKind.Industry) };
            var westerly = new AirWeather(4f, 270f, 0f, 15f); // from the west: drifts east
            for (int h = 0; h < 12; h++)
            {
                AirPollution.Step(layer, sources, westerly);
            }

            float east = layer.Sample(600f, 0f), west = layer.Sample(-600f, 0f);
            Assert.That(east, Is.GreaterThan(1f));
            Assert.That(east, Is.GreaterThan(west * 10f));
            Assert.That(layer.Sample(0f, 600f), Is.LessThan(east));
        }

        [Test]
        public void StepIsDeterministic()
        {
            byte[] Run()
            {
                NumberLayerSet set = Set();
                NumberLayer layer = AirPollution.Layer(set);
                var sources = new List<AirSource>
                {
                    new AirSource(-300f, 120f, 40f, AirSourceKind.Traffic),
                    new AirSource(250f, -80f, 90f, AirSourceKind.Industry),
                    new AirSource(10f, 10f, 3f, AirSourceKind.Heating),
                };
                for (int h = 0; h < 30; h++)
                {
                    AirPollution.Step(layer, sources, new AirWeather(h % 7, h * 37 % 360, h % 5 == 0 ? 2f : 0f, 5f));
                }

                using var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms)) set.Write(w);
                return ms.ToArray();
            }

            Assert.That(Run(), Is.EqualTo(Run()));
        }

        [Test]
        public void WindAndRainClearTheAirFaster()
        {
            var still = new AirWeather(0f, 0f, 0f, 15f);
            var windy = new AirWeather(8f, 0f, 0f, 15f);
            var rain = new AirWeather(0f, 0f, 2f, 15f);
            Assert.That(AirPollution.HalfLifeHours(still), Is.EqualTo(AirPollution.StillHalfLifeHours));
            Assert.That(AirPollution.Keep(windy), Is.LessThan(AirPollution.Keep(still)));
            Assert.That(AirPollution.Keep(rain), Is.LessThan(AirPollution.Keep(windy)));
            // The Padé form is close to 2^(-1/h).
            Assert.That(AirPollution.Keep(still), Is.EqualTo(Math.Pow(2, -1.0 / 12)).Within(1e-3));
        }

        [Test]
        public void CalmAirStaysPut()
        {
            NumberLayer layer = AirPollution.Layer(Set());
            AirPollution.Step(layer, new[] { new AirSource(0f, 0f, 50f, AirSourceKind.Power) }, new AirWeather(0f, 0f, 0f, 15f));
            Assert.That(layer.Sample(0f, 0f), Is.GreaterThan(layer.Sample(200f, 0f)));
            Assert.That(layer.Sample(200f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void EmissionRates()
        {
            Assert.That(AirPollution.TrafficGrams(10, 2), Is.EqualTo(10 * AirPollution.CarGramsPerHour + 2 * AirPollution.HeavyGramsPerHour));
            Assert.That(AirPollution.IndustryGrams(0, 100), Is.EqualTo(0f), "offices do not pollute");
            Assert.That(AirPollution.IndustryGrams(3, 100), Is.GreaterThan(AirPollution.IndustryGrams(1, 100)));
            Assert.That(AirPollution.IndustryGrams(9, 10), Is.EqualTo(AirPollution.IndustryGrams(3, 10)), "classes past heavy count as heavy");

            Assert.That(AirPollution.HeatingLoad(25f), Is.EqualTo(0f));
            Assert.That(AirPollution.HeatingLoad(-10f), Is.EqualTo(1f));
            Assert.That(AirPollution.HomeHeatingGrams(20f), Is.EqualTo(0f), "no heating in summer");

            float summer = AirPollution.FacilityGrams("heat.biomass_plant", 25f, out AirSourceKind kind);
            float winter = AirPollution.FacilityGrams("heat.biomass_plant", -5f, out _);
            Assert.That(kind, Is.EqualTo(AirSourceKind.Heating));
            Assert.That(summer, Is.GreaterThan(0f), "hot water all year");
            Assert.That(winter, Is.GreaterThan(summer * 3f));
            Assert.That(AirPollution.FacilityGrams("power.waste_to_energy", 25f, out kind), Is.EqualTo(40f));
            Assert.That(kind, Is.EqualTo(AirSourceKind.Power));
            Assert.That(AirPollution.FacilityGrams("power.solar", 25f, out _), Is.EqualTo(0f));
        }

        [Test]
        public void CompassPointsAndDownwind()
        {
            Assert.That(AirPollution.CompassPoint(0f), Is.EqualTo(0));
            Assert.That(AirPollution.CompassPoint(359f), Is.EqualTo(0));
            Assert.That(AirPollution.CompassPoint(90f), Is.EqualTo(4));
            Assert.That(AirPollution.CompassPoint(-90f), Is.EqualTo(12));
            AirPollution.Downwind(270f, out float x, out float z);
            Assert.That(x, Is.EqualTo(1f), "a westerly blows east");
            Assert.That(z, Is.EqualTo(0f).Within(1e-6f));
        }

        [Test]
        public void HealthAndBands()
        {
            Assert.That(AirPollution.HealthPenalty(0f), Is.EqualTo(0));
            Assert.That(AirPollution.HealthPenalty(10f), Is.EqualTo(0));
            Assert.That(AirPollution.HealthPenalty(22f), Is.EqualTo(2));
            Assert.That(AirPollution.HealthPenalty(1000f), Is.EqualTo(AirPollution.MaxHealthPenalty));
            Assert.That(AirPollution.HealthPenalty(float.NaN), Is.EqualTo(0));
            Assert.That(AirPollution.Band(5f), Is.EqualTo(0));
            Assert.That(AirPollution.Band(30f), Is.EqualTo(3));
            Assert.That(AirPollution.Band(100f), Is.EqualTo(5));
        }
    }
}
