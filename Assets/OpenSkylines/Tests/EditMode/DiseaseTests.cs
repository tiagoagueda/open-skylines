using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Infectious disease (issue #290, Core/Services/Disease.cs).</summary>
    public class DiseaseTests
    {
        const int Neighbourhoods = 4;
        const int PerNeighbourhood = 5_000;

        static List<DiseaseCell> Town(int clinicPercent = 0, int vaccinatedPercent = 0, int risk = 0, int peoplePerHome = 25)
        {
            var cells = new List<DiseaseCell>();
            for (int i = 0; i < Neighbourhoods; i++)
            {
                cells.Add(new DiseaseCell
                {
                    Cell = DiseaseRules.CellOf(i * 1000 + 500, 500),
                    People = PerNeighbourhood,
                    Homes = PerNeighbourhood * 10 / peoplePerHome,
                    ClinicPeople = PerNeighbourhood * clinicPercent / 100,
                    VaccinatedPeople = PerNeighbourhood * vaccinatedPercent / 100,
                    RiskPoints = (long)risk * PerNeighbourhood,
                });
            }

            return cells;
        }

        /// <summary>Infections over <paramref name="days"/> days from 1 October, a month being 30 days.</summary>
        static long Season(Epidemics e, List<DiseaseCell> cells, int days = 365)
        {
            long before = 0;
            for (int d = 0; d < days; d++)
            {
                int month = (9 + d / 30) % 12 + 1;
                e.Step(month, false, cells);
                if (d % 30 == 29)
                {
                    before += e.Month.Infections;
                    e.StartMonth();
                }
            }

            return before + e.Month.Infections;
        }

        [Test]
        public void FluComesEveryWinterAndInfectsSomeOfTheTown()
        {
            var e = new Epidemics();
            List<DiseaseCell> town = Town();
            Season(e, town); // a first year to settle
            long infections = Season(e, town);
            long people = Neighbourhoods * PerNeighbourhood;
            Assert.That(infections, Is.GreaterThan(people * 3 / 100), "a flu season reaches a few per cent at least");
            Assert.That(infections, Is.LessThan(people * 60 / 100), "and not everyone");
        }

        [Test]
        public void FluPeaksInWinter()
        {
            var e = new Epidemics();
            List<DiseaseCell> town = Town();
            Season(e, town);
            long winter = 0, summer = 0;
            for (int d = 0; d < 365; d++)
            {
                int month = (9 + d / 30) % 12 + 1;
                e.Step(month, false, town);
                long ill = e.Infected(DiseaseRules.FluId);
                if (month == 12 || month <= 2) winter += ill;
                if (month >= 6 && month <= 8) summer += ill;
            }

            Assert.That(winter, Is.GreaterThan(summer * 3));
        }

        [Test]
        public void ClinicsVaccinesAndRoomierHomesCutTheSpread()
        {
            long plain = Season(new Epidemics(), Town(), 730);
            Assert.That(Season(new Epidemics(), Town(clinicPercent: 100), 730), Is.LessThan(plain), "family doctors");
            Assert.That(Season(new Epidemics(), Town(vaccinatedPercent: 40), 730), Is.LessThan(plain), "the vaccine");
            Assert.That(Season(new Epidemics(), Town(peoplePerHome: 50), 730), Is.GreaterThan(plain), "crowded homes pass it on");
        }

        [Test]
        public void GastroNeedsADirtyEnvironmentOrACase()
        {
            var clean = new Epidemics();
            Season(clean, Town());
            Assert.That(clean.LastMonth.Infections + clean.Month.Infections, Is.EqualTo(0));
            Assert.That(clean.Infected(DiseaseRules.GastroId), Is.EqualTo(0));

            var dirty = new Epidemics();
            Season(dirty, Town(risk: 60));
            Assert.That(dirty.Immune(DiseaseRules.GastroId), Is.GreaterThan(Neighbourhoods * PerNeighbourhood / 20), "sewage and rubbish bring it on");

            Assert.That(DiseaseRules.EnvironmentRisk(0, 0, 10f), Is.EqualTo(0));
            Assert.That(DiseaseRules.EnvironmentRisk(5, 40, 500f), Is.GreaterThan(DiseaseRules.EnvironmentRisk(5, 0, 0f)));
            Assert.That(DiseaseRules.WaterHealthPenalty(50f), Is.EqualTo(0));
            Assert.That(DiseaseRules.WaterHealthPenalty(5_000f), Is.EqualTo(5));
        }

        [Test]
        public void ASeededOutbreakSpreadsAcrossTheCityThenEnds()
        {
            var e = new Epidemics();
            var plague = new Pathogen
            {
                Id = "test.plague", Name = "Plague", R0Percent = 250, InfectiousDays = 7, ImmunityDays = 0,
                SymptomaticPercent = 80, HospitalPpm = 50_000, CriticalPpm = 10_000, FatalityPpm = 5_000,
            };
            List<DiseaseCell> town = Town();
            e.Seed(plague, 500f, 500f, 10);
            Assert.That(e.Find("test.plague"), Is.SameAs(plague));
            e.Step(6, false, town);
            Assert.That(e.SeedsPending, Is.EqualTo(0));
            Assert.That(e.InfectedPpb("test.plague", town[0].Cell), Is.GreaterThan(0));
            Assert.That(e.InfectedPpb("test.plague", town[3].Cell), Is.EqualTo(0));

            long peak = 0;
            for (int d = 0; d < 120; d++)
            {
                e.Step(6, false, town);
                peak = System.Math.Max(peak, e.Infected("test.plague"));
            }

            Assert.That(e.TryPatch("test.plague", town[3].Cell, out DiseasePatch far) && far.RecoveredPpb > 0, Is.True, "it reached the far side of town");
            Assert.That(e.Immune("test.plague"), Is.GreaterThan(Neighbourhoods * PerNeighbourhood / 2), "most caught it with an R0 of 2.5");
            Assert.That(peak, Is.GreaterThan(1_000));

            for (int d = 0; d < 400; d++) e.Step(6, false, town);
            Assert.That(e.Infected("test.plague"), Is.EqualTo(0), "lifelong immunity: it burns out");
        }

        [Test]
        public void TheIllComeToTheSymptomaticShareAndStayIllForTheirDays()
        {
            Pathogen flu = Pathogen.Flu();
            const long infected = 50_000_000; // 5 %
            int ill = 0, starts = 0;
            const int people = 40_000;
            for (ulong id = 1; id <= people; id++)
            {
                if (DiseaseRules.IsIll(7u, flu, id, 1000, infected, false, 0, out bool start)) ill++;
                if (start) starts++;
            }

            int expected = people * 5 / 100 * flu.SymptomaticPercent / 100;
            Assert.That(ill, Is.InRange(expected * 85 / 100, expected * 115 / 100));
            Assert.That(starts, Is.InRange(ill / flu.InfectiousDays * 70 / 100, ill / flu.InfectiousDays * 130 / 100));

            // An episode lasts its days: someone ill on its first day is ill until it ends.
            for (ulong id = 1; id <= 2_000; id++)
            {
                if (!DiseaseRules.IsIll(7u, flu, id, 1000, infected, false, 0, out bool start) || !start) continue;
                for (int d = 1; d < flu.InfectiousDays; d++)
                {
                    Assert.That(DiseaseRules.IsIll(7u, flu, id, 1000 + d, infected, false, 0, out bool again), Is.True);
                    Assert.That(again, Is.False);
                }
            }

            Assert.That(DiseaseRules.IsIll(7u, flu, 5, 1000, 0, false, 0, out _), Is.False);
        }

        [Test]
        public void AgePoorHealthAndPoorCareMakeItWorse()
        {
            Assert.That(DiseaseRules.SeverityPercent(85, 100), Is.GreaterThan(DiseaseRules.SeverityPercent(30, 100) * 10));
            Assert.That(DiseaseRules.SeverityPercent(50, 300), Is.EqualTo(DiseaseRules.SeverityPercent(50, 100) * 3), "chronic illness");
            Assert.That(DiseaseRules.CarePercent(100, 0), Is.LessThan(DiseaseRules.CarePercent(60, 0)));
            Assert.That(DiseaseRules.CarePercent(60, 0), Is.EqualTo(100));
            Assert.That(DiseaseRules.CarePercent(60, 20_000), Is.EqualTo(150), "overcrowded hospitals");
            Assert.That(DiseaseRules.VaccineUptakePercent(70, true, false), Is.GreaterThan(DiseaseRules.VaccineUptakePercent(70, false, false)));
            Assert.That(DiseaseRules.VaccineUptakePercent(30, true, true), Is.GreaterThan(DiseaseRules.VaccineUptakePercent(30, true, false)));

            Pathogen flu = Pathogen.Flu();
            int Deaths(int severity, int care)
            {
                int n = 0;
                for (ulong id = 1; id <= 200_000; id++)
                {
                    DiseaseRules.Outcome(3u, flu, id, 500, severity, care, out bool dies, out _, out _);
                    if (dies) n++;
                }

                return n;
            }

            int old = Deaths(DiseaseRules.SeverityPercent(85, 100), 100);
            Assert.That(old, Is.GreaterThan(Deaths(DiseaseRules.SeverityPercent(30, 100), 100) * 5));
            Assert.That(Deaths(DiseaseRules.SeverityPercent(85, 100), 160), Is.GreaterThan(old));
        }

        [Test]
        public void SavesAndReadsBack()
        {
            var e = new Epidemics { Campaign = true };
            List<DiseaseCell> town = Town(risk: 40);
            e.Seed(new Pathogen { Id = "test.pox", Name = "Pox", R0Percent = 300, InfectiousDays = 6 }, 1500f, 500f, 20);
            for (int d = 0; d < 40; d++) e.Step(1, false, town);
            e.Seed(Pathogen.Flu(), 2500f, 500f, 5);
            e.Admit(1234);
            e.Admit(1234);
            e.Admit(1240);

            byte[] bytes = Save(e);
            var back = new Epidemics();
            using (var r = new BinaryReader(new MemoryStream(bytes))) back.Read(r, Epidemics.SaveVersion);
            Assert.That(Save(back), Is.EqualTo(bytes));
            Assert.That(back.Campaign, Is.True);
            Assert.That(back.Inpatients, Is.EqualTo(3));
            Assert.That(back.Discharge(1234), Is.EqualTo(1));
            Assert.That(back.Find("test.pox")?.R0Percent, Is.EqualTo(300));

            // Both go on the same.
            e.Step(2, false, town);
            back.Step(2, false, town);
            Assert.That(back.Infected("test.pox"), Is.EqualTo(e.Infected("test.pox")));
            Assert.That(back.Infected(DiseaseRules.FluId), Is.EqualTo(e.Infected(DiseaseRules.FluId)));
            Assert.That(back.Infected(DiseaseRules.GastroId), Is.EqualTo(e.Infected(DiseaseRules.GastroId)));

            back.Clear();
            Assert.That(back.Find(DiseaseRules.FluId), Is.Not.Null, "the game's diseases are always there");
            Assert.That(back.Find("test.pox"), Is.Null);
        }

        [Test]
        public void AnnouncesAnOutbreakOnce()
        {
            var e = new Epidemics();
            Assert.That(e.Announce(DiseaseRules.FluId, 10, 10_000), Is.False);
            Assert.That(e.Announce(DiseaseRules.FluId, 60, 10_000), Is.True);
            Assert.That(e.Announce(DiseaseRules.FluId, 80, 10_000), Is.False);
            Assert.That(e.Announce(DiseaseRules.FluId, 5, 10_000), Is.False);
            Assert.That(e.Announce(DiseaseRules.FluId, 60, 10_000), Is.True, "a new wave after it died down");
        }

        static byte[] Save(Epidemics e)
        {
            using (var m = new MemoryStream())
            {
                using (var w = new BinaryWriter(m)) e.Write(w);
                return m.ToArray();
            }
        }
    }
}
