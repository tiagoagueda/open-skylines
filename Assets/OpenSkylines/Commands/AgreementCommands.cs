using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Territory;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>What the agreement commands share: the partner, the month, the book (issue #336).</summary>
    static class AgreementContext
    {
        /// <summary>The open map's book, the month, the city's residents and the partner; false (with a reason) when there is none.</summary>
        public static bool Find(EntityManager em, byte number, out AgreementBook book, out long nowMs, out int cityPopulation,
            out AgreementPartner partner, out string reason)
        {
            book = null;
            nowMs = 0;
            cityPopulation = 0;
            partner = default;
            reason = Translations.Mark("There is no such partner to make an agreement with.");
            TerrainMap map = MapSession.Current;
            if (map == null) return false;
            SimClock clock;
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                if (q.CalculateEntityCount() != 1) return false;
                clock = q.GetSingleton<SimClock>();
            }

            nowMs = clock.CalendarMs;
            cityPopulation = EconomySession.Current?.Services.Households.Population ?? 0;
            NeighbourSet neighbours = NeighbourSession.For(map, map.Territory, clock.WorldSeed);
            if (!Agreements.Partner(neighbours, number, cityPopulation, out partner)) return false;
            book = AgreementSession.For(map, clock.WorldSeed);
            reason = null;
            return true;
        }

        /// <summary>The partner's name in the player's language.</summary>
        public static string Name(in AgreementPartner p) =>
            p.IsRegion ? Translations.T("the region")
            : string.IsNullOrEmpty(p.Name) ? Translations.T("neighbouring municipality {0}", p.Number) : p.Name;

        public static void Post(long nowMs, Importance importance, string title, string body) =>
            NotificationFeed.Post(nowMs, NotificationArea.Politics, importance, title, body, null, "agreements");
    }

    /// <summary>
    /// The city proposes an agreement to a neighbouring municipality or the
    /// region (issue #336). The partner answers at once
    /// (<see cref="AgreementBook.Negotiate"/>): it accepts, counters (the
    /// terms it would sign are in <see cref="Reply"/> and the book's talks;
    /// proposing them is accepting), refuses terms that cannot be, or breaks
    /// the talks off after too many rounds. Accepted terms still need the
    /// city's own approval while politics runs (decision kind
    /// <c>agreement</c>, tiered by what it is worth): where the ruleset wants
    /// a vote the agreement becomes a proposal (<see cref="Proposed"/>) whose
    /// <see cref="SignAgreementCommand"/> signs once enacted. Every answer is
    /// posted to the timeline.
    /// </summary>
    public sealed class NegotiateAgreementCommand : ISimCommand, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly AgreementTerms Terms;

        public NegotiationReply Reply { get; private set; }

        /// <summary>The agreement signed at once (the mayor's own decision, or no politics), or null.</summary>
        public Agreement Signed { get; private set; }

        /// <summary>The partner accepted and the city's approval is under way.</summary>
        public bool Proposed { get; private set; }

        /// <summary>Why nothing was agreed, English (to translate), or null.</summary>
        public string Reason { get; private set; }

        public NegotiateAgreementCommand(AgreementTerms terms) => Terms = terms;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!AgreementContext.Find(entityManager, Terms.Partner, out AgreementBook book, out long nowMs, out int people, out AgreementPartner partner, out string reason))
            {
                Reason = reason;
                Reply = new NegotiationReply { Outcome = NegotiationOutcome.Refused, Terms = Terms, Reason = reason };
                AgreementContext.Post(nowMs, Importance.Warning, Translations.T("No agreement"), Translations.T(reason));
                return;
            }

            long month = GameCalendar.MonthNumber(nowMs);
            Reply = book.Negotiate(Terms, partner, people, month);
            string name = AgreementContext.Name(partner);
            switch (Reply.Outcome)
            {
                case NegotiationOutcome.Countered:
                    Reason = Translations.Mark("The partner made a counter-proposal.");
                    AgreementContext.Post(nowMs, Importance.Info, Translations.T("{0} makes a counter-proposal", name),
                        Translations.T("Round {0} of {1}: {2}.", Reply.Round, AgreementBook.CounterRounds, Agreements.Describe(Reply.Terms)));
                    return;
                case NegotiationOutcome.Refused:
                case NegotiationOutcome.BrokenOff:
                    Reason = Reply.Reason;
                    AgreementContext.Post(nowMs, Reply.Outcome == NegotiationOutcome.BrokenOff ? Importance.Warning : Importance.Info,
                        Translations.T("No agreement with {0}", name), Translations.T(Reply.Reason));
                    return;
            }

            var sign = new SignAgreementCommand(Reply.Terms);
            if (!GameSession.IsScenarioEditor && PoliticsSession.Current != null &&
                !PoliticsSession.Gate(Agreements.Request(CommandSponsor.Of(this), Reply.Terms, partner.IsRegion ? null : partner.Name, sign), out _))
            {
                Proposed = true;
                AgreementContext.Post(nowMs, Importance.Info, Translations.T("{0} accepts", name),
                    Translations.T("The agreement goes to the city's vote: {0}.", Agreements.Describe(Reply.Terms)));
                return;
            }

            Signed = book.Sign(Reply.Terms, partner, people, month, out string why);
            Reason = why;
            if (Signed != null)
            {
                AgreementContext.Post(nowMs, Importance.Info, Translations.T("Agreement signed with {0}", name), Agreements.Describe(Signed.Terms) + ".");
            }
        }
    }

    /// <summary>
    /// Signs agreed terms (issue #336): what an agreement proposal carries out
    /// once the city has approved it. The partner signs if it still would
    /// (relations may have moved since; <see cref="AgreementBook.Sign"/>), so
    /// issuing it directly gains nothing over negotiating.
    /// </summary>
    public sealed class SignAgreementCommand : ISimCommand, IProposalPayload
    {
        public readonly AgreementTerms Terms;

        public Agreement Signed { get; private set; }
        public string Reason { get; private set; }

        public SignAgreementCommand(AgreementTerms terms) => Terms = terms;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!AgreementContext.Find(entityManager, Terms.Partner, out AgreementBook book, out long nowMs, out int people, out AgreementPartner partner, out string reason))
            {
                Reason = reason;
                return;
            }

            Signed = book.Sign(Terms, partner, people, GameCalendar.MonthNumber(nowMs), out reason);
            Reason = reason;
            string name = AgreementContext.Name(partner);
            if (Signed != null) AgreementContext.Post(nowMs, Importance.Info, Translations.T("Agreement signed with {0}", name), Agreements.Describe(Signed.Terms) + ".");
            else AgreementContext.Post(nowMs, Importance.Warning, Translations.T("No agreement with {0}", name), Translations.T(reason));
        }

        // Kept in saved games while its proposal is open (NegotiateAgreementCommand).
        public string PayloadId => "politics.agreement";

        public void WritePayload(BinaryWriter o) => AgreementBook.WriteTerms(o, Terms);

        [ProposalPayloadReader("politics.agreement")]
        static SignAgreementCommand ReadPayload(BinaryReader i) => new SignAgreementCommand(AgreementBook.ReadTerms(i));
    }

    /// <summary>Ends an agreement before its term is over (issue #336); the partner's relations with the city suffer.</summary>
    public sealed class EndAgreementCommand : ISimCommand
    {
        public readonly int Id;

        public string Reason { get; private set; }

        public EndAgreementCommand(int id) => Id = id;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            AgreementBook book = MapSession.HasMap ? AgreementSession.Of(MapSession.Current) : null;
            if (book == null || !book.End(Id)) Reason = Translations.Mark("There is no agreement with that number.");
        }
    }
}
