using System;
using System.Collections.Generic;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Chronicle;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;

namespace OpenSquare.Core.Rules
{
    /// <summary>An objective as the debrief sees it, with how it ended.</summary>
    public struct DebriefObjective
    {
        /// <summary>The scenario's own words.</summary>
        public string Text;

        public bool Optional;

        /// <summary>Whether it was met or missed; false while still open.</summary>
        public bool Settled;

        /// <summary>Of a settled one: it was missed.</summary>
        public bool Failed;

        /// <summary>When it was settled.</summary>
        public long CalendarMs;
    }

    /// <summary>A feature the scenario unlocked during play.</summary>
    public struct DebriefUnlock
    {
        /// <summary>What is said about it, already translated.</summary>
        public string Text;

        public long CalendarMs;
    }

    /// <summary>What a scenario's debrief is made from: the saved rules state, the chronicle and the histories.</summary>
    public sealed class DebriefInput
    {
        public long StartMs, EndMs;
        public bool Bankrupt;
        public List<DebriefObjective> Objectives = new List<DebriefObjective>();
        public List<DebriefUnlock> Unlocks = new List<DebriefUnlock>();
        public IReadOnlyList<ChronicleEvent> Events = Array.Empty<ChronicleEvent>();

        /// <summary>The residents month by month (<see cref="GameCalendar.MonthNumber"/>), oldest first.</summary>
        public List<(int month, int residents)> Population = new List<(int, int)>();

        public int Residents;

        /// <summary>Months of the budget's history that closed since the start, and of those the ones not in the red.</summary>
        public int MonthsClosed, MonthsInSurplus;

        public bool UnlimitedMoney;
        public long BalanceCents;

        /// <summary>Approval of the mayor now, basis points; -1 without politics.</summary>
        public int ApprovalBp = -1;
    }

    /// <summary>The kinds of key moment, the ones kept first when there are too many first.</summary>
    public enum DebriefMomentKind : byte
    {
        Start,
        End,
        ObjectiveMet,
        ObjectiveMissed,
        Disaster,
        Election,
        BigBuild,
        Policy,
        Unlock,
    }

    /// <summary>One key moment of the scenario.</summary>
    public struct DebriefMoment
    {
        public long CalendarMs;
        public DebriefMomentKind Kind;

        /// <summary>In the player's language.</summary>
        public string Text;

        /// <summary>The residents that month; -1 when the history does not reach it.</summary>
        public int Residents;

        /// <summary>
        /// Where it is, as far as its source says: the district a policy was
        /// in (the players' own name, not translated). Null for a moment with
        /// no place (a disaster, a big build, an unlock), which stays list-only.
        /// </summary>
        public string District;
    }

    /// <summary>
    /// A scenario's debrief (issue #661, docs/UI.md "Scenario debrief"): what
    /// went well, what failed, and the key moments in order, to be replayed
    /// one by one. Worked out when asked for from what the save keeps, so
    /// nothing of it is saved. Unity-free.
    /// </summary>
    public sealed class ScenarioDebrief
    {
        /// <summary>The most key moments kept.</summary>
        public const int MaxMoments = 30;

        /// <summary>Approval at the end counts as going well from this, and as failing under <see cref="PoorApprovalBp"/> (basis points).</summary>
        public const int GoodApprovalBp = 5_500, PoorApprovalBp = 4_500;

        public readonly List<string> WentWell = new List<string>();
        public readonly List<string> Failed = new List<string>();

        /// <summary>Oldest first.</summary>
        public readonly List<DebriefMoment> Moments = new List<DebriefMoment>();

        /// <summary>Moments left out for want of room.</summary>
        public int Omitted;

        public static ScenarioDebrief Build(DebriefInput input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            var d = new ScenarioDebrief();
            d.Judge(input);
            d.Gather(input);
            return d;
        }

