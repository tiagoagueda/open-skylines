using System;
using System.Collections.Generic;
using System.IO;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Saving;

namespace OpenSquare.Core.Chronicle
{
    /// <summary>The figures at one moment that a year is measured between.</summary>
    public struct YearFigures
    {
        public int Year;
        public long CalendarMs;
        public int Residents;

        /// <summary>Approval of the mayor, basis points; -1 without politics.</summary>
        public int ApprovalBp;

        public readonly void Write(BinaryWriter w)
        {
            w.Write(Year);
            w.Write(CalendarMs);
            w.Write(Residents);
            w.Write(ApprovalBp);
        }

        public static YearFigures Read(BinaryReader r) => new YearFigures
        {
            Year = r.ReadInt32(), CalendarMs = r.ReadInt64(), Residents = r.ReadInt32(), ApprovalBp = r.ReadInt32(),
        };
    }

    /// <summary>How happy one district's households are.</summary>
    public struct DistrictScore
    {
        /// <summary>The players' own name for it.</summary>
        public string Name;

        /// <summary>Its households' average satisfaction, 0 to 100.</summary>
        public int Satisfaction;

        public int Households;
    }

    /// <summary>A grade: A (best) to E, or none when there is nothing to grade.</summary>
    public enum Grade : sbyte
    {
        None = -1,
        A,
        B,
        C,
        D,
        E,
    }

    /// <summary>
    /// One year of the city on one screen (issue #655): population, budget,
    /// approval, the happiest and unhappiest district, each with a grade. The
    /// year's events are the chronicle's (<see cref="CityChronicle.EventsOf"/>).
    /// </summary>
    public sealed class YearReview
    {
        /// <summary>A district needs this many households to be ranked.</summary>
        public const int MinimumDistrictHouseholds = 5;

        public int Year;

        /// <summary>The record began part way through the year (a new game, or a save from before it was kept).</summary>
        public bool Partial;

        public int StartResidents, EndResidents;

        /// <summary>Whether any month of the year closed. Income and spending leave out loans taken and repaid.</summary>
        public bool HasBudget;

        public long IncomeCents, SpendingCents, BalanceCents;
        public bool UnlimitedMoney;

        /// <summary>Basis points; -1 without politics.</summary>
        public int StartApprovalBp = -1, EndApprovalBp = -1;

        public bool HasBest, HasWorst;
        public DistrictScore Best, Worst;

        public Grade PopulationGrade = Grade.None, BudgetGrade = Grade.None, ApprovalGrade = Grade.None, OverallGrade = Grade.None;

        /// <summary>The scenario's objectives met and missed by the year's end (issue #828); both 0 in a sandbox game.</summary>
        public int ObjectivesMet, ObjectivesMissed;

        public Grade ObjectivesGrade = Grade.None;

        public long NetCents => IncomeCents - SpendingCents;

        /// <summary>Builds the review of the year that <paramref name="start"/> belongs to, ending with the figures <paramref name="end"/>.</summary>
        public static YearReview Build(in YearFigures start, in YearFigures end, IReadOnlyList<BudgetMonth> months, long balanceCents,
            bool unlimitedMoney, IReadOnlyList<DistrictScore> districts)
        {
            var review = new YearReview
            {
                Year = start.Year,
                Partial = start.CalendarMs >= Calendar.GameCalendar.ToMilliseconds(start.Year, 1, 2),
                StartResidents = start.Residents,
                EndResidents = end.Residents,
                StartApprovalBp = start.ApprovalBp,
                EndApprovalBp = end.ApprovalBp,
                BalanceCents = balanceCents,
                UnlimitedMoney = unlimitedMoney,
            };

            if (months != null)
            {
                foreach (BudgetMonth m in months)
                {
                    if (m.Year != review.Year) continue;
                    review.HasBudget = true;
                    foreach (KeyValuePair<string, long> line in m.Income)
                    {
                        if (!line.Key.StartsWith("loan:", StringComparison.Ordinal)) review.IncomeCents += line.Value;
                    }

                    foreach (KeyValuePair<string, long> line in m.Expenses)
                    {
                        if (!line.Key.StartsWith("principal:", StringComparison.Ordinal)) review.SpendingCents += line.Value;
                    }
                }
            }

            review.PickDistricts(districts);
            review.PopulationGrade = GradePopulation(review.StartResidents, review.EndResidents);
            review.BudgetGrade = !review.HasBudget || unlimitedMoney ? Grade.None : GradeBudget(review.IncomeCents, review.SpendingCents, balanceCents);
            review.ApprovalGrade = GradeApproval(review.EndApprovalBp);
            review.OverallGrade = Overall(review.PopulationGrade, review.BudgetGrade, review.ApprovalGrade);
            return review;
        }

