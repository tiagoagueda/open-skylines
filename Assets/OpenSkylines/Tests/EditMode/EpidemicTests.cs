using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>The epidemic disaster (issue #353, Core/Services/Epidemic.cs, Core/Disasters/EpidemicDisaster.cs) on the disease model (#290).</summary>
    public class EpidemicTests
    {
        const int Neighbourhoods = 4;
        const int PerNeighbourhood = 5_000;
        const uint Seed = 12345;
        const long StartMs = 1_800_000_000_000L; // a calendar time in 2027

        static List<DiseaseCell> Town(int risk = 0, int riskyCell = -1)
        {
            var cells = new List<DiseaseCell>();
            for (int i = 0; i < Neighbourhoods; i++)
            {
                int r = riskyCell < 0 || riskyCell == i ? risk : 0;
                cells.Add(new DiseaseCell
                {
                    Cell = DiseaseRules.CellOf(i * 1000 + 500, 500),
                    People = PerNeighbourhood,
                    Homes = PerNeighbourhood * 10 / 25,
                    RiskPoints = (long)r * PerNeighbourhood,
                });
            }

            return cells;
        }

        /// <summary>
        /// Runs <paramref name="days"/> mornings as the disease system does:
        /// the epidemics, then the step. Returns the people who have had the
        /// latest epidemic's disease (infected or immune: its immunity
        /// outlasts the run), not the flu and gastroenteritis the town also has.
        /// </summary>
        static long Run(Epidemics e, List<DiseaseCell> town, int firstDay, int days, int month = 3)
        {
            for (int d = 0; d < days; d++)
            {
                e.Outbreaks.Day(e, firstDay + d, town, Seed, null);
                e.Step(month, false, town);
            }

            IReadOnlyList<Epidemic> all = e.Outbreaks.All;
            string id = all.Count > 0 ? all[all.Count - 1].PathogenId : null;
            return e.Infected(id) + e.Immune(id);
        }

        [Test]
        public void StrainsAreDeterministicAndWorseWithSeverity()
        {
            Pathogen a = EpidemicRules.Strain(EpidemicType.Influenza, 1, 2, Seed);
            Pathogen b = EpidemicRules.Strain(EpidemicType.Influenza, 1, 2, Seed);
            Assert.That(a.Id, Is.EqualTo("epidemic-1"));
            Assert.That(a.R0Percent, Is.EqualTo(b.R0Percent));
            Assert.That(a.VaccinePercent, Is.EqualTo(0), "a new disease has no vaccine");
            Assert.That(EpidemicRules.IsEpidemic(a.Id), Is.True);
            Assert.That(EpidemicRules.IsEpidemic(DiseaseRules.FluId), Is.False);
            for (int s = 1; s < 3; s++)
            {
                foreach (EpidemicType t in new[] { EpidemicType.Influenza, EpidemicType.Cholera })
                {
                    Pathogen milder = EpidemicRules.Strain(t, 1, s, Seed), worse = EpidemicRules.Strain(t, 1, s + 1, Seed);
                    Assert.That(worse.FatalityPpm, Is.GreaterThan(milder.FatalityPpm));
                    Assert.That(worse.R0Percent, Is.GreaterThan(milder.R0Percent));
                }
            }

            Pathogen cholera = EpidemicRules.Strain(EpidemicType.Cholera, 2, 2, Seed);
            Assert.That(cholera.Spread, Is.EqualTo(DiseaseSpread.Water));
            Assert.That(cholera.RiskContactPercent, Is.GreaterThan(0));
            Assert.That(EpidemicRules.SeverityOf(0), Is.EqualTo(1));
            Assert.That(EpidemicRules.SeverityOf(0.5), Is.EqualTo(2));
            Assert.That(EpidemicRules.SeverityOf(1), Is.EqualTo(3));
            Assert.That(EpidemicRules.SeverityOf(double.NaN), Is.EqualTo(1));
        }

        [Test]
        public void AnEpidemicIsReportedArrivesSpreadsAndEnds()
        {
            var e = new Epidemics();
            List<DiseaseCell> town = Town();
            const int today = 20_000;
            Epidemic ep = e.Outbreaks.Start(e, EpidemicType.Influenza, 2, today, Seed, 10);
            Assert.That(ep.Phase, Is.EqualTo(EpidemicPhase.Reported));
            Assert.That(e.Find(ep.PathogenId), Is.Not.Null, "its disease is registered");

            var news = new List<EpidemicNews>();
            e.Outbreaks.Day(e, today, town, Seed, news);
            Assert.That(news.Count, Is.EqualTo(1));
            Assert.That(news[0].Kind, Is.EqualTo(EpidemicNewsKind.Reported));
            Assert.That(ep.DaysToArrival(today), Is.EqualTo(10));
            e.Step(3, false, town);
            Run(e, town, today + 1, 8);
            Assert.That(e.Infected(ep.PathogenId), Is.EqualTo(0), "nobody has it during the warning");
            Assert.That(ep.Phase, Is.EqualTo(EpidemicPhase.Reported));

            news.Clear();
            e.Outbreaks.Day(e, today + 10, town, Seed, news);
            Assert.That(news.Count, Is.EqualTo(1));
            Assert.That(news[0].Kind, Is.EqualTo(EpidemicNewsKind.Arrived));
            Assert.That(ep.Phase, Is.EqualTo(EpidemicPhase.Spreading));
            Assert.That(town.Exists(c => c.Cell == ep.StartCell), Is.True, "it starts where people live");
            e.Step(3, false, town);

            long infections = Run(e, town, today + 11, 120);
            Assert.That(infections, Is.GreaterThan(Neighbourhoods * PerNeighbourhood / 5), "an R0 over 2 reaches much of the town");

            // It burns out: called over, with nobody left infected.
            int day = today + 131;
            for (; day < today + 131 + EpidemicRules.MaxDays && ep.Phase != EpidemicPhase.Over; day++)
            {
                e.Outbreaks.Day(e, day, town, Seed, null);
                e.Step(3, false, town);
            }

            Assert.That(ep.Phase, Is.EqualTo(EpidemicPhase.Over));
            Assert.That(ep.EndDay, Is.LessThan(today + 10 + EpidemicRules.MaxDays), "it died out before the limit");
            Assert.That(e.Outbreaks.AnyActive, Is.False);
        }

        static long Wave(EpidemicResponse response)
        {
            var e = new Epidemics { Response = response };
            List<DiseaseCell> town = Town();
            e.Outbreaks.Start(e, EpidemicType.Influenza, 2, 0, Seed, 0);
            return Run(e, town, 0, 200);
        }

        [Test]
        public void EachLevelOfResponseSlowsTheEpidemic()
        {
            long none = Wave(EpidemicResponse.None);
            long advice = Wave(EpidemicResponse.Advice);
            long schools = Wave(EpidemicResponse.SchoolsClosed);
            long lockdown = Wave(EpidemicResponse.Lockdown);
            Assert.That(advice, Is.LessThan(none));
            Assert.That(schools, Is.LessThan(advice));
            Assert.That(lockdown, Is.LessThan(schools));
            Assert.That(lockdown, Is.LessThan(none / 2), "a lockdown halves contacts");
        }

        [Test]
        public void ResponseKeepsPeopleFromTripsAndShutsSchools()
        {
            Assert.That(EpidemicRules.SchoolsShut(EpidemicResponse.Advice), Is.False);
            Assert.That(EpidemicRules.SchoolsShut(EpidemicResponse.SchoolsClosed), Is.True);
            Assert.That(EpidemicRules.SchoolsShut(EpidemicResponse.Lockdown), Is.True);
            Assert.That(EpidemicRules.WorkTripPercent(EpidemicResponse.SchoolsClosed), Is.EqualTo(100));
            Assert.That(EpidemicRules.WorkTripPercent(EpidemicResponse.Lockdown), Is.LessThan(100));
            Assert.That(EpidemicRules.LeisureTripPercent(EpidemicResponse.Lockdown), Is.LessThan(EpidemicRules.LeisureTripPercent(EpidemicResponse.Advice)));
            Assert.That(EpidemicRules.ShoppingTripPercent(EpidemicResponse.None), Is.EqualTo(100));
        }

        static long Cholera(int risk)
        {
            var e = new Epidemics();
            List<DiseaseCell> town = Town(risk);
            e.Outbreaks.Start(e, EpidemicType.Cholera, 2, 0, Seed, 0);
            return Run(e, town, 0, 200);
        }

        [Test]
        public void CholeraSpreadsWhereTheTownIsDirtyAndDiesOutWhereItIsClean()
        {
            long clean = Cholera(0);
            long dirty = Cholera(60);
            Assert.That(clean, Is.LessThan(200), "a clean town stops it");
            Assert.That(dirty, Is.GreaterThan(clean * 10));
            Assert.That(DiseaseRules.RiskContactPercent(25, 60), Is.EqualTo(100));
            Assert.That(DiseaseRules.RiskContactPercent(0, 60), Is.EqualTo(40));
            Assert.That(DiseaseRules.RiskContactPercent(80, 0), Is.EqualTo(100), "the place does not matter to other diseases");
        }

        [Test]
        public void CholeraStartsInTheDirtiestNeighbourhood()
        {
            List<DiseaseCell> town = Town(70, 2);
            Assert.That(EpidemicRules.StartCell(EpidemicType.Cholera, town, Seed, 1, out long cell), Is.True);
            Assert.That(cell, Is.EqualTo(town[2].Cell));
            Assert.That(EpidemicRules.StartCell(EpidemicType.Influenza, new List<DiseaseCell>(), Seed, 1, out _), Is.False, "nobody lives here");
        }

        [Test]
        public void StoppingEndsItAndKeepsTheImmune()
        {
            var e = new Epidemics();
            List<DiseaseCell> town = Town();
            Epidemic ep = e.Outbreaks.Start(e, EpidemicType.Influenza, 3, 0, Seed, 0);
            Run(e, town, 0, 30);
            Assert.That(e.Infected(ep.PathogenId), Is.GreaterThan(0));
            Assert.That(e.Outbreaks.Stop(e, ep.Number, 30), Is.True);
            Assert.That(ep.Phase, Is.EqualTo(EpidemicPhase.Over));
            Assert.That(e.HasInfectedPatch(ep.PathogenId), Is.False);
            Assert.That(e.Immune(ep.PathogenId), Is.GreaterThan(0));
            Assert.That(e.Outbreaks.Stop(e, ep.Number, 31), Is.False, "once");
        }

        [Test]
        public void TotalsAreCountedByDisease()
        {
            var e = new Epidemics();
            e.CountCase(DiseaseRules.FluId);
            e.CountCase(DiseaseRules.FluId);
            e.CountDeath(DiseaseRules.FluId);
            e.NoteIll(DiseaseRules.FluId, 40);
            e.NoteIll(DiseaseRules.FluId, 10);
            e.CountCase("no-such-disease");
            DiseaseTotals t = e.Totals(DiseaseRules.FluId);
            Assert.That(t.Cases, Is.EqualTo(2));
            Assert.That(t.Deaths, Is.EqualTo(1));
            Assert.That(t.PeakIll, Is.EqualTo(40));
            Assert.That(e.Totals(DiseaseRules.GastroId).Cases, Is.EqualTo(0));
        }

        [Test]
        public void SavesTheResponseTheEpidemicsAndTheTotals()
        {
            var e = new Epidemics { Response = EpidemicResponse.Lockdown };
            List<DiseaseCell> town = Town(40);
            Epidemic ep = e.Outbreaks.Start(e, EpidemicType.Cholera, 2, 100, Seed, 3, 7);
            Run(e, town, 100, 20);
            e.CountCase(ep.PathogenId);
            e.CountDeath(ep.PathogenId);

            var ms = new MemoryStream();
            e.Write(new BinaryWriter(ms));
            var back = new Epidemics();
            ms.Position = 0;
            back.Read(new BinaryReader(ms));

            Assert.That(back.Response, Is.EqualTo(EpidemicResponse.Lockdown));
            Assert.That(back.Outbreaks.NextNumber, Is.EqualTo(e.Outbreaks.NextNumber));
            Epidemic b = back.Outbreaks.Find(ep.Number);
            Assert.That(b, Is.Not.Null);
            Assert.That(b.Phase, Is.EqualTo(ep.Phase));
            Assert.That(b.Kind, Is.EqualTo(EpidemicType.Cholera));
            Assert.That(b.StartCell, Is.EqualTo(ep.StartCell));
            Assert.That(b.ArrivalDay, Is.EqualTo(ep.ArrivalDay));
            Assert.That(b.DisasterId, Is.EqualTo(7));
            Assert.That(b.Told, Is.EqualTo(ep.Told));
            Assert.That(back.Totals(ep.PathogenId).Deaths, Is.EqualTo(1));
            Assert.That(back.Find(ep.PathogenId).RiskContactPercent, Is.EqualTo(e.Find(ep.PathogenId).RiskContactPercent));
            Assert.That(back.Infected(ep.PathogenId), Is.EqualTo(e.Infected(ep.PathogenId)));

            // The same days after the load as without it.
            Run(e, town, 120, 10);
            Run(back, town, 120, 10);
            Assert.That(back.Infected(ep.PathogenId), Is.EqualTo(e.Infected(ep.PathogenId)));
        }

        [Test]
        public void ReadsAVersionOneSave()
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(true); // campaign
            for (int k = 0; k < 2; k++)
            {
                w.Write(0L);
                for (int i = 0; i < 7; i++) w.Write(0);
            }

            w.Write(1); // one disease, without the version 2 fields
            w.Write("flu");
            w.Write("Influenza");
            w.Write((byte)DiseaseSpread.Contact);
            foreach (int v in new[] { 135, 4, 365, 40, 300, 60, 1_500, 250, 80, 5, 50, 0 }) w.Write(v);
            w.Write(false); // announced
            w.Write(0);     // patches
            w.Write(0);     // seeds
            w.Write(0);     // inpatients
            ms.Position = 0;

            var e = new Epidemics { Response = EpidemicResponse.Advice };
            e.Read(new BinaryReader(ms), 1);
            Assert.That(e.Campaign, Is.True);
            Assert.That(e.Response, Is.EqualTo(EpidemicResponse.None));
            Assert.That(e.Outbreaks.All.Count, Is.EqualTo(0));
            Assert.That(e.Find(DiseaseRules.FluId).R0Percent, Is.EqualTo(135));
            Assert.That(e.Find(DiseaseRules.GastroId), Is.Not.Null);
            Assert.That(ms.Position, Is.EqualTo(ms.Length), "read to the end");
        }

        [Test]
        public void TheDisasterBringsTheEpidemicAndEndsWithIt()
        {
            var diseases = new Epidemics();
            Epidemics was = EpidemicDisaster.Diseases;
            EpidemicDisaster.Diseases = diseases;
            try
            {
                var registry = new DisasterRegistry();
                registry.Register(new EpidemicDisaster());
                var site = new DisasterSite(0, 0, 4_000, 1_000);
                site.Add(DisasterFeatures.People, 2_000, 500);
                var scheduler = new DisasterScheduler(registry, Seed) { Site = site };

                Assert.That(registry.Get(DisasterIds.Epidemic).RateAt(site), Is.GreaterThan(0d));
                Assert.That(registry.Get(DisasterIds.Epidemic).RateAt(new DisasterSite(0, 0, 10, 10)), Is.EqualTo(0d), "nobody to fall ill");

                Disaster d = scheduler.Start(DisasterIds.Epidemic, 0.9, null, DisasterOrigin.ByHand, StartMs, out string reason);
                Assert.That(d, Is.Not.Null, reason);
                Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Warning));
                Assert.That(d.Warned, Is.True, "the health authority's report warns at once");
                Assert.That(d.IntensityAt(2_000, 500, StartMs + 20 * DisasterTime.Day), Is.EqualTo(0f), "nothing to damage");
                Epidemic ep = EpidemicDisaster.EpidemicOf(d);
                Assert.That(ep, Is.Not.Null);
                Assert.That(ep.Severity, Is.EqualTo(3));
                Assert.That(ep.DisasterId, Is.EqualTo(d.Id));
                int today = (int)GameCalendar.DayNumber(StartMs);
                Assert.That(ep.ArrivalDay, Is.EqualTo(today + EpidemicRules.DisasterWarningDays));

                // Its kind's data survives a save of the scheduler.
                var ms = new MemoryStream();
                d.Kind.WriteData(d, new BinaryWriter(ms));
                var copy = new Disaster();
                ms.Position = 0;
                d.Kind.ReadData(copy, new BinaryReader(ms), (int)ms.Length);
                Assert.That(copy.Data, Is.EqualTo(ep.Number));

                List<DiseaseCell> town = Town(60);
                int day = 0;
                for (; day <= EpidemicRules.MaxDays + 30 && d.Active; day++)
                {
                    diseases.Outbreaks.Day(diseases, today + day, town, Seed, null);
                    diseases.Step(3, false, town);
                    if (day == 40) diseases.CountDeath(ep.PathogenId);
                    scheduler.Step(StartMs + day * DisasterTime.Day + DisasterTime.Hour);
                }

                Assert.That(ep.Phase, Is.EqualTo(EpidemicPhase.Over));
                Assert.That(d.Active, Is.False, "the disaster ends when the epidemic does");
                Assert.That(d.Toll.Deaths, Is.EqualTo(1), "its dead are its toll");
                Assert.That(ep.Totals.Cases + diseases.Immune(ep.PathogenId), Is.GreaterThan(0));
            }
            finally
            {
                EpidemicDisaster.Diseases = was;
            }
        }

        [Test]
        public void EndingTheDisasterByHandStopsTheEpidemic()
        {
            var diseases = new Epidemics();
            Epidemics was = EpidemicDisaster.Diseases;
            EpidemicDisaster.Diseases = diseases;
            try
            {
                var registry = new DisasterRegistry();
                registry.Register(new EpidemicDisaster());
                var site = new DisasterSite(0, 0, 4_000, 1_000);
                site.Add(DisasterFeatures.People, 2_000, 500);
                var scheduler = new DisasterScheduler(registry, Seed) { Site = site };
                Disaster d = scheduler.Start(DisasterIds.Epidemic, 0.5, null, DisasterOrigin.ByHand, StartMs, out _);
                Epidemic ep = EpidemicDisaster.EpidemicOf(d);
                Assert.That(scheduler.End(d.Id, StartMs + DisasterTime.Day), Is.True);
                Assert.That(ep.Phase, Is.EqualTo(EpidemicPhase.Over));
                Assert.That(diseases.Outbreaks.AnyActive, Is.False);
            }
            finally
            {
                EpidemicDisaster.Diseases = was;
            }
        }

        [Test]
        public void WithoutADiseaseModelTheDisasterEndsAtOnce()
        {
            Epidemics was = EpidemicDisaster.Diseases;
            EpidemicDisaster.Diseases = null;
            try
            {
                var registry = new DisasterRegistry();
                registry.Register(new EpidemicDisaster());
                var site = new DisasterSite(0, 0, 4_000, 1_000);
                site.Add(DisasterFeatures.People, 2_000, 500);
                var scheduler = new DisasterScheduler(registry, Seed) { Site = site };
                Disaster d = scheduler.Start(DisasterIds.Epidemic, 0.5, null, DisasterOrigin.ByHand, StartMs, out _);
                scheduler.Step(StartMs + 20 * DisasterTime.Day);
                Assert.That(d.Active, Is.False);
            }
            finally
            {
                EpidemicDisaster.Diseases = was;
            }
        }
    }
}
