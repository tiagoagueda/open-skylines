using System;
using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// One line of an AI mayor's agenda (<see cref="PoliticsWorld.MayorAgenda"/>)
    /// read back: a build it promised (<c>build:park</c>) or where its party
    /// stands on an axis (<c>stance:growth:40</c>).
    /// </summary>
    public readonly struct MayorAgendaItem
    {
        /// <summary>The tag of a promised build ("park", "school", "social_housing"...), or null for a stance.</summary>
        public readonly string Build;

        public readonly Axis Axis;

        /// <summary>-100 to +100 on <see cref="Axis"/>.</summary>
        public readonly int Stance;

        MayorAgendaItem(string build, Axis axis, int stance)
        {
            Build = build;
            Axis = axis;
            Stance = stance;
        }

        public bool IsBuild => Build != null;

        /// <summary>False for a line that is neither form.</summary>
        public static bool TryParse(string line, out MayorAgendaItem item)
        {
            item = default;
            if (string.IsNullOrEmpty(line)) return false;
            if (line.StartsWith("build:", StringComparison.Ordinal))
            {
                string tag = line.Substring(6);
                if (tag.Length == 0) return false;
                item = new MayorAgendaItem(tag, default, 0);
                return true;
            }

            string[] parts = line.Split(':');
            if (parts.Length != 3 || parts[0] != "stance") return false;
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) return false;
            foreach (Axis a in new[] { Axis.Economy, Axis.Environment, Axis.Growth, Axis.Social })
            {
                if (string.Equals(parts[1], a.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    item = new MayorAgendaItem(null, a, Math.Max(-Ideology.Max, Math.Min(Ideology.Max, value)));
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// A public service the AI mayor would build: a category with homes it
    /// leaves unserved, ranked by how much the agenda wants it.
    /// </summary>
    public sealed class MayorNeed
    {
        public string CategoryId;

        /// <summary>The tag promises use for it ("park", "school"), or null.</summary>
        public string Tag;

        /// <summary>A promise of the mayor's party is about it.</summary>
        public bool Promised;

        /// <summary>Clients of the category in the city, as its types count them.</summary>
        public int Demand;

        /// <summary>Of <see cref="Demand"/>, those no building serves.</summary>
        public int Unserved;

        /// <summary>Unserved demand times how much the agenda wants it: higher is built first.</summary>
        public long Score;
    }

    /// <summary>
    /// How an AI mayor turns its agenda into building (issue #317,
    /// docs/POLITICS.md "The AI mayor"). Unity-free and deterministic: sites,
    /// types and categories are taken in a fixed order and ties go to the
    /// lower key or id. <c>Scripting/AiMayorSystem</c> feeds it the city and
    /// issues the commands.
    /// <list type="bullet">
    /// <item>Promises first: a category a <c>build:</c> promise is about is
    /// wanted whenever it leaves anyone unserved.</item>
    /// <item>Then the party line: any category the city runs that leaves a
    /// share of its clients unserved (<see cref="GapBp"/>; a party for
    /// public services acts on smaller gaps, a low-tax one on larger ones),
    /// parks weighted by the environment stance, schools by the social and
    /// growth stances.</item>
    /// <item>Money: a low-tax party keeps a reserve after paying (<see cref="ReserveCents"/>).</item>
    /// </list>
    /// </summary>
    public static class MayorPlanner
    {
        public const string Park = PromiseTags.Park;
        public const string School = PromiseTags.School;
        public const string SocialHousing = PromiseTags.SocialHousing;

        /// <summary>Fewer unserved clients than this is not worth a building.</summary>
        public const int MinUnserved = 40;

        /// <summary>At most this many unserved home sites are weighed as a new building's centre.</summary>
        public const int MaxCentres = 200;

        /// <summary>At most this many unserved home sites are counted around each centre.</summary>
        public const int MaxCounted = 2000;

        /// <summary>The tag promises use for a service type ("park", "school"), as building it is reported (<see cref="PromiseTags.ForService"/>), or null.</summary>
        public static string TagOf(ServiceType type) => type == null ? null : PromiseTags.ForService(type.CategoryId);

        /// <summary>The stances an agenda gives (0 on axes it does not name).</summary>
        public static Ideology StanceOf(IReadOnlyList<string> agenda)
        {
            var stance = new Ideology();
            if (agenda == null) return stance;
            foreach (string line in agenda)
            {
                if (!MayorAgendaItem.TryParse(line, out MayorAgendaItem item) || item.IsBuild) continue;
                switch (item.Axis)
                {
                    case Axis.Economy: stance.Economy = item.Stance; break;
                    case Axis.Environment: stance.Environment = item.Stance; break;
                    case Axis.Growth: stance.Growth = item.Stance; break;
                    case Axis.Social: stance.Social = item.Stance; break;
                }
            }

            return stance;
        }

        /// <summary>The tags of the builds the agenda promises, in agenda order, each once.</summary>
        public static List<string> PromisedBuilds(IReadOnlyList<string> agenda)
        {
            var tags = new List<string>();
            if (agenda == null) return tags;
            foreach (string line in agenda)
            {
                if (MayorAgendaItem.TryParse(line, out MayorAgendaItem item) && item.IsBuild && !tags.Contains(item.Build)) tags.Add(item.Build);
            }

            return tags;
        }

        /// <summary>
        /// The share of a category's clients (basis points) that must go
        /// unserved before the mayor builds for it on its party line alone:
        /// 20 % at the centre, less for a party for public services or growth,
        /// more for a low-tax party or one that keeps the town as it is.
        /// </summary>
        public static int GapBp(Ideology stance) =>
            Math.Max(500, Math.Min(5_000, 2_000 + stance.Economy * 15 - stance.Growth * 5));

        /// <summary>How much the agenda wants a category, basis points (10 000 is plain need).</summary>
        public static int WeightBp(string tag, bool promised, Ideology stance)
        {
            int w = 10_000;
            if (tag == Park) w += stance.Environment * 100;
            if (tag == School) w += stance.Social * 50 + stance.Growth * 30;
            w = Math.Max(2_000, w);
            return promised ? w + 30_000 : w;
        }

        /// <summary>What the mayor keeps in the bank after paying <paramref name="costCents"/>: nothing for a party for public services, up to twice the cost for a low-tax one.</summary>
        public static long ReserveCents(Ideology stance, long costCents) =>
            costCents <= 0 || stance.Economy <= 0 ? 0 : costCents * stance.Economy / 50;

        /// <summary>
        /// The categories worth building for, best first. <paramref name="buildable"/>
        /// gives the types the mayor may put up (the city runs them, they are
        /// unlocked and on offer); <paramref name="served"/> says whether a
        /// building of a category serves a home site.
        /// </summary>
        public static List<MayorNeed> Needs(ServiceRegistry registry, IReadOnlyList<ServiceSite> sites, Func<ServiceSite, string, bool> served,
            IReadOnlyList<string> agenda, Func<ServiceType, bool> buildable)
        {
            var needs = new List<MayorNeed>();
            if (registry == null || sites == null || served == null) return needs;
            Ideology stance = StanceOf(agenda);
            List<string> promised = PromisedBuilds(agenda);
            int gap = GapBp(stance);
            foreach (ServiceCategory category in registry.Categories)
            {
                ServiceType first = null;
                foreach (ServiceType t in registry.TypesOf(category.Id))
                {
                    if (buildable == null || buildable(t))
                    {
                        first = t;
                        break;
                    }
                }

                if (first == null) continue;
                int demand = 0, unserved = 0;
                foreach (ServiceSite s in sites)
                {
                    int d = s.DemandFor(first.Demand);
                    if (d <= 0) continue;
                    demand += d;
                    if (!served(s, category.Id)) unserved += d;
                }

                if (unserved < MinUnserved) continue;
                string tag = TagOf(first);
                bool isPromised = tag != null && promised.Contains(tag);
                if (!isPromised && (long)unserved * 10_000 < (long)demand * gap) continue;
                needs.Add(new MayorNeed
                {
                    CategoryId = category.Id, Tag = tag, Promised = isPromised, Demand = demand, Unserved = unserved,
                    Score = (long)unserved * WeightBp(tag, isPromised, stance) / 10_000,
                });
            }

            needs.Sort((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : string.CompareOrdinal(a.CategoryId, b.CategoryId));
            return needs;
        }

        /// <summary>
        /// Where a new building best goes: the unserved home site with the
        /// most unserved clients within <paramref name="radius"/> metres of it.
        /// False when no site is unserved.
        /// </summary>
        public static bool TryPickCentre(IReadOnlyList<ServiceSite> sites, Func<ServiceSite, bool> unserved, ServiceDemand demand, float radius,
            out float x, out float z, out int reached)
        {
            x = z = 0f;
            reached = 0;
            if (sites == null || unserved == null) return false;
            var open = new List<ServiceSite>();
            foreach (ServiceSite s in sites)
            {
                if (s.DemandFor(demand) > 0 && unserved(s)) open.Add(s);
            }

            if (open.Count == 0) return false;
            open.Sort((a, b) =>
            {
                int da = a.DemandFor(demand), db = b.DemandFor(demand);
                return da != db ? db.CompareTo(da) : a.Key.CompareTo(b.Key);
            });

            int counted = Math.Min(open.Count, MaxCounted);
            float r2 = radius * radius;
            int best = -1;
            for (int c = 0; c < Math.Min(open.Count, MaxCentres); c++)
            {
                int sum = 0;
                for (int i = 0; i < counted; i++)
                {
                    float dx = open[i].X - open[c].X, dz = open[i].Z - open[c].Z;
                    if (dx * dx + dz * dz <= r2) sum += open[i].DemandFor(demand);
                }

                if (sum > reached || (sum == reached && best >= 0 && open[c].Key < open[best].Key))
                {
                    reached = sum;
                    best = c;
                }
            }

            x = open[best].X;
            z = open[best].Z;
            return true;
        }

        /// <summary>
        /// Which type of a category to put up for <paramref name="clients"/>:
        /// the smallest that takes them all, else the largest, among those
        /// <paramref name="costCents"/> says the city can pay (a negative cost
        /// is not on offer) with <paramref name="moneyCents"/> and the reserve
        /// still left. Null when none can be paid for.
        /// </summary>
        public static ServiceType PickType(IEnumerable<ServiceType> types, int clients, Func<ServiceType, long> costCents, long moneyCents, Ideology stance,
            bool unlimitedMoney = false)
        {
            ServiceType fits = null, largest = null;
            if (types == null || costCents == null) return null;
            foreach (ServiceType t in types)
            {
                long cost = costCents(t);
                if (cost < 0) continue;
                if (!unlimitedMoney && cost > 0 && moneyCents - cost < ReserveCents(stance, cost)) continue;
                if (t.Capacity >= clients && (fits == null || t.Capacity < fits.Capacity)) fits = t;
                if (largest == null || t.Capacity > largest.Capacity) largest = t;
            }

            return fits ?? largest;
        }

        /// <summary>
        /// Spots to try a building of a footprint <paramref name="size"/>
        /// metres across around a centre, nearest first: the centre is a home,
        /// so rings of eight from one footprint away outwards.
        /// </summary>
        public static List<(float x, float z)> SpotsAround(float x, float z, float size)
        {
            var spots = new List<(float, float)>();
            float step = Math.Max(10f, size);
            for (int ring = 1; ring <= 5; ring++)
            {
                float r = step * (0.5f + 0.75f * ring);
                for (int k = 0; k < 8; k++)
                {
                    double a = (k * 45 + (ring % 2) * 22.5) * Math.PI / 180.0;
                    float px = (float)Math.Round((x + r * Math.Sin(a)) * 10.0) / 10f;
                    float pz = (float)Math.Round((z + r * Math.Cos(a)) * 10.0) / 10f;
                    spots.Add((px, pz));
                }
            }

            return spots;
        }

        /// <summary>The home sites to try taking into social housing, most households first (ties by key).</summary>
        public static List<ServiceSite> SocialHousingCandidates(IReadOnlyList<ServiceSite> sites, int max = 16)
        {
            var list = new List<ServiceSite>();
            if (sites == null) return list;
            foreach (ServiceSite s in sites)
            {
                if (s.Households > 0) list.Add(s);
            }

            list.Sort((a, b) => a.Households != b.Households ? b.Households.CompareTo(a.Households) : a.Key.CompareTo(b.Key));
            if (list.Count > max) list.RemoveRange(max, list.Count - max);
            return list;
        }
    }
}
