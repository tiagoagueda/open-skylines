using System;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// The ruleset's <c>works</c> cost tiers applied to what the municipality
    /// builds (issue #323): a public service building or a utility facility
    /// the city pays for is a <see cref="Decisions.Works"/> decision, and its
    /// cost picks the tier (default rules: the mayor alone up to 5 M€, then
    /// the assembly; Portugal: the presidente up to 149 639,37 €, then the
    /// câmara, Decreto-Lei 197/99 art. 18.º). Within the mayor's own tier the
    /// work goes ahead at once and leaves no proposal behind; above it the
    /// player's command becomes a proposal and its approved copy builds it
    /// once enacted. Contested projects (<see cref="ContestedProjects"/>) go
    /// through their own decision instead, never both. Pure.
    /// </summary>
    public static class PublicWorks
    {
        /// <summary>
        /// True when work costing <paramref name="costCents"/> is the mayor's
        /// own decision for the player's side under the running rules (or no
        /// politics runs): nothing to ask.
        /// </summary>
        public static bool MayorsOwn(long costCents)
        {
            PoliticsWorld w = PoliticsSession.Current;
            return w == null || MayorsOwn(w, PoliticsSession.PlayerSponsor, costCents);
        }

        /// <summary>Like <see cref="MayorsOwn(long)"/>, for works <paramref name="sponsor"/> asks for under the running rules (issue #546).</summary>
        public static bool MayorsOwn(long costCents, int sponsor)
        {
            PoliticsWorld w = PoliticsSession.Current;
            return w == null || MayorsOwn(w, sponsor, costCents);
        }

        /// <summary>Like <see cref="MayorsOwn(long)"/>, for a given world and sponsor (a party id, or -1 for the mayor's office).</summary>
        public static bool MayorsOwn(PoliticsWorld w, int sponsor, long costCents)
        {
            if (costCents <= 0) return true;
            ApprovalRule rule = w.Rules.ApprovalFor(Decisions.Works, costCents);
            bool mayorsSide = sponsor < 0 || sponsor == w.MayorPartyId;
            return rule.By == Approver.Mayor && rule.ConsultationDays == 0 && !rule.StateOpinion && mayorsSide;
        }

        /// <summary>
        /// Asks for the go-ahead for public works costing <paramref name="costCents"/>.
        /// True when the caller may build now: no politics running, nothing to
        /// pay, the mayor's own tier, or enacted at once (god mode deciding for
        /// the state). False when it went to politics as <paramref name="proposal"/>:
        /// the request's payload is carried out once enacted. <paramref name="request"/>
        /// is only built when it is needed.
        /// </summary>
        public static bool Consent(long costCents, Func<ProposalRequest> request, out Proposal proposal) =>
            Consent(costCents, PoliticsSession.PlayerSponsor, request, out proposal);

        /// <summary>
        /// Like <see cref="Consent(long, Func{ProposalRequest}, out Proposal)"/>, for works a
        /// given party asks for (issue #546: the issuer's party, which is not
        /// the mayor's side once they changed party).
        /// </summary>
        public static bool Consent(long costCents, int sponsor, Func<ProposalRequest> request, out Proposal proposal)
        {
            proposal = null;
            PoliticsWorld w = PoliticsSession.Current;
            if (request == null || w == null || MayorsOwn(w, sponsor, costCents))
            {
                return true;
            }

            return PoliticsSession.Gate(request(), out proposal);
        }

        /// <summary>
        /// The proposal for public works: <paramref name="whatEnglish"/> (a
        /// building's English name, translated when shown) built at
        /// (<paramref name="x"/>, <paramref name="z"/>) for <paramref name="costCents"/>.
        /// A public building serves the town, and its cost is felt in the
        /// taxes in proportion to it (more for a bigger bill). Neighbours
        /// within <paramref name="radiusM"/> (0: none) feel it a little, as
        /// building works nearby. <paramref name="payload"/> is the command
        /// that builds it once enacted (an <see cref="IProposalPayload"/>, so
        /// saved games keep it).
        /// </summary>
        public static ProposalRequest Request(int sponsor, string whatEnglish, long costCents, float x, float z, int radiusM, object payload)
        {
            long cost = Math.Max(0, costCents);
            var city = new int[Topics.Count];
            city[(int)Topic.Services] = 800;
            // 1 M€ of spending weighs 100 bp on the taxes, up to 1 500 bp.
            city[(int)Topic.Taxes] = -(int)Math.Min(1_500, cost / 1_000_000_00L * 100 + 100);
            var local = new int[Topics.Count];
            local[(int)Topic.Noise] = -300;   // the building works
            local[(int)Topic.Services] = 1_200;
            return new ProposalRequest
            {
                Kind = Decisions.Works,
                Title = "Public works: {0}, for {1}",
                TitleArgs = new object[] { new LocalText(string.IsNullOrEmpty(whatEnglish) ? "Public building" : whatEnglish), MunicipalBudget.Money(cost) },
                CostCents = cost,
                HasLocation = true,
                Location = new MapPoint((int)Math.Round(x), (int)Math.Round(z)),
                RadiusM = Math.Max(0, radiusM),
                SponsorParty = sponsor,
                // Public spending: towards public services on the economy axis, a little towards growth.
                Stance = new Ideology(-20, 0, 20, 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Payload = payload,
            };
        }
    }
}
