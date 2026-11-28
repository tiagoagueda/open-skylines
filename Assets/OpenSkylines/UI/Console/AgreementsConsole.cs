using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;
using Unity.Entities;

namespace OpenSkylines.UI
{
    /// <summary>The <c>agreements</c> console command: agreements with the neighbours and the region (issue #336; see docs/COMMANDS.md).</summary>
    static class AgreementsConsole
    {
        const string UsageText =
            "Usage: agreements | partners | propose <partner> waste take|send <tonnes> <euros a tonne> <months> | propose <partner> transit <share %> <months> | " +
            "propose <partner> cover give|get <euros a month> <months> | propose <partner|region> costs roads|transport|utilities|services <share %> <ceiling euros> <months> | " +
            "accept <talks> | end <agreement>";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "agreements",
                Usage = "| partners | propose <partner> <kind> ... | accept <talks> | end <agreement>",
                Help = "Lists the agreements with neighbouring municipalities and the region, and the talks under way; lists the partners with their relations and what each would open with; proposes an agreement (waste disposal, shared public transport, emergency cover, cost sharing with a neighbour, co-funding from the region), which the partner accepts, counters or refuses; accepts a counter-proposal or an offer; or ends an agreement early.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            if (!MapSession.HasMap || !TryClock(out SimClock clock)) return Translations.T("No map is open.");
            string verb = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
            switch (verb)
            {
                case "":
                    return List(clock);
                case "partners":
                    return Partners(clock);
                case "propose":
                    return Propose(args);
                case "accept":
                    return Accept(args, clock);
                case "end":
                    if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)) return UsageText;
                    CommandQueue.Enqueue(new EndAgreementCommand(id));
                    return Translations.T("Agreement {0} ends from the next tick.", id);
                default:
                    return UsageText;
            }
        }

        static string List(SimClock clock)
        {
            AgreementBook book = AgreementSession.Of(MapSession.Current);
            if (book == null || book.All.Count == 0 && book.Talks.Count == 0) return Translations.T("No agreements with the neighbours or the region. See 'agreements partners'.");
            long month = GameCalendar.MonthNumber(clock.CalendarMs);
            NeighbourSet neighbours = NeighbourSession.Of(MapSession.Current);
            var sb = new StringBuilder();
            foreach (Agreement a in book.All)
            {
                sb.Append(Translations.T("{0}: {1}, {2}: {3}; {4} months left, last month {5}",
                    a.Id, Name(neighbours, a.Terms.Partner), Translations.T(Agreements.KindName(a.Terms.Kind)), Agreements.Describe(a.Terms),
                    a.EndMonth - System.Math.Max(month, a.StartMonth), MunicipalBudget.Money(a.LastMonthCents))).Append('\n');
            }

            for (int i = 0; i < book.Talks.Count; i++)
            {
                AgreementTalks t = book.Talks[i];
                if (month < t.CooldownUntil)
                {
                    sb.Append(Translations.T("Talks {0} with {1} on {2}: broken off, {3} months before they may resume",
                        i + 1, Name(neighbours, t.Partner), Translations.T(Agreements.KindName(t.Kind)), t.CooldownUntil - month)).Append('\n');
                }
                else if (t.HasOffer)
                {
                    sb.Append(t.OfferUntil != 0
                        ? Translations.T("Talks {0}: {1} offers {2}; 'agreements accept {0}' to take it", i + 1, Name(neighbours, t.Partner), Agreements.Describe(t.Offer))
                        : Translations.T("Talks {0}: {1} counters with {2} (round {3} of {4}); 'agreements accept {0}' to take it",
                            i + 1, Name(neighbours, t.Partner), Agreements.Describe(t.Offer), t.Round, AgreementBook.CounterRounds)).Append('\n');
                }
            }

            return sb.ToString().TrimEnd('\n');
        }

        static string Partners(SimClock clock)
        {
            TerrainMap map = MapSession.Current;
            NeighbourSet neighbours = NeighbourSession.For(map, map.Territory, clock.WorldSeed);
            AgreementBook book = AgreementSession.Of(map) ?? new AgreementBook(clock.WorldSeed);
            int people = EconomySession.Current?.Services.Households.Population ?? 0;
            var sb = new StringBuilder();
            foreach (AgreementPartner p in Agreements.Neighbours(neighbours))
            {
                var cover = new AgreementTerms { Kind = AgreementKind.EmergencyCover, Partner = p.Number, Side = AgreementSide.CityProvides, Months = 24 };
                var transit = new AgreementTerms { Kind = AgreementKind.SharedTransit, Partner = p.Number, Side = AgreementSide.CityProvides, Months = 24 };
                var waste = new AgreementTerms { Kind = AgreementKind.WasteDisposal, Partner = p.Number, Side = AgreementSide.CityProvides, Months = 24 };
                sb.Append(Translations.T("{0} ({1}), {2} residents, relations {3}: opens at {4} a tonne for up to {5} t of its waste a month, {6} a month for emergency cover, {7} % of transit running costs",
                    Name(neighbours, p.Number), p.Number, p.Population, book.Relations(p.Number),
                    MunicipalBudget.Money(book.Opening(waste, p, people)), book.MaxQuantity(AgreementKind.WasteDisposal, AgreementSide.CityProvides, p, people, GameCalendar.MonthNumber(clock.CalendarMs)),
                    MunicipalBudget.Money(book.Opening(cover, p, people)), (book.Opening(transit, p, people) / 10.0).ToString("0.#", CultureInfo.CurrentCulture))).Append('\n');
            }

            Agreements.Partner(neighbours, AgreementBook.Region, people, out AgreementPartner region);
            var funding = new AgreementTerms { Kind = AgreementKind.RegionalFunding, Partner = AgreementBook.Region, Side = AgreementSide.CityProvides, Months = 36 };
            sb.Append(Translations.T("The region (0), relations {0}: co-funds from {1} % of a kind of construction, up to {2} in all",
                book.Relations(AgreementBook.Region), (book.Opening(funding, region, people) / 10.0).ToString("0.#", CultureInfo.CurrentCulture),
                MunicipalBudget.Money(book.MaxQuantity(AgreementKind.RegionalFunding, AgreementSide.CityProvides, region, people, GameCalendar.MonthNumber(clock.CalendarMs)))));
            return sb.ToString();
        }

        static string Propose(string[] args)
        {
            if (args.Length < 3) return UsageText;
            byte partner;
            if (args[1].ToLowerInvariant() == "region") partner = AgreementBook.Region;
            else if (!byte.TryParse(args[1], NumberStyles.Integer, Inv, out partner)) return UsageText;

            var t = new AgreementTerms { Partner = partner, Side = AgreementSide.CityProvides };
            string kind = args[2].ToLowerInvariant();
            int months;
            switch (kind)
            {
                case "waste":
                    if (args.Length < 7 || !TrySide(args[3], "take", "send", out t.Side) || !long.TryParse(args[4], NumberStyles.Integer, Inv, out t.Quantity) ||
                        !TryCents(args[5], out t.PriceCents) || !int.TryParse(args[6], NumberStyles.Integer, Inv, out months)) return UsageText;
                    t.Kind = AgreementKind.WasteDisposal;
                    break;
                case "transit":
                    if (args.Length < 5 || !TryPermille(args[3], out t.SharePermille) || !int.TryParse(args[4], NumberStyles.Integer, Inv, out months)) return UsageText;
                    t.Kind = AgreementKind.SharedTransit;
                    break;
                case "cover":
                    if (args.Length < 6 || !TrySide(args[3], "give", "get", out t.Side) || !TryCents(args[4], out t.PriceCents) ||
                        !int.TryParse(args[5], NumberStyles.Integer, Inv, out months)) return UsageText;
                    t.Kind = AgreementKind.EmergencyCover;
                    break;
                case "costs":
                    if (args.Length < 7 || !TryPermille(args[4], out t.SharePermille) || !TryCents(args[5], out t.Quantity) ||
                        !int.TryParse(args[6], NumberStyles.Integer, Inv, out months)) return UsageText;
                    t.Kind = partner == AgreementBook.Region ? AgreementKind.RegionalFunding : AgreementKind.CostSharing;
                    t.Tag = args[3].ToLowerInvariant();
                    break;
                default:
                    return UsageText;
            }

            t.Months = months;
            CommandQueue.Enqueue(new NegotiateAgreementCommand(t));
            return Translations.T("Proposed from the next tick; the partner's answer goes to the timeline (see 'agreements').");
        }

        static string Accept(string[] args, SimClock clock)
        {
            AgreementBook book = AgreementSession.Of(MapSession.Current);
            if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int n)) return UsageText;
            if (book == null || n < 1 || n > book.Talks.Count || !book.Talks[n - 1].HasOffer) return Translations.T("There are no such talks with an offer on the table.");
            CommandQueue.Enqueue(new NegotiateAgreementCommand(book.Talks[n - 1].Offer));
            return Translations.T("Accepted from the next tick; the agreement may still need the city's vote.");
        }

        static bool TrySide(string word, string cityWord, string partnerWord, out AgreementSide side)
        {
            side = AgreementSide.CityProvides;
            string w = word.ToLowerInvariant();
            if (w == cityWord) return true;
            side = AgreementSide.PartnerProvides;
            return w == partnerWord;
        }

        static bool TryCents(string text, out long cents)
        {
            cents = 0;
            if (!double.TryParse(text, NumberStyles.Float, Inv, out double euros) || euros < 0) return false;
            cents = (long)System.Math.Round(euros * 100);
            return true;
        }

        static bool TryPermille(string text, out int permille)
        {
            permille = 0;
            if (!double.TryParse(text, NumberStyles.Float, Inv, out double percent) || percent < 0 || percent > 100) return false;
            permille = (int)System.Math.Round(percent * 10);
            return true;
        }

        static string Name(NeighbourSet neighbours, byte number)
        {
            if (number == AgreementBook.Region) return Translations.T("the region");
            string name = neighbours?.Find(number)?.Name;
            return string.IsNullOrEmpty(name) ? Translations.T("neighbouring municipality {0}", number) : name;
        }

        static bool TryClock(out SimClock clock)
        {
            clock = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null) return false;
            using EntityQuery q = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            if (q.CalculateEntityCount() != 1) return false;
            clock = q.GetSingleton<SimClock>();
            return true;
        }
    }
}
