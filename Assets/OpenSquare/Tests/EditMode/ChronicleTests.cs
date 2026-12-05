using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Chronicle;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Politics.Policies;

namespace OpenSquare.Tests
{
    /// <summary>The city's chronicle (events marked on charts, #672) and the year in review (#655).</summary>
    public class ChronicleTests
    {
        static long At(int year, int month, int day) => GameCalendar.ToMilliseconds(year, month, day, 12);

        static long DayOf(int year, int month, int day) => GameCalendar.DayNumber(At(year, month, day));

        [Test]
        public void ElectionsAreToldOnce()
        {
            var chronicle = new CityChronicle();
            var elections = new List<ElectionResult> { new ElectionResult { Day = DayOf(2027, 5, 2), Electors = 1000, Turnout = 600, MayorParty = 1 } };
            chronicle.ObserveElections(elections, p => "Party " + p);
            chronicle.ObserveElections(elections, p => "Party " + p);
            Assert.That(chronicle.Events, Has.Count.EqualTo(1));
            Assert.That(chronicle.Events[0].Kind, Is.EqualTo(ChronicleKind.Election));
            Assert.That(chronicle.Events[0].Amount, Is.EqualTo(600));
            Assert.That(chronicle.Events[0].Describe(), Does.Contain("Party 1"));

            elections.Add(new ElectionResult { Day = DayOf(2031, 5, 2), MayorParty = 2 });
            chronicle.ObserveElections(elections, p => "Party " + p);
            Assert.That(chronicle.Events, Has.Count.EqualTo(2));
        }

        [Test]
        public void PoliciesAreMarkedWhenEnactedChangedAndRepealed()
        {
            var chronicle = new CityChronicle();
            var book = new PolicyBook();
            void Look(long now) => chronicle.ObservePolicies(book.All, id => "Speed limit", d => "Old Town", now);

            book.Enact("speed_limit", 3, 30, DayOf(2026, 2, 10));
            Look(At(2026, 2, 11));
            Look(At(2026, 2, 12));
            book.Enact("speed_limit", 3, 20, DayOf(2026, 4, 1));
            Look(At(2026, 4, 1));
            book.Repeal("speed_limit", 3);
            Look(At(2026, 6, 5));
            Look(At(2026, 6, 6));

            Assert.That(chronicle.Events.Select(e => e.Kind),
                Is.EqualTo(new[] { ChronicleKind.PolicyEnacted, ChronicleKind.PolicyChanged, ChronicleKind.PolicyRepealed }));
            Assert.That(chronicle.Events.Select(e => GameCalendar.ToDate(e.CalendarMs).Month), Is.EqualTo(new[] { 2, 4, 6 }));
            Assert.That(chronicle.Events[2].Describe(), Does.Contain("Old Town"));
        }

        [Test]
        public void DisastersOnceAndOnlyBigBuilds()
        {
            var chronicle = new CityChronicle();
            chronicle.ObserveDisaster(4, "Flood", At(2026, 3, 3));
            chronicle.ObserveDisaster(4, "Flood", At(2026, 3, 3));
            long startingCash = 1_000_000_00;
            Assert.That(CityChronicle.BigBuildFromCents(startingCash), Is.EqualTo(50_000_00), "a twentieth of the starting cash");
            chronicle.ObserveProject(At(2026, 1, 9), ProjectTags.Roads, 10_000_00, startingCash);
            chronicle.ObserveProject(At(2026, 1, 10), ProjectTags.Services, 60_000_00, startingCash);

            Assert.That(chronicle.Events.Select(e => e.Kind), Is.EqualTo(new[] { ChronicleKind.BigBuild, ChronicleKind.Disaster }), "in time order");
            Assert.That(chronicle.EventsOf(2026), Has.Count.EqualTo(2));
            Assert.That(chronicle.EventsOf(2027), Is.Empty);
        }

        [Test]
        public void ChartColumnsGetTheirMonthsEvents()
        {
            var chronicle = new CityChronicle();
            chronicle.ObserveDisaster(1, "Flood", At(2026, 3, 3));
            chronicle.ObserveDisaster(2, "Storm", At(2026, 3, 20));
            chronicle.ObserveDisaster(3, "Fire", At(2026, 5, 1));
            int march = (int)GameCalendar.MonthNumber(At(2026, 3, 1));
            var columns = CityChronicle.ByColumn(chronicle.Events, new[] { march - 1, march, march + 1, march });
            Assert.That(columns[0], Is.Null);
            Assert.That(columns[1], Has.Count.EqualTo(2));
            Assert.That(columns[2], Is.Null);
            Assert.That(columns[3], Is.Null, "a month shown twice keeps its events in the first column");
        }