        /// <summary>
        /// Notes the objectives of the scenario that were settled by the year's
        /// end, grades them and takes them into the year as a whole. Objectives
        /// still open count for nothing either way.
        /// </summary>
        public void SetObjectives(int met, int missed)
        {
            ObjectivesMet = Math.Max(0, met);
            ObjectivesMissed = Math.Max(0, missed);
            ObjectivesGrade = GradeObjectives(ObjectivesMet, ObjectivesMissed);
            OverallGrade = Overall(PopulationGrade, BudgetGrade, ApprovalGrade, ObjectivesGrade);
        }

        /// <summary>The share of the settled objectives that were met: A all, B from 75 %, C from 50 %, D some, E none; none when none is settled.</summary>
        public static Grade GradeObjectives(int met, int missed)
        {
            if (met < 0 || missed < 0 || met + missed == 0) return Grade.None;
            if (missed == 0) return Grade.A;
            if (met == 0) return Grade.E;
            double share = met / (double)(met + missed);
            return share >= 0.75 ? Grade.B : share >= 0.5 ? Grade.C : Grade.D;
        }

        /// <summary>How the grades of this year compare with the year before: +1 better, 0 the same, -1 worse; 0 too when either has none.</summary>
        public static int Trend(Grade now, Grade before) =>
            now == Grade.None || before == Grade.None ? 0 : now < before ? 1 : now > before ? -1 : 0;

        /// <summary>The happiest and unhappiest of the districts with enough households (the worst only when there are two).</summary>
        void PickDistricts(IReadOnlyList<DistrictScore> districts)
        {
            if (districts == null) return;
            var ranked = new List<DistrictScore>();
            foreach (DistrictScore d in districts)
            {
                if (d.Households >= MinimumDistrictHouseholds) ranked.Add(d);
            }

            ranked.Sort((a, b) => a.Satisfaction != b.Satisfaction ? b.Satisfaction.CompareTo(a.Satisfaction) : string.CompareOrdinal(a.Name, b.Name));
            if (ranked.Count == 0) return;
            HasBest = true;
            Best = ranked[0];
            if (ranked.Count < 2) return;
            HasWorst = true;
            Worst = ranked[ranked.Count - 1];
        }

        /// <summary>Growth over the year: A from 5 %, B from 2 %, C without loss, D down to -3 %, else E.</summary>
        public static Grade GradePopulation(int start, int end)
        {
            if (start <= 0) return end > 0 ? Grade.A : Grade.None;
            long bp = (end - (long)start) * 10_000 / start;
            return bp >= 500 ? Grade.A : bp >= 200 ? Grade.B : end >= start ? Grade.C : bp >= -300 ? Grade.D : Grade.E;
        }

        /// <summary>What was left of the income: A from 10 %, B in balance, C down to -5 %, D to -15 %, else E; an overdraft is E.</summary>
        public static Grade GradeBudget(long incomeCents, long spendingCents, long balanceCents)
        {
            if (balanceCents < 0) return Grade.E;
            if (incomeCents <= 0) return spendingCents > 0 ? Grade.E : Grade.None;
            long net = incomeCents - spendingCents;
            double share = net / (double)incomeCents;
            return share >= 0.10 ? Grade.A : net >= 0 ? Grade.B : share >= -0.05 ? Grade.C : share >= -0.15 ? Grade.D : Grade.E;
        }

