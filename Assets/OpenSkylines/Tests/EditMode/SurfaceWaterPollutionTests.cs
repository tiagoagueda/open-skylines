using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Sewage carried down rivers and spreading in lakes (issue #114).</summary>
    public class SurfaceWaterPollutionTests
    {
        // A 4 km square map with 8 m cells. A river 40 m wide runs along z = 1000 from west to east, falling 1 m per km;
        // a round lake 300 m across sits at (3000, 3000).
        const float Side = 4000f, MapCell = 8f, RiverZ = 1000f;

        static float River(float x, float z) => Math.Abs(z - RiverZ) <= 20f ? 20f - x * 0.001f : float.NaN;

        static float Lake(float x, float z)
        {
            float dx = x - 3000f, dz = z - 3000f;
            return dx * dx + dz * dz <= 300f * 300f ? 5f : float.NaN;
        }

        static float Both(float x, float z)
        {
            float r = River(x, z);
            return float.IsNaN(r) ? Lake(x, z) : r;
        }

        static SurfaceWaterPollution Model(Func<float, float, float> water = null) =>
            new SurfaceWaterPollution(SurfaceWaterPollution.LayerOf(new NumberLayerSet(0f, 0f, Side, Side, MapCell)), water ?? Both);

        static void Run(SurfaceWaterPollution m, int hours, params WaterSpill[] spills)
        {
            for (int n = 0; n < hours * 6; n++) m.Step(600, spills);
        }

        static float At(SurfaceWaterPollution m, float x, float z)
        {
            m.Layer.CellOf(x, z, out int i, out int j);
            return m.Layer.Get(i, j);
        }

        // 50 L/s of raw sewage from a works on the river's north bank at x = 1000.
        static readonly WaterSpill Works = new WaterSpill(1000f, RiverZ + 40f, 50_000);

        [Test]
        public void LayerIsSavedOnThirtyTwoMetreCells()
        {
            SurfaceWaterPollution m = Model();
            Assert.That(m.Layer.Kind, Is.EqualTo(NumberLayerKind.Saved));
            Assert.That(m.Layer.CellSize, Is.EqualTo(32f));
            Assert.That(m.Layer.Name, Is.EqualTo(SurfaceWaterPollution.LayerName));
        }

        [Test]
        public void SewageIsCarriedDownstreamNotUp()
        {
            SurfaceWaterPollution m = Model();
            Run(m, 24, Works);

            float upstream = At(m, 700f, RiverZ), outfall = m.ConcentrationNear(Works.X, Works.Z);
            float below = At(m, 1500f, RiverZ), farBelow = At(m, 2500f, RiverZ);
            Assert.That(outfall, Is.GreaterThan(1000f), "a few thousand ppm at the outfall");
            Assert.That(below, Is.GreaterThan(SurfaceWaterPollution.BathingLimitPpm), "dirty half a kilometre downstream");
            Assert.That(farBelow, Is.LessThan(below), "fading further down");
            Assert.That(farBelow, Is.GreaterThan(0f));
            Assert.That(upstream, Is.LessThan(below / 10f), "very little gets upstream");
        }

        [Test]
        public void OutfallSettlesNearTheSpillOverTheReferenceFlow()
        {
            SurfaceWaterPollution m = Model();
            Run(m, 48, Works);
            float expected = Works.MlPerS / SurfaceWaterPollution.ReferenceFlowM3PerS; // 10 000 ppm, 1 %
            Assert.That(m.ConcentrationNear(Works.X, Works.Z), Is.InRange(expected / 3f, expected * 2f), "the cell the works spills into");
        }

        [Test]
        public void LandStaysClean()
        {
            SurfaceWaterPollution m = Model();
            Run(m, 24, Works);
            Assert.That(At(m, 1000f, RiverZ + 200f), Is.EqualTo(0f));
            Assert.That(At(m, 1500f, RiverZ - 100f), Is.EqualTo(0f));
        }

        [Test]
        public void SpillFarFromWaterGoesNowhere()
        {
            SurfaceWaterPollution m = Model();
            Run(m, 2, new WaterSpill(2000f, 2000f, 50_000));
            Assert.That(m.Layer.IsEmpty);
        }

        [Test]
        public void LakeSpreadsEvenly()
        {
            SurfaceWaterPollution m = Model();
            Run(m, 24, new WaterSpill(3000f, 3000f, 20_000));
            float centre = At(m, 3000f, 3000f);
            float east = At(m, 3128f, 3000f), west = At(m, 2872f, 3000f), north = At(m, 3000f, 3128f);
            Assert.That(centre, Is.GreaterThan(east));
            Assert.That(east, Is.GreaterThan(0f));
            Assert.That(west, Is.EqualTo(east).Within(east * 0.01f), "still water spreads alike every way");
            Assert.That(north, Is.EqualTo(east).Within(east * 0.01f));
            Assert.That(At(m, 3000f, 3500f), Is.EqualTo(0f), "beyond the shore is land");
        }

        [Test]
        public void CleansUpOnceTheSpillStops()
        {
            SurfaceWaterPollution m = Model();
            Run(m, 24, Works);
            float before = At(m, 1500f, RiverZ);
            Run(m, 24);
            Assert.That(At(m, 1500f, RiverZ), Is.LessThan(before / 20f));
            Run(m, 24 * 10);
            Assert.That(m.Layer.IsEmpty, "back to clean water in days");
        }

        [Test]
        public void SameSpillsGiveTheSameBits()
        {
            byte[] Once()
            {
                SurfaceWaterPollution m = Model();
                Run(m, 12, Works, new WaterSpill(3000f, 3300f, 5_000));
                using var stream = new MemoryStream();
                using (var w = new BinaryWriter(stream)) m.Layer.Write(w);
                return stream.ToArray();
            }

            Assert.That(Once(), Is.EqualTo(Once()));
        }

        [Test]
        public void IntakesNearTheBankReadTheRiver()
        {
            SurfaceWaterPollution m = Model();
            Run(m, 24, Works);
            float bank = m.ConcentrationNear(1500f, RiverZ - 50f);
            Assert.That(bank, Is.EqualTo(At(m, 1500f, RiverZ)).Within(bank * 0.5f + 1f));
            Assert.That(m.ConcentrationNear(1500f, RiverZ + 500f), Is.EqualTo(0f), "no water within reach");
        }

        [Test]
        public void EffectsFollowTheThresholds()
        {
            Assert.That(SurfaceWaterPollution.ExtraTreatmentPermille(50f), Is.EqualTo(0));
            Assert.That(SurfaceWaterPollution.ExtraTreatmentPermille(SurfaceWaterPollution.HeavyTreatmentPpm), Is.EqualTo(1000));
            Assert.That(SurfaceWaterPollution.ExtraTreatmentPermille(1e6f), Is.EqualTo(2000));

            Assert.That(SurfaceWaterPollution.IntakeOutputPermille(1000f), Is.EqualTo(1000));
            Assert.That(SurfaceWaterPollution.IntakeOutputPermille(11_000f), Is.EqualTo(500));
            Assert.That(SurfaceWaterPollution.IntakeOutputPermille(SurfaceWaterPollution.IntakeClosePpm), Is.EqualTo(0));

            Assert.That(SurfaceWaterPollution.ShoreNuisancePermille(99f), Is.EqualTo(0));
            Assert.That(SurfaceWaterPollution.ShoreNuisancePermille(100f), Is.EqualTo(50));
            Assert.That(SurfaceWaterPollution.ShoreNuisancePermille(1e5f), Is.EqualTo(1000));
        }

        [Test]
        public void SurfaceIntakesAreTheOnesOnWater()
        {
            Assert.That(SurfaceWaterPollution.IsSurfaceIntake(UtilityCatalog.Facility("water.river_intake")));
            Assert.That(SurfaceWaterPollution.IsSurfaceIntake(UtilityCatalog.Facility("water.lake_intake")));
            Assert.That(SurfaceWaterPollution.IsSurfaceIntake(UtilityCatalog.Facility("water.desalination")));
            Assert.That(SurfaceWaterPollution.IsSurfaceIntake(UtilityCatalog.Facility("water.well")), Is.False);
            Assert.That(SurfaceWaterPollution.IsSurfaceIntake(UtilityCatalog.Facility("water.treatment_works")), Is.False);
        }
    }
}
