using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Base of the economy's player commands. They change the running
    /// <see cref="EconomyWorld"/> at a tick boundary, so games replay the
    /// same. A refusal (outside the rules, no money) is posted to the
    /// timeline and kept in <see cref="Error"/>.
    /// </summary>
    public abstract class EconomyCommand : ISimCommand
    {
        /// <summary>Why the command was refused, translated, or null when it was carried out.</summary>
        public string Error { get; private set; }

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

    public sealed class SetFeeCommand : EconomyCommand
    {
        public readonly string FeeId;
        public readonly long AmountCents;

        public SetFeeCommand(string feeId, long amountCents)
        {
            FeeId = feeId;
            AmountCents = amountCents;
        }

        protected override string Run(EconomyWorld world) => world.Budget.SetFee(FeeId, AmountCents);
    }

    public sealed class TakeLoanCommand : EconomyCommand
    {
        public readonly long AmountCents;
        public readonly int Years;

        public TakeLoanCommand(long amountCents, int years)
        {
            AmountCents = amountCents;
            Years = years;
        }

        protected override string Run(EconomyWorld world) => world.Budget.TakeLoan(AmountCents, Years, world.NowMs);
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
            world.Budget.SetIncentive(new Incentive { IndustryId = IndustryId, TaxReliefBp = TaxReliefBp, Years = Years, RentSubsidyBp = RentSubsidyBp });
            return null;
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
