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
            TelecomAccess[] got = Telecom.Solve(2020, premises, new TelecomMast[0], Eras);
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
            Assert.That(Telecom.Solve(2021, new[] { Home(1_500, 0) }, mast, Eras)[0].Data, Is.EqualTo(TelecomTechnology.Lte), "5G has a short range");
            Assert.That(Telecom.Solve(1995, new[] { Home(100, 0) }, mast, Eras)[0].Data, Is.EqualTo(TelecomTechnology.None), "GSM before GPRS: voice only");
            Assert.That(Telecom.Solve(1995, new[] { Home(100, 0) }, mast, Eras)[0].Telephone, Is.True);

            var small = new[] { new TelecomMast { X = 0, Z = 0, SmallCell = true } };
            Assert.That(Telecom.Solve(2021, new[] { Home(200, 0) }, small, Eras)[0].Data, Is.EqualTo(TelecomTechnology.Nr));
            Assert.That(Telecom.Solve(2021, new[] { Home(400, 0) }, small, Eras)[0].Data, Is.EqualTo(TelecomTechnology.None), "a small cell serves its street only");
        }

        [Test]
        public void TelevisionGoesDigitalAtTheSwitchOff()
        {
            var transmitter = new[] { new TelecomMast { X = 0, Z = 0, Television = true } };
            Assert.That(Telecom.Solve(1980, new[] { Home(50_000, 0) }, transmitter, Eras)[0].Television, Is.EqualTo(TelecomTechnology.AnalogTv), "analogue reaches far");
            Assert.That(Telecom.Solve(2010, new[] { Home(1_000, 0) }, transmitter, Eras)[0].Television, Is.EqualTo(TelecomTechnology.DigitalTv));
            Assert.That(Telecom.Solve(2010, new[] { Home(50_000, 0) }, transmitter, Eras)[0].Television, Is.EqualTo(TelecomTechnology.AnalogTv),
                "beyond digital's range, analogue until the switch-off");
            TelecomAccess after = Telecom.Solve(2013, new[] { Home(50_000, 0) }, transmitter, Eras)[0];
            Assert.That(after.Television, Is.EqualTo(TelecomTechnology.None), "then nothing");
            Assert.That(Telecom.NoTelevision(after, 2013, Eras), Is.True);
            Assert.That(Telecom.NoTelevision(default, 1940, Eras), Is.False, "nobody misses television in its first years");

            var fibre = new[] { new TelecomPremises { X = 0, Z = 0, Lines = 1, Fibre = true } };
            Assert.That(Telecom.Solve(2013, fibre, new TelecomMast[0], Eras)[0].Television, Is.EqualTo(TelecomTechnology.Iptv), "television over fibre");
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
