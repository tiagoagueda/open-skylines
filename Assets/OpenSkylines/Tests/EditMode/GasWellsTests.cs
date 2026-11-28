using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Gas wells on the map's natural gas deposits feed the gas mains (issue #256, <see cref="GasWells"/>).</summary>
    public class GasWellsTests
    {
        const float Size = 8_000f;
        const float Ground = 120f;
        const long MsPerHour = 3_600_000;

        static FacilityType Well => UtilityCatalog.Facility(GasWells.TypeId);

        /// <summary>A salt basin (gas in patches over 15 % of it), on the first seed with gas well inside the map.</summary>
        static ResourceDeposits Deposits(out MapPoint field)
        {
            for (uint seed = 1; seed <= 40; seed++)
            {
                var deposits = new ResourceDeposits(new GeologyModel(seed, 0f, (x, z) => GeologyUnit.SaltBasin, (x, z) => Ground),
                    new NumberLayerSet(0f, 0f, Size, Size, 8f));
                NumberLayer grid = deposits.Grid;
                for (int j = 40; j < grid.CellsZ - 40; j += 4)
                {
                    for (int i = 40; i < grid.CellsX - 40; i += 4)
                    {
                        if (deposits.Original(ResourceKind.NaturalGas, i, j) <= 0f) continue;
                        field = new MapPoint((int)grid.CellX(i), (int)grid.CellZ(j));
                        if (GasWells.RemainingTonnes(deposits, Well, field) > ExtractionSites.MinimumKnownTonnes * 2) return deposits;
                    }
                }
            }

            Assert.Fail("no natural gas in the test ground");
            field = default;
            return null;
        }

        static void Survey(ResourceDeposits deposits, MapPoint at)
        {
            foreach ((int i, int j) in deposits.CellsAround(at.X, at.Z, GasWells.Reach(Well))) deposits.RecordSurvey(ResourceKind.NaturalGas, i, j, 60);
        }

        [Test]
        public void TheWellIsAGasProducerOnTheMains()
        {
            FacilityType well = Well;
            Assert.That(well, Is.Not.Null);
            Assert.That(well.Kind, Is.EqualTo(UtilityKind.Gas));
            Assert.That(well.Role, Is.EqualTo(FacilityRole.Producer));
            Assert.That(well.Layer, Is.EqualTo(UtilityLayer.GasDistribution), "the town may sink its own, unlike the state's transmission");
            Assert.That(well.Capacity, Is.GreaterThan(0));
            Assert.That(GasWells.IsWell(well), Is.True);
            Assert.That(GasWells.IsWell(UtilityCatalog.Facility("gas.city_gate")), Is.False);
            Assert.That(GasWells.Reach(well), Is.EqualTo(ExtractionReach.Radius("oil_gas", 900)), "it drains a field like an oil and gas field's wells");
            Assert.That(GasWells.MeritCentsPerMwh, Is.LessThan(0), "drawn on before the city gate");
            Assert.That(UtilityCosts.Staff(well), Is.GreaterThan(0));
        }

        [Test]
        public void AWellIsSunkOnlyWhereSurveysShowGasAndAPermitCoversIt()
        {
            ResourceDeposits deposits = Deposits(out MapPoint at);
            var permits = new ExtractionPermits();

            Assert.That(GasWells.Refusal(deposits, permits, Well, at), Is.Not.Null, "nobody has surveyed it");
            Assert.That(GasWells.Refusal(null, null, Well, at), Is.Not.Null, "no map, no gas");
            Survey(deposits, at);
            Assert.That(GasWells.KnownTonnes(deposits, Well, at), Is.GreaterThanOrEqualTo(ExtractionSites.MinimumKnownTonnes));
            string noPermit = GasWells.Refusal(deposits, permits, Well, at);
            Assert.That(noPermit, Is.Not.Null);
            Assert.That(noPermit, Does.Contain("permit"));
            permits.Grant("aggregates", at, 300, 0);
            Assert.That(GasWells.Refusal(deposits, permits, Well, at), Is.Not.Null, "a quarry's permit does not cover a well");
            permits.Grant(GasWells.Resource, at, 300, 0);
            Assert.That(GasWells.Refusal(deposits, permits, Well, at), Is.Null);
            Assert.That(GasWells.Refusal(deposits, null, Well, at), Is.Null, "with no permits asked for, the survey is enough");
            Assert.That(GasWells.Refusal(deposits, permits, Well, new MapPoint(at.X + 2_000, at.Z)), Is.Not.Null, "outside the permit and the survey");
        }

        [Test]
        public void AWellKeepsItsRateOnALargeFieldAndDeclinesAsItEmpties()
        {
            FacilityType well = Well;
            // A field holding five years at the full rate, or more: the full rate.
            double fiveYears = well.Capacity / 1000.0 / GasWells.KwhPerTonne * GasWells.DeclineYears * 8_760;
            Assert.That(GasWells.Capacity(well, fiveYears * 1.01), Is.EqualTo(well.Capacity));
            Assert.That(GasWells.Capacity(well, fiveYears * 100), Is.EqualTo(well.Capacity));
            // Half of that: half the rate.
            Assert.That(GasWells.Capacity(well, fiveYears / 2), Is.EqualTo(well.Capacity / 2).Within(well.Capacity / 1000));
            // Under 5 % of its rate it is worked out.
            Assert.That(GasWells.Capacity(well, fiveYears * 0.06), Is.GreaterThan(0));
            Assert.That(GasWells.Capacity(well, fiveYears * 0.04), Is.EqualTo(0));
            Assert.That(GasWells.Capacity(well, 0), Is.EqualTo(0));
            Assert.That(GasWells.Capacity(well, -5), Is.EqualTo(0));
            Assert.That(GasWells.Capacity(null, fiveYears), Is.EqualTo(0));
        }

        [Test]
        public void TheGasGivenIsItsEnergyInTonnes()
        {
            Assert.That(GasWells.TonnesFor(13_000_000, MsPerHour), Is.EqualTo(1.0).Within(1e-9), "13 MWh is a tonne of gas");
            Assert.That(GasWells.TonnesFor(0, MsPerHour), Is.EqualTo(0));
            Assert.That(GasWells.TonnesFor(1_000_000, 0), Is.EqualTo(0));
        }

        [Test]
        public void WhatAWellGivesComesOutOfTheDepositsInItsReach()
        {
            ResourceDeposits deposits = Deposits(out MapPoint at);
            FacilityType well = Well;
            double original = GasWells.RemainingTonnes(deposits, well, at);

            // The first step measures the field.
            double pending = 0, remaining = 0;
            Assert.That(GasWells.Step(deposits, well, at, 0, 0, ref pending, ref remaining, measure: true), Is.True);
            Assert.That(remaining, Is.EqualTo(original).Within(1e-6 * original));

            // An hour at 13 MW is a tonne: kept, the deposits untouched.
            Assert.That(GasWells.Step(deposits, well, at, 13_000_000, MsPerHour, ref pending, ref remaining, measure: false), Is.False);
            Assert.That(pending, Is.EqualTo(1.0).Within(1e-9));
            Assert.That(GasWells.RemainingTonnes(deposits, well, at), Is.EqualTo(original).Within(1e-6 * original));

            // Enough hours to reach a take: it comes out of the deposits and the field is measured again.
            Assert.That(GasWells.Step(deposits, well, at, 13_000_000, (long)(GasWells.TakeTonnes * MsPerHour), ref pending, ref remaining, measure: false), Is.True);
            Assert.That(pending, Is.EqualTo(0));
            double taken = GasWells.TakeTonnes + 1;
            Assert.That(remaining, Is.EqualTo(original - taken).Within(taken * 0.05 + original * 1e-5));
            Assert.That(GasWells.RemainingTonnes(deposits, well, at), Is.EqualTo(remaining).Within(1e-6 * original));
            Assert.That(GasWells.KnownTonnes(deposits, well, at), Is.EqualTo(0), "the field was never surveyed");
        }

        [Test]
        public void AWellRunsItsFieldDry()
        {
            ResourceDeposits deposits = Deposits(out MapPoint at);
            FacilityType well = Well;
            double original = GasWells.RemainingTonnes(deposits, well, at);
            Assert.That(original, Is.GreaterThan(0));

            Assert.That(GasWells.Take(deposits, well, at, original * 2), Is.EqualTo(original).Within(original * 1e-3), "no more than the field holds");
            double left = GasWells.RemainingTonnes(deposits, well, at);
            Assert.That(left, Is.LessThan(original * 1e-3));
            Assert.That(GasWells.Capacity(well, left), Is.EqualTo(0));

            // With no deposits (no map or geology) nothing is left.
            double pending = 3, remaining = 99;
            Assert.That(GasWells.Step(null, well, at, 1_000_000, MsPerHour, ref pending, ref remaining, measure: true), Is.True);
            Assert.That(remaining, Is.EqualTo(0));
            Assert.That(pending, Is.EqualTo(0));
        }
    }
}
