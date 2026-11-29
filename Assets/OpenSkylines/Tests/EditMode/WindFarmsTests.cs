using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Wind farms (issue #43): the turbines' wind, wakes, placement rules, array grouping and noise. Plain .NET.</summary>
    public class WindFarmsTests
    {
        static FacilityType Onshore => UtilityCatalog.Facility("power.wind_turbine");
        static FacilityType Offshore => UtilityCatalog.Facility("power.wind_turbine_offshore");

        static WeatherState Wind(float speed, float from = 270f) => new WeatherState { WindSpeed = speed, WindGust = speed * 1.4f, WindFrom = from };

        [Test]
        public void TheCatalogueHasTurbinesSubstationsAndAnArrayCable()
        {
            Assert.That(WindFarms.IsTurbine(Onshore) && WindFarms.IsTurbine(Offshore), Is.True);
            Assert.That(WindFarms.IsOffshore(Onshore), Is.False);
            Assert.That(WindFarms.IsOffshore(Offshore), Is.True);
            Assert.That(Offshore.Capacity, Is.GreaterThan(Onshore.Capacity), "offshore turbines are bigger");
            Assert.That(Offshore.HubHeightM, Is.GreaterThan(Onshore.HubHeightM));
            Assert.That(Offshore.RotorDiameterM, Is.GreaterThan(Onshore.RotorDiameterM));
            Assert.That(Offshore.CostCents, Is.GreaterThan(Onshore.CostCents));
            Assert.That(Onshore.Rating, Is.EqualTo(WindFarms.ArrayRating));
            Assert.That(Offshore.Rating, Is.EqualTo(WindFarms.ArrayRating));

            Assert.That(WindFarms.IsSubstation(UtilityCatalog.Facility("power.wind_substation")), Is.True);
            Assert.That(WindFarms.IsSubstation(UtilityCatalog.Facility("power.wind_substation_mv")), Is.True);
            Assert.That(WindFarms.IsSubstation(UtilityCatalog.Facility("power.substation")), Is.False);

            LineType cable = UtilityCatalog.Line(WindFarms.ArrayCableId);
            Assert.That(cable, Is.Not.Null);
            Assert.That(cable.Rating, Is.EqualTo(WindFarms.ArrayRating));
            Assert.That(cable.Overhead, Is.False, "buried, or on the sea bed");
            Assert.That(cable.ServiceConnections, Is.False, "no building taps a wind farm's array");
        }

        [Test]
        public void TheToolOffersOnlyTheModelsThatFit()
        {
            Assert.That(WindFarms.ModelsFor(false), Has.Member(Onshore));
            Assert.That(WindFarms.ModelsFor(false), Has.No.Member(Offshore));
            Assert.That(WindFarms.ModelsFor(true), Has.Member(Offshore));
            Assert.That(WindFarms.ModelsFor(true), Has.No.Member(Onshore));
        }

        [Test]
        public void ALoneOnshoreTurbineOnFlatGroundFollowsTheWindFieldModel()
        {
            foreach (float speed in new[] { 0f, 2f, 4f, 6f, 8f, 12f, 20f })
            {
                WeatherState w = Wind(speed);
                Assert.That(WindFarms.OutputPermille(w, Onshore, 0f, 1000), Is.EqualTo(WindField.TurbinePermille(w)), $"{speed} m/s");
            }
        }

        [Test]
        public void NothingInACalmFullInAStrongWindStoppedInAStorm()
        {
            Assert.That(WindFarms.OutputPermille(Wind(0.5f), Onshore, 0f, 1000), Is.EqualTo(0), "below cut-in");
            Assert.That(WindFarms.OutputPermille(Wind(11f), Onshore, 0f, 1000), Is.EqualTo(1000), "rated");
            Assert.That(WindFarms.OutputPermille(Wind(24f), Onshore, 0f, 1000), Is.EqualTo(0), "feathered in a storm");
            Assert.That(WindFarms.OutputPermille(Wind(24f), Offshore, 0f, 1000), Is.EqualTo(0));
        }

        [Test]
        public void TheOpenSeaAndRidgesAreWindier()
        {
            WeatherState w = Wind(6f);
            Assert.That(WindFarms.HubSpeed(w, Offshore, 0f), Is.GreaterThan(WindFarms.HubSpeed(w, Onshore, 0f)));
            Assert.That(WindFarms.HubSpeed(w, Onshore, 150f), Is.GreaterThan(WindFarms.HubSpeed(w, Onshore, 0f)), "a ridge");
            Assert.That(WindFarms.HubSpeed(w, Onshore, -50f), Is.LessThan(WindFarms.HubSpeed(w, Onshore, 0f)), "a valley");
            Assert.That(WindFarms.Exposure(10_000f), Is.EqualTo(WindFarms.MaxExposure));
            Assert.That(WindFarms.Exposure(-10_000f), Is.EqualTo(WindFarms.MinExposure));
            Assert.That(WindFarms.OutputPermille(w, Offshore, 0f, 1000), Is.GreaterThan(WindFarms.OutputPermille(w, Onshore, 0f, 1000)));
        }

        [Test]
        public void ReliefIsTheSiteAgainstItsSurroundings()
        {
            Assert.That(WindFarms.Relief((x, z) => 40f, 0f, 0f), Is.EqualTo(0f).Within(1e-4f), "flat");
            // A hill 100 m high at the origin, falling to nothing 600 m away.
            float Hill(float x, float z) => System.Math.Max(0f, 100f - 100f * (float)System.Math.Sqrt(x * x + z * z) / 600f);
            Assert.That(WindFarms.Relief(Hill, 0f, 0f), Is.EqualTo(100f).Within(0.5f));
            Assert.That(WindFarms.Relief(null, 0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void ReadingsShowTheHubWindTheWakeAndTheSameOutput()
        {
            // Issue #246: the wind farm panel reads what the solver used, so the readings agree with the outputs.
            WeatherState w = Wind(7f, 270f);
            var row = new List<WindTurbineSite> { new WindTurbineSite(0f, 0f, 100f, false), new WindTurbineSite(500f, 0f, 100f, false) };
            var types = new List<FacilityType> { Onshore, Onshore };
            var reliefs = new List<float> { 0f, 50f };
            WindTurbineReading[] readings = WindFarms.Readings(w, types, row, reliefs);
            int[] outputs = WindFarms.OutputsPermille(w, types, row, reliefs);
            for (int i = 0; i < row.Count; i++)
            {
                Assert.That(readings[i].OutputPermille, Is.EqualTo(outputs[i]));
                Assert.That(readings[i].FreeSpeed, Is.EqualTo(WindFarms.HubSpeed(w, Onshore, reliefs[i])).Within(1e-5f));
                Assert.That(readings[i].WakePermille, Is.EqualTo(WindFarms.WakePermille(row, i, 270f)));
            }

            Assert.That(readings[0].WakePermille, Is.EqualTo(1000));
            Assert.That(readings[0].Speed, Is.EqualTo(readings[0].FreeSpeed), "no wake, the free wind");
            Assert.That(readings[1].WakePermille, Is.LessThan(1000));
            Assert.That(readings[1].Speed, Is.EqualTo(readings[1].FreeSpeed * readings[1].WakePermille / 1000f).Within(1e-4f));
            Assert.That(readings[1].FreeSpeed, Is.GreaterThan(readings[0].FreeSpeed), "the second stands on a rise");
        }

        [Test]
        public void ATurbineDownwindOfAnotherCatchesLessWind()
        {
            // The wind from the west (270°): the turbine at x = 0 is upwind of the one 500 m east of it.
            var row = new List<WindTurbineSite> { new WindTurbineSite(0f, 0f, 100f, false), new WindTurbineSite(500f, 0f, 100f, false) };
            Assert.That(WindFarms.WakePermille(row, 0, 270f), Is.EqualTo(1000), "nothing upwind of the first");
            int behind = WindFarms.WakePermille(row, 1, 270f);
            Assert.That(behind, Is.InRange(700, 950), "in the first one's wake");

            // From the east the roles swap; from the north they stand side by side and neither shades the other.
            Assert.That(WindFarms.WakePermille(row, 1, 90f), Is.EqualTo(1000));
            Assert.That(WindFarms.WakePermille(row, 0, 90f), Is.EqualTo(behind));
            Assert.That(WindFarms.WakePermille(row, 0, 0f), Is.EqualTo(1000));
            Assert.That(WindFarms.WakePermille(row, 1, 0f), Is.EqualTo(1000));

            // Further downwind the wake has spread and weakened.
            var far = new List<WindTurbineSite> { new WindTurbineSite(0f, 0f, 100f, false), new WindTurbineSite(1500f, 0f, 100f, false) };
            Assert.That(WindFarms.WakePermille(far, 1, 270f), Is.GreaterThan(behind));

            // A wake at sea spreads more slowly, so it costs more at the same distance.
            var sea = new List<WindTurbineSite> { new WindTurbineSite(0f, 0f, 100f, true), new WindTurbineSite(500f, 0f, 100f, true) };
            Assert.That(WindFarms.WakePermille(sea, 1, 270f), Is.LessThan(behind));
        }

        [Test]
        public void WakesAddUpTheSameInAnyOrder()
        {
            var a = new List<WindTurbineSite>
            {
                new WindTurbineSite(0f, 0f, 100f, false), new WindTurbineSite(400f, 10f, 100f, false),
                new WindTurbineSite(800f, -10f, 100f, false), new WindTurbineSite(1200f, 5f, 100f, false),
            };
            var b = new List<WindTurbineSite> { a[3], a[1], a[2], a[0] };
            Assert.That(WindFarms.WakePermille(b, 0, 268f), Is.EqualTo(WindFarms.WakePermille(a, 3, 268f)));
            Assert.That(WindFarms.WakePermille(a, 3, 268f), Is.LessThan(WindFarms.WakePermille(a, 1, 268f)), "the last of a row is shaded most");

            WeatherState w = Wind(9f, 268f);
            var types = new List<FacilityType> { Onshore, Onshore, Onshore, Onshore };
            int[] outputs = WindFarms.OutputsPermille(w, types, a, null);
            Assert.That(outputs[0], Is.EqualTo(WindField.TurbinePermille(w)), "the first of the row has the free wind");
            Assert.That(outputs[3], Is.LessThan(outputs[0]));
        }

        [Test]
        public void TurbinesStandOnTheRightGroundAndApart()
        {
            var none = new List<(FacilityType, float, float)>();
            Assert.That(WindFarms.PlacementRefusal(Onshore, 0f, 0f, false, false, 0f, none), Is.Null);
            Assert.That(WindFarms.PlacementRefusal(Onshore, 0f, 0f, true, true, 10f, none), Is.Not.Null, "onshore at sea");
            Assert.That(WindFarms.PlacementRefusal(Offshore, 0f, 0f, false, false, 0f, none), Does.StartWith("Needs open water"), "offshore on land (#605)");
            Assert.That(WindFarms.PlacementRefusal(Offshore, 0f, 0f, true, false, 10f, none), Is.Not.Null, "offshore in a lake");
            Assert.That(WindFarms.PlacementRefusal(Offshore, 0f, 0f, true, true, 30f, none), Is.Null);
            Assert.That(WindFarms.PlacementRefusal(Offshore, 0f, 0f, true, true, 80f, none), Is.Not.Null, "too deep for the foundation");

            float spacing = WindFarms.Spacing(Onshore, Onshore);
            Assert.That(spacing, Is.EqualTo(300f), "three rotors of 100 m");
            var one = new List<(FacilityType, float, float)> { (Onshore, 0f, 0f) };
            Assert.That(WindFarms.PlacementRefusal(Onshore, spacing - 1f, 0f, false, false, 0f, one), Is.Not.Null);
            Assert.That(WindFarms.PlacementRefusal(Onshore, spacing + 1f, 0f, false, false, 0f, one), Is.Null);
            Assert.That(WindFarms.Spacing(Onshore, Offshore), Is.EqualTo(3f * Offshore.RotorDiameterM), "the larger rotor sets it");

            // Other facilities are kept clear by the ordinary footprint check, not the turbines' spacing.
            var substation = new List<(FacilityType, float, float)> { (UtilityCatalog.Facility("power.wind_substation"), 100f, 0f) };
            Assert.That(WindFarms.PlacementRefusal(Onshore, 0f, 0f, false, false, 0f, substation), Is.Null);
            Assert.That(WindFarms.PlacementRefusal(UtilityCatalog.Facility("power.substation"), 0f, 0f, true, true, 0f, one), Is.Null, "not a turbine");
        }

        [Test]
        public void ArrayCablesGroupTheirPoints()
        {
            // Points 0-1-2 cabled together, 3-4 together, 5 alone; given in a jumbled order.
            int[] roots = WindFarms.Arrays(6, new[] { (2, 1), (4, 3), (0, 2) });
            Assert.That(roots, Is.EqualTo(new[] { 0, 0, 0, 3, 3, 5 }));
            int[] again = WindFarms.Arrays(6, new[] { (3, 4), (0, 2), (1, 2), (9, 0) });
            Assert.That(again, Is.EqualTo(roots), "the same whatever the order; out-of-range cables are ignored");
        }

        [Test]
        public void ATurbineIsHeardFromItsHub()
        {
            NoiseLine line = WindFarms.NoiseOf(Onshore, 100f, 20f, 200f);
            Assert.That(line.HasHeights, Is.True);
            Assert.That(line.Y0, Is.EqualTo(100f).Within(1e-3f), "20 m of ground and an 80 m hub");
            Assert.That(line.X1 - line.X0, Is.EqualTo(WindFarms.NoiseLineMetres).Within(1e-3f));
            Assert.That(line.PowerDb + 10f * (float)System.Math.Log10(WindFarms.NoiseLineMetres), Is.EqualTo(WindFarms.SoundPowerDb).Within(1e-3f));
            Assert.That(TrafficNoise.LevelFrom(line, 100f, 600f), Is.InRange(25f, 50f), "a quiet hum 400 m away");
        }
    }
}
