using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Politics
{
    /// <summary>Colours the UI gives parties, picked from where they stand.</summary>
    public enum PartyColour : byte
    {
        Red,
        Blue,
        Green,
        Orange,
        Purple,
        Teal,
        Yellow,
        Grey,
    }

    /// <summary>
    /// A political party: where it stands, how much voters trust it, its
    /// money (party funds, never the city budget) and the goals it campaigns
    /// and bargains for. The player leads one of them.
    /// </summary>
    public sealed class Party
    {
        public int Id;
        public string Name;
        public string ShortName;
        public PartyColour Colour;
        public Ideology Ideology;
        public bool IsPlayer;

        /// <summary>How much voters trust the party to do what it says, 0 to 10 000 (5 000 neutral).</summary>
        public int TrustBp = 5_000;

        /// <summary>Party funds, in cents. Pays for campaigns.</summary>
        public long FundsCents;

        /// <summary>Votes at the last local election.</summary>
        public long LastVotes;

        /// <summary>What the party wants, most wanted first: it campaigns on these and asks for them in coalition talks.</summary>
        public readonly List<PromiseSpec> Goals = new List<PromiseSpec>();

        /// <summary>Campaign spending for the coming election, in cents (taken from the funds on election day).</summary>
        public long CampaignCents;

        public override string ToString() => $"{ShortName} ({Name})";
    }

    /// <summary>Invents a town's parties on the ideology axes, deterministically from the seed.</summary>
    public static class PartyGenerator
    {
        // Party names are proper nouns, generated once per game and not translated (like a real party abroad).
        // i18n-ignore: generated party names
        static readonly string[] s_Kinds = { "Party", "Alliance", "Movement", "Union", "List", "Citizens", "Front", "Platform" };

        /// <summary>
        /// Makes <paramref name="count"/> parties spread over the axes. The
        /// first is the player's, at <paramref name="playerIdeology"/> when
        /// given. Names and colours follow where each stands.
        /// </summary>
        public static List<Party> Generate(uint seed, int count, Ideology? playerIdeology = null)
        {
            count = Math.Max(2, Math.Min(8, count));
            var positions = new List<Ideology>();
            if (playerIdeology.HasValue)
            {
                positions.Add(playerIdeology.Value);
            }

            // Farthest-point sampling over seeded candidates: parties that differ, like a real ballot.
            int round = 0;
            while (positions.Count < count)
            {
                Ideology best = default;
                int bestGap = -1;
                for (int c = 0; c < 24; c++)
                {
                    Ideology candidate = Candidate(seed, round, c, positions.Count == 0);
                    int gap = int.MaxValue;
                    foreach (Ideology p in positions)
                    {
                        gap = Math.Min(gap, p.DistanceTo(candidate));
                    }

                    if (positions.Count == 0)
                    {
                        gap = 800 - candidate.DistanceTo(default);
                    }

                    if (gap > bestGap)
                    {
                        bestGap = gap;
                        best = candidate;
                    }
                }

                positions.Add(best);
                round++;
            }

            var parties = new List<Party>();
            var usedNames = new HashSet<string>();
            var usedColours = new HashSet<PartyColour>();
            for (int i = 0; i < positions.Count; i++)
            {
                var party = new Party { Id = i, Ideology = positions[i], IsPlayer = i == 0 };
                party.Name = UniqueName(seed, i, party.Ideology, usedNames);
                party.ShortName = Initials(party.Name);
                party.Colour = PickColour(party.Ideology, usedColours);
                party.Goals.AddRange(PromiseCatalog.GoalsFor(party.Ideology));
                parties.Add(party);
            }

            return parties;
        }

        static Ideology Candidate(uint seed, int round, int c, bool moderate)
        {
            int span = moderate ? 50 : 80;
            int Axis(int k) => PoliticsRandom.Range(PoliticsRandom.Hash(seed, 0x9A27, round, c, k), -span, span + 1);
            return new Ideology(Axis(0), Axis(1), Axis(2), Axis(3));
        }

        static string UniqueName(uint seed, int index, Ideology ideology, HashSet<string> used)
        {
            for (int attempt = 0; ; attempt++)
            {
                string name = MakeName(seed, index, attempt, ideology);
                if (used.Add(name) || attempt > 20)
                {
                    return name;
                }
            }
        }

        static string MakeName(uint seed, int index, int attempt, Ideology ideology)
        {
            // The two axes the party leans on most give the words.
            var axes = new List<Axis> { Axis.Economy, Axis.Environment, Axis.Growth, Axis.Social };
            axes.Sort((a, b) =>
            {
                int c = Math.Abs(ideology[b]).CompareTo(Math.Abs(ideology[a]));
                return c != 0 ? c : a.CompareTo(b);
            });
            ulong h = PoliticsRandom.Hash(seed, 0x4E41, index, attempt);
            string first = Word(axes[0], ideology[axes[0]], h);
            string second = Word(axes[1], ideology[axes[1]], h >> 8);
            string kind = s_Kinds[(int)((h >> 16) % (ulong)s_Kinds.Length)];
            bool two = Math.Abs(ideology[axes[1]]) >= 35 && second != first && ((h >> 24) & 1) == 0;
            return two ? $"{first} and {second} {kind}" : $"{first} {kind}";
        }

        static string Word(Axis axis, int value, ulong h)
        {
            string[] words;
            switch (axis)
            {
                // i18n-ignore: generated party names
                case Axis.Economy: words = value >= 0 ? new[] { "Free Enterprise", "Liberal", "Taxpayers'", "Enterprise" } : new[] { "Workers'", "Solidarity", "Social", "Fair Share" }; break;
                // i18n-ignore: generated party names
                case Axis.Environment: words = value >= 0 ? new[] { "Green", "Clean Air", "Ecology", "Nature" } : new[] { "Industry", "Jobs First", "Development", "Prosperity" }; break;
                // i18n-ignore: generated party names
                case Axis.Growth: words = value >= 0 ? new[] { "Progress", "Build", "Growth", "Forward" } : new[] { "Heritage", "Conservation", "Our Town", "Village" }; break;
                // i18n-ignore: generated party names
                default: words = value >= 0 ? new[] { "Open City", "Future", "Equality", "New Generation" } : new[] { "Family", "Tradition", "Common Sense", "Community" }; break;
            }

            return words[(int)(h % (ulong)words.Length)];
        }

        static string Initials(string name)
        {
            var s = new System.Text.StringBuilder();
            foreach (string w in name.Split(' '))
            {
                if (w.Length > 0 && char.IsUpper(w[0]))
                {
                    s.Append(w[0]);
                }
            }

            return s.Length >= 2 ? s.ToString() : name.Substring(0, Math.Min(3, name.Length)).ToUpperInvariant();
        }

        static PartyColour PickColour(Ideology i, HashSet<PartyColour> used)
        {
            var wishes = new List<PartyColour>();
            if (i.Environment >= 40) wishes.Add(PartyColour.Green);
            if (i.Economy <= -40) wishes.Add(PartyColour.Red);
            if (i.Economy >= 40) wishes.Add(PartyColour.Blue);
            if (i.Social >= 40) wishes.Add(PartyColour.Purple);
            if (i.Growth >= 40) wishes.Add(PartyColour.Orange);
            if (i.Growth <= -40) wishes.Add(PartyColour.Teal);
            wishes.AddRange(new[] { PartyColour.Yellow, PartyColour.Grey, PartyColour.Orange, PartyColour.Teal, PartyColour.Purple, PartyColour.Blue, PartyColour.Red, PartyColour.Green });
            foreach (PartyColour c in wishes)
            {
                if (used.Add(c))
                {
                    return c;
                }
            }

            return PartyColour.Grey;
        }
    }
}
