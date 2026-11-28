using System;
using System.Text;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Core.Modding
{
    /// <summary>
    /// Turns what the game's systems raise into <see cref="PluginEvents"/>
    /// (issue #364): disasters, elections, proposals, the news, the economy's
    /// month. <see cref="Follow"/> keeps the bus connected to the running
    /// politics and economy; the building and notification events are
    /// published where they happen. Every field is counted from saved,
    /// deterministic state, except the display texts named in
    /// docs/MODDING.md (in the player's language).
    /// </summary>
    public static class PluginEventSources
    {
        static PoliticsWorld s_Politics;
        static EconomyWorld s_Economy;
        static bool s_Disasters;

        /// <summary>
        /// Connects the bus to the disaster events and to the given politics
        /// and economy (the running ones, or null), dropping any it followed
        /// before. Cheap when nothing changed: call it every tick.
        /// </summary>
        public static void Follow(PoliticsWorld politics, EconomyWorld economy)
        {
            if (!s_Disasters)
            {
                DisasterEvents.Raised += OnDisaster;
                s_Disasters = true;
            }

            if (!ReferenceEquals(politics, s_Politics))
            {
                if (s_Politics != null)
                {
                    s_Politics.ElectionHeld -= OnElection;
                    s_Politics.Enacted -= OnEnacted;
                    s_Politics.Settled -= OnSettled;
                    s_Politics.News.Published -= OnNews;
                }

                s_Politics = politics;
                if (politics != null)
                {
                    politics.ElectionHeld += OnElection;
                    politics.Enacted += OnEnacted;
                    politics.Settled += OnSettled;
                    politics.News.Published += OnNews;
                }
            }

            if (!ReferenceEquals(economy, s_Economy))
            {
                if (s_Economy != null) s_Economy.MonthClosed -= OnMonth;
                s_Economy = economy;
                if (economy != null) economy.MonthClosed += OnMonth;
            }
        }

        /// <summary>Disconnects from everything (the system that follows is destroyed, tests).</summary>
        public static void Unfollow()
        {
            Follow(null, null);
            if (s_Disasters)
            {
                DisasterEvents.Raised -= OnDisaster;
                s_Disasters = false;
            }
        }

        static void OnDisaster(DisasterEvent e) => Disaster(e);
        static void OnElection(ElectionResult r) => Election(r, s_Politics);
        static void OnEnacted(Proposal p) => Proposal(PluginEvents.ProposalEnacted, p);
        static void OnSettled(Proposal p) => Proposal(PluginEvents.ProposalSettled, p);
        static void OnNews(NewsItem n) => News(n);
        static void OnMonth(EconomyMonth m) => Month(m, s_Economy?.Budget?.BalanceCents ?? 0);

        /// <summary>The event name of a disaster event.</summary>
        public static string NameOf(DisasterEventKind what)
        {
            switch (what)
            {
                case DisasterEventKind.Scheduled: return PluginEvents.DisasterScheduled;
                case DisasterEventKind.Warned: return PluginEvents.DisasterWarned;
                case DisasterEventKind.Impact: return PluginEvents.DisasterImpact;
                case DisasterEventKind.Aftermath: return PluginEvents.DisasterAftermath;
                case DisasterEventKind.Over: return PluginEvents.DisasterOver;
                default: return PluginEvents.DisasterToll;
            }
        }

        /// <summary>
        /// Publishes a disaster event: id, kind, severity, origin, cause, x, z,
        /// radius; a toll adds what was added (damaged, destroyed, deaths,
        /// injured, evacuated, cost in cents), the end the whole toll.
        /// </summary>
        public static PluginEvent Disaster(in DisasterEvent e)
        {
            Disaster d = e.Disaster;
            if (d == null) return null;
            PluginEvent p = PluginEvents.Publish(NameOf(e.What), e.NowMs);
            if (p == null) return null;
            p.Set("id", d.Id)
                .Set("kind", d.KindId ?? string.Empty)
                .Set("severity", d.Severity)
                .Set("origin", SnakeCase(d.Origin.ToString()))
                .Set("cause", d.CauseId)
                .Set("x", d.Place.X)
                .Set("z", d.Place.Z)
                .Set("radius", d.RadiusM);
            if (e.What == DisasterEventKind.Toll) Toll(p, e.Toll);
            else if (e.What == DisasterEventKind.Over) Toll(p, d.Toll);
            return p;
        }

        static void Toll(PluginEvent p, in DisasterToll t) =>
            p.Set("damaged", t.Damaged)
                .Set("destroyed", t.Destroyed)
                .Set("deaths", t.Deaths)
                .Set("injured", t.Injured)
                .Set("evacuated", t.Evacuated)
                .Set("cost", t.CostCents);

        /// <summary>Publishes an election: electors, turnout, the mayor's party (id and name), whether the player won.</summary>
        public static PluginEvent Election(ElectionResult r, PoliticsWorld world)
        {
            if (r == null) return null;
            PluginEvent p = PluginEvents.Publish(PluginEvents.ElectionHeld);
            if (p == null) return null;
            string party = world != null && r.MayorParty >= 0 && r.MayorParty < world.Parties.Count ? world.Parties[r.MayorParty].Name : string.Empty;
            return p.Set("day", r.Day)
                .Set("electors", r.Electors)
                .Set("turnout", r.Turnout)
                .Set("mayor_party", r.MayorParty)
                .Set("mayor_party_name", party ?? string.Empty)
                .Set("player_won", r.PlayerWon);
        }

        /// <summary>Publishes a proposal's outcome: id, kind, cost in cents, stage, sponsor party, and x, z when it has a place.</summary>
        public static PluginEvent Proposal(string name, Proposal pr)
        {
            if (pr == null) return null;
            PluginEvent p = PluginEvents.Publish(name);
            if (p == null) return null;
            p.Set("id", pr.Id)
                .Set("kind", pr.Kind ?? string.Empty)
                .Set("cost", pr.CostCents)
                .Set("stage", SnakeCase(pr.Stage.ToString()))
                .Set("sponsor_party", pr.SponsorParty);
            if (pr.HasLocation) p.Set("x", pr.Location.X).Set("z", pr.Location.Z);
            return p;
        }

        /// <summary>
        /// Publishes a news story: id, kind, the English headline template and
        /// the values for its placeholders (<c>arg1</c>, <c>arg2</c>...,
        /// <see cref="SetMessageArgs"/>), party, sentiment, importance, and x,
        /// z, radius when local. Not its text in the player's language: a
        /// handler that read it could act differently on each machine (#513).
        /// Quiet copies (importance -1) are left out.
        /// </summary>
        public static PluginEvent News(NewsItem n)
        {
            if (n == null || n.Importance < 0) return null;
            PluginEvent p = PluginEvents.Publish(PluginEvents.News);
            if (p == null) return null;
            p.Set("id", n.Id)
                .Set("kind", SnakeCase(n.Kind.ToString()))
                .Set("headline", n.Headline ?? string.Empty)
                .Set("party", n.PartyId)
                .Set("sentiment", n.Sentiment)
                .Set("importance", n.Importance);
            SetMessageArgs(p, Notifications.NotificationMessage.PlainArgs(n.Args));
            if (n.HasLocation) p.Set("x", n.Location.X).Set("z", n.Location.Z).Set("radius", n.RadiusM);
            return p;
        }

        /// <summary>
        /// Sets a message's values as <c>arg1</c>, <c>arg2</c>... (strings,
        /// numbers, booleans; at most <see cref="Notifications.NotificationMessage.MaxArgs"/>)
        /// and <c>args</c>, how many there are.
        /// </summary>
        public static PluginEvent SetMessageArgs(PluginEvent p, object[] plain)
        {
            if (p == null) return null;
            int count = plain?.Length ?? 0;
            p.Set("args", count);
            for (int i = 0; i < count; i++)
            {
                string key = "arg" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                switch (plain[i])
                {
                    case bool b: p.Set(key, b); break;
                    case double d: p.Set(key, d); break;
                    default: p.Set(key, plain[i] as string ?? string.Empty); break;
                }
            }

            return p;
        }

        /// <summary>Publishes a closed month: year and month (1-12), firms, employed, in-commuters, vacancies, seekers, imports and the balance in cents.</summary>
        public static PluginEvent Month(EconomyMonth m, long balanceCents)
        {
            if (m == null) return null;
            PluginEvent p = PluginEvents.Publish(PluginEvents.EconomyMonth);
            if (p == null) return null;
            int year = 1970 + (int)Math.Floor(m.Month / 12d);
            int month = m.Month - (year - 1970) * 12 + 1;
            return p.Set("year", year)
                .Set("month", month)
                .Set("firms", m.Firms)
                .Set("employed", m.Employed)
                .Set("in_commuters", m.InCommuters)
                .Set("vacancies", m.Vacancies)
                .Set("seekers", m.Seekers)
                .Set("imports", m.ImportValueCents)
                .Set("balance", balanceCents);
        }

        /// <summary>Publishes a finished building site: its persistent id, zone id, floors, homes, jobs and centre.</summary>
        public static PluginEvent BuildingFinished(long calendarMs, ulong id, string zone, int floors, int homes, int jobs, float x, float z)
        {
            PluginEvent p = PluginEvents.Publish(PluginEvents.BuildingFinished, calendarMs);
            return p?.Set("id", (long)id)
                .Set("zone", zone ?? string.Empty)
                .Set("floors", floors)
                .Set("homes", homes)
                .Set("jobs", jobs)
                .Set("x", x)
                .Set("z", z);
        }

        /// <summary>"ByHand" to "by_hand".</summary>
        public static string SnakeCase(string pascal)
        {
            var sb = new StringBuilder(pascal.Length + 4);
            for (int i = 0; i < pascal.Length; i++)
            {
                char c = pascal[i];
                if (char.IsUpper(c))
                {
                    if (i > 0) sb.Append('_');
                    sb.Append(char.ToLowerInvariant(c));
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Politics = null;
            s_Economy = null;
            s_Disasters = false;
        }
    }
}
