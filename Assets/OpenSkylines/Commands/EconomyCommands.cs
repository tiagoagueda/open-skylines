using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Base of the economy's player commands. They change the running
    /// <see cref="EconomyWorld"/> at a tick boundary, so games replay the
    /// same. A refusal (outside the rules, no money) is posted to the
    /// timeline and kept in <see cref="Error"/>.
    /// </summary>
    public abstract class EconomyCommand : ISimCommand, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>Why the command was refused, translated, or null when it was carried out (or proposed).</summary>
        public string Error { get; private set; }

        /// <summary>Politics took it as a proposal: nothing changed yet, and an approved copy is carried out once it is enacted.</summary>
        public bool Proposed { get; protected set; }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            EconomyWorld world = EconomySession.Current;
            Error = world == null ? Translations.T("The economy has not started yet.") : Run(world);
            if (Error != null)
            {
                NotificationFeed.Post(world?.NowMs ?? 0, NotificationArea.Finance, Importance.Warning,
                    Translations.T("Not done"), Error, null, "finance");
            }
        }

        /// <summary>Does the change. Returns an error message, or null.</summary>
        protected abstract string Run(EconomyWorld world);
    }

 // Tax rates are set with the rules' SetTaxRateCommand (RulesCommands.cs): the
    // rate lives in the game's rule state, and the economy reads it every hour.

    /// <summary>
    /// Sets a municipal fee. While politics runs, a player's change goes
    /// through it first (decision kind <c>fees</c>), like a tax change: where
    /// the ruleset wants a vote, the command becomes a proposal and its
    /// approved copy applies once enacted. A change the rules would refuse
    /// anyway is refused at once, without a proposal. The scenario editor
    /// and approved copies apply at once.
    /// </summary>
    public sealed class SetFeeCommand : EconomyCommand, IProposalPayload
    {
        public readonly string FeeId;
        public readonly long AmountCents;

        /// <summary>Already approved (by politics), or made in the scenario editor: apply without asking.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        public SetFeeCommand(string feeId, long amountCents) : this(feeId, amountCents, GameSession.IsScenarioEditor)
        {
        }

        public SetFeeCommand(string feeId, long amountCents, bool approved)
        {
            FeeId = feeId;
            AmountCents = amountCents;
            Approved = approved;
        }

        protected override string Run(EconomyWorld world)
        {
            if (!Approved && PoliticsSession.Current != null && NeedsDeciding(world.Budget, out FeeRule fee)
                && !PoliticalGate.Fee(this, fee.Name, world.Budget.FeeCents(FeeId)))
            {
                Proposed = true;
                return null;
            }

            return world.Budget.SetFee(FeeId, AmountCents);
        }

        /// <summary>A real change within the rules' range: refusals and no-op changes need no vote.</summary>
        bool NeedsDeciding(MunicipalBudget budget, out FeeRule fee)
        {
            foreach (FeeRule f in budget.Rules.Fees)
            {
                if (f.Id == FeeId)
                {
                    fee = f;
                    return AmountCents >= f.MinCents && AmountCents <= f.MaxCents && AmountCents != budget.FeeCents(FeeId);
                }
            }

            fee = default;
            return false;
        }

        public SetFeeCommand AsApproved() => new SetFeeCommand(FeeId, AmountCents, approved: true);

        // Kept in saved games while its proposal is open (PoliticalGate.Fee).
        public string PayloadId => "economy.fee";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(FeeId);
            o.Write(AmountCents);
            o.Write(Approved);
        }

        [ProposalPayloadReader("economy.fee")]
        static SetFeeCommand ReadPayload(BinaryReader i) => new SetFeeCommand(i.ReadString(), i.ReadInt64(), i.ReadBoolean());
    }

    /// <summary>
    /// Borrows from a bank. While politics runs, a player's loan goes through
    /// it first (decision kind <c>loan</c>, the tier for the amount): where the
    /// ruleset wants a vote, the command becomes a proposal and its approved
    /// copy borrows once enacted (checked against the debt limit again then).
    /// A loan the rules would refuse anyway is refused at once. The scenario
    /// editor and approved copies borrow at once.
    /// </summary>
    public sealed class TakeLoanCommand : EconomyCommand, IProposalPayload
    {
        public readonly long AmountCents;
        public readonly int Years;

        /// <summary>Already approved (by politics), or made in the scenario editor: borrow without asking.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        public TakeLoanCommand(long amountCents, int years) : this(amountCents, years, GameSession.IsScenarioEditor)
        {
        }

        public TakeLoanCommand(long amountCents, int years, bool approved)
        {
            AmountCents = amountCents;
            Years = years;
            Approved = approved;
        }

        protected override string Run(EconomyWorld world)
        {
            MunicipalBudget budget = world.Budget;
            bool allowed = AmountCents > 0 && Years >= 1 && Years <= budget.Rules.Debt.MaxYears && budget.DebtCents + AmountCents <= budget.DebtLimitCents
                && !budget.UnderOversight;
            if (!Approved && allowed && PoliticsSession.Current != null && !PoliticalGate.Loan(this))
            {
                Proposed = true;
                return null;
            }

            return budget.TakeLoan(AmountCents, Years, world.NowMs);
        }

        public TakeLoanCommand AsApproved() => new TakeLoanCommand(AmountCents, Years, approved: true);

        // Kept in saved games while its proposal is open (PoliticalGate.Loan).
        public string PayloadId => "economy.loan";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(AmountCents);
            o.Write(Years);
            o.Write(Approved);
        }

        [ProposalPayloadReader("economy.loan")]
        static TakeLoanCommand ReadPayload(BinaryReader i) => new TakeLoanCommand(i.ReadInt64(), i.ReadInt32(), i.ReadBoolean());
    }

    public sealed class RepayLoanCommand : EconomyCommand
    {
        public readonly int LoanId;

        /// <summary>Amount to repay; 0 repays the whole loan.</summary>
        public readonly long AmountCents;

        public RepayLoanCommand(int loanId, long amountCents = 0)
        {
            LoanId = loanId;
            AmountCents = amountCents;
        }

        protected override string Run(EconomyWorld world) => world.Budget.RepayLoan(LoanId, AmountCents);
    }

    public sealed class ApplyForGrantCommand : EconomyCommand
    {
        public readonly string GrantId;

        public ApplyForGrantCommand(string grantId)
        {
            GrantId = grantId;
        }

        protected override string Run(EconomyWorld world) =>
            world.Budget.ApplyForGrant(GrantId, world.Services.Households.Population, world.NowMs);
    }

    /// <summary>Offers (or, with zeros, withdraws) incentives to new firms of an industry, or of every industry ("*").</summary>
    public sealed class SetIncentiveCommand : EconomyCommand
    {
        public readonly string IndustryId;
        public readonly int TaxReliefBp;
        public readonly int Years;
        public readonly int RentSubsidyBp;

        public SetIncentiveCommand(string industryId, int taxReliefBp, int years, int rentSubsidyBp)
        {
            IndustryId = industryId;
            TaxReliefBp = taxReliefBp;
            Years = years;
            RentSubsidyBp = rentSubsidyBp;
        }

        protected override string Run(EconomyWorld world)
        {
            if (IndustryId != "*" && world.Catalog.Industry(IndustryId) == null) return Translations.T("There is no industry '{0}'.", IndustryId);
            if (TaxReliefBp < 0 || TaxReliefBp > 10_000 || RentSubsidyBp < 0 || RentSubsidyBp > 10_000) return Translations.T("Relief and subsidy run from 0 to 100 %.");
            if (Years < 0 || Years > 20) return Translations.T("Incentives last up to 20 years.");
            if (world.Budget.UnderOversight && (TaxReliefBp > 0 || RentSubsidyBp > 0))
                return Translations.T("Under the state's recovery programme there are no new incentives.");
            world.Budget.SetIncentive(new Incentive { IndustryId = IndustryId, TaxReliefBp = TaxReliefBp, Years = Years, RentSubsidyBp = RentSubsidyBp });
            return null;
        }
    }

    /// <summary>
    /// Offers (or, with a zero discount, withdraws) cheap or free municipal
    /// land to new firms on premises of a land-use group: the budget pays
    /// that share of their rent for the years given (issue #312).
    /// </summary>
    public sealed class SetLandIncentiveCommand : EconomyCommand
    {
        public readonly string LandUse;
        public readonly int DiscountBp;
        public readonly int Years;

        public SetLandIncentiveCommand(string landUse, int discountBp, int years)
        {
            LandUse = landUse;
            DiscountBp = discountBp;
            Years = years;
        }

        protected override string Run(EconomyWorld world)
        {
            bool known = false;
            foreach (IndustryDef i in world.Catalog.Industries) known |= i.LandUse == LandUse;
            if (!known) return Translations.T("No industry uses '{0}' land.", LandUse ?? string.Empty);
            if (DiscountBp < 0 || DiscountBp > 10_000) return Translations.T("The discount runs from 0 to 100 %.");
            if (Years < 0 || Years > IncentiveProgrammes.MaxYears || DiscountBp > 0 && Years == 0) return Translations.T("Land offers last 1 to 20 years.");
            world.Budget.Programmes.SetLandOffer(LandUse, DiscountBp, Years);
            return null;
        }
    }

    /// <summary>
    /// Runs (or, with no seats, stops) the municipality's training courses:
    /// each month up to <see cref="Seats"/> unskilled job seekers are trained
    /// one skill level up at <see cref="CostCents"/> each (issue #312).
    /// </summary>
    public sealed class SetTrainingProgrammeCommand : EconomyCommand
    {
        public readonly int Seats;
        public readonly long CostCents;

        public SetTrainingProgrammeCommand(int seats, long costCents)
        {
            Seats = seats;
            CostCents = costCents;
        }

        protected override string Run(EconomyWorld world)
        {
            if (Seats < 0 || Seats > IncentiveProgrammes.MaxTrainingSeats) return Translations.T("Train 0 to {0} people a month.", IncentiveProgrammes.MaxTrainingSeats);
            if (CostCents < 0 || CostCents > IncentiveProgrammes.MaxTrainingCostCents)
                return Translations.T("A course may cost up to {0}.", MunicipalBudget.Money(IncentiveProgrammes.MaxTrainingCostCents));
            world.Budget.Programmes.SetTraining(Seats, CostCents);
            return null;
        }
    }

    /// <summary>Sets the share of private owners' renovations the municipality pays (0 for no grant; issue #312).</summary>
    public sealed class SetRenovationGrantCommand : EconomyCommand
    {
        public readonly int GrantBp;

        public SetRenovationGrantCommand(int grantBp)
        {
            GrantBp = grantBp;
        }

        protected override string Run(EconomyWorld world)
        {
            if (GrantBp < 0 || GrantBp > 10_000) return Translations.T("The grant runs from 0 to 100 % of the cost.");
            world.Budget.Programmes.SetRenovationGrant(GrantBp);
            return null;
        }
    }

    /// <summary>
    /// Shares the budget out between departments (<see cref="Departments"/>),
    /// in basis points in their order; null stops sharing it out. While
    /// politics runs, a player's change goes through it first (decision kind
    /// <c>budget</c>), like a fee: where the ruleset wants a vote, the command
    /// becomes a proposal and its approved copy applies once enacted. Shares
    /// the rules would refuse anyway (not one per department, over 100 %) are
    /// refused at once. The scenario editor and approved copies apply at once.
    /// </summary>
    public sealed class SetBudgetSharesCommand : EconomyCommand, IProposalPayload
    {
        public readonly int[] SharesBp;

        /// <summary>Already approved (by politics), or made in the scenario editor: apply without asking.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        public SetBudgetSharesCommand(int[] sharesBp) : this(sharesBp, GameSession.IsScenarioEditor)
        {
        }

        public SetBudgetSharesCommand(int[] sharesBp, bool approved)
        {
            SharesBp = sharesBp == null ? null : (int[])sharesBp.Clone();
            Approved = approved;
        }

        protected override string Run(EconomyWorld world)
        {
            MunicipalBudget budget = world.Budget;
            if (SharesBp != null && Departments.Check(SharesBp) is string error) return error;
            if (!Approved && PoliticsSession.Current != null && SharesBp != null && !Same(budget.Shares, SharesBp)
                && !PoliticalGate.BudgetShares(this, budget.Shares))
            {
                Proposed = true;
                return null;
            }

            return budget.SetBudgetShares(SharesBp);
        }

        static bool Same(IReadOnlyList<int> a, int[] b)
        {
            if (a == null || a.Count != b.Length) return false;
            for (int i = 0; i < b.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }

            return true;
        }

        public SetBudgetSharesCommand AsApproved() => new SetBudgetSharesCommand(SharesBp, approved: true);

        // Kept in saved games while its proposal is open (PoliticalGate.BudgetShares).
        public string PayloadId => "economy.budget_shares";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(SharesBp != null);
            o.Write(SharesBp?.Length ?? 0);
            if (SharesBp != null)
            {
                foreach (int s in SharesBp) o.Write(s);
            }

            o.Write(Approved);
        }

        [ProposalPayloadReader("economy.budget_shares")]
        static SetBudgetSharesCommand ReadPayload(BinaryReader i)
        {
            bool has = i.ReadBoolean();
            var shares = new int[global::OpenSkylines.Core.Saving.BoundedRead.Count(i, 4, what: "the budget shares")];
            for (int k = 0; k < shares.Length; k++) shares[k] = i.ReadInt32();
            return new SetBudgetSharesCommand(has ? shares : null, i.ReadBoolean());
        }
    }

    /// <summary>
    /// Developer demo: puts made-up households, premises on demand, road links
    /// at the map edges and a neighbouring town around the map centre, so the
    /// economy can be watched before people, zoning and traffic exist.
    /// </summary>
    public sealed class StartEconomyDemoCommand : EconomyCommand
    {
        public readonly int Households;
        public readonly int HalfSizeM;

        public StartEconomyDemoCommand(int households, int halfSizeM)
        {
            Households = households;
            HalfSizeM = halfSizeM;
        }

        protected override string Run(EconomyWorld world)
        {
            if (Households < 1 || Households > 200_000) return Translations.T("Use 1 to 200,000 households.");
            EconomyServices s = world.Services;
            s.Households = new SyntheticHouseholds(Households, new MapPoint(0, 0), System.Math.Max(500, HalfSizeM / 3), world.Seed);
            var sites = new VirtualSites();
            foreach (string r in new[] { "aggregates", "clay", "forest", "fish" }) sites.Resources.Add(r);
            s.Sites = sites;
            ExternalRegion neighbour = world.AddRegion(new ExternalRegion { Name = "Neighbouring town", Kind = RegionKind.Neighbour, Population = 40_000 });
            var links = new FixedConnections();
            int h = HalfSizeM;
            links.Set(new List<ExternalLinkView>
            {
                new ExternalLinkView { Id = 1, Mode = TransportMode.Road, Position = new MapPoint(-h, 0), RegionId = 0 },
                new ExternalLinkView { Id = 2, Mode = TransportMode.Road, Position = new MapPoint(h, 0), RegionId = neighbour.Id },
                new ExternalLinkView { Id = 3, Mode = TransportMode.Rail, Position = new MapPoint(0, -h), RegionId = 0 },
            });
            s.Connections = links;
            return null;
        }
    }
}
