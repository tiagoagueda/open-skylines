using NUnit.Framework;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Terrain.Layers;

namespace OpenSquare.Tests
{
    /// <summary>Land value per plot (issue #109): the index, the layer it is built into, and how plots read it.</summary>
    public class LandValueTests
    {
        const float OriginX = -1000f, OriginZ = -1000f, Width = 2000f, Length = 2000f, MapCell = 8f;

        static NumberLayerSet Set() => new NumberLayerSet(OriginX, OriginZ, Width, Length, MapCell);

        /// <summary>A straight east-west street along z = 0 from x = -400 to 400.</summary>
        static LandValueSources Street()
        {
            var s = new LandValueSources();
            for (float x = -400f; x <= 400f; x += LandValue.RoadStepMetres) s.RoadPoints.Add((x, 0f));
            return s;
        }

        static LayerArea Plot(float x, float z) => new LayerArea(x - 8f, z - 8f, x + 8f, z + 8f);

        [Test]
        public void AnOrdinaryPlaceIsWorthTheReference()
        {
            Assert.That(LandValue.Index(LandValueInputs.Neutral), Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void GoodThingsRaiseItAndNuisancesLowerIt()
        {
            float neutral = LandValue.Index(LandValueInputs.Neutral);
            LandValueInputs x = LandValueInputs.Neutral;
            x.Amenity = 100f;
            Assert.That(LandValue.Index(x), Is.EqualTo(neutral + LandValue.AmenityShare).Within(1e-5f));
            x = LandValueInputs.Neutral;
            x.Water = 1f;
            x.Green = 1f;
            Assert.That(LandValue.Index(x), Is.GreaterThan(neutral));
            x = LandValueInputs.Neutral;
            x.NoiseDb = 80f;
            Assert.That(LandValue.Index(x), Is.EqualTo(1f - LandValue.NoiseLoss).Within(1e-5f));
            x.NoiseDb = 40f;
            Assert.That(LandValue.Index(x), Is.EqualTo(1f).Within(1e-5f), "quiet streets lose nothing");
            x = LandValueInputs.Neutral;
            x.AirMicrograms = 30f;
            Assert.That(LandValue.Index(x), Is.LessThan(neutral));
            x = LandValueInputs.Neutral;
            x.Accessibility = 0f;
            Assert.That(LandValue.Index(x), Is.EqualTo(LandValue.AccessLow).Within(1e-5f));
            x.Accessibility = 1f;
            Assert.That(LandValue.Index(x), Is.EqualTo(LandValue.AccessHigh).Within(1e-5f));
            x = LandValueInputs.Neutral;
            x.DemandPermille = 1000;
            Assert.That(LandValue.Index(x), Is.EqualTo(LandValue.DemandHigh).Within(1e-5f));
        }

        [Test]
        public void ThePlaceSaysWhatMovesItsValueHeaviestFirst()
        {
            LandValueInputs x = LandValueInputs.Neutral;
            x.Water = 1f;
            x.NoiseDb = 80f;
            x.Amenity = 5f;
            LandValueExplanation e = LandValue.ExplainPlace(x);
            Assert.That(e.IndexPermille, Is.EqualTo((int)System.Math.Round(LandValue.Index(x) * 1000f)));
            var main = e.Main();
            Assert.That(main.Count, Is.EqualTo(3));
            Assert.That(main[0].Kind, Is.EqualTo(LandValueFactorKind.Noise));
            Assert.That(main[0].Permille, Is.EqualTo(-350));
            Assert.That(main[1].Kind, Is.EqualTo(LandValueFactorKind.Water));
            Assert.That(main[1].Permille, Is.EqualTo(250));
            Assert.That(main[2].Kind, Is.EqualTo(LandValueFactorKind.Services));
            Assert.That(e.Main(most: 1).Count, Is.EqualTo(1));
            Assert.That(LandValue.ExplainPlace(LandValueInputs.Neutral).Main(), Is.Empty, "an ordinary place has nothing to say");
        }

        [Test]
        public void AnAreaIsExplainedAsTheLayerIsBuilt()
        {
            NumberLayerSet set = Set();
            LandValueSources sources = Street();
            sources.Amenities.Add(new LandValueAmenity { X = 0f, Z = 0f, RadiusMetres = 500f, Points = 80f });
            sources.GreenPoints.Add((0f, 20f));
            sources.DemandPermille = 800;
            NumberLayer layer = LandValue.Build(set, sources);

            LandValueExplanation here = LandValue.Explain(set, sources, 4f, 20f, 0f);
            Assert.That(here.Places, Is.EqualTo(1));
            Assert.That(here.IndexPermille, Is.EqualTo(layer.Nearest(4f, 20f) / LandValue.ReferenceEurosPerM2 * 1000f).Within(10f));
            Assert.That(here.Main().Exists(f => f.Kind == LandValueFactorKind.Services && f.Permille > 0), Is.True);
            Assert.That(here.Main().Exists(f => f.Kind == LandValueFactorKind.Parks && f.Permille > 0), Is.True);
            Assert.That(here.Main().Exists(f => f.Kind == LandValueFactorKind.Demand && f.Permille > 0), Is.True);

            LandValueExplanation area = LandValue.Explain(set, sources, 0f, 0f, 150f);
            Assert.That(area.Places, Is.GreaterThan(1));
            Assert.That(area.Places, Is.LessThan(36), "places away from the road are not building land");
            Assert.That(LandValue.Explain(set, sources, 0f, 700f, 100f).Places, Is.Zero);
            Assert.That(layer.Nearest(4f, 20f), Is.GreaterThan(LandValue.ReferenceEurosPerM2), "explaining leaves the layer alone");
        }

        [Test]
        public void SewageWasteAndTankersAreListedAsFactors()
        {
            NumberLayerSet set = Set();
            LandValueSources sources = Street();
            LandValue.Build(set, sources);
            LandValueExplanation clean = LandValue.Explain(set, sources, 4f, 20f, 0f);

            sources.Penalties = (x, z) =>
            {
                LandValuePenalties p = LandValuePenalties.None;
                p.SewagePermille = 800;
                p.HazardPermille = 900;
                return p;
            };
            LandValueExplanation here = LandValue.Explain(set, sources, 4f, 20f, 0f);
            System.Collections.Generic.List<LandValueFactor> main = here.Main();
            Assert.That(main[0].Kind, Is.EqualTo(LandValueFactorKind.Sewage));
            Assert.That(main[0].Permille, Is.EqualTo(-200));
            Assert.That(main[1].Kind, Is.EqualTo(LandValueFactorKind.Hazard));
            Assert.That(main[1].Permille, Is.EqualTo(-100));
            Assert.That(main.Exists(f => f.Kind == LandValueFactorKind.Waste || f.Kind == LandValueFactorKind.WasteFacility), Is.False, "none: not listed");
            Assert.That(here.IndexPermille, Is.EqualTo(clean.IndexPermille * 720 / 1000).Within(2), "the index counts them as the plot's value does");
        }

        [Test]
        public void IndexStaysInItsRange()
        {
            LandValueInputs x = LandValueInputs.Neutral;
            x.NoiseDb = 120f;
            x.AirMicrograms = 500f;
            x.Accessibility = 0f;
            x.DemandPermille = 0;
            Assert.That(LandValue.Index(x), Is.GreaterThanOrEqualTo(LandValue.MinIndex));
            x = new LandValueInputs { Accessibility = 1f, Amenity = 1000f, Green = 1f, Water = 1f, View = 1f, TreeCover = 1f, NoiseDb = 0f, AirMicrograms = 0f, DemandPermille = 1000 };
            Assert.That(LandValue.Index(x), Is.LessThanOrEqualTo(LandValue.MaxIndex));
        }

        [Test]
        public void LayerCoversOnlyLandInReachOfARoad()
        {
            NumberLayerSet set = Set();
            NumberLayer layer = LandValue.Build(set, Street());
            Assert.That(layer.Name, Is.EqualTo(LandValue.LayerName));
            Assert.That(layer.Kind, Is.EqualTo(NumberLayerKind.Derived), "worked out again after a load, never saved");
            Assert.That(layer.CellSize, Is.EqualTo(LandValue.CellMetres));
            Assert.That(layer.Nearest(0f, 24f), Is.EqualTo(LandValue.ReferenceEurosPerM2).Within(0.01f));
            Assert.That(layer.Nearest(0f, 400f), Is.EqualTo(0f), "far from roads is not building land");
            Assert.That(LandValue.PlotPermille(layer, Plot(0f, 24f)), Is.EqualTo(1000));
            Assert.That(LandValue.PlotPermille(layer, Plot(0f, 400f)), Is.EqualTo(1000), "no value reads as ordinary");
            Assert.That(ReferenceEquals(set.Get(LandValue.LayerName), layer));
        }

        [Test]
        public void ServicesParksAndWaterRaiseValuesNearThem()
        {
            NumberLayerSet set = Set();
            LandValueSources s = Street();
            s.Amenities.Add(new LandValueAmenity { X = -350f, Z = 0f, RadiusMetres = 100f, Points = 50f });
            s.Ground = (x, z) => z > 150f && x > 350f ? LandValueGround.Water : z < -150f && x > -200f && x < -100f ? LandValueGround.Green : LandValueGround.Other;
            NumberLayer layer = LandValue.Build(set, s);
            int byService = LandValue.PlotPermille(layer, Plot(-350f, 24f));
            int byPark = LandValue.PlotPermille(layer, Plot(-150f, -24f));
            int byWater = LandValue.PlotPermille(layer, Plot(390f, 24f));
            int plain = LandValue.PlotPermille(layer, Plot(100f, 24f));
            Assert.That(plain, Is.EqualTo(1000));
            Assert.That(byService, Is.GreaterThan(1100));
            Assert.That(byPark, Is.GreaterThan(1000));
            Assert.That(byWater, Is.GreaterThan(byPark), "water is worth more than a park");
        }

        [Test]
        public void ParksPlacedAsBuildingsCountAsGreen()
        {
            LandValueSources s = Street();
            s.GreenPoints.Add((200f, 60f));
            NumberLayer layer = LandValue.Build(Set(), s);
            Assert.That(LandValue.PlotPermille(layer, Plot(200f, 24f)), Is.GreaterThan(1050));
            Assert.That(LandValue.PlotPermille(layer, Plot(-200f, 24f)), Is.EqualTo(1000));
        }

        [Test]
        public void ReadsOtherSystemsLayersByName()
        {
            NumberLayerSet set = Set();
            NumberLayer noise = set.GetOrCreateMetres(LandValue.NoiseLayer, NumberLayerKind.Derived, 16f, min: 0f);
            noise.Splat(200f, 0f, 100f, 80f, NumberFalloff.Flat, NumberCombine.Max);
            NumberLayer layer = LandValue.Build(set, Street());
            Assert.That(LandValue.PlotPermille(layer, Plot(200f, 24f)), Is.EqualTo((int)System.Math.Round((1f - LandValue.NoiseLoss) * 1000f)).Within(1));
            Assert.That(LandValue.PlotPermille(layer, Plot(-200f, 24f)), Is.EqualTo(1000));
        }

        [Test]
        public void ViewsFromHighGroundCount()
        {
            NumberLayerSet set = Set();
            LandValueSources s = Street();
            s.Height = (x, z) => x > 300f ? 100f : 0f;
            NumberLayer layer = LandValue.Build(set, s);
            Assert.That(LandValue.PlotPermille(layer, Plot(380f, 24f)), Is.GreaterThan(1000));
            Assert.That(LandValue.PlotPermille(layer, Plot(-200f, 24f)), Is.EqualTo(1000));
        }

        [Test]
        public void RebuildingGivesTheSameBits()
        {
            LandValueSources s = Street();
            s.Amenities.Add(new LandValueAmenity { X = 10f, Z = 5f, RadiusMetres = 500f, Points = 30f });
            s.Amenities.Add(new LandValueAmenity { X = -50f, Z = 5f, RadiusMetres = 200f, Points = 20f });
            s.Ground = (x, z) => z > 100f ? LandValueGround.Green : LandValueGround.Other;
            s.Height = (x, z) => x * 0.05f;
            NumberLayer a = LandValue.Build(Set(), s);
            NumberLayer b = LandValue.Build(Set(), s);
            using var ma = new System.IO.MemoryStream();
            using var mb = new System.IO.MemoryStream();
            a.Write(new System.IO.BinaryWriter(ma));
            b.Write(new System.IO.BinaryWriter(mb));
            Assert.That(ma.ToArray(), Is.EqualTo(mb.ToArray()));
        }

        static byte[] Bytes(NumberLayer layer)
        {
            using var m = new System.IO.MemoryStream();
            layer.Write(new System.IO.BinaryWriter(m));
            return m.ToArray();
        }

        [Test]
        public void SavedAndLoadedLayerGoesOnAsIfNeverSaved()
        {
            // What zoning.land-value does: the layer written whole, read back into a new map's layer.
            LandValueSources s = Street();
            s.Amenities.Add(new LandValueAmenity { X = 0f, Z = 30f, RadiusMetres = 400f, Points = 40f });
            s.Ground = (x, z) => z > 200f ? LandValueGround.Water : LandValueGround.Other;
            NumberLayerSet played = Set();
            NumberLayer before = LandValue.Build(played, s);

            NumberLayerSet loaded = Set();
            using (var m = new System.IO.MemoryStream(Bytes(before)))
            {
                var reader = new System.IO.BinaryReader(m);
                NumberLayer.Header header = NumberLayer.ReadHeader(reader);
                LandValue.Layer(loaded).ReadCells(reader, header);
            }

            NumberLayer after = loaded.Get(LandValue.LayerName);
            Assert.That(Bytes(after), Is.EqualTo(Bytes(before)));
            Assert.That(LandValue.PlotPermille(after, Plot(0f, 24f)), Is.EqualTo(LandValue.PlotPermille(before, Plot(0f, 24f))));

            // Then both games build a new road on the same tick: the same values again.
            for (float z = 0f; z <= 300f; z += LandValue.RoadStepMetres) s.RoadPoints.Add((0f, z));
            Assert.That(Bytes(LandValue.Build(loaded, s)), Is.EqualTo(Bytes(LandValue.Build(played, s))));
        }

        [Test]
        public void ScaleRoundsHalfAway()
        {
            Assert.That(LandValue.Scale(1000, 1500), Is.EqualTo(1500));
            Assert.That(LandValue.Scale(3, 500), Is.EqualTo(2));
            Assert.That(LandValue.Scale(-3, 500), Is.EqualTo(-2));
        }
    }
}
