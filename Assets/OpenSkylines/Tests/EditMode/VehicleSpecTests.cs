using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Vehicle performance, energy, emissions and costs: reading and writing the
    /// [vehicle_*] tables, defaults by role, the checks, and the integer
    /// arithmetic of value, maintenance, wear, failures, energy and dwell.
    /// </summary>
    public class VehicleSpecTests
    {
        const string Minimal = "id = \"van\"\ntype = \"vehicle\"\nmodel = \"m.glb\"\nwidth_m = 2.0\ndepth_m = 5.9\nheight_m = 2.6\n[vehicle]\nmode = \"road\"\nmax_speed_kmh = 150\npassengers = 2\ncargo_t = 1.2\nrole = \"van\"\n";

        static AssetDefinition Bus() => AssetDefinition.Parse(
            "id = \"bus\"\ntype = \"vehicle\"\nmodel = \"m.glb\"\nwidth_m = 2.55\ndepth_m = 12.0\nheight_m = 3.1\n" +
            "[vehicle]\nmode = \"road\"\nmax_speed_kmh = 80\npassengers = 90\nrole = \"bus\"\nseats = 30\ndoors = 3\nboarding_s = 2.0\n" +
            "[vehicle_performance]\nacceleration_ms2 = 1.3\nbraking_ms2 = 1.3\nemergency_braking_ms2 = 5.0\npower_kw = 220\nempty_mass_t = 11.5\ngross_mass_t = 19\naxles = 2\n" +
            "[vehicle_energy]\nprimary = \"diesel\"\nprimary_per_km = 0.42\nprimary_range_km = 500\n" +
            "[vehicle_costs]\nprice_eur = 280000\nlife_years = 15\nlife_km = 900000\ndepreciation = \"straight_line\"\nresidual_pct = 3\nmaintenance_eur_per_km = 0.35\nmaintenance_eur_per_year = 3000\nmaintenance_growth_pct_per_year = 4\nmdbf_km = 15000\nwear_pct_per_year = 2.4\nwear_pct_per_100k_km = 6\n");

        [Test]
        public void TheTablesReadAndRoundTrip()
        {
            AssetDefinition bus = Bus();
            VehicleSpec s = bus.Spec;
            Assert.That(s.Seats, Is.EqualTo(30));
            Assert.That(s.Standing, Is.EqualTo(60), "standing is the rest of the passengers");
            Assert.That(s.Primary, Is.EqualTo(EnergySource.Diesel));
            Assert.That(s.Powertrain, Is.EqualTo(PowertrainKind.Single));
            Assert.That(s.PriceCents, Is.EqualTo(28_000_000));
            Assert.That(s.AccelerationMilli, Is.EqualTo(1300));

            AssetDefinition back = AssetDefinition.Parse(bus.ToToml());
            Assert.That(back.ToToml(), Is.EqualTo(bus.ToToml()));
            Assert.That(back.Spec.MdbfKm, Is.EqualTo(15000));
            Assert.That(back.Spec.Depreciation, Is.EqualTo(DepreciationCurve.StraightLine));
        }

        [Test]
        public void MissingKeysTakeTheDefaultsForTheRole()
        {
            AssetDefinition van = AssetDefinition.Parse(Minimal);
            Assert.That(van.Spec.Primary, Is.EqualTo(EnergySource.Diesel));
            Assert.That(van.Spec.PriceEuros, Is.GreaterThan(0));
            Assert.That(van.Spec.AccelerationMs2, Is.GreaterThan(0));
            Assert.That(van.Spec.Seats, Is.EqualTo(2));
            Assert.That(van.Spec.CargoKind, Is.EqualTo("general"));
            Assert.That(AssetChecks.Run(van, null).Where(c => c.Code.StartsWith("vehicle")), Is.Empty, "defaults pass the checks");

            // Every role and mode has defaults that pass the checks.
            foreach (string role in AssetDefinition.VehicleRoles)
            {
                foreach (VehicleMode mode in new[] { VehicleMode.Road, VehicleMode.Rail, VehicleMode.Water, VehicleMode.Air })
                {
                    VehicleSpec d = VehicleSpec.Defaults(role, mode, 10, 0, 10);
                    if (!AssetChecks.SuitsMode(d.Primary, mode)) continue;
                    var a = new AssetDefinition { Id = "x", Type = BuildingType.Vehicle, Mode = mode, MaxSpeedKmh = 50, Passengers = 10, Spec = d };
                    Assert.That(d.Seats + d.Standing, Is.EqualTo(10), role);
                    Assert.That(d.LifeYears, Is.GreaterThan(0), role);
                    Assert.That(d.PriceEuros, Is.GreaterThan(0), role);
                    Assert.That(AssetChecks.Run(a, null).Where(c => c.Code.StartsWith("vehicle") && c.Severity == CheckSeverity.Error), Is.Empty, role);
                }
            }
        }

        [Test]
        public void BadValuesAreRefusedOrFlagged()
        {
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Minimal + "[vehicle_energy]\nprimary = \"coal\"\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Minimal + "[vehicle_energy]\nprimary = \"diesel\"\nsecondary = \"battery\"\npowertrain = \"magic\"\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Minimal + "[vehicle_costs]\ndepreciation = \"sudden\"\n"));
            Assert.Throws<ModException>(() => AssetDefinition.Parse(Minimal.Replace("role = \"van\"", "role = \"van\"\ncargo_kind = \"stuff\"")));

            List<string> Codes(string extra) => AssetChecks.Run(AssetDefinition.Parse(Minimal + extra), null)
                .Where(c => c.Severity != CheckSeverity.Info && c.Code.StartsWith("vehicle")).Select(c => $"{c.Severity} {c.Code}").ToList();

            Assert.That(Codes("[vehicle_energy]\nprimary = \"third_rail\"\nprimary_per_km = 2\n"), Has.Member("Error vehicle-energy"), "no conductor rail on roads");
            Assert.That(Codes("[vehicle_energy]\nprimary = \"diesel\"\nprimary_per_km = 0.1\nprimary_range_km = 800\nsecondary = \"diesel\"\n"), Has.Member("Error vehicle-energy"), "a hybrid of one source");
            Assert.That(Codes("[vehicle_energy]\nprimary = \"diesel\"\nprimary_per_km = 0.1\nprimary_range_km = 800\npowertrain = \"series\"\n"), Has.Member("Error vehicle-energy"), "series needs a secondary");
            Assert.That(Codes("[vehicle_energy]\nprimary = \"diesel\"\n"), Has.Member("Warning vehicle-energy"), "no consumption or range");
            Assert.That(Codes("[vehicle_performance]\nbraking_ms2 = 3\nemergency_braking_ms2 = 2\n"), Has.Member("Warning vehicle-performance"));
            Assert.That(Codes("[vehicle_performance]\nempty_mass_t = 30\ngross_mass_t = 50\naxles = 3\n"), Has.Member("Warning vehicle-performance"), "over EU mass and axle limits");
            Assert.That(Codes("[vehicle_costs]\nresidual_pct = 120\n"), Has.Member("Error vehicle-costs"));
            Assert.That(Codes("[vehicle_costs]\nprice_eur = -5\n"), Has.Member("Error vehicle"));
            Assert.That(Codes("[vehicle_performance]\nempty_mass_t = 2.1\ngross_mass_t = 3.5\naxles = 2\n"), Is.Empty);
            Assert.That(AssetChecks.Run(AssetDefinition.Parse(Minimal.Replace("role = \"van\"", "role = \"van\"\ngauge_mm = 1000")), null)
                .Any(c => c.Severity == CheckSeverity.Warning), Is.True, "only rail vehicles have a gauge");
        }

        [Test]
        public void RailVehiclesRunOnAGauge()
        {
            const string Tram = "id = \"t\"\ntype = \"vehicle\"\nmodel = \"m.glb\"\nwidth_m = 2.2\ndepth_m = 8.4\nheight_m = 3.3\n[vehicle]\nmode = \"rail\"\nmax_speed_kmh = 35\npassengers = 50\nrole = \"tram\"\n";
            AssetDefinition standard = AssetDefinition.Parse(Tram);
            Assert.That(standard.Spec.GaugeMm, Is.EqualTo(VehicleSpec.StandardGaugeMm), "standard gauge unless the file says otherwise");
            AssetDefinition metre = AssetDefinition.Parse(Tram.Replace("role = \"tram\"", "role = \"tram\"\ngauge_mm = 1000"));
            Assert.That(metre.Spec.GaugeMm, Is.EqualTo(1000));
            Assert.That(AssetDefinition.Parse(metre.ToToml()).Spec.GaugeMm, Is.EqualTo(1000), "round trip");
            Assert.That(AssetDefinition.Parse(Minimal).Spec.GaugeMm, Is.Zero, "road vehicles have none");
            AssetDefinition odd = AssetDefinition.Parse(Tram.Replace("role = \"tram\"", "role = \"tram\"\ngauge_mm = 3000"));
            Assert.That(AssetChecks.Run(odd, null).Any(c => c.Severity == CheckSeverity.Warning && c.Code == "vehicle-performance"), Is.True);
        }

        [Test]
        public void ValueFollowsTheDepreciationCurve()
        {
            VehicleSpec bus = Bus().Spec;
            Assert.That(VehicleEconomics.ValueCents(bus, 0), Is.EqualTo(28_000_000));
            long residual = 28_000_000L * 300 / 10_000;
            long half = VehicleEconomics.ValueCents(bus, 15 * 365 / 2);
            Assert.That(half, Is.InRange(residual + (28_000_000 - residual) / 2 - 5000, residual + (28_000_000 - residual) / 2 + 5000));
            Assert.That(VehicleEconomics.ValueCents(bus, 15 * 365), Is.EqualTo(residual));
            Assert.That(VehicleEconomics.ValueCents(bus, 40 * 365), Is.EqualTo(residual), "never below the residual value");

            VehicleSpec car = new VehicleSpec { PriceEuros = 20_000, Depreciation = DepreciationCurve.DecliningBalance, DepreciationPercentPerYear = 15, ResidualPercent = 5, LifeYears = 15 };
            Assert.That(VehicleEconomics.ValueCents(car, 365), Is.EqualTo(1_700_000));
            Assert.That(VehicleEconomics.ValueCents(car, 730), Is.EqualTo(1_445_000));
            long midYear = VehicleEconomics.ValueCents(car, 365 + 182);
            Assert.That(midYear, Is.LessThan(1_700_000).And.GreaterThan(1_445_000));
            Assert.That(VehicleEconomics.ValueCents(car, 100 * 365), Is.EqualTo(100_000), "floors at 5 %");
        }

        [Test]
        public void MaintenanceWearAndFailuresGrowWithAgeAndNeglect()
        {
            VehicleSpec bus = Bus().Spec;
            long newYear = VehicleEconomics.MaintenanceCents(bus, 0, 365, 60_000_000);
            Assert.That(newYear, Is.EqualTo(300_000 + 35 * 60_000));
            long tenthYear = VehicleEconomics.MaintenanceCents(bus, 10 * 365, 365, 60_000_000);
            Assert.That(tenthYear, Is.EqualTo(newYear * 14_000 / 10_000), "+4 % of the new cost a year");

            long wear = VehicleEconomics.WearBp(bus, 365, 60_000_000, true);
            Assert.That(wear, Is.EqualTo(240 + 360));
            Assert.That(VehicleEconomics.WearBp(bus, 365, 60_000_000, false), Is.EqualTo(wear * VehicleEconomics.NeglectWearFactor));
            Assert.That(VehicleEconomics.ConditionAfter(500, 900), Is.EqualTo(0));

            Assert.That(VehicleEconomics.MdbfMetres(bus, 10_000), Is.EqualTo(15_000_000));
            Assert.That(VehicleEconomics.MdbfMetres(bus, 0), Is.EqualTo(15_000_000 / 4));
            Assert.That(VehicleEconomics.FailureChancePpm(bus, 10_000, 15_000), Is.EqualTo(1000), "15 km of 15 000 km between failures");
            Assert.That(VehicleEconomics.FailureChancePpm(bus, 0, 15_000), Is.EqualTo(4000));

            Assert.That(VehicleEconomics.IsPastLife(bus, 15 * 365, 0), Is.True);
            Assert.That(VehicleEconomics.IsPastLife(bus, 365, 900_000_000), Is.True, "or by distance");
            Assert.That(VehicleEconomics.IsPastLife(bus, 365, 1000), Is.False);
        }

        [Test]
        public void EnergyFollowsThePowertrain()
        {
            var diesel = new VehicleSpec { Primary = EnergySource.Diesel, PrimaryPerKm = 0.42 };
            Assert.That(VehicleEconomics.Energy(diesel, 10_000), Is.EqualTo((4200L, 0L)), "4.2 l over 10 km");

            var trolleybus = new VehicleSpec { Primary = EnergySource.OverheadWire, PrimaryPerKm = 1.8, Secondary = EnergySource.Battery, SecondaryPerKm = 2.0, Powertrain = PowertrainKind.DualMode };
            Assert.That(VehicleEconomics.Energy(trolleybus, 10_000, 2_000), Is.EqualTo((14_400L, 4_000L)), "8 km on the wires, 2 on the battery");

            var hybrid = new VehicleSpec { Primary = EnergySource.Diesel, PrimaryPerKm = 0.3, Secondary = EnergySource.Hydrogen, SecondaryPerKm = 0.05, Powertrain = PowertrainKind.Parallel };
            Assert.That(VehicleEconomics.Energy(hybrid, 1_000, 500), Is.EqualTo((300L, 50L)), "a parallel hybrid draws both all the way");

            Assert.That(VehicleSpec.UnitOf(EnergySource.Hydrogen), Is.EqualTo(EnergyUnit.Kilogram));
            Assert.That(VehicleSpec.IsStored(EnergySource.OverheadWire), Is.False);
            Assert.That(VehicleSpec.SourceName(EnergySource.OverheadWire), Is.EqualTo("overhead_wire"));
        }

        [Test]
        public void DwellSpreadsPassengersOverTheDoors()
        {
            VehicleSpec bus = Bus().Spec;
            Assert.That(VehicleEconomics.DwellSeconds(bus, 0, 0), Is.EqualTo(0));
            Assert.That(VehicleEconomics.DwellSeconds(bus, 10, 5), Is.EqualTo(10), "15 people over 3 doors, 2 s each");
            Assert.That(VehicleEconomics.DwellSeconds(bus, 1, 0), Is.EqualTo(2));
        }
    }
}
