using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Politics
{
    /// <summary>What a neighbour comes to the city with about its boundary (issue #576).</summary>
    public enum BoundaryOffer : byte
    {
        /// <summary>It offers land bordering the city (a small town that cannot keep up its outskirts).</summary>
        Cede,

        /// <summary>It asks for land of the city's bordering it (a growing town that wants room).</summary>
        Take,
    }

    /// <summary>A neighbour's proposal about its boundary: who, which way, and the hash that places it.</summary>
    public readonly struct BoundaryProposal
    {
        public readonly byte Neighbour;
        public readonly BoundaryOffer Offer;

        /// <summary>A deterministic number for picking the land (which border cell).</summary>
        public readonly ulong Pick;

        public BoundaryProposal(byte neighbour, BoundaryOffer offer, ulong pick)
        {
            Neighbour = neighbour;
            Offer = offer;
            Pick = pick;
        }
    }

    /// <summary>
    /// The neighbours' own say about their boundary (issue #576), pure and
    /// deterministic (hashes of the world seed and what they are about):
    /// whether a neighbour's assembly agrees to cede land the city annexes,
    /// and what a neighbour proposes of its own accord.
    /// </summary>
    public static class BoundaryVotes
    {
        /// <summary>Months between a neighbour's proposals, on average.</summary>
        public const int MonthsBetweenProposals = 60;

        /// <summary>A neighbour this small, or shrinking, may offer land; one this large and growing may ask for some.</summary>
        public const int SmallTown = 5_000;

        /// <summary>Growth per year, thousandths, above which a town wants room.</summary>
        public const int GrowingPermille = 15;

        /// <summary>
        /// Whether the neighbour's assembly agrees to cede
        /// <paramref name="cellsCeded"/> of its <paramref name="cellsBefore"/>
        /// cells: on relations with the city (0 to 100, 50 neutral) less what
        /// share of its land and people it loses, a vote that leans with a
        /// draw of its own. A whole merger counts as all of it.
        /// </summary>
        public static bool AgreesToCede(uint seed, byte neighbour, long day, int relations, long cellsCeded, long cellsBefore, int residentsLost)
        {
            if (cellsBefore <= 0 || cellsCeded <= 0) return true;
            long sharePermille = Math.Min(1000, cellsCeded * 1000 / cellsBefore);
            int score = (Math.Max(0, Math.Min(100, relations)) - 50) * 2      // -100 to +100
                        - (int)(sharePermille / 5)                             // all of it: -200
                        - Math.Min(100, Math.Max(0, residentsLost) / 50)       // 5 000 residents: -100
                        + 60;                                                  // a little land is no great loss
            int lean = PoliticsRandom.Range(PoliticsRandom.Hash(seed, 0x424F_5641L, neighbour, day), -40, 41);
            return score + lean >= 0;
        }

        /// <summary>
        /// A neighbour asks for land of the city's (decision kind
        /// <c>annexation</c>, the ruleset's approvals for boundary changes:
        /// the city gives up the land). Effect: the kind, and the neighbour.
        /// </summary>
        public static ProposalRequest Cession(object neighbourName, byte neighbour, double hectares, long residents, Economy.MapPoint location, int radiusM, object payload)
        {
            var city = new int[Topics.Count];
            city[(int)Topic.Housing] = -300;   // less room to grow
            city[(int)Topic.Taxes] = -200;
            var local = new int[Topics.Count];
            local[(int)Topic.Services] = -500; // its residents change town hall
            return new ProposalRequest
            {
                Kind = Decisions.Annexation,
                Title = "Cede {1} to {0}, with about {2} residents",
                TitleArgs = new object[] { neighbourName ?? string.Empty, LocalText.Area(Math.Max(hectares, 0.1) * 10_000), residents },
                HasLocation = true,
                Location = location,
                RadiusM = radiusM,
                SponsorParty = -1,
                Stance = new Ideology(0, 10, -30, 0),
                CityImpactBp = city,
                LocalImpactBp = local,
                Contested = true,
                Effect = new ProposalEffect { Kind = "cession", Value = neighbour },
                Payload = payload,
            };
        }

        /// <summary>
        /// What one of <paramref name="neighbours"/> (number, residents,
        /// growth per year in thousandths) proposes in month
        /// <paramref name="month"/>, if any: at most one a month, each about once
        /// in <see cref="MonthsBetweenProposals"/>, in number order. Small or
        /// shrinking towns offer land; large growing ones ask for some.
        /// </summary>
        public static BoundaryProposal? Plan(uint seed, long month, IEnumerable<(byte number, int residents, int growthPermille)> neighbours)
        {
            if (neighbours == null) return null;
            foreach ((byte number, int residents, int growth) in neighbours)
            {
                ulong h = PoliticsRandom.Hash(seed, 0x424F_4E44L, number, month);
                if (PoliticsRandom.Range(h, 0, MonthsBetweenProposals) != 0) continue;
                if (residents <= SmallTown || growth < 0) return new BoundaryProposal(number, BoundaryOffer.Cede, PoliticsRandom.Mix(h));
                if (growth >= GrowingPermille) return new BoundaryProposal(number, BoundaryOffer.Take, PoliticsRandom.Mix(h));
            }

            return null;
        }
    }
}