        [Test]
        public void ANewYearEndsTheOneBefore()
        {
            var chronicle = new CityChronicle();
            var first = new YearFigures { Year = 2026, CalendarMs = At(2026, 1, 1), Residents = 100, ApprovalBp = 5_000 };
            Assert.That(chronicle.ObserveYear(first, out _), Is.False);
            Assert.That(chronicle.ObserveYear(new YearFigures { Year = 2026, Residents = 150 }, out _), Is.False);
            Assert.That(chronicle.ObserveYear(new YearFigures { Year = 2027, Residents = 200 }, out YearFigures started), Is.True);
            Assert.That(started.Residents, Is.EqualTo(100));
            Assert.That(chronicle.YearStart.Residents, Is.EqualTo(200), "the new year starts with these");
        }

        static BudgetMonth Month(int year, int month, long income, long spending)
        {
            var m = new BudgetMonth { Year = year, Month = month };
            m.Income["tax:income"] = income;
            m.Income["loan:1"] = 999_000_00;
            m.Expenses["upkeep:roads"] = spending;
            m.Expenses["principal:1"] = 5_00;
            return m;
        }

        [Test]
        public void TheReviewAddsUpTheYearAndGradesIt()
        {
            var start = new YearFigures { Year = 2026, CalendarMs = At(2026, 1, 1), Residents = 1_000, ApprovalBp = 4_000 };
            var end = new YearFigures { Year = 2027, CalendarMs = At(2027, 1, 1), Residents = 1_100, ApprovalBp = 5_600 };
            var months = new[] { Month(2025, 12, 1, 1_000_00), Month(2026, 1, 100_00, 80_00), Month(2026, 2, 100_00, 90_00) };
            var districts = new[]
            {
                new DistrictScore { Name = "Harbour", Satisfaction = 40, Households = 20 },
                new DistrictScore { Name = "Hill", Satisfaction = 80, Households = 10 },
                new DistrictScore { Name = "Empty", Satisfaction = 99, Households = 1 },
                new DistrictScore { Name = "Mill", Satisfaction = 60, Households = 30 },
            };

            YearReview review = YearReview.Build(start, end, months, 500_00, false, districts);
            Assert.That(review.Year, Is.EqualTo(2026));
            Assert.That(review.Partial, Is.False);
            Assert.That((review.IncomeCents, review.SpendingCents, review.NetCents), Is.EqualTo((200_00L, 170_00L, 30_00L)), "loans left out");
            Assert.That((review.Best.Name, review.Worst.Name), Is.EqualTo(("Hill", "Harbour")), "a district too small to tell is left out");
            Assert.That((review.PopulationGrade, review.BudgetGrade, review.ApprovalGrade), Is.EqualTo((Grade.A, Grade.A, Grade.B)));
            Assert.That(review.OverallGrade, Is.EqualTo(Grade.A));

            using var stream = new MemoryStream();
            review.Write(new BinaryWriter(stream));
            stream.Position = 0;
            YearReview read = YearReview.Read(new BinaryReader(stream));
            Assert.That((read.Year, read.NetCents, read.Worst.Name, read.OverallGrade), Is.EqualTo((2026, 30_00L, "Harbour", Grade.A)));
        }

        [Test]
        public void AReviewWithNothingToGradeHasNoGrades()
        {
            var start = new YearFigures { Year = 2026, CalendarMs = At(2026, 7, 1), Residents = 0, ApprovalBp = -1 };
            YearReview review = YearReview.Build(start, new YearFigures { Year = 2027, ApprovalBp = -1 }, null, 0, false, null);
            Assert.That(review.Partial, Is.True, "the record began in July");
            Assert.That(review.OverallGrade, Is.EqualTo(Grade.None));
            Assert.That(review.HasBest || review.HasWorst || review.HasBudget, Is.False);
        }

        [Test]
        public void GradeSteps()
        {
            Assert.That(YearReview.GradePopulation(1000, 1030), Is.EqualTo(Grade.B));
            Assert.That(YearReview.GradePopulation(1000, 1000), Is.EqualTo(Grade.C));
            Assert.That(YearReview.GradePopulation(1000, 980), Is.EqualTo(Grade.D));
            Assert.That(YearReview.GradePopulation(1000, 900), Is.EqualTo(Grade.E));
            Assert.That(YearReview.GradeBudget(100, 100, 0), Is.EqualTo(Grade.B));
            Assert.That(YearReview.GradeBudget(100, 110, 0), Is.EqualTo(Grade.D));
            Assert.That(YearReview.GradeBudget(100, 50, -1), Is.EqualTo(Grade.E), "overdrawn");
            Assert.That(YearReview.GradeApproval(3_000), Is.EqualTo(Grade.E));
            Assert.That(YearReview.Overall(Grade.A, Grade.B, Grade.None), Is.EqualTo(Grade.B), "a half goes to the worse");
        }

