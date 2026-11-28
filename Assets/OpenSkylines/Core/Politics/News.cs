using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    public enum NewsKind : byte
    {
        /// <summary>What residents say about their lives (the citizen opinion feed).</summary>
        Citizens,
        Election,
        Vote,
        Consultation,
        Petition,
        Protest,
        Referendum,
        Court,
        Promise,
        Scandal,
        Coalition,
        National,

        /// <summary>The team's own politics: a member speaking out, quitting in protest, defecting or running against the head (issue #328).</summary>
        Team,
    }

    /// <summary>
    /// One story in the news and opinion feed. Households who hear it judge
    /// the party it is about: a positive story lifts the mayor, a scandal
    /// sinks them, fading over <see cref="DecayDays"/>. Local stories reach
    /// people within <see cref="RadiusM"/> of the place (0 for the whole town).
    /// </summary>
    public sealed class NewsItem
    {
        public long Id;
        public long Day;
        public NewsKind Kind;

        /// <summary>English, with <c>{0}</c>, <c>{1}</c> filled from <see cref="Args"/> (translated at display).</summary>
        [Localised]
        public string Headline;
        public object[] Args = Array.Empty<object>();
        public string Body;

        /// <summary>The party the story is about, or -1.</summary>
        public int PartyId = -1;

        /// <summary>How good the story is for that party, -10 000 to 10 000.</summary>
        public int Sentiment;

        public bool HasLocation;
        public MapPoint Location;
        public int RadiusM;
        public int DecayDays = 60;

        /// <summary>0 info, 1 notable, 2 warning, 3 critical (as the notification feed); -1 a quiet copy of another story for a second party, which moves opinion but is not shown.</summary>
        public int Importance;

        /// <summary>The headline in the player's language.</summary>
        public string Text() => new LocalText(Headline, Args).ToString();
    }

    /// <summary>The news and opinion feed politics writes and households read.</summary>
    public sealed partial class NewsFeed
    {
        readonly List<NewsItem> m_Items = new List<NewsItem>();
        long m_NextId = 1;

        public IReadOnlyList<NewsItem> Items => m_Items;

        public event Action<NewsItem> Published;

        public NewsItem Publish(NewsItem item)
        {
            item.Id = m_NextId++;
            m_Items.Add(item);
            if (m_Items.Count > 500)
            {
                m_Items.RemoveAt(0);
            }

            Published?.Invoke(item);
            return item;
        }

        /// <summary>How the news changes a household's view of a party today, in approval basis points.</summary>
        public int EffectOn(int partyId, MapPoint home, long day)
        {
            long effect = 0;
            for (int i = m_Items.Count - 1; i >= 0; i--)
            {
                NewsItem n = m_Items[i];
                long age = day - n.Day;
                if (age >= n.DecayDays)
                {
                    if (age > 400) break;
                    continue;
                }

                if (n.PartyId != partyId || n.Sentiment == 0 || age < 0)
                {
                    continue;
                }

                long strength = n.Sentiment * (n.DecayDays - age) / n.DecayDays;
                if (n.HasLocation && n.RadiusM > 0)
                {
                    // Local stories matter twice as much nearby and a quarter as much elsewhere.
                    strength = home.DistanceTo(n.Location) <= n.RadiusM ? strength * 2 : strength / 4;
                }

                effect += strength / 4;
            }

            return (int)PMath.Clamp(effect, -4_000, 4_000);
        }
    }
}
