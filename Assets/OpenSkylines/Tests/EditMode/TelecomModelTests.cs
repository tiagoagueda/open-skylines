using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Telecommunications: fibre, telephone lines and the airwaves, by the year.</summary>
    public class TelecomModelTests
    {
        static readonly TelecomEras Eras = TelecomEras.Default();

        /// <summary>The default eras without satellites, for what the ground networks alone give.</summary>
        static readonly TelecomEras Ground = WithoutSatellites();

        static TelecomEras WithoutSatellites()
        {
            TelecomEras e = TelecomEras.Default();
            foreach (TelecomTechnology t in new[] { TelecomTechnology.SatelliteTv, TelecomTechnology.SatelliteBroadband, TelecomTechnology.LeoBroadband })
            {
                e.Set(t, 9999, 0);
            }

            return e;
        }

        static TelecomPremises Home(float x, float z, long lines = 1) => new TelecomPremises { X = x, Z = z, Lines = lines, CopperMetres = long.MaxValue };

        [Test]
        public void EachTechnologyHasItsYears()
        {
            Assert.That(Eras.Available(TelecomTechnology.AnalogTv, 1960), Is.True);
            Assert.That(Eras.Available(TelecomTechnology.AnalogTv, 2012), Is.False, "the analogue switch-off");
            Assert.That(Eras.Available(TelecomTechnology.DigitalTv, 2008), Is.False);
            Assert.That(Eras.Available(TelecomTechnology.DigitalTv, 2010), Is.True, "simulcast with analogue until the switch-off");
            Assert.That(Eras.Available(TelecomTechnology.Gsm, 1990), Is.False);
            Assert.That(Eras.Available(TelecomTechnology.Nr, 2018), Is.False);
            Assert.That(Eras.Available(TelecomTechnology.Nr, 2019), Is.True);

            TelecomEras portugal = Eras.Clone();
            portugal.Set(TelecomTechnology.Nr, 2021, 0);
            Assert.That(portugal.Available(TelecomTechnology.Nr, 2020), Is.False, "a ruleset moves a technology's year");
            Assert.That(Eras.Available(TelecomTechnology.Nr, 2020), Is.True, "without touching the defaults");

            Assert.That(Telecom.Specs.Select(s => s.Key).Distinct().Count(), Is.EqualTo(Telecom.Specs.Count), "ruleset keys are unique");
        }

        [Test]
        public void ACopperLineSlowsWithItsLength()
        {
            Assert.That(Telecom.CopperKbps(1985, 500, Eras), Is.EqualTo((TelecomTechnology.Telephone, 0L)), "voice only before modems");
            Assert.That(Telecom.CopperKbps(1995, 500, Eras), Is.EqualTo((TelecomTechnology.DialUp, 56L)));
            Assert.That(Telecom.CopperKbps(2002, 200, Eras), Is.EqualTo((TelecomTechnology.Adsl, 8_000L)));

            (TelecomTechnology near, long fast) = Telecom.CopperKbps(2020, 300, Eras);
            (TelecomTechnology mid, long slower) = Telecom.CopperKbps(2020, 1_400, Eras);
            (TelecomTechnology far, long slowest) = Telecom.CopperKbps(2020, 4_000, Eras);
            Assert.That(near, Is.EqualTo(TelecomTechnology.Vdsl));
            Assert.That(fast, Is.EqualTo(100_000L));
            Assert.That(slower, Is.LessThan(fast));
            Assert.That(far, Is.EqualTo(TelecomTechnology.Adsl2), "beyond VDSL's reach, ADSL2+");
            Assert.That(slowest, Is.LessThan(slower));
            Assert.That(Telecom.CopperKbps(2020, 8_000, Eras), Is.EqualTo((TelecomTechnology.DialUp, 56L)), "too far for any DSL");
        }

        [Test]
        public void FibreBeatsCopperAndMobileCellsAreSharedByTheirUsers()
        {
            var premises = new[]
            {
                new TelecomPremises { X = 0, Z = 0, Lines = 1, Fibre = true },
                new TelecomPremises { X = 10, Z = 0, Lines = 1, Copper = true, CopperMetres = 300 },
                Home(20, 0),
            };
            TelecomAccess[] got = Telecom.Solve(2020, premises, new TelecomMast[0], Ground);
            Assert.That(got[0].Data, Is.EqualTo(TelecomTechnology.Fibre));
            Assert.That(got[0].DataKbps, Is.EqualTo(1_000_000L));
            Assert.That(got[1].Data, Is.EqualTo(TelecomTechnology.Vdsl));
            Assert.That(got[2].Data, Is.EqualTo(TelecomTechnology.None));
            Assert.That(got[2].Telephone, Is.False);

            var mast = new[] { new TelecomMast { X = 0, Z = 0 } };
            TelecomAccess few = Telecom.Solve(2015, new[] { Home(100, 0, 10) }, mast, Eras)[0];
            TelecomAccess many = Telecom.Solve(2015, new[] { Home(100, 0, 2_000) }, mast, Eras)[0];
            Assert.That(few.Data, Is.EqualTo(TelecomTechnology.Lte));
            Assert.That(few.DataKbps, Is.EqualTo(75_000L), "a quiet cell gives its peak");
            Assert.That(many.DataKbps, Is.EqualTo(300_000L / 200), "a busy cell is shared at the busy hour");

            Assert.That(Telecom.Solve(2015, new[] { Home(2_500, 0) }, mast, Eras)[0].Data, Is.EqualTo(TelecomTechnology.Umts), "3G reaches farther than 4G");
            Assert.That(Telecom.Solve(2021, new[] { Home(500, 0) }, mast, Eras)[0].Data, Is.EqualTo(TelecomTechnology.Nr));
            Assert.That(Telecom.Solve(2021, new[] { Home(1_500, 0) }, mast, Ground)[0].Data, Is.EqualTo(TelecomTechnology.Lte), "5G has a short range");
            Assert.That(Telecom.Solve(2021, new[] { Home(1_500, 0) }, mast, Eras)[0].Data, Is.EqualTo(TelecomTechnology.Lte),
                "4G gives over half the 100 Mbit/s people expect by then: no dish");
            Assert.That(Telecom.Solve(2021, new[] { Home(2_500, 0) }, mast, Eras)[0].Data, Is.EqualTo(TelecomTechnology.LeoBroadband),
                "far out, with only 3G, well short of what people expect: a low-orbit dish");
            Assert.That(Telecom.Solve(1995, new[] { Home(100, 0) }, mast, Eras)[0].Data, Is.EqualTo(TelecomTechnology.None), "GSM before GPRS: voice only");
            Assert.That(Telecom.Solve(1995, new[] { Home(100, 0) }, mast, Eras)[0].Telephone, Is.True);

            var small = new[] { new TelecomMast { X = 0, Z = 0, SmallCell = true } };
            Assert.That(Telecom.Solve(2021, new[] { Home(200, 0) }, small, Eras)[0].Data, Is.EqualTo(TelecomTechnology.Nr));
            Assert.That(Telecom.Solve(2021, new[] { Home(400, 0) }, small, Ground)[0].Data, Is.EqualTo(TelecomTechnology.None), "a small cell serves its street only");
        }

        [Test]
        public void TelevisionGoesDigitalAtTheSwitchOff()
        {
            var transmitter = new[] { new TelecomMast { X = 0, Z = 0, Television = true } };
            Assert.That(Telecom.Solve(1980, new[] { Home(50_000, 0) }, transmitter, Eras)[0].Television, Is.EqualTo(TelecomTechnology.AnalogTv), "analogue reaches far");
            Assert.That(Telecom.Solve(2010, new[] { Home(1_000, 0) }, transmitter, Eras)[0].Television, Is.EqualTo(TelecomTechnology.DigitalTv));
            Assert.That(Telecom.Solve(2010, new[] { Home(50_000, 0) }, transmitter, Eras)[0].Television, Is.EqualTo(TelecomTechnology.AnalogTv),
                "beyond digital's range, analogue until the switch-off");
            TelecomAccess after = Telecom.Solve(2013, new[] { Home(50_000, 0) }, transmitter, Ground)[0];
            Assert.That(after.Television, Is.EqualTo(TelecomTechnology.None), "then nothing on the ground");
            Assert.That(Telecom.NoTelevision(after, 2013, Ground), Is.True);
            Assert.That(Telecom.Solve(2013, new[] { Home(50_000, 0) }, transmitter, Eras)[0].Television, Is.EqualTo(TelecomTechnology.SatelliteTv),
                "but a dish gets it from space");
            Assert.That(Telecom.NoTelevision(default, 1940, Eras), Is.False, "nobody misses television in its first years");

            var fibre = new[] { new TelecomPremises { X = 0, Z = 0, Lines = 1, Fibre = true } };
            Assert.That(Telecom.Solve(2013, fibre, new TelecomMast[0], Eras)[0].Television, Is.EqualTo(TelecomTechnology.Iptv), "television over fibre");
        }

        [Test]
        public void CableCarriesTelevisionThenBroadband()
        {
            var cable = new[] { new TelecomPremises { X = 0, Z = 0, Lines = 1, Coax = true, CopperMetres = long.MaxValue } };
            Assert.That(Telecom.Solve(1985, cable, new TelecomMast[0], Ground)[0].Television, Is.EqualTo(TelecomTechnology.CableTv));
            Assert.That(Telecom.Solve(1985, cable, new TelecomMast[0], Ground)[0].Data, Is.EqualTo(TelecomTechnology.None), "television only before DOCSIS");
            TelecomAccess docsis = Telecom.Solve(2012, cable, new TelecomMast[0], Ground)[0];
            Assert.That(docsis.Data, Is.EqualTo(TelecomTechnology.Docsis));
            Assert.That(docsis.DataKbps, Is.EqualTo(200_000L * Telecom.DocsisBusyHourPermille / 1000), "DOCSIS 3.0, shared at the busy hour");
            Assert.That(docsis.Telephone, Is.True, "a telephone over the cable");
            Assert.That(Telecom.DocsisKbps(2020, Eras), Is.GreaterThan(Telecom.DocsisKbps(2012, Eras)), "DOCSIS 3.1");

            var both = new[] { new TelecomPremises { X = 0, Z = 0, Lines = 1, Coax = true, Fibre = true } };
            Assert.That(Telecom.Solve(2020, both, new TelecomMast[0], Ground)[0].Data, Is.EqualTo(TelecomTechnology.Fibre), "fibre still beats cable");
        }

        [Test]
        public void SatellitesServeWhereNothingElseReachesButFillUpInTown()
        {
            Assert.That(Eras.Available(TelecomTechnology.SatelliteTv, 1988), Is.False);
            Assert.That(Eras.Available(TelecomTechnology.SatelliteTv, 1990), Is.True, "Astra, from 1989");

            TelecomAccess farm = Telecom.Solve(2015, new[] { Home(0, 0) }, new TelecomMast[0], Eras)[0];
            Assert.That(farm.Data, Is.EqualTo(TelecomTechnology.SatelliteBroadband));
            Assert.That(farm.DataKbps, Is.EqualTo(20_000L));
            Assert.That(Telecom.NoBroadband(farm, 2015), Is.True, "the geostationary lag: 20 Mbit/s that feels like 5");

            TelecomAccess leo = Telecom.Solve(2022, new[] { Home(0, 0) }, new TelecomMast[0], Eras)[0];
            Assert.That(leo.Data, Is.EqualTo(TelecomTechnology.LeoBroadband));
            Assert.That(Telecom.NoBroadband(leo, 2022), Is.False, "low orbit: fast and without the lag");

            TelecomAccess town = Telecom.Solve(2022, new[] { Home(0, 0, 5_000) }, new TelecomMast[0], Eras)[0];
            Assert.That(town.DataKbps, Is.LessThan(leo.DataKbps), "a whole town under one cell shares it");
            Assert.That(Telecom.NoBroadband(town, 2022), Is.True);

            var fibre = new[] { new TelecomPremises { X = 0, Z = 0, Lines = 1, Fibre = true } };
            Assert.That(Telecom.Solve(2022, fibre, new TelecomMast[0], Eras)[0].Data, Is.EqualTo(TelecomTechnology.Fibre), "nobody takes a dish over fibre");
        }

        [Test]
        public void WhatPeopleExpectRisesWithTheYears()
        {
            Assert.That(Telecom.ExpectedKbps(1990), Is.Zero);
            Assert.That(Telecom.ExpectedKbps(2000), Is.LessThan(Telecom.ExpectedKbps(2008)));
            Assert.That(Telecom.ExpectedKbps(2008), Is.LessThan(Telecom.ExpectedKbps(2024)));
            var adsl = new TelecomAccess { Data = TelecomTechnology.Adsl, DataKbps = 8_000 };
            Assert.That(Telecom.NoBroadband(adsl, 2004), Is.False, "ADSL was broadband in 2004");
            Assert.That(Telecom.NoBroadband(adsl, 2024), Is.True, "and is not any more");
            Assert.That(Telecom.NoBroadband(default, 1990), Is.False, "nobody missed the internet in 1990");
        }

        [Test]
        public void ALineIsAsLongAsTheCablesFromItsExchange()
        {
            var graph = new UtilityGraph(UtilityKind.Copper);
            int exchange = graph.AddNode(0), a = graph.AddNode(0), b = graph.AddNode(0), c = graph.AddNode(0), lone = graph.AddNode(0);
            graph.AddSource(exchange, 1000);
            graph.AddLine(exchange, a, 100, 400);
            graph.AddLine(a, b, 100, 300);
            graph.AddLine(exchange, c, 100, 2_000);
            graph.AddLine(c, b, 100, 100);
            long[] metres = Telecom.LineMetres(graph);
            Assert.That(metres[exchange], Is.Zero);
            Assert.That(metres[b], Is.EqualTo(700), "the shorter way round");
            Assert.That(metres[c], Is.EqualTo(800));
            Assert.That(metres[lone], Is.EqualTo(long.MaxValue));
        }

        [Test]
        public void TelecomIsBuiltOnlyWhileItsTechnologyIsInService()
        {
            Assert.That(UtilityCatalog.Available(UtilityCatalog.Line("fibre.cable_96"), 2000, Eras), Is.False);
            Assert.That(UtilityCatalog.Available(UtilityCatalog.Line("fibre.cable_96"), 2010, Eras), Is.True);
            Assert.That(UtilityCatalog.Available(UtilityCatalog.Line("copper.cable_100"), 1950, Eras), Is.True);
            Assert.That(UtilityCatalog.Available(UtilityCatalog.Line("water.pipe_100"), 1850, Eras), Is.True, "not telecom: any year");
            Assert.That(UtilityCatalog.Available(UtilityCatalog.Facility("radio.small_cell"), 2005, Eras), Is.False);
            Assert.That(UtilityCatalog.Available(UtilityCatalog.Facility("radio.cell_mast"), 1990, Eras), Is.False);
            Assert.That(UtilityCatalog.Available(UtilityCatalog.Facility("radio.cell_mast"), 1995, Eras), Is.True);
            Assert.That(UtilityCatalog.Available(UtilityCatalog.Facility("radio.tv_transmitter"), 2020, Eras), Is.True, "digital after the switch-off");
            Assert.That(UtilityCatalog.IsFlow(UtilityKind.Copper), Is.True);
            Assert.That(UtilityCatalog.IsTelecom(UtilityKind.Radio), Is.True);
            Assert.That(UtilityCatalog.Facility("copper.exchange").Kind, Is.EqualTo(UtilityKind.Copper));
        }

        [Test]
        public void SlowInternetAndNoTelevisionAreFelt()
        {
            var now = new SanitationSources();
            now.AddBuilding(10f, 10f, 10, false, 0, false, 0, noBroadband: true, noTelevision: true);
            var field = new SanitationField();
            field.Step(now, 120L * 86_400);
            Assert.That(field.Level(10f, 10f, Nuisance.NoBroadband), Is.GreaterThan(900));
            Assert.That(field.Level(10f, 10f, Nuisance.NoTelevision), Is.GreaterThan(900));
            Assert.That(SanitationField.QualityAtWorst.Length, Is.EqualTo(SanitationField.NuisanceCount));
            Assert.That(SanitationField.RiseSeconds.Length, Is.EqualTo(SanitationField.NuisanceCount));
            Assert.That(SanitationField.FadeSeconds.Length, Is.EqualTo(SanitationField.NuisanceCount));
            Assert.That(SanitationField.HealthAtWorst.Length, Is.EqualTo(SanitationField.NuisanceCount));
            Assert.That(SanitationField.LandValueAtWorst.Length, Is.EqualTo(SanitationField.NuisanceCount));
        }

        [Test]
        public void TwoGAndThreeGSwitchOffByDefault()
        {
            Assert.That(Eras.Available(TelecomTechnology.Umts, 2024), Is.True);
            Assert.That(Eras.Available(TelecomTechnology.Umts, 2025), Is.False, "3G off in 2025");
            Assert.That(Eras.Available(TelecomTechnology.Gsm, 2029), Is.True);
            Assert.That(Eras.Available(TelecomTechnology.Gsm, 2030), Is.False, "2G off in 2030");
            Assert.That(Eras.Available(TelecomTechnology.Lte, 2040), Is.True, "4G stays");
            Assert.That(Telecom.MobileSwitchedOff(2024, Eras), Is.Empty);
            Assert.That(Telecom.MobileSwitchedOff(2026, Eras), Is.EqualTo(new[] { TelecomTechnology.Umts }));
            Assert.That(Telecom.MobileSwitchedOff(2031, Eras), Is.EqualTo(new[] { TelecomTechnology.Gsm, TelecomTechnology.Umts }));

            // 2.5 km from a mast: beyond 4G, within 3G and 2G.
            var mast = new[] { new TelecomMast { X = 0, Z = 0 } };
            TelecomAccess before = Telecom.Solve(2024, new[] { Home(2_500, 0) }, mast, Ground)[0];
            TelecomAccess after3G = Telecom.Solve(2026, new[] { Home(2_500, 0) }, mast, Ground)[0];
            TelecomAccess after2G = Telecom.Solve(2031, new[] { Home(2_500, 0) }, mast, Ground)[0];
            Assert.That(before.Data, Is.EqualTo(TelecomTechnology.Umts));
            Assert.That(after3G.Data, Is.EqualTo(TelecomTechnology.Gsm), "only 2G left out there");
            Assert.That(after3G.Telephone, Is.True);
            Assert.That(after2G.Data, Is.EqualTo(TelecomTechnology.None), "no signal at all once 2G goes");
            Assert.That(after2G.Telephone, Is.False);
            Assert.That(Telecom.Solve(2031, new[] { Home(500, 0) }, mast, Ground)[0].Data, Is.EqualTo(TelecomTechnology.Nr), "the mast carries what is left");

            TelecomEras keep = Ground.Clone();
            keep.Set(TelecomTechnology.Umts, 2001, 0);
            Assert.That(Telecom.Solve(2031, new[] { Home(2_500, 0) }, mast, keep)[0].Data, Is.EqualTo(TelecomTechnology.Umts), "a ruleset can keep 3G on");
        }

        [Test]
        public void PhonesInTheStreetLoadTheCells()
        {
            Assert.That(Telecom.PhonePermille(1990, Eras), Is.Zero);
            Assert.That(Telecom.PhonePermille(1993, Eras), Is.LessThan(Telecom.PhonePermille(2000, Eras)));
            Assert.That(Telecom.PhonePermille(2015, Eras), Is.EqualTo(1000));
            Assert.That(Telecom.StreetPeople(ConsumerCategory.Residential, 10), Is.EqualTo(5L));
            Assert.That(Telecom.StreetPeople(ConsumerCategory.Commercial, 10), Is.EqualTo(30L));
            Assert.That(Telecom.StreetPeople(ConsumerCategory.Industrial, 0), Is.Zero);

            var mast = new[] { new TelecomMast { X = 0, Z = 0 } };
            TelecomPremises home = Home(100, 0, 10);
            var shops = new TelecomPremises { X = 50, Z = 0, Lines = 100, Fibre = true, StreetPeople = 40_000 };
            TelecomAccess[] quiet = Telecom.Solve(2015, new[] { home }, mast, Ground);
            TelecomAccess[] busy = Telecom.Solve(2015, new[] { home, shops }, mast, Ground);
            Assert.That(quiet[0].DataKbps, Is.EqualTo(75_000L), "a quiet cell gives its peak");
            Assert.That(busy[1].Data, Is.EqualTo(TelecomTechnology.Fibre), "the shops keep their fibre");
            Assert.That(busy[1].StreetPhones, Is.EqualTo(40_000L));
            Assert.That(busy[1].StreetMobile, Is.EqualTo(TelecomTechnology.Lte));
            // 40 000 phones, a twentieth on line (2 000), and the home's 10 premises, a tenth (1): 2 001 sharing 300 Mbit/s.
            Assert.That(busy[0].DataKbps, Is.EqualTo(300_000L / 2_001), "the street fills the cell the home's internet comes over");
            Assert.That(busy[1].StreetKbps, Is.EqualTo(300_000L / 2_001));

            TelecomAccess[] again = Telecom.Solve(2015, new[] { home, shops }, mast, Ground);
            Assert.That(again[0].DataKbps, Is.EqualTo(busy[0].DataKbps), "deterministic");

            var nowhere = new TelecomPremises { X = 50_000, Z = 0, Lines = 1, CopperMetres = long.MaxValue, StreetPeople = 10 };
            TelecomAccess lost = Telecom.Solve(2015, new[] { nowhere }, mast, Ground)[0];
            Assert.That((lost.StreetPhones, lost.StreetMobile, lost.StreetKbps), Is.EqualTo((10L, TelecomTechnology.None, 0L)));

            var t = new TelecomTotals();
            t.Add(busy[1], false, false);
            t.Add(lost, true, true);
            Assert.That((t.StreetPhones, t.StreetNoSignal), Is.EqualTo((40_010L, 10L)));
            Assert.That(t.AverageStreetKbps, Is.EqualTo(40_000L * (300_000L / 2_001) / 40_010));
        }

        [Test]
        public void TotalsCountWhatBuildingsGet()
        {
            var t = new TelecomTotals { Buildings = 3 };
            t.Add(new TelecomAccess { Data = TelecomTechnology.Fibre, DataKbps = 1_000_000, Television = TelecomTechnology.Iptv }, false, false);
            t.Add(new TelecomAccess { Data = TelecomTechnology.Adsl2, DataKbps = 20_000, Television = TelecomTechnology.DigitalTv }, true, false);
            t.Add(new TelecomAccess { Data = TelecomTechnology.Lte, DataKbps = 30_000 }, true, true);
            Assert.That((t.OnFibre, t.OnCopper, t.OnMobile), Is.EqualTo((1, 1, 1)));
            Assert.That((t.Short, t.NoTelevision, t.Iptv, t.DigitalTv), Is.EqualTo((2, 1, 1, 1)));
            Assert.That(t.AverageKbps, Is.EqualTo(350_000L));
        }
    }
}