        [Test]
        public void OnlyBigProjectsWaitForACeremonyAndEachGetsOne()
        {
            var chronicle = new CityChronicle();
            long startingCash = 1_000_000_00;
            long paid = At(2026, 3, 1);
            chronicle.ObserveProject(paid, ProjectTags.Roads, 10_000_00, startingCash);
            Assert.That(chronicle.WaitingOpenings, Is.Empty);
            chronicle.ObserveProject(paid, ProjectTags.Roads, 60_000_00, startingCash);
            chronicle.ObserveProject(paid, ProjectTags.Roads, 70_000_00, startingCash);
            chronicle.ObserveProject(paid, ProjectTags.Services, 80_000_00, startingCash, "Primary school", 10f, 20f);
            Assert.That(chronicle.WaitingOpenings.Select(o => o.Title()), Is.EqualTo(new[] { "roads and tracks", "Primary school" }),
                "one for the road's payments, one for the school");
            Assert.That(chronicle.WaitingOpenings[0].HasPlace, Is.False);
            Assert.That(chronicle.WaitingOpenings[1].HasPlace, Is.True);

            ProjectOpening road = chronicle.WaitingOpenings[0], school = chronicle.WaitingOpenings[1];
            Assert.That(chronicle.Open(school, paid), Is.True, "open at once");
            Assert.That(chronicle.Open(school, paid), Is.False, "only once");
            Assert.That(chronicle.Events.Count(e => e.Kind == ChronicleKind.Opening), Is.EqualTo(0), "its big build marks it");
            Assert.That(chronicle.Open(road, At(2026, 5, 1)), Is.True);
            ChronicleEvent opened = chronicle.Events.Single(e => e.Kind == ChronicleKind.Opening);
            Assert.That(opened.CalendarMs, Is.EqualTo(At(2026, 5, 1)));
            Assert.That(opened.Describe(), Is.EqualTo("Opening ceremony: roads and tracks"));
            Assert.That(chronicle.WaitingOpenings, Is.Empty);
        }

        [Test]
        public void WaitingOpeningsAreSavedAndOlderSavesHaveNone()
        {
            var chronicle = new CityChronicle { Municipality = 0 };
            chronicle.ObserveProject(At(2026, 3, 1), ProjectTags.Services, 80_000_00, 1_000_000_00, "Primary school", 10f, 20f);
            chronicle.ObserveProject(At(2026, 3, 2), ProjectTags.Roads, 80_000_00, 1_000_000_00);

            var loaded = new CityChronicle();
            loaded.Read(new BinaryReader(new MemoryStream(Saved(chronicle))));
            CollectionAssert.AreEqual(Saved(chronicle), Saved(loaded));
            Assert.That(loaded.WaitingOpenings, Has.Count.EqualTo(2));
            Assert.That(loaded.WaitingOpenings[0].Name, Is.EqualTo("Primary school"));
            Assert.That(loaded.WaitingOpenings[0].Z, Is.EqualTo(20f));

            // Layout 1 ended before the openings: an empty list's count is its last four bytes.
            var plain = new CityChronicle { Municipality = 0 };
            plain.ObserveDisaster(1, "Flood", At(2026, 3, 3));
            byte[] bytes = Saved(plain);
            var old = new CityChronicle();
            old.Read(new BinaryReader(new MemoryStream(bytes, 0, bytes.Length - 4)), 1);
            Assert.That(old.Events, Has.Count.EqualTo(1));
            Assert.That(old.WaitingOpenings, Is.Empty);

            ProjectOpening gone = loaded.WaitingOpenings[1];
            loaded.CancelOpening(gone);
            Assert.That(loaded.WaitingOpenings, Has.No.Member(gone));
        }