        /// <summary>Approval at the year's end: A from 65 %, then B, C and D in steps of 10, else E.</summary>
        public static Grade GradeApproval(int bp) =>
            bp < 0 ? Grade.None : bp >= 6_500 ? Grade.A : bp >= 5_500 ? Grade.B : bp >= 4_500 ? Grade.C : bp >= 3_500 ? Grade.D : Grade.E;

        /// <summary>The average of the grades there are, a half going to the worse.</summary>
        public static Grade Overall(params Grade[] grades)
        {
            int sum = 0, count = 0;
            foreach (Grade g in grades)
            {
                if (g == Grade.None) continue;
                sum += (int)g;
                count++;
            }

            return count == 0 ? Grade.None : (Grade)((2 * sum + count) / (2 * count));
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Year);
            w.Write(Partial);
            w.Write(StartResidents);
            w.Write(EndResidents);
            w.Write(HasBudget);
            w.Write(IncomeCents);
            w.Write(SpendingCents);
            w.Write(BalanceCents);
            w.Write(UnlimitedMoney);
            w.Write(StartApprovalBp);
            w.Write(EndApprovalBp);
            w.Write(HasBest);
            WriteScore(w, Best);
            w.Write(HasWorst);
            WriteScore(w, Worst);
            w.Write((sbyte)PopulationGrade);
            w.Write((sbyte)BudgetGrade);
            w.Write((sbyte)ApprovalGrade);
            w.Write((sbyte)OverallGrade);
        }

        public static YearReview Read(BinaryReader r) => new YearReview
        {
            Year = r.ReadInt32(),
            Partial = r.ReadBoolean(),
            StartResidents = r.ReadInt32(),
            EndResidents = r.ReadInt32(),
            HasBudget = r.ReadBoolean(),
            IncomeCents = r.ReadInt64(),
            SpendingCents = r.ReadInt64(),
            BalanceCents = r.ReadInt64(),
            UnlimitedMoney = r.ReadBoolean(),
            StartApprovalBp = r.ReadInt32(),
            EndApprovalBp = r.ReadInt32(),
            HasBest = r.ReadBoolean(),
            Best = ReadScore(r),
            HasWorst = r.ReadBoolean(),
            Worst = ReadScore(r),
            PopulationGrade = ReadGrade(r),
            BudgetGrade = ReadGrade(r),
            ApprovalGrade = ReadGrade(r),
            OverallGrade = ReadGrade(r),
        };

        /// <summary>What came after the first layout: the objectives.</summary>
        public void WriteExtra(BinaryWriter w)
        {
            w.Write(ObjectivesMet);
            w.Write(ObjectivesMissed);
            w.Write((sbyte)ObjectivesGrade);
        }

        public void ReadExtra(BinaryReader r)
        {
            ObjectivesMet = r.ReadInt32();
            ObjectivesMissed = r.ReadInt32();
            if (ObjectivesMet < 0 || ObjectivesMissed < 0) throw new InvalidDataException("The save is damaged (objectives).");
            ObjectivesGrade = ReadGrade(r);
        }

        static void WriteScore(BinaryWriter w, in DistrictScore d)
        {
            w.Write(d.Name ?? string.Empty);
            w.Write(d.Satisfaction);
            w.Write(d.Households);
        }

        static DistrictScore ReadScore(BinaryReader r) => new DistrictScore
        {
            Name = BoundedRead.String(r, 1024), Satisfaction = r.ReadInt32(), Households = r.ReadInt32(),
        };

        static Grade ReadGrade(BinaryReader r)
        {
            sbyte g = r.ReadSByte();
            if (g < (sbyte)Grade.None || g > (sbyte)Grade.E) throw new InvalidDataException("The save is damaged (a grade).");
            return (Grade)g;
        }
    }
}
