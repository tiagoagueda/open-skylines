using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Economy
{
    /// <summary>How the municipality's finances stand (issue #306).</summary>
    public enum FiscalStanding : byte
    {
        /// <summary>Paying its way, or in trouble that has not lasted long enough to count.</summary>
        Sound,

        /// <summary>
        /// Long overdrawn or long over the legal debt limit: bankruptcy can be
        /// accepted by the player or declared through politics. Nothing
        /// happens on its own.
        /// </summary>
        Insolvent,

        /// <summary>Bankrupt: the state runs the finances under a recovery programme until they are sound again.</summary>
        Bankrupt,
    }

    /// <summary>
    /// Municipal bankruptcy (issue #306; see "Bankruptcy" in docs/design/ECONOMY.md).
    /// At each month end the budget counts how long it has been overdrawn
    /// and over the legal debt limit; past the thresholds it is
    /// <see cref="FiscalStanding.Insolvent"/>. Bankruptcy is never automatic:
    /// the player accepts it, or politics declares it (a motion in the
    /// assembly, an AI mayor, or the state where the ruleset says so). Once
    /// declared the state takes over the finances, in the manner of
    /// Portugal's Fundo de Apoio Municipal or a French commune under the
    /// préfet's tutelle:
    /// <list type="bullet">
    /// <item>every loan and any overdraft is rolled into one state restructuring loan at the bank's base rate over a long term;</item>
    /// <item>municipal taxes go to the most the rules allow and cannot be cut;</item>
    /// <item>no new loans and no new incentives; one-off spending (anything that asks <see cref="CanAfford"/>) is held to a monthly ceiling;</item>
    /// <item>a scenario is lost and play goes on as a sandbox (done by the command).</item>
    /// </list>
    /// The programme ends after <see cref="MinOversightMonths"/> once the
    /// balance has been positive and the debt within the limit for
    /// <see cref="RecoveryMonthsNeeded"/> months in a row. Integer maths,
    /// stepped by month ends only, so deterministic; saved by the
    /// <c>economy.bankruptcy</c> section (<see cref="WriteStanding"/>).
    /// </summary>
    public sealed partial class MunicipalBudget
    {
        /// <summary>Months in a row overdrawn after which the municipality is insolvent.</summary>
        public const int OverdrawnMonthsToInsolvency = 6;

        /// <summary>Months in a row over the legal debt limit after which it is insolvent.</summary>
        public const int OverLimitMonthsToInsolvency = 12;

        /// <summary>An overdraft deeper than this share of a year's revenue makes it insolvent at once, in bp.</summary>
        public const int DeepOverdraftBp = 5_000;

        /// <summary>Months insolvent before politics moves to declare bankruptcy (the player has the first word).</summary>
        public const int MotionAfterMonths = 3;

        /// <summary>Days between two motions to declare it, when one fails.</summary>
        public const int MotionEveryDays = 365;

        /// <summary>Shortest time under the state's recovery programme, in months.</summary>
        public const int MinOversightMonths = 36;

        /// <summary>Months in a row with a positive balance and the debt within the limit that end the programme.</summary>
        public const int RecoveryMonthsNeeded = 12;

        /// <summary>Shortest term of the restructuring loan, in years.</summary>
        public const int RestructuringMinYears = 20;

        /// <summary>One-off spending allowed each month under oversight, as a share of the operating budget, in bp.</summary>
        public const int OversightSpendingBp = 1_000;

        /// <summary>The ledger line one-off spending under the ceiling is counted from.</summary>
        public const string ConstructionLinePrefix = "construction:";

        int m_OverdrawnMonths;
        int m_OverLimitMonths;
        int m_InsolventMonths;
        int m_OversightMonths;
        int m_RecoveryMonths;
        long m_LastMotionMs = long.MinValue;

        public FiscalStanding Standing { get; private set; }

        public bool Insolvent => Standing == FiscalStanding.Insolvent;

        /// <summary>Bankrupt: the state runs the finances (spending ceiling, taxes at their maximum, no new loans).</summary>
        public bool UnderOversight => Standing == FiscalStanding.Bankrupt;

        /// <summary>Months in a row overdrawn, at the last month end.</summary>
        public int OverdrawnMonths => m_OverdrawnMonths;

        /// <summary>Months in a row over the debt limit, at the last month end.</summary>
        public int OverLimitMonths => m_OverLimitMonths;

        /// <summary>Months the municipality has been insolvent without bankruptcy being declared.</summary>
        public int InsolventMonths => m_InsolventMonths;

        /// <summary>Months under the recovery programme so far.</summary>
        public int OversightMonths => m_OversightMonths;

        /// <summary>Months in a row the programme's targets were met.</summary>
        public int RecoveryMonths => m_RecoveryMonths;

        /// <summary>When the last bankruptcy was declared (calendar ms); 0 for never.</summary>
        public long BankruptSinceMs { get; private set; }

        /// <summary>Whether politics declared the last bankruptcy (false: the player accepted it).</summary>
        public bool DeclaredByPolitics { get; private set; }

        /// <summary>Bankruptcies so far in this game.</summary>
        public int Bankruptcies { get; private set; }

        /// <summary>The state's restructuring loan of the last bankruptcy, 0 for none.</summary>
        public int RestructuringLoanId { get; private set; }

        /// <summary>Whether a loan is the state's restructuring loan.</summary>
        public bool IsRestructuringLoan(int loanId) => loanId != 0 && loanId == RestructuringLoanId;

        /// <summary>One-off spending allowed each month while under oversight, in cents.</summary>
        public long OversightSpendingCapCents => EconomyMath.MulDiv(OperatingBudgetCents, OversightSpendingBp, EconomyMath.BasisPoints);

        /// <summary>One-off spending (<see cref="ConstructionLinePrefix"/> lines) this month so far, in cents.</summary>
        public long OneOffSpentThisMonthCents
        {
            get
            {
                long sum = 0;
                foreach (KeyValuePair<string, long> kv in Current.Expenses)
                {
                    if (kv.Key.StartsWith(ConstructionLinePrefix, StringComparison.Ordinal)) sum += kv.Value;
                }

                return sum;
            }
        }

        /// <summary>Under oversight, whether a one-off cost still fits this month's ceiling (always, otherwise).</summary>
        bool WithinOversightCeiling(long cents) =>
            !UnderOversight || cents <= 0 || OneOffSpentThisMonthCents + cents <= OversightSpendingCapCents;

        /// <summary>Lowest rate a municipal tax may have now: its maximum under oversight, else 0 (the rules' own range applies).</summary>
        public int TaxFloorBp(string taxId)
        {
            if (!UnderOversight) return 0;
            foreach (TaxRate t in Rules.Taxes)
            {
                if (t.Id == taxId) return t.SetByState ? 0 : t.MaxRateBp;
            }

            return 0;
        }

        /// <summary>Why bankruptcy cannot be declared now (translated), or null when it can.</summary>
        public string BankruptcyRefusal()
        {
            if (UnderOversight) return Translations.T("The municipality is already under the state's recovery programme.");
            if (!Insolvent) return Translations.T("Only an insolvent municipality can go bankrupt: long overdrawn or long over the legal debt limit.");
            return null;
        }

        /// <summary>
        /// Declares the municipality bankrupt: the state takes over its
        /// finances (see the class summary). <paramref name="byPolitics"/>
        /// says whether politics declared it or the player accepted it.
        /// Returns an error message, or null when done.
        /// </summary>
        public string DeclareBankruptcy(long calendarMs, bool byPolitics)
        {
            string refusal = BankruptcyRefusal();
            if (refusal != null) return refusal;

            Standing = FiscalStanding.Bankrupt;
            BankruptSinceMs = calendarMs;
            DeclaredByPolitics = byPolitics;
            Bankruptcies++;
            m_OversightMonths = 0;
            m_RecoveryMonths = 0;
            m_InsolventMonths = 0;

            // The state's fund pays off every loan and the overdraft, and lends the whole at its own rate.
            long overdraft = BalanceCents < 0 && !UnlimitedMoney ? -BalanceCents : 0;
            long total = DebtCents + overdraft;
            RestructuringLoanId = 0;
            if (total > 0)
            {
                int years = Math.Max(RestructuringMinYears, Rules.Debt.MaxYears);
                int rate = Math.Max(0, Rules.Debt.BaseInterestBp);
                var loan = new Loan
                {
                    Id = m_NextLoanId++,
                    PrincipalCents = total,
                    OutstandingCents = total,
                    RateBp = rate,
                    MonthsLeft = years * 12,
                    MonthlyPaymentCents = Annuity(total, rate, years * 12),
                    TakenMs = calendarMs,
                };
                Receive("loan:" + loan.Id, total);
                foreach (Loan old in m_Loans) Pay("principal:" + old.Id, old.OutstandingCents);
                m_Loans.Clear();
                m_Loans.Add(loan);
                RestructuringLoanId = loan.Id;
            }

            // Taxes at the most the rules allow; incentives to firms withdrawn.
            foreach (TaxRate t in Rules.Taxes)
            {
                if (!t.SetByState && m_TaxRates.ContainsKey(t.Id)) m_TaxRates[t.Id] = Math.Max(m_TaxRates[t.Id], t.MaxRateBp);
            }

            m_Incentives.Clear();

            Notify(3, byPolitics ? Translations.Mark("Bankruptcy declared") : Translations.Mark("Bankruptcy accepted"),
                Translations.Mark("The state takes over the finances: {0} of debt is rolled into one loan of {1} a month, taxes go to their maximum, no new loans, and one-off spending is held to {2} a month."),
                new object[] { Money(total), Money(RestructuringLoanId != 0 ? m_Loans[0].MonthlyPaymentCents : 0), Money(OversightSpendingCapCents) });
            return null;
        }

        /// <summary>
        /// Whether politics should now move to declare bankruptcy: insolvent for
        /// <see cref="MotionAfterMonths"/>, and no motion in the last
        /// <see cref="MotionEveryDays"/> days.
        /// </summary>
        public bool BankruptcyMotionDue(long calendarMs) =>
            Insolvent && m_InsolventMonths >= MotionAfterMonths
            && (m_LastMotionMs == long.MinValue || calendarMs - m_LastMotionMs >= MotionEveryDays * EconomyMath.MsPerDay);

        /// <summary>Politics moved to declare bankruptcy now (the next motion waits <see cref="MotionEveryDays"/>).</summary>
        public void NoteBankruptcyMotion(long calendarMs) => m_LastMotionMs = calendarMs;

        /// <summary>Month end, after the debt limit is worked out: insolvency, and the recovery programme's progress.</summary>
        void StepStanding()
        {
            m_OverdrawnMonths = Overdrawn ? m_OverdrawnMonths + 1 : 0;
            m_OverLimitMonths = OverDebtLimit ? m_OverLimitMonths + 1 : 0;

            if (UnderOversight)
            {
                m_OversightMonths++;
                m_RecoveryMonths = !Overdrawn && !OverDebtLimit ? m_RecoveryMonths + 1 : 0;
                if (m_OversightMonths >= MinOversightMonths && m_RecoveryMonths >= RecoveryMonthsNeeded)
                {
                    Standing = FiscalStanding.Sound;
                    m_RecoveryMonths = 0;
                    Notify(1, Translations.Mark("The recovery programme ends"), Translations.Mark("The finances are sound again: the municipality sets its own taxes, borrows and spends without the state's ceiling."),
                        Array.Empty<object>());
                }

                return;
            }

            long yearRevenue = OperatingBudgetCents * 12;
            bool deep = Overdrawn && -BalanceCents > EconomyMath.MulDiv(yearRevenue, DeepOverdraftBp, EconomyMath.BasisPoints);
            bool insolvent = deep || m_OverdrawnMonths >= OverdrawnMonthsToInsolvency || m_OverLimitMonths >= OverLimitMonthsToInsolvency;
            if (insolvent)
            {
                if (Standing != FiscalStanding.Insolvent)
                {
                    Standing = FiscalStanding.Insolvent;
                    m_InsolventMonths = 0;
                    WarnOfBankruptcy(3, Translations.Mark("The municipality is insolvent"),
                        Translations.Mark("It cannot pay its way: {0} overdrawn, debt {1} against a limit of {2}. Accept bankruptcy and the state takes over the finances, or put them right; the assembly may declare it."),
                        new object[] { Money(Math.Max(0, -BalanceCents)), Money(DebtCents), Money(DebtLimitCents) });
                }
                else
                {
                    m_InsolventMonths++;
                }
            }
            else if (Standing == FiscalStanding.Insolvent)
            {
                Standing = FiscalStanding.Sound;
                m_InsolventMonths = 0;
                Notify(1, Translations.Mark("No longer insolvent"), Translations.Mark("The balance and the debt are back within bounds; bankruptcy is off the table."), Array.Empty<object>());
            }
        }

        // ---------- Saves (the economy.bankruptcy section) ----------

        const byte StandingLayout = 1;

        /// <summary>Writes the standing, its counters and the last bankruptcy.</summary>
        public void WriteStanding(BinaryWriter w)
        {
            w.Write(StandingLayout);
            w.Write((byte)Standing);
            w.Write(m_OverdrawnMonths);
            w.Write(m_OverLimitMonths);
            w.Write(m_InsolventMonths);
            w.Write(m_OversightMonths);
            w.Write(m_RecoveryMonths);
            w.Write(m_LastMotionMs);
            w.Write(BankruptSinceMs);
            w.Write(DeclaredByPolitics);
            w.Write(Bankruptcies);
            w.Write(RestructuringLoanId);
        }

        /// <summary>Reads <see cref="WriteStanding"/>.</summary>
        public void ReadStanding(BinaryReader r)
        {
            byte layout = r.ReadByte();
            if (layout > StandingLayout) throw new InvalidDataException($"bankruptcy layout {layout} is newer than this game");
            Standing = (FiscalStanding)r.ReadByte();
            m_OverdrawnMonths = r.ReadInt32();
            m_OverLimitMonths = r.ReadInt32();
            m_InsolventMonths = r.ReadInt32();
            m_OversightMonths = r.ReadInt32();
            m_RecoveryMonths = r.ReadInt32();
            m_LastMotionMs = r.ReadInt64();
            BankruptSinceMs = r.ReadInt64();
            DeclaredByPolitics = r.ReadBoolean();
            Bankruptcies = r.ReadInt32();
            RestructuringLoanId = r.ReadInt32();
        }

        /// <summary>A save from before bankruptcy: sound, nothing counted (the counters start at the next month end).</summary>
        public void ResetStanding()
        {
            Standing = FiscalStanding.Sound;
            m_OverdrawnMonths = m_OverLimitMonths = m_InsolventMonths = m_OversightMonths = m_RecoveryMonths = 0;
            m_LastMotionMs = long.MinValue;
            BankruptSinceMs = 0;
            DeclaredByPolitics = false;
            Bankruptcies = 0;
            RestructuringLoanId = 0;
        }
    }
}