        [Test]
        public void ObjectivesAreGradedByTheShareMet()
        {
            Assert.That(YearReview.GradeObjectives(0, 0), Is.EqualTo(Grade.None));
            Assert.That(YearReview.GradeObjectives(3, 0), Is.EqualTo(Grade.A));
            Assert.That(YearReview.GradeObjectives(3, 1), Is.EqualTo(Grade.B));
            Assert.That(YearReview.GradeObjectives(1, 1), Is.EqualTo(Grade.C));
            Assert.That(YearReview.GradeObjectives(1, 3), Is.EqualTo(Grade.D));
            Assert.That(YearReview.GradeObjectives(0, 2), Is.EqualTo(Grade.E));

            YearReview review = YearReview.Build(new YearFigures { Year = 2026, Residents = 100, ApprovalBp = -1 },
                new YearFigures { Year = 2027, Residents = 100, ApprovalBp = -1 }, null, 0, false, null);
            Assert.That(review.OverallGrade, Is.EqualTo(Grade.C));
            review.SetObjectives(2, 0);
            Assert.That(review.ObjectivesGrade, Is.EqualTo(Grade.A));
            Assert.That(review.OverallGrade, Is.EqualTo(Grade.B), "the objectives count in the year as a whole");
        }

        [Test]
        public void ATrendComparesGradesWithTheYearBefore()
        {
            Assert.That(YearReview.Trend(Grade.A, Grade.B), Is.EqualTo(1));
            Assert.That(YearReview.Trend(Grade.D, Grade.B), Is.EqualTo(-1));
            Assert.That(YearReview.Trend(Grade.C, Grade.C), Is.EqualTo(0));
            Assert.That(YearReview.Trend(Grade.None, Grade.C), Is.EqualTo(0));
        }

        [Test]
        public void PastReviewsAreKeptAndSaved()
        {
            var chronicle = new CityChronicle { Municipality = 0 };
            for (int year = 2025; year <= 2027; year++)
            {
                YearReview r = YearReview.Build(new YearFigures { Year = year, Residents = 10 }, new YearFigures { Year = year + 1, Residents = 20 },
                    null, 0, false, null);
                r.SetObjectives(year - 2024, 1);
                chronicle.RecordReview(r);
            }

            Assert.That(chronicle.LastReview.Year, Is.EqualTo(2027));
            Assert.That(chronicle.PastReviews, Has.Count.EqualTo(2));
            Assert.That(chronicle.ReviewOf(2026).ObjectivesMet, Is.EqualTo(2));
            Assert.That(chronicle.ReviewOf(2020), Is.Null);

            var loaded = new CityChronicle();
            loaded.Read(new BinaryReader(new MemoryStream(Saved(chronicle))));
            Assert.That(loaded.PastReviews, Has.Count.EqualTo(2));
            Assert.That(loaded.LastReview.ObjectivesMet, Is.EqualTo(3));
            Assert.That(loaded.ReviewOf(2025).ObjectivesGrade, Is.EqualTo(chronicle.ReviewOf(2025).ObjectivesGrade));
            CollectionAssert.AreEqual(Saved(chronicle), Saved(loaded));
        }

        static byte[] Saved(CityChronicle chronicle)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true)) chronicle.Write(w);
            return stream.ToArray();
        }

        [Test]
        public void ALoadedChronicleTellsNothingTwice()
        {
            var chronicle = new CityChronicle { Municipality = 0 };
            var elections = new List<ElectionResult> { new ElectionResult { Day = DayOf(2026, 5, 2) } };
            var book = new PolicyBook();
            book.Enact("speed_limit", 0, 30, DayOf(2026, 2, 10));
            chronicle.ObserveElections(elections, p => "Party");
            chronicle.ObservePolicies(book.All, id => "Speed limit", d => null, At(2026, 6, 1));
            chronicle.ObserveDisaster(1, "Flood", At(2026, 3, 3));
            chronicle.ObserveYear(new YearFigures { Year = 2026, Residents = 5 }, out _);
            chronicle.LastReview = YearReview.Build(new YearFigures { Year = 2025 }, new YearFigures { Year = 2026 }, null, 0, false, null);

            var loaded = new CityChronicle();
            loaded.Read(new BinaryReader(new MemoryStream(Saved(chronicle))));
            loaded.ObserveElections(elections, p => "Party");
            loaded.ObservePolicies(book.All, id => "Speed limit", d => null, At(2026, 7, 1));
            loaded.ObserveDisaster(1, "Flood", At(2026, 3, 3));
            Assert.That(loaded.Events, Has.Count.EqualTo(3));
            Assert.That(loaded.YearStart.Residents, Is.EqualTo(5));
            Assert.That(loaded.LastReview.Year, Is.EqualTo(2025));
            CollectionAssert.AreEqual(Saved(chronicle), Saved(loaded));
        }

        [Test]
        public void AHostileChronicleIsRefused()
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(0);
                w.Write(int.MaxValue);
            }

            Assert.Throws<InvalidDataException>(() => new CityChronicle().Read(new BinaryReader(new MemoryStream(stream.ToArray()))));
        }
    }
}
