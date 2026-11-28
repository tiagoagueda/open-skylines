using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;
using Unity.Entities;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// Agreements with the neighbours and the region (issue #336), once a
    /// budget month closes: each agreement in force that month pays or is
    /// paid on its budget line (<see cref="Agreements.Line"/>; transit and
    /// construction shares from that month's spending), the agreements whose
    /// term is over end, and neighbours may come to the city with an
    /// agreement of their own (<see cref="AgreementBook.Approach"/>). Each is
    /// posted to the timeline. Nothing runs in the scenario editor or before
    /// the economy has closed a month.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(EconomySystem))]
    public sealed partial class AgreementSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            if (GameSession.IsScenarioEditor || !MapSession.HasMap) return;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null || budget.History.Count == 0) return;
            BudgetMonth closed = budget.History[budget.History.Count - 1];
            long month = (closed.Year - 1970) * 12L + closed.Month - 1;
            TerrainMap map = MapSession.Current;
            AgreementBook existing = AgreementSession.Of(map);
            if (existing != null && month <= existing.SettledThrough) return;

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            NeighbourSet neighbours = NeighbourSession.Of(map);
            if (existing == null && (neighbours == null || neighbours.Summed.Count == 0)) return; // nobody to agree with yet
            AgreementBook book = existing ?? AgreementSession.For(map, clock.WorldSeed);

            // A neighbour merged into the city (issue #337) is gone from the set: its agreements end, unpaid for the month.
            if (neighbours != null)
            {
                foreach (Agreement a in book.ForgetPartnersGone(n => neighbours.Find(n) != null))
                {
                    NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Info,
                        Translations.T("Agreement {0} ends", a.Id),
                        Translations.T("The partner is now part of the municipality: {0}.", Agreements.Describe(a.Terms)), null, "agreements");
                }
            }

            foreach (AgreementPayment p in book.Settle(month, closed.Expenses))
            {
                if (p.Cents > 0) budget.Receive(p.Line, p.Cents);
                else budget.Pay(p.Line, -p.Cents);
            }

            int people = EconomySession.Current.Services.Households.Population;
            foreach (Agreement a in book.Expire(month + 1))
            {
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Info,
                    Translations.T("Agreement with {0} has run its term", PartnerName(neighbours, a.Terms.Partner)),
                    Translations.T("It ended as agreed: {0}. Relations with the partner are better for it.", Agreements.Describe(a.Terms)), null, "agreements");
            }

            List<AgreementTerms> approaches = book.Approach(month + 1, Agreements.Neighbours(neighbours), people);
            foreach (AgreementTerms t in approaches)
            {
                NotificationFeed.Post(clock.CalendarMs, NotificationArea.Politics, Importance.Notable,
                    Translations.T("{0} proposes an agreement", PartnerName(neighbours, t.Partner)),
                    Translations.T("It offers {0}. The offer stands for {1} months; see 'agreements'.", Agreements.Describe(t), AgreementBook.OfferMonths), null, "agreements");
            }
        }

        static string PartnerName(NeighbourSet neighbours, byte number)
        {
            if (number == AgreementBook.Region) return Translations.T("the region");
            string name = neighbours?.Find(number)?.Name;
            return string.IsNullOrEmpty(name) ? Translations.T("neighbouring municipality {0}", number) : name;
        }
    }

    /// <summary>
    /// The agreements with the neighbours and the region (issue #336) as
    /// <see cref="AgreementBook.Write"/> writes them: the seed, the next
    /// number, the last month settled, relations with each partner, the
    /// agreements in force (terms, start, what was paid under a ceiling) and
    /// the talks under way. A save made before agreements existed opens with
    /// none.
    /// </summary>
    [SaveSection]
    public sealed class AgreementSaveSection : SaveSection
    {
        public override string Id => "politics.agreements";
        public override int Version => AgreementBook.SaveVersion;

        /// <summary>After the neighbours (6) and the utility trade (168).</summary>
        public override int Order => 169;

        public override void Write(SaveWriter w)
        {
            AgreementBook book = MapSession.HasMap ? AgreementSession.Of(MapSession.Current) : null;
            w.Out.Write(book != null);
            book?.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            if (r.In.ReadBoolean()) AgreementSession.Set(MapSession.Current, AgreementBook.Read(r.In, r.Version));
            else AgreementSession.Clear();
        }

        public override void ReadMissing(SaveReader r) => AgreementSession.Clear();
    }
}
