using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Rules;

namespace OpenSkylines.Tests
{
    /// <summary>Issue #306: insolvency, bankruptcy accepted or declared through politics, the state's recovery programme and its end.</summary>
    public class BankruptcyTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);
        const long Month = 31 * EconomyMath.MsPerDay;

        /// <summary>No starting cash and no transfers: the money is what the test puts in.</summary>
        static MunicipalBudget Budget(List<string> notes = null)
        {
            var rules = new FixedFiscalRules { StartingCashCents = 0 };
            rules.TransferList.Clear();
            var b = new MunicipalBudget(rules, Start);
            if (notes != null) b.Notify = (_, title, _, args) => notes.Add(string.Format(title, args));
            return b;
        }

        static void Close(MunicipalBudget b, ref long now, long revenue, long costs)
        {
            b.Receive("tax:income", revenue);
            b.Pay("construction:roads", costs);
            b.CloseMonth(now += Month, 0, _ => true);
        }

        /// <summary>Six months overdrawn: insolvent, with 50 000 a month of deficit on 100 000 of revenue.</summary>
        static MunicipalBudget Insolvent(ref long now, List<string> notes = null)
        {
            MunicipalBudget b = Budget(notes);
            for (int m = 0; m < MunicipalBudget.OverdrawnMonthsToInsolvency; m++) Close(b, ref now, 100_000_00, 150_000_00);
            return b;
        }

        [Test]
        public void LongOverdrawnMakesItInsolventButNeverBankruptOnItsOwn()
        {
            var notes = new List<string>();
            MunicipalBudget b = Budget(notes);
            long now = Start;
            for (int m = 1; m < MunicipalBudget.OverdrawnMonthsToInsolvency; m++)
            {
                Close(b, ref now, 100_000_00, 150_000_00);
                Assert.AreEqual(FiscalStanding.Sound, b.Standing, "month " + m);
            }

            Close(b, ref now, 100_000_00, 150_000_00);
            Assert.AreEqual(FiscalStanding.Insolvent, b.Standing);
            Assert.That(notes, Has.Member("The municipality is insolvent"));

            for (int m = 0; m < 24; m++) Close(b, ref now, 100_000_00, 150_000_00);
            Assert.AreEqual(FiscalStanding.Insolvent, b.Standing, "bankruptcy is not automatic");
            Assert.AreEqual(24, b.InsolventMonths);
            Assert.AreEqual(0, b.Bankruptcies);
        }

        [Test]
        public void LongOverTheDebtLimitMakesItInsolventToo()
        {
            MunicipalBudget b = Budget();
            b.MinimumDebtLimitCents = 10_000_000_00;
            Assert.IsNull(b.TakeLoan(10_000_000_00, 30, Start));
            long now = Start;
            Close(b, ref now, 100_000_00, 0);
            b.MinimumDebtLimitCents = 0; // the limit is now the rules' own, far below the debt
            for (int m = 1; m < MunicipalBudget.OverLimitMonthsToInsolvency; m++)
            {
                Close(b, ref now, 100_000_00, 0);
                Assert.IsTrue(b.OverDebtLimit);
                Assert.IsFalse(b.Overdrawn, "the balance is positive throughout");
                Assert.AreEqual(FiscalStanding.Sound, b.Standing, "month " + m);
            }

            Close(b, ref now, 100_000_00, 0);
            Assert.AreEqual(FiscalStanding.Insolvent, b.Standing);
        }

        [Test]
        public void ADeepOverdraftIsInsolventAtOnce()
        {
            MunicipalBudget b = Budget();
            long now = Start;
            Close(b, ref now, 100_000_00, 2_000_000_00);
            Assert.AreEqual(FiscalStanding.Insolvent, b.Standing, "an overdraft of more than half a year's revenue");
        }

        [Test]
        public void PuttingTheFinancesRightTakesBankruptcyOffTheTable()
        {
            var notes = new List<string>();
            long now = Start;
            MunicipalBudget b = Insolvent(ref now, notes);
            Close(b, ref now, 2_000_000_00, 0);
            Assert.AreEqual(FiscalStanding.Sound, b.Standing);
            Assert.That(notes, Has.Member("No longer insolvent"));
            Assert.IsNotNull(b.DeclareBankruptcy(now, false), "a sound municipality cannot go bankrupt");
        }

        [Test]
        public void OnlyAnInsolventMunicipalityCanGoBankrupt()
        {
            MunicipalBudget b = Budget();
            Assert.IsNotNull(b.BankruptcyRefusal());
            Assert.IsNotNull(b.DeclareBankruptcy(Start, false));
            Assert.AreEqual(FiscalStanding.Sound, b.Standing);
        }

        [Test]
        public void BankruptcyHandsTheFinancesToTheState()
        {
            var notes = new List<string>();
            long now = Start;
            MunicipalBudget b = Insolvent(ref now, notes);
            b.MinimumDebtLimitCents = 1_000_000_00;
            Assert.IsNull(b.TakeLoan(200_000_00, 10, now), "a loan the restructuring takes over");
            b.SetIncentive(new Incentive { IndustryId = "*", TaxReliefBp = 5_000, Years = 5 });
            long overdraft = -b.BalanceCents;
            long debt = b.DebtCents;
            Assert.Greater(overdraft, 0);

            Assert.IsNull(b.DeclareBankruptcy(now, byPolitics: true));
            Assert.AreEqual(FiscalStanding.Bankrupt, b.Standing);
            Assert.IsTrue(b.UnderOversight);
            Assert.IsTrue(b.DeclaredByPolitics);
            Assert.AreEqual(1, b.Bankruptcies);
            Assert.That(notes, Has.Member("Bankruptcy declared"));

            // One state loan for every debt and the overdraft, at the bank's base rate, over a long term.
            Assert.AreEqual(1, b.Loans.Count);
            Loan restructuring = b.Loans[0];
            Assert.IsTrue(b.IsRestructuringLoan(restructuring.Id));
            Assert.AreEqual(debt + overdraft, restructuring.OutstandingCents);
            Assert.AreEqual(b.Rules.Debt.BaseInterestBp, restructuring.RateBp);
            Assert.GreaterOrEqual(restructuring.MonthsLeft, MunicipalBudget.RestructuringMinYears * 12);
            Assert.AreEqual(0, b.BalanceCents, "the overdraft is paid off");

            // Taxes at their maximum, and they cannot be cut, not even through the rule state.
            foreach (TaxRate t in b.Rules.Taxes.Where(t => !t.SetByState))
            {
                Assert.AreEqual(t.MaxRateBp, b.TaxRateBp(t.Id), t.Id);
                Assert.AreEqual(t.MaxRateBp, b.TaxFloorBp(t.Id), t.Id);
            }

            Assert.IsNotNull(b.SetTaxRate("income", 300));
            b.SyncTaxRate("income", 300);
            Assert.AreEqual(800, b.TaxRateBp("income"));

            // No new loans, no incentives, and one-off spending held to the ceiling.
            Assert.IsNotNull(b.TakeLoan(1_00, 1, now));
            Assert.AreEqual(0, b.Incentives.Count);
            long cap = b.OversightSpendingCapCents;
            Assert.Greater(cap, 0);
            b.Receive("tax:income", 10 * cap);
            Assert.IsTrue(b.CanAfford(cap));
            Assert.IsFalse(b.CanAfford(cap + 1), "more than the month's ceiling, though the money is there");
            b.Pay("construction:roads", cap);
            Assert.IsFalse(b.CanAfford(1_00), "the ceiling is spent for this month");
            Close(b, ref now, 0, 0);
            Assert.IsTrue(b.CanAfford(1_00), "a new month, a new ceiling");

            Assert.IsNotNull(b.DeclareBankruptcy(now, false), "already bankrupt");
        }

        [Test]
        public void TheRecoveryProgrammeEndsWhenTheFinancesAreSoundLongEnough()
        {
            var notes = new List<string>();
            long now = Start;
            MunicipalBudget b = Insolvent(ref now, notes);
            Assert.IsNull(b.DeclareBankruptcy(now, false));
            Assert.IsFalse(b.DeclaredByPolitics);
            Assert.That(notes, Has.Member("Bankruptcy accepted"));

            for (int m = 1; m < MunicipalBudget.MinOversightMonths; m++)
            {
                Close(b, ref now, 100_000_00, 50_000_00);
                Assert.IsTrue(b.UnderOversight, "month " + m);
            }

            Assert.GreaterOrEqual(b.RecoveryMonths, MunicipalBudget.RecoveryMonthsNeeded);
            Close(b, ref now, 100_000_00, 50_000_00);
            Assert.AreEqual(FiscalStanding.Sound, b.Standing);
            Assert.That(notes, Has.Member("The recovery programme ends"));
            Assert.AreEqual(0, b.TaxFloorBp("income"));
            Assert.IsNull(b.SetTaxRate("income", 300), "the municipality sets its taxes again");
            Assert.IsTrue(b.IsRestructuringLoan(b.Loans[0].Id), "the restructuring loan is still being repaid");
        }

        [Test]
        public void TheProgrammeGoesOnWhileTheTargetsAreMissed()
        {
            long now = Start;
            MunicipalBudget b = Insolvent(ref now);
            Assert.IsNull(b.DeclareBankruptcy(now, false));
            for (int m = 0; m < MunicipalBudget.MinOversightMonths + 6; m++) Close(b, ref now, 100_000_00, 150_000_00);
            Assert.IsTrue(b.UnderOversight, "still overdrawn: the state stays in charge");
            Assert.AreEqual(0, b.RecoveryMonths);
        }

        [Test]
        public void PoliticsMovesOnlyAfterThePlayerHadTheFirstWordAndOnceAYear()
        {
            long now = Start;
            MunicipalBudget b = Insolvent(ref now);
            Assert.IsFalse(b.BankruptcyMotionDue(now), "just insolvent: the player decides first");
            for (int m = 0; m < MunicipalBudget.MotionAfterMonths; m++) Close(b, ref now, 100_000_00, 150_000_00);
            Assert.IsTrue(b.BankruptcyMotionDue(now));
            b.NoteBankruptcyMotion(now);
            Assert.IsFalse(b.BankruptcyMotionDue(now + 100 * EconomyMath.MsPerDay));
            Assert.IsTrue(b.BankruptcyMotionDue(now + MunicipalBudget.MotionEveryDays * EconomyMath.MsPerDay));
            Assert.IsNull(b.DeclareBankruptcy(now, true));
            Assert.IsFalse(b.BankruptcyMotionDue(now + 2L * MunicipalBudget.MotionEveryDays * EconomyMath.MsPerDay), "nothing to move once bankrupt");
        }

        [Test]
        public void TheStandingIsSavedAndGoesOnTheSame()
        {
            long nowA = Start, nowB = Start;
            MunicipalBudget a = Insolvent(ref nowA);
            Assert.IsNull(a.DeclareBankruptcy(nowA, true));
            for (int m = 0; m < 5; m++) Close(a, ref nowA, 100_000_00, 50_000_00);

            MunicipalBudget b = Insolvent(ref nowB);
            Assert.IsNull(b.DeclareBankruptcy(nowB, true));
            for (int m = 0; m < 5; m++) Close(b, ref nowB, 100_000_00, 50_000_00);
            CollectionAssert.AreEqual(Bytes(a), Bytes(b), "the same months give the same standing");

            MunicipalBudget loaded = Budget();
            using (var r = new BinaryReader(new MemoryStream(Bytes(a)))) loaded.ReadStanding(r);
            CollectionAssert.AreEqual(Bytes(a), Bytes(loaded));
            Assert.AreEqual(FiscalStanding.Bankrupt, loaded.Standing);
            Assert.AreEqual(5, loaded.OversightMonths);
            Assert.AreEqual(a.RestructuringLoanId, loaded.RestructuringLoanId);
            Assert.IsTrue(loaded.DeclaredByPolitics);

            loaded.ResetStanding();
            Assert.AreEqual(FiscalStanding.Sound, loaded.Standing, "a save from before bankruptcy opens sound");
            Assert.AreEqual(0, loaded.Bankruptcies);

            byte[] newer = Bytes(a);
            newer[0] = 99;
            Assert.Throws<InvalidDataException>(() => Budget().ReadStanding(new BinaryReader(new MemoryStream(newer))));
        }

        static byte[] Bytes(MunicipalBudget b)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) b.WriteStanding(w);
            return ms.ToArray();
        }

        [Test]
        public void ABankruptScenarioIsLostAndASandboxStaysAsItIs()
        {
            Assert.AreEqual(ScenarioOutcome.Lost, ScenarioEnd.OutcomeAfterBankruptcy(ScenarioOutcome.Running, scenario: true));
            Assert.AreEqual(ScenarioOutcome.Won, ScenarioEnd.OutcomeAfterBankruptcy(ScenarioOutcome.Won, scenario: true), "already won: it stays won");
            Assert.AreEqual(ScenarioOutcome.Running, ScenarioEnd.OutcomeAfterBankruptcy(ScenarioOutcome.Running, scenario: false));
        }

        // ---------- Politics ----------

        sealed class City : ICityReadings
        {
            public long MoneyCents => -1_000_000_00;
            public long DebtCents => 5_000_000_00;
            public int UnemploymentRateBp => 700;
            public int TaxRateBp(string taxId) => 40;
        }

        static PoliticsWorld Politics()
        {
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 }, City = new City() };
            var w = new PoliticsWorld(new SimpleRules(), services, 3, Start, new PoliticsSetup());
            w.StepDay(Start);
            return w;
        }

        [Test]
        public void TheOppositionMovesToDeclareItAndTheAssemblyVotes()
        {
            PoliticsWorld w = Politics();
            Assert.IsTrue(w.PlayerIsMayor);
            int? mover = w.BankruptcyMover();
            Assert.IsTrue(mover.HasValue, "an opposition party with seats moves it");
            Assert.AreNotEqual(w.PlayerPartyId, mover.Value);
            Assert.IsFalse(w.InCoalition(mover.Value));
            IReadOnlyList<int> seats = w.SeatsIn("assembly");
            Assert.AreEqual(Enumerable.Range(0, seats.Count).Where(i => !w.InCoalition(i)).Max(i => seats[i]), seats[mover.Value], "the largest party outside the government");

            ProposalRequest request = PlayerRequests.Bankruptcy(mover.Value, 5_000_000_00, payload: null);
            Assert.AreEqual(Decisions.Bankruptcy, request.Kind);
            Assert.AreEqual(Decisions.Bankruptcy, request.Effect.Kind);
            Proposal p = w.Submit(request);
            Assert.AreEqual(Approver.Body, p.Rule.By, "a ruleset without a bankruptcy rule: the assembly votes on the opposition's motion");
            Assert.AreEqual(ProposalStage.AwaitingVote, p.Stage);
            Assert.IsNull(w.BankruptcyMover(), "one motion at a time");

            var settled = new List<Proposal>();
            w.Enacted += settled.Add;
            w.Settled += settled.Add;
            for (int d = 0; d <= PoliticsWorld.VoteNoticeDays; d++) w.StepDay((w.Day + 1) * GameCalendar.MsPerDay);
            Assert.IsNotNull(p.Vote, "voted");
            Assert.That(settled, Has.Member(p));
            Assert.AreEqual(p.Vote.Passed ? ProposalStage.Enacted : ProposalStage.Rejected, p.Stage);
        }

        [Test]
        public void TheMayorsOwnMotionNeedsNoVoteWhereTheRulesetSaysNothing()
        {
            PoliticsWorld w = Politics();
            Proposal p = w.Submit(PlayerRequests.Bankruptcy(w.PlayerPartyId, 5_000_000_00, payload: null));
            Assert.AreEqual(ProposalStage.Enacted, p.Stage);
        }
    }
}