        void Judge(DebriefInput i)
        {
            foreach (DebriefObjective o in i.Objectives)
            {
                if (o.Settled && !o.Failed)
                {
                    WentWell.Add(o.Optional ? Translations.T("Optional objective met: {0}", o.Text) : Translations.T("Objective met: {0}", o.Text));
                }
                else if (o.Settled)
                {
                    Failed.Add(o.Optional ? Translations.T("Optional objective missed: {0}", o.Text) : Translations.T("Objective missed: {0}", o.Text));
                }
                else
                {
                    Failed.Add(o.Optional ? Translations.T("Optional objective not reached: {0}", o.Text) : Translations.T("Objective not reached: {0}", o.Text));
                }
            }

            if (i.Bankrupt) Failed.Add(Translations.T("The municipality went bankrupt."));

            // The first month on record since the start: the history is monthly and keeps ten years.
            long startMonth = GameCalendar.MonthNumber(i.StartMs);
            foreach ((int month, int residents) in i.Population)
            {
                if (month < startMonth) continue;
                if (i.Residents > residents)
                {
                    WentWell.Add(Translations.T("The population grew from {0} to {1}.", residents, i.Residents));
                }
                else if (i.Residents < residents)
                {
                    Failed.Add(Translations.T("The population fell from {0} to {1}.", residents, i.Residents));
                }

                break;
            }

            if (!i.UnlimitedMoney)
            {
                if (i.BalanceCents < 0) Failed.Add(Translations.T("The city ended in the red."));
                else if (!i.Bankrupt) WentWell.Add(Translations.T("The city ended with money in the bank."));

                if (i.MonthsClosed > 0)
                {
                    string months = Translations.T("The budget was not in the red in {0} of {1} months.", i.MonthsInSurplus, i.MonthsClosed);
                    (i.MonthsInSurplus * 2 >= i.MonthsClosed ? WentWell : Failed).Add(months);
                }
            }

            if (i.ApprovalBp >= GoodApprovalBp)
            {
                WentWell.Add(Translations.T("The mayor ended with {0} approval.", DisplayUnits.Permille(i.ApprovalBp / 10)));
            }
            else if (i.ApprovalBp >= 0 && i.ApprovalBp < PoorApprovalBp)
            {
                Failed.Add(Translations.T("The mayor ended with only {0} approval.", DisplayUnits.Permille(i.ApprovalBp / 10)));
            }

            int disasters = 0;
            foreach (ChronicleEvent e in i.Events)
            {
                if (e.Kind == ChronicleKind.Disaster && e.CalendarMs >= i.StartMs && e.CalendarMs <= i.EndMs) disasters++;
            }

            if (disasters > 0) Failed.Add(Translations.N(disasters, "{0} disaster struck the city.", "{0} disasters struck the city."));
        }

        void Gather(DebriefInput i)
        {
            var all = new List<DebriefMoment>();
            void Add(long ms, DebriefMomentKind kind, string text, string district = null) =>
                all.Add(new DebriefMoment { CalendarMs = ms, Kind = kind, Text = text, Residents = ResidentsAt(i, ms), District = district });

            Add(i.StartMs, DebriefMomentKind.Start, Translations.T("The scenario began."));
            foreach (DebriefObjective o in i.Objectives)
            {
                if (!o.Settled) continue;
                Add(o.CalendarMs, o.Failed ? DebriefMomentKind.ObjectiveMissed : DebriefMomentKind.ObjectiveMet,
                    o.Failed ? Translations.T("Objective missed: {0}", o.Text) : Translations.T("Objective met: {0}", o.Text));
            }

            foreach (ChronicleEvent e in i.Events)
            {
                if (e.CalendarMs < i.StartMs || e.CalendarMs > i.EndMs) continue;
                DebriefMomentKind kind = e.Kind == ChronicleKind.Disaster ? DebriefMomentKind.Disaster
                    : e.Kind == ChronicleKind.Election ? DebriefMomentKind.Election
                    : e.Kind == ChronicleKind.BigBuild || e.Kind == ChronicleKind.Opening ? DebriefMomentKind.BigBuild
                    : DebriefMomentKind.Policy;
                string place = kind == DebriefMomentKind.Policy && !string.IsNullOrEmpty(e.Place) ? e.Place : null;
                Add(e.CalendarMs, kind, e.Describe(), place);
            }

            foreach (DebriefUnlock u in i.Unlocks) Add(u.CalendarMs, DebriefMomentKind.Unlock, u.Text);
            Add(i.EndMs, DebriefMomentKind.End, Translations.T("The scenario ended."));
            all[all.Count - 1] = new DebriefMoment
            {
                CalendarMs = i.EndMs, Kind = DebriefMomentKind.End, Text = all[all.Count - 1].Text, Residents = i.Residents,
            };

            // Too many: the weightiest kinds stay, the earlier of two alike first. Then in time order.
            var order = new int[all.Count];
            for (int n = 0; n < order.Length; n++) order[n] = n;
            Array.Sort(order, (a, b) => all[a].Kind != all[b].Kind ? all[a].Kind.CompareTo(all[b].Kind)
                : all[a].CalendarMs != all[b].CalendarMs ? all[a].CalendarMs.CompareTo(all[b].CalendarMs) : a.CompareTo(b));
            int kept = Math.Min(MaxMoments, order.Length);
            Omitted = order.Length - kept;
            Array.Resize(ref order, kept);
            Array.Sort(order, (a, b) =>
            {
                int byEdge = Edge(all[a].Kind).CompareTo(Edge(all[b].Kind));
                if (byEdge != 0) return byEdge;
                return all[a].CalendarMs != all[b].CalendarMs ? all[a].CalendarMs.CompareTo(all[b].CalendarMs) : a.CompareTo(b);
            });
            foreach (int n in order) Moments.Add(all[n]);
        }

        /// <summary>The start stays first and the end last, whatever shares their moment.</summary>
        static int Edge(DebriefMomentKind kind) => kind == DebriefMomentKind.Start ? 0 : kind == DebriefMomentKind.End ? 2 : 1;

        static int ResidentsAt(DebriefInput i, long ms)
        {
            long month = GameCalendar.MonthNumber(ms);
            int residents = -1;
            foreach ((int m, int r) in i.Population)
            {
                if (m > month) break;
                residents = r;
            }

            return residents;
        }
    }
}
