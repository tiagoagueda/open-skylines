using System;
using NUnit.Framework;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Solar power plants drawn as a site (issue #42): the panel layout, the row spacing, and what the panels give.</summary>
    public class SolarFarmTests
    {
        const double Lisbon = 38.7;

        static readonly double[] SquareX = { 0, 300, 300, 0 };
        static readonly double[] SquareZ = { 0, 0, 300, 300 };

        static double Flat(double x, double z) => 0.0;
        static SolarGround Open(double x, double z) => SolarGround.Open;

        static SolarLayout Square(Func<double, double, double> height = null, Func<double, double, SolarGround> ground = null, double latitude = Lisbon) =>
            SolarFarm.Layout(SquareX, SquareZ, latitude, height ?? Flat, ground ?? Open, -100, -100);

        [Test]
        public void PanelsFaceTheEquatorTiltedForTheLatitude()
        {
            Assert.That(SolarFarm.OptimalTiltDegrees(Lisbon), Is.EqualTo(32.5).Within(0.1));
            Assert.That(SolarFarm.OptimalTiltDegrees(-33.9), Is.EqualTo(SolarFarm.OptimalTiltDegrees(33.9)));
            Assert.That(SolarFarm.OptimalTiltDegrees(0), Is.EqualTo(5.0), "rain must run off");
            Assert.That(SolarFarm.EquatorAzimuthDegrees(Lisbon), Is.EqualTo(180.0));
            Assert.That(SolarFarm.EquatorAzimuthDegrees(-33.9), Is.EqualTo(0.0));
        }

        [Test]
        public void RowsAreSpacedSoTheyDoNotShadeEachOtherAtNoonInMidwinter()
        {
            double tilt = SolarFarm.OptimalTiltDegrees(Lisbon);
            double pitch = SolarFarm.RowPitch(Lisbon, tilt, 0.0);
            double t = tilt * Math.PI / 180.0;
            double footprint = SolarFarm.CollectorMetres * Math.Cos(t);
            Assert.That(pitch, Is.GreaterThan(footprint));

            // The top edge's shadow at the design sun reaches exactly to the next row.
            double sun = SolarFarm.DesignSunElevationDegrees(Lisbon) * Math.PI / 180.0;
            Assert.That(pitch - footprint, Is.EqualTo(SolarFarm.CollectorMetres * Math.Sin(t) / Math.Tan(sun)).Within(1e-9));

            // Further north the sun is lower: rows further apart. Ground facing the sun lets them close up.
            Assert.That(SolarFarm.RowPitch(55, SolarFarm.OptimalTiltDegrees(55), 0), Is.GreaterThan(pitch));
            Assert.That(SolarFarm.RowPitch(Lisbon, tilt, 8), Is.LessThan(pitch));
            Assert.That(SolarFarm.RowPitch(Lisbon, tilt, -5), Is.GreaterThan(pitch));
        }

        [Test]
        public void ASquareSiteOnFlatGroundIsFilledWithRowsInsideTheFence()
        {
            SolarLayout layout = Square();
            Assert.That(layout.Panels, Is.GreaterThan(10_000));
            Assert.That(layout.PeakWatts, Is.EqualTo((long)layout.Panels * SolarFarm.PanelWatts));
            int sum = 0;
            foreach (SolarRow row in layout.Rows)
            {
                Assert.That(row.Panels % (SolarFarm.PanelsHigh * SolarFarm.PanelsAcross), Is.EqualTo(0));
                Assert.That(row.X0, Is.GreaterThanOrEqualTo(SolarFarm.SetbackMetres - 1e-9));
                Assert.That(row.X1, Is.LessThanOrEqualTo(300 - SolarFarm.SetbackMetres + 1e-9));
                Assert.That(row.Z, Is.GreaterThan(SolarFarm.SetbackMetres));
                Assert.That(row.Z, Is.LessThan(300 - SolarFarm.SetbackMetres));
                sum += row.Panels;
            }

            Assert.That(sum, Is.EqualTo(layout.Panels));

            // Ground cover between a quarter and two thirds of the site, as real plants.
            double covered = layout.Panels * SolarFarm.PanelLength * SolarFarm.PanelWidth;
            Assert.That(covered / layout.AreaSquareMetres, Is.InRange(0.25, 0.67));
        }

        [Test]
        public void TheSameSiteAlwaysGetsTheSameLayout()
        {
            SolarLayout a = Square(), b = Square();
            Assert.That(b.Panels, Is.EqualTo(a.Panels));
            Assert.That(b.Rows.Count, Is.EqualTo(a.Rows.Count));
            for (int i = 0; i < a.Rows.Count; i++)
            {
                Assert.That(b.Rows[i].X0, Is.EqualTo(a.Rows[i].X0));
                Assert.That(b.Rows[i].Z, Is.EqualTo(a.Rows[i].Z));
            }
        }

        [Test]
        public void AccessTracksAndTheServiceBuildingAreLeftClear()
        {
            SolarLayout layout = SolarFarm.Layout(SquareX, SquareZ, Lisbon, Flat, Open, 150, 150);
            foreach (SolarRow row in layout.Rows)
            {
                // No table within the service building's clearance.
                double nearestX = Math.Max(row.X0, Math.Min(150, row.X1));
                double d = Math.Sqrt((nearestX - 150) * (nearestX - 150) + (row.Z - 150) * (row.Z - 150));
                Assert.That(d, Is.GreaterThan(SolarFarm.ServiceClearanceMetres - SolarFarm.TableWidthMetres));
                Assert.That(row.X1 - row.X0, Is.LessThanOrEqualTo(SolarFarm.BlockMetres + SolarFarm.TableWidthMetres), "tracks cross the rows every block");
            }

            Assert.That(layout.Panels, Is.LessThan(Square().Panels));
        }

        [Test]
        public void WaterRoadsAndBuildingsGetNoPanels()
        {
            SolarLayout layout = Square(ground: (x, z) => x < 150 ? SolarGround.Water : SolarGround.Open);
            Assert.That(layout.Panels, Is.GreaterThan(0));
            Assert.That(layout.Blocked, Is.GreaterThan(0));
            foreach (SolarRow row in layout.Rows)
            {
                Assert.That(row.X0, Is.GreaterThanOrEqualTo(150));
            }

            Assert.That(Square(ground: (x, z) => SolarGround.Built).Panels, Is.EqualTo(0));
        }

        [Test]
        public void ProtectedGroundIsCounted()
        {
            SolarLayout layout = Square(ground: (x, z) => x > 250 && z > 250 ? SolarGround.Protected : SolarGround.Open);
            Assert.That(layout.Protected, Is.GreaterThan(0));
        }

        [Test]
        public void SteepGroundAndGroundFacingAwayFromTheSunAreLeft()
        {
            SolarLayout steep = Square(height: (x, z) => 0.5 * x);   // 27°
            Assert.That(steep.Panels, Is.EqualTo(0));
            Assert.That(steep.Steep, Is.GreaterThan(0));

            // In the north, ground falling to the north (rising to the south) faces away from the sun.
            SolarLayout away = Square(height: (x, z) => -0.2 * z);   // 11° to the north
            Assert.That(away.Panels, Is.EqualTo(0));
            Assert.That(away.FacingAway, Is.GreaterThan(0));

            // Falling to the south it faces the sun: rows close up, more panels than on the flat.
            SolarLayout toward = Square(height: (x, z) => 0.2 * z);
            Assert.That(toward.SlopeTowardSunDegrees, Is.EqualTo(11.3).Within(0.1));
            Assert.That(toward.PitchMetres, Is.LessThan(Square().PitchMetres));
            Assert.That(toward.Panels, Is.GreaterThan(Square().Panels));

            // In the south the same slope faces away.
            Assert.That(Square(height: (x, z) => 0.2 * z, latitude: -34).Panels, Is.EqualTo(0));
        }

        [Test]
        public void OutlinesMustBeASimpleShapeOfAPlantsSize()
        {
            Assert.That(SolarFarm.CheckOutline(SquareX, SquareZ), Is.Null);
            Assert.That(SolarFarm.CheckOutline(new double[] { 0, 10 }, new double[] { 0, 0 }), Is.Not.Null);
            Assert.That(SolarFarm.CheckOutline(new double[] { 0, 20, 20, 0 }, new double[] { 0, 0, 20, 20 }), Is.Not.Null, "too small");
            Assert.That(SolarFarm.CheckOutline(new double[] { 0, 300, 0, 300 }, new double[] { 0, 300, 300, 0 }), Is.Not.Null, "a figure of eight");
            Assert.That(SolarFarm.CheckOutline(new double[] { 0, 3000, 3000, 0 }, new double[] { 0, 0, 3000, 3000 }), Is.Not.Null, "too large");
        }

        [Test]
        public void SitesOverlapWhenTheyCrossOrOneHoldsTheOther()
        {
            Assert.That(SolarFarm.Overlap(SquareX, SquareZ, new double[] { 200, 500, 500, 200 }, new double[] { 200, 200, 500, 500 }), Is.True);
            Assert.That(SolarFarm.Overlap(SquareX, SquareZ, new double[] { 100, 200, 200, 100 }, new double[] { 100, 100, 200, 200 }), Is.True);
            Assert.That(SolarFarm.Overlap(SquareX, SquareZ, new double[] { 400, 500, 500, 400 }, new double[] { 0, 0, 100, 100 }), Is.False);
        }

        [Test]
        public void PanelsGiveNothingAtNightLessUnderCloudAndMostFacingTheSun()
        {
            double tilt = SolarFarm.OptimalTiltDegrees(Lisbon), pitch = SolarFarm.RowPitch(Lisbon, tilt, 0);
            int Out(double az, double el, double cloud) => SolarFarm.OutputPermille(az, el, cloud, tilt, 180, pitch, SolarFarm.CollectorMetres);

            Assert.That(Out(180, -5, 0), Is.EqualTo(0));
            int noon = Out(180, 74, 0);
            Assert.That(noon, Is.InRange(700, 900));
            Assert.That(Out(180, 74, 1), Is.LessThan(noon / 2));
            Assert.That(Out(180, 74, 0.5), Is.InRange(Out(180, 74, 1), noon));
            Assert.That(Out(180, 30, 0), Is.LessThan(noon));

            // Morning sun from the east gives less than noon sun at the same height from the south.
            Assert.That(Out(90, 40, 0), Is.LessThan(Out(180, 40, 0)));
        }

        [Test]
        public void LowSunIsShadedByTheRowInFront()
        {
            double tilt = SolarFarm.OptimalTiltDegrees(Lisbon);
            double el = 8 * Math.PI / 180, t = tilt * Math.PI / 180;
            double tight = SolarFarm.ShadedShare(el, 0, t, SolarFarm.CollectorMetres * Math.Cos(t) + 0.5, SolarFarm.CollectorMetres);
            double wide = SolarFarm.ShadedShare(el, 0, t, 20, SolarFarm.CollectorMetres);
            Assert.That(tight, Is.GreaterThan(wide));
            Assert.That(SolarFarm.ShadedShare(80 * Math.PI / 180, 0, t, SolarFarm.RowPitch(Lisbon, tilt, 0), SolarFarm.CollectorMetres), Is.EqualTo(0.0));

            // At the design sun (noon, midwinter) the rows just clear each other.
            double design = SolarFarm.DesignSunElevationDegrees(Lisbon) * Math.PI / 180;
            Assert.That(SolarFarm.ShadedShare(design, 0, t, SolarFarm.RowPitch(Lisbon, tilt, 0), SolarFarm.CollectorMetres), Is.EqualTo(0.0).Within(1e-9));
        }

        [Test]
        public void TheCatalogHasTheDrawnPlantAndItsCostFollowsThePanels()
        {
            FacilityType type = UtilityCatalog.Facility(SolarFarm.FacilityTypeId);
            Assert.That(type, Is.Not.Null);
            Assert.That(type.SolarSite, Is.True);
            Assert.That(type.Role, Is.EqualTo(FacilityRole.Producer));
            Assert.That(type.Layer, Is.EqualTo(UtilityLayer.PowerGeneration));
            Assert.That(SolarFarm.CostCents(1000), Is.EqualTo(SolarFarm.ServiceCostCents + 1000 * SolarFarm.PanelCostCents));

            var small = new FacilityRun { Type = type, BuiltCents = SolarFarm.CostCents(1_000) };
            var large = new FacilityRun { Type = type, BuiltCents = SolarFarm.CostCents(100_000) };
            Assert.That(UtilityCosts.FacilityMonth(large).UpkeepCents, Is.GreaterThan(UtilityCosts.FacilityMonth(small).UpkeepCents));
        }
    }
}
