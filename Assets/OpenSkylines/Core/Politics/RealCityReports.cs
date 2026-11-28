using System;
using System.IO;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// The tags of the things promises may be about (<see cref="PromiseCatalog"/>),
    /// which the building commands report to <see cref="PoliticsWorld.ReportBuilt"/>
    /// when the municipality builds one (issue #316). They are politics' own
    /// words, not the budget's project tags (a grant's "roads" counts every
    /// metre of track too; the promise "Build a new road" only roads).
    /// </summary>
    public static class PromiseTags
    {
        /// <summary>A park, playground or town square (the "parks" service category).</summary>
        public const string Park = "park";

        /// <summary>A new public transport line: bus, tram, train, funicular or cable car.</summary>
        public const string Transit = "transit";

        /// <summary>A building taken into the social housing stock.</summary>
        public const string SocialHousing = "social_housing";

        /// <summary>A primary or secondary school (not day care, not a university).</summary>
        public const string School = "school";

        /// <summary>A municipal road with traffic lanes (not track alone, not the state's roads).</summary>
        public const string Road = "road";

        /// <summary>The service category parks are placed under.</summary>
        public const string ParksCategory = "parks";

        /// <summary>Every tag, in the order the promise list shows them.</summary>
        public static readonly string[] All = { Park, Transit, SocialHousing, School, Road };

        /// <summary>
        /// What a public service building of <paramref name="categoryId"/>
        /// counts as for promises, or null: "parks" is a park; an
        /// <c>education.*</c> category is a school, except day care and higher
        /// education.
        /// </summary>
        public static string ForService(string categoryId)
        {
            if (string.IsNullOrEmpty(categoryId))
            {
                return null;
            }

            if (categoryId == ParksCategory || categoryId.StartsWith(ParksCategory + ".", StringComparison.Ordinal))
            {
                return Park;
            }

            if (categoryId.StartsWith("education.", StringComparison.Ordinal)
                && categoryId != "education.daycare" && categoryId != "education.higher")
            {
                return School;
            }

            return null;
        }

        /// <summary>
        /// What a built road counts as: a road when the municipality built it
        /// (<paramref name="municipal"/>) and it has traffic lanes
        /// (<paramref name="driving"/>), else nothing.
        /// </summary>
        public static string ForRoad(bool driving, bool municipal) => driving && municipal ? Road : null;
    }

    /// <summary>A utility whose outages politics hears about.</summary>
    public enum OutageKind : byte
    {
        /// <summary>Buildings dark: tripped lines or rolling blackouts.</summary>
        Power,

        /// <summary>Buildings with too little water or none.</summary>
        Water,
    }

    // Outages reported from the real city (issue #316). The utility system
    // tells politics after every solve how many buildings are without power
    // or water; an outage that leaves at least OutageScandalBp of the city's
    // buildings without for OutageGraceDays becomes a scandal for the mayor's
    // party (FailureKind.Outage), once per outage and at most once per
    // OutageCooldownDays for each utility. Saved (layout version 3).
    public sealed partial class PoliticsWorld
    {
        /// <summary>Share of the city's buildings an outage must leave without, basis points, before it counts.</summary>
        public const int OutageScandalBp = 1_000;

        /// <summary>Whole days a serious outage may last before it is a scandal (a trip fixed overnight is not).</summary>
        public const int OutageGraceDays = 2;

        /// <summary>Days after an outage scandal before the same utility can cause another.</summary>
        public const int OutageCooldownDays = 30;

        sealed class OutageWatch
        {
            /// <summary>The day the current serious outage began, or <see cref="long.MinValue"/> when there is none.</summary>
            public long StartDay = long.MinValue;

            /// <summary>The largest share of buildings it has left without, basis points.</summary>
            public int PeakBp;

            /// <summary>Whether this outage has already been a scandal.</summary>
            public bool Reported;

            /// <summary>The day of this utility's last outage scandal, or <see cref="long.MinValue"/>.</summary>
            public long LastScandalDay = long.MinValue;

            public bool Active => StartDay != long.MinValue;
        }

        readonly OutageWatch[] m_Outages = { new OutageWatch(), new OutageWatch() };

        /// <summary>Whether a serious outage of <paramref name="kind"/> is going on.</summary>
        public bool OutageOngoing(OutageKind kind) => Watch(kind).Active;

        /// <summary>The day the current serious outage of <paramref name="kind"/> began, or null.</summary>
        public long? OutageSince(OutageKind kind) => Watch(kind).Active ? Watch(kind).StartDay : (long?)null;

        /// <summary>
        /// The utility system's reading after a solve: <paramref name="affected"/>
        /// of the city's <paramref name="buildings"/> are without
        /// <paramref name="kind"/>. Call it as often as the network is solved;
        /// politics judges the outage on its own days.
        /// </summary>
        public void ReportOutage(OutageKind kind, int affected, int buildings)
        {
            OutageWatch w = Watch(kind);
            int bp = buildings <= 0 || affected <= 0 ? 0 : (int)Math.Min(10_000L, (long)affected * 10_000 / buildings);
            if (bp < OutageScandalBp)
            {
                // Over, or too small to matter: the next serious one starts afresh.
                w.StartDay = long.MinValue;
                w.PeakBp = 0;
                w.Reported = false;
                return;
            }

            if (!w.Active)
            {
                w.StartDay = Day;
                w.PeakBp = 0;
                w.Reported = false;
            }

            w.PeakBp = Math.Max(w.PeakBp, bp);
            JudgeOutage(kind);
        }

        /// <summary>Each day: outages that have gone on too long become scandals.</summary>
        void JudgeOutages()
        {
            JudgeOutage(OutageKind.Power);
            JudgeOutage(OutageKind.Water);
        }

        void JudgeOutage(OutageKind kind)
        {
            OutageWatch w = Watch(kind);
            if (!m_Started || !w.Active || w.Reported || Day - w.StartDay < OutageGraceDays)
            {
                return;
            }

            if (w.LastScandalDay != long.MinValue && Day - w.LastScandalDay < OutageCooldownDays)
            {
                return;
            }

            w.Reported = true;
            w.LastScandalDay = Day;
            object subject = kind == OutageKind.Power ? new LocalText("the blackout") : new LocalText("the water outage");
            ReportFailure(FailureKind.Outage, subject, 10_000, 10_000 - w.PeakBp);
        }

        OutageWatch Watch(OutageKind kind) => m_Outages[kind == OutageKind.Water ? 1 : 0];

        void WriteOutages(BinaryWriter o)
        {
            o.Write(m_Outages.Length);
            foreach (OutageWatch w in m_Outages)
            {
                o.Write(w.StartDay);
                o.Write(w.PeakBp);
                o.Write(w.Reported);
                o.Write(w.LastScandalDay);
            }
        }

        void ReadOutages(BinaryReader i)
        {
            int count = i.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                var w = new OutageWatch { StartDay = i.ReadInt64(), PeakBp = i.ReadInt32(), Reported = i.ReadBoolean(), LastScandalDay = i.ReadInt64() };
                if (k < m_Outages.Length)
                {
                    m_Outages[k] = w;
                }
            }
        }
    }
}
