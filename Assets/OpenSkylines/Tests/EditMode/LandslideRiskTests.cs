using System;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Landslide risk (issue #124): the infinite slope's factor of safety, the slip plane under a column, the calibration, rain and shaking, the layer.</summary>
    public class LandslideRiskTests
    {
        static NumberLayerSet Set() => new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);

        /// <summary>A column of one material from the surface down to 20 m, then granite, the water table <paramref name="waterDepth"/> down.</summary>
        static GroundColumn Column(GroundMaterial top, float waterDepth = 5f, float surface = 100f, float thickness = 20f) =>
            new GroundColumn(0f, 0f, GeologyUnit.ClayVale, surface, surface, surface - waterDepth, new[]
            {
                new Stratum(top, surface, surface - thickness),
                new Stratum(GroundMaterial.Granite, surface - thickness, GroundColumn.DeepY),
            }, null);

        static SlipSurface Plane(GroundMaterial m, float grade, float waterDepth = 5f, float trees = 0f) =>
            LandslideRisk.SurfaceOf(Column(m, waterDepth), grade, trees);

        [Test]
        public void TheLayerIsDerivedOnSixteenMetreCells()
        {
            NumberLayer layer = LandslideRisk.Layer(Set());
            Assert.That(layer.Kind, Is.EqualTo(NumberLayerKind.Derived));
            Assert.That(layer.CellSize, Is.EqualTo(16f));
            Assert.That(layer.Max, Is.EqualTo(1f));
            Assert.That(LandslideRisk.Existing(Set()), Is.Null);
        }

        [Test]
        public void LevelGroundNeverSlides()
        {
            SlipSurface s = Plane(GroundMaterial.Clay, 0f);
            Assert.That(LandslideRisk.FactorOfSafety(s, LandslideRisk.Soaked, 0f), Is.EqualTo(LandslideRisk.MaxFs));
            Assert.That(LandslideRisk.RiskOf(s), Is.EqualTo(0f));
        }

        [Test]
        public void SteeperWetterAndShakenSlopesAreLessSafe()
        {
            // Uncalibrated planes (strength 1), to compare the mechanics alone.
            SlipSurface gentle = Plane(GroundMaterial.Clay, 0.15f).WithStrength(1f);
            SlipSurface steep = Plane(GroundMaterial.Clay, 0.4f).WithStrength(1f);
            float dry = LandslideRisk.FactorOfSafety(gentle, 0f, 0f);
            Assert.That(LandslideRisk.FactorOfSafety(steep, 0f, 0f), Is.LessThan(dry));
            Assert.That(LandslideRisk.FactorOfSafety(gentle, 2f, 0f), Is.LessThan(dry), "rain raises the water table");
            Assert.That(LandslideRisk.FactorOfSafety(gentle, LandslideRisk.Soaked, 0f), Is.LessThan(LandslideRisk.FactorOfSafety(gentle, 2f, 0f)));
            Assert.That(LandslideRisk.FactorOfSafety(gentle, 0f, 0.1f), Is.LessThan(dry), "shaking pushes sideways");
        }

        [Test]
        public void ClayIsWeakerThanGraniteAndRootsHoldTheTopsoil()
        {
            float clay = LandslideRisk.FactorOfSafety(Plane(GroundMaterial.Clay, 0.6f).WithStrength(1f), LandslideRisk.Soaked, 0f);
            float granite = LandslideRisk.FactorOfSafety(Plane(GroundMaterial.Granite, 0.6f).WithStrength(1f), LandslideRisk.Soaked, 0f);
            Assert.That(granite, Is.GreaterThan(clay * 3f));

            // A shallow cover of loose sand over rock: roots make a difference there.
            GroundColumn shallow = Column(GroundMaterial.Sand, 0.5f, 100f, 1.2f);
            SlipSurface bare = LandslideRisk.SurfaceOf(shallow, 0.7f, 0f).WithStrength(1f);
            SlipSurface wooded = LandslideRisk.SurfaceOf(shallow, 0.7f, 1f).WithStrength(1f);
            Assert.That(wooded.CohesionKPa, Is.GreaterThan(bare.CohesionKPa));
            Assert.That(LandslideRisk.FactorOfSafety(wooded, 0f, 0f), Is.GreaterThan(LandslideRisk.FactorOfSafety(bare, 0f, 0f)));
        }

        [Test]
        public void ThePlaneIsTheWeakestLayer()
        {
            // Two metres of gravel over clay: the plane runs in the clay, not the gravel.
            var column = new GroundColumn(0f, 0f, GeologyUnit.Alluvium, 50f, 50f, 46f, new[]
            {
                new Stratum(GroundMaterial.Gravel, 50f, 48f),
                new Stratum(GroundMaterial.Clay, 48f, 30f),
                new Stratum(GroundMaterial.Granite, 30f, GroundColumn.DeepY),
            }, null);
            SlipSurface s = LandslideRisk.SurfaceOf(column, 0.5f, 0f);
            Assert.That(s.Material, Is.EqualTo(GroundMaterial.Clay));
            Assert.That(s.Depth, Is.GreaterThan(2f));
            Assert.That(s.Depth, Is.LessThanOrEqualTo(LandslideRisk.MaxSlipDepth));
            Assert.That(s.WeightKPa, Is.EqualTo(2f * LandslideRisk.UnitWeight(GroundMaterial.Gravel) + (s.Depth - 2f) * LandslideRisk.UnitWeight(GroundMaterial.Clay)).Within(0.01f));
        }

        [Test]
        public void GroundThatStandsIsTakenToHoldInOrdinaryWeather()
        {
            // A 50 % clay slope would fail dry by the table's figures: it stands, so it is taken stronger.
            SlipSurface s = Plane(GroundMaterial.Clay, 0.5f);
            Assert.That(s.Strength, Is.GreaterThan(1f));
            Assert.That(LandslideRisk.FactorOfSafety(s, 0f, 0f), Is.EqualTo(LandslideRisk.StandingFs).Within(1e-4f));
            Assert.That(LandslideRisk.RiskOf(s), Is.GreaterThan(0.75f), "soaked it would go");
            Assert.That(LandslideRisk.ClassOf(LandslideRisk.RiskOf(s)), Is.EqualTo(LandslideRiskClass.VeryHigh));

            // About 1.3 m of rise (a hundred-odd millimetres of rain over a few days) brings it down.
            Assert.That(LandslideRisk.FactorOfSafety(s, 1f, 0f), Is.GreaterThan(1f));
            Assert.That(LandslideRisk.FactorOfSafety(s, 1.6f, 0f), Is.LessThan(1f));

            // A gentle slope is not touched and never at risk.
            SlipSurface gentle = Plane(GroundMaterial.Clay, 0.08f);
            Assert.That(gentle.Strength, Is.EqualTo(1f));
            Assert.That(LandslideRisk.RiskOf(gentle), Is.EqualTo(0f));
        }

        [Test]
        public void RiskRunsFromSafeToCertain()
        {
            Assert.That(LandslideRisk.RiskOf(LandslideRisk.SafeFs), Is.EqualTo(0f));
            Assert.That(LandslideRisk.RiskOf(LandslideRisk.CertainFs), Is.EqualTo(1f));
            Assert.That(LandslideRisk.RiskOf(0.1f), Is.EqualTo(1f));
            Assert.That(LandslideRisk.RiskOf(1f), Is.EqualTo(0.5f).Within(1e-5f));
            Assert.That(LandslideRisk.SoakedFsOf(0.5f), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(LandslideRisk.ClassOf(0.01f), Is.EqualTo(LandslideRiskClass.None));
            Assert.That(LandslideRisk.ClassOf(0.3f), Is.EqualTo(LandslideRiskClass.Moderate));
        }

        [Test]
        public void RainSoaksInAndDrainsInThreeDays()
        {
            Assert.That(Math.Pow(LandslideRisk.SoilWaterKeepPerHour, 72), Is.EqualTo(0.5).Within(1e-4));
            float s = 0f;
            for (int h = 0; h < 10; h++) s = LandslideRisk.StepSoilWater(s, 8f); // 80 mm in ten hours
            Assert.That(s, Is.GreaterThan(76f).And.LessThan(80f));
            Assert.That(LandslideRisk.WaterRise(LandslideRisk.RainMmPerMetreRise), Is.EqualTo(1f));
            for (int h = 0; h < 72; h++) s = LandslideRisk.StepSoilWater(s, 0f);
            Assert.That(s, Is.LessThan(40f), "half gone in three dry days");
            Assert.That(LandslideRisk.StepSoilWater(0.0001f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void SeismicCoefficientIsHalfThePeakAcceleration()
        {
            Assert.That(LandslideRisk.SeismicCoefficient(0.3f), Is.EqualTo(0.15f).Within(1e-6f));
            Assert.That(LandslideRisk.SeismicCoefficient(-1f), Is.EqualTo(0f));
        }

        [Test]
        public void TheLayerHoldsRiskOnlyOnSlopes()
        {
            // A valley: level ground west of x = 0, a 50 % clay slope rising east of it.
            NumberLayer layer = LandslideRisk.Layer(Set());
            int kept = 0;
            int count = LandslideRisk.Rebuild(layer, (float x, float z, out SlipSurface s) =>
            {
                s = default;
                if (x < 0f) return false;
                s = LandslideRisk.SurfaceOf(Column(GroundMaterial.Clay, 5f, 100f + x * 0.5f), 0.5f, 0f);
                return true;
            }, (i, j, s) => kept++);
            Assert.That(count, Is.GreaterThan(0));
            Assert.That(kept, Is.EqualTo(count));
            Assert.That(layer.Sample(-500f, 0f), Is.EqualTo(0f));
            Assert.That(layer.Sample(500f, 0f), Is.GreaterThan(0.75f));

            // The same build twice gives the same bits.
            NumberLayer again = new NumberLayer(LandslideRisk.LayerName, NumberLayerKind.Derived, -1000f, -1000f, 2000f, 2000f, 8f, 1, 0f, 0f, 1f);
            LandslideRisk.Rebuild(again, (float x, float z, out SlipSurface s) =>
            {
                s = default;
                if (x < 0f) return false;
                s = LandslideRisk.SurfaceOf(Column(GroundMaterial.Clay, 5f, 100f + x * 0.5f), 0.5f, 0f);
                return true;
            });
            Assert.That(again.Get(100, 60), Is.EqualTo(layer.Get(100, 60)));
        }

        [Test]
        public void TheRampHidesGroundWithoutRisk()
        {
            NumberRamp ramp = LandslideRisk.Ramp();
            Assert.That(ramp.HideAtOrBelow, Is.EqualTo(0.05f));
        }
    }
}
