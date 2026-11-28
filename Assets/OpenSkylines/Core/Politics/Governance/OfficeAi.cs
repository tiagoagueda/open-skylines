using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Politics
{
    /// <summary>A loan as the office AI sees it.</summary>
    public struct LoanView
    {
        public int Id;
        public long OutstandingCents;

        /// <summary>A bankruptcy's restructuring loan: never repaid early.</summary>
        public bool Restructuring;
    }

    /// <summary>The city's money as the office AI sees it, read once a month by the rules layer.</summary>
    public struct TreasuryView
    {
        public long BalanceCents;
        public long DebtCents;
        public long DebtLimitCents;

        /// <summary>What the city spent last month (a month's reserve).</summary>
        public long MonthlyExpensesCents;

        /// <summary>Under the state's oversight after a bankruptcy: no new loans.</summary>
        public bool UnderOversight;

        /// <summary>The longest loan the ruleset allows, in years.</summary>
        public int MaxLoanYears;

        /// <summary>A loan is already waiting for a vote.</summary>
        public bool LoanProposalOpen;

        public IReadOnlyList<LoanView> Loans;
    }

    public enum OfficeDuty : byte
    {
        /// <summary>Borrow <see cref="OfficeAiAction.AmountCents"/> over <see cref="OfficeAiAction.Years"/> years.</summary>
        TakeLoan,

        /// <summary>Repay loan <see cref="OfficeAiAction.LoanId"/> in full.</summary>
        RepayLoan,
    }

    /// <summary>One thing the game does in an office it runs, carried out as that office's command (issuer <see cref="GovernanceActors.Ai"/>).</summary>
    public sealed class OfficeAiAction
    {
        public string Office { get; internal set; }
        public OfficeDuty Duty { get; internal set; }
        public long AmountCents { get; internal set; }
        public int Years { get; internal set; }
        public int LoanId { get; internal set; }

        public override string ToString() => $"{Office}: {Duty} {AmountCents} {Years} {LoanId}";
    }

    /// <summary>
    /// The game acting in the offices it runs (issue #328): an office of the
    /// player's level that no person holds or runs (a vacancy in co-op, a
    /// party colleague the game plays, the AI's own team after an election
    /// was lost) does its routine duties once a month, as a command checked
    /// against the office's permissions like a player's. The head office is
    /// left to the AI mayor (<see cref="PoliticsWorld"/>). Duties so far: the
    /// office holding <c>finance.loans</c> (its own, or delegated to a party
    /// colleague the game plays there) keeps the city out of the red
    /// (borrows when overdrawn, within the debt limit) and repays the smallest
    /// loan when the city has money to spare. Plain C#, deterministic.
    /// </summary>
    public static class OfficeAi
    {
        /// <summary>Loans are rounded up to this (10 000 in the currency).</summary>
        public const long LoanStepCents = 1_000_000;

        /// <summary>The first office (script order) the game runs whose own powers include <paramref name="permission"/>, or null.</summary>
        public static string OfficeFor(GovernanceState s, string permission)
        {
            GovernanceDefinition d = s.Definition;
            foreach (OfficeDefinition o in d.Offices)
            {
                if (o.Head || o.Filling == OfficeFilling.ExOfficio || o.Level != d.PlayerLevel || !s.RunByAi(o.Id))
                {
                    continue;
                }

                // Its own powers, and what was delegated to a party colleague the game plays there (a pelouro), or to a holder who dropped out (issue #376).
                IEnumerable<string> grants = o.Grants.Concat(s.HoldersOf(o.Id).Where(h => h.Player == GovernanceActors.Ai || s.IsDropped(h.Player)).SelectMany(h => h.Delegated));
                if (Permissions.Expand(grants, d.KnownPermissions).Contains(permission) && s.Allows(GovernanceActors.Ai, permission))
                {
                    return o.Id;
                }
            }

            return null;
        }

        /// <summary>What the game does this month in the offices it runs.</summary>
        public static List<OfficeAiAction> Plan(GovernanceState s, in TreasuryView t)
        {
            var actions = new List<OfficeAiAction>();
            string treasurer = OfficeFor(s, Permissions.FinanceLoans);
            if (treasurer != null)
            {
                Treasury(treasurer, t, actions);
            }

            return actions;
        }

        static void Treasury(string office, in TreasuryView t, List<OfficeAiAction> actions)
        {
            long reserve = Math.Max(0, t.MonthlyExpensesCents);
            if (t.BalanceCents < 0)
            {
                if (t.UnderOversight || t.LoanProposalOpen)
                {
                    return;
                }

                long need = -t.BalanceCents + reserve;
                long amount = (need + LoanStepCents - 1) / LoanStepCents * LoanStepCents;
                long room = t.DebtLimitCents - t.DebtCents;
                amount = Math.Min(amount, room / LoanStepCents * LoanStepCents);
                if (amount > 0)
                {
                    actions.Add(new OfficeAiAction { Office = office, Duty = OfficeDuty.TakeLoan, AmountCents = amount, Years = Math.Max(1, t.MaxLoanYears / 2) });
                }

                return;
            }

            if (reserve <= 0 || t.Loans == null)
            {
                return;
            }

            // Money to spare: three months' reserve and the whole loan on top.
            LoanView? smallest = null;
            foreach (LoanView l in t.Loans.Where(l => !l.Restructuring && l.OutstandingCents > 0).OrderBy(l => l.OutstandingCents).ThenBy(l => l.Id))
            {
                smallest = l;
                break;
            }

            if (smallest is LoanView loan && t.BalanceCents >= 3 * reserve + loan.OutstandingCents)
            {
                actions.Add(new OfficeAiAction { Office = office, Duty = OfficeDuty.RepayLoan, LoanId = loan.Id, AmountCents = loan.OutstandingCents });
            }
        }
    }
}
