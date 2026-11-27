using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// The numbers of the justice model (issue #286, docs/design/SERVICES.md
    /// "Courts and prisons"). Constants for now; a ruleset could set them.
    /// </summary>
    public static class JusticeRules
    {
        /// <summary>Cases reaching the courts each month per 10 000 residents from the rest of the justice system (the state's police, complaints), whatever the city's own police do.</summary>
        public const int BaselineCasesPer10k = 3;

        /// <summary>Without a courthouse in the city, the district court elsewhere hears this many of the city's cases a month per 10 000 residents (at least one).</summary>
        public const int StandInCourtCasesPer10k = 4;

        /// <summary>Without a prison in the city, the state's prisons elsewhere hold this many of its prisoners per 10 000 residents (at least ten).</summary>
        public const int StandInPrisonPlacesPer10k = 12;

        /// <summary>Per cent of the cases heard that end in a prison sentence; the rest are acquittals, fines and suspended sentences.</summary>
        public const int CustodialPercent = 20;

        /// <summary>Prison sentences, in months, and the per cent of custodial sentences of each length.</summary>
        public static readonly int[] SentenceMonths = { 6, 12, 24, 60 };

        public static readonly int[] SentencePercent = { 40, 30, 20, 10 };

        /// <summary>Prisons take prisoners up to this per cent of their places; beyond it a prison sentence is suspended.</summary>
        public const int MaxOccupancyPercent = 150;

        /// <summary>A backlog this many months long (in tenths) costs no deterrence.</summary>
        public const int BacklogGraceTenths = 30;

        /// <summary>Deterrence points lost per month of backlog beyond the grace.</summary>
        public const int BacklogPointsPerMonth = 6;

        public const int MaxBacklogPenalty = 50;

        /// <summary>Overcrowding costs one point per two per cent of occupancy over 100 %, so at most 25 at <see cref="MaxOccupancyPercent"/>.</summary>
        public const int MaxOvercrowdingPenalty = 25;

        /// <summary>Points lost when every prison sentence of the month was suspended for want of places.</summary>
        public const int MaxSuspendedPenalty = 25;
    }

    /// <summary>The courts' and prisons' capacity for one month: the city's buildings, or the state's stand-in elsewhere when it has none.</summary>
    public struct JusticeCapacity
    {
        /// <summary>Cases heard a month.</summary>
        public int CourtCases;

        /// <summary>Prison places.</summary>
        public int PrisonPlaces;

        /// <summary>No courthouse in the city: the district court elsewhere hears its cases.</summary>
        public bool CourtStandIn;

        /// <summary>No prison in the city: the state's prisons elsewhere hold its prisoners.</summary>
        public bool PrisonStandIn;

        /// <summary>
        /// The capacity of <paramref name="points"/>: every open court
        /// (<see cref="ServiceDemand.Cases"/>) and prison
        /// (<see cref="ServiceDemand.Inmates"/>) at its capacity times its
        /// staffing. A city with no building of a kind at all (open or
        /// closed) uses the stand-in; one whose buildings are closed or
        /// unstaffed has none.
        /// </summary>
        public static JusticeCapacity Of(ServiceRegistry registry, IReadOnlyList<ServicePoint> points, int residents)
        {
            var c = new JusticeCapacity();
            bool courts = false, prisons = false;
            foreach (ServicePoint p in points ?? Array.Empty<ServicePoint>())
            {
                ServiceType t = registry?.Find(p.TypeKey);
                if (t == null) continue;
                if (t.Demand == ServiceDemand.Cases)
                {
                    courts = true;
                    c.CourtCases += Room(t, p);
                }
                else if (t.Demand == ServiceDemand.Inmates)
                {
                    prisons = true;
                    c.PrisonPlaces += Room(t, p);
                }
            }

            long r = Math.Max(0, residents);
            if (!courts)
            {
                c.CourtStandIn = true;
                c.CourtCases = (int)Math.Max(1, r * JusticeRules.StandInCourtCasesPer10k / 10_000);
            }

            if (!prisons)
            {
                c.PrisonStandIn = true;
                c.PrisonPlaces = (int)Math.Max(10, r * JusticeRules.StandInPrisonPlacesPer10k / 10_000);
            }

            return c;
        }

        /// <summary>A building's room: its capacity times its staffing, nothing while closed.</summary>
        public static int Room(ServiceType type, in ServicePoint p) =>
            p.Open && type != null ? (int)((long)type.Capacity * Math.Max(0, Math.Min(10_000, p.StaffingBp)) / 10_000) : 0;
    }

    /// <summary>What the justice system did in the last month.</summary>
    public struct JusticeMonth
    {
        public int Filed;
        public int Heard;

        /// <summary>Prison sentences handed down.</summary>
        public int Sentenced;

        /// <summary>Of <see cref="Sentenced"/>, those suspended because the prisons were full.</summary>
        public int Suspended;

        public int Released;
        public int CourtCases;
        public int PrisonPlaces;
        public bool CourtStandIn;
        public bool PrisonStandIn;
    }

    /// <summary>
    /// The path from arrest to sentence (issue #286), city-wide and
    /// deterministic: cases are filed (<see cref="FileCases"/>: arrests by the
    /// police, #285; crimes brought to court, #287; and a baseline from the
    /// rest of the justice system) into the courts' backlog; each month the
    /// courts hear as many as their capacity allows, a share of them end in
    /// prison sentences of fixed lengths, and the prisons take the convicts
    /// up to <see cref="JusticeRules.MaxOccupancyPercent"/> of their places
    /// (beyond it the sentence is suspended). A long backlog, overcrowded
    /// prisons and suspended sentences lower <see cref="Deterrence"/>, which
    /// crime reads. Prisoners are counts, not people taken out of households.
    /// Integer arithmetic with carried remainders, so the same everywhere.
    /// </summary>
    public sealed class JusticeLedger
    {
        /// <summary>Months run so far: release dates count from it.</summary>
        public int Month { get; private set; }

        /// <summary>Cases waiting to be heard.</summary>
        public int Backlog { get; private set; }

        /// <summary>Prisoners serving sentences now.</summary>
        public int Inmates { get; private set; }

        /// <summary>
        /// 0 to 100: how sure and swift punishment is. 100 when cases are heard
        /// within three months, the prisons are within their places and no
        /// sentence is suspended; crime (#287) treats 100 as the norm and
        /// lower values as more crime. Recomputed every month.
        /// </summary>
        public int Deterrence { get; private set; } = 100;

        /// <summary>The last month, for the UI and advisors.</summary>
        public JusticeMonth Last;

        public long TotalFiled { get; private set; }
        public long TotalHeard { get; private set; }
        public long TotalImprisoned { get; private set; }
        public long TotalSuspended { get; private set; }

        int m_FiledThisMonth;
        int m_BaselineCarry;
        int m_CustodyCarry;

        // Release month -> prisoners released then. Sorted, so saves and releases go in order.
        readonly SortedDictionary<int, int> m_Releases = new SortedDictionary<int, int>();

        /// <summary>Changes whenever cases are filed or a month is run.</summary>
        public int Version { get; private set; }

        /// <summary>
        /// Files <paramref name="cases"/> cases with the courts: the one way
        /// into the justice system. The police (#285) call it for arrests, crime
        /// (#287) for offences brought to court. Negative counts are ignored.
        /// </summary>
        public void FileCases(int cases)
        {
            if (cases <= 0) return;
            Backlog = (int)Math.Min(int.MaxValue, (long)Backlog + cases);
            m_FiledThisMonth = (int)Math.Min(int.MaxValue, (long)m_FiledThisMonth + cases);
            TotalFiled += cases;
            Version++;
        }

        /// <summary>The backlog in months of the courts' capacity, in tenths (999 when the courts hear nothing).</summary>
        public int BacklogMonthsTenths => BacklogTenths(Backlog, Last.CourtCases);

        /// <summary>Prisoners over places, per cent.</summary>
        public int OccupancyPercent => Occupancy(Inmates, Last.PrisonPlaces);

        /// <summary>
        /// One month of justice: the baseline cases are filed, the courts hear
        /// what they can, prisoners whose sentence is over go free, the new
        /// convicts go to prison while there is room, and deterrence is reckoned.
        /// </summary>
        public JusticeMonth RunMonth(JusticeCapacity capacity, int residents)
        {
            long baseline = (long)Math.Max(0, residents) * JusticeRules.BaselineCasesPer10k + m_BaselineCarry;
            m_BaselineCarry = (int)(baseline % 10_000);
            FileCases((int)(baseline / 10_000));

            var m = new JusticeMonth
            {
                Filed = m_FiledThisMonth,
                CourtCases = Math.Max(0, capacity.CourtCases),
                PrisonPlaces = Math.Max(0, capacity.PrisonPlaces),
                CourtStandIn = capacity.CourtStandIn,
                PrisonStandIn = capacity.PrisonStandIn,
            };
            m_FiledThisMonth = 0;

            m.Heard = Math.Min(Backlog, m.CourtCases);
            Backlog -= m.Heard;
            TotalHeard += m.Heard;

            long custody = (long)m.Heard * JusticeRules.CustodialPercent + m_CustodyCarry;
            m_CustodyCarry = (int)(custody % 100);
            m.Sentenced = (int)(custody / 100);

            while (m_Releases.Count > 0)
            {
                int first = FirstKey();
                if (first > Month) break;
                m.Released += m_Releases[first];
                m_Releases.Remove(first);
            }

            Inmates -= m.Released;

            long room = (long)m.PrisonPlaces * JusticeRules.MaxOccupancyPercent / 100 - Inmates;
            int admitted = (int)Math.Max(0, Math.Min(m.Sentenced, room));
            m.Suspended = m.Sentenced - admitted;
            Admit(admitted);
            TotalImprisoned += admitted;
            TotalSuspended += m.Suspended;

            Deterrence = DeterrenceOf(Backlog, m.CourtCases, Inmates, m.PrisonPlaces, m.Sentenced, m.Suspended);
            Last = m;
            Month++;
            Version++;
            return m;
        }

        void Admit(int count)
        {
            if (count <= 0) return;
            int[] months = JusticeRules.SentenceMonths;
            int[] shares = JusticeRules.SentencePercent;
            int given = 0;
            for (int i = months.Length - 1; i >= 0; i--)
            {
                // Longest first takes its floor; the shortest takes what is left, so short sentences get the rounding.
                int n = i == 0 ? count - given : count * shares[i] / 100;
                if (n <= 0) continue;
                int release = Month + months[i];
                m_Releases[release] = (m_Releases.TryGetValue(release, out int had) ? had : 0) + n;
                given += n;
            }

            Inmates += count;
        }

        int FirstKey()
        {
            foreach (int k in m_Releases.Keys) return k;
            return int.MaxValue;
        }

        /// <summary>The backlog in tenths of months of capacity.</summary>
        public static int BacklogTenths(int backlog, int casesPerMonth)
        {
            if (backlog <= 0) return 0;
            if (casesPerMonth <= 0) return 999;
            return (int)Math.Min(999, (long)backlog * 10 / casesPerMonth);
        }

        public static int Occupancy(int inmates, int places)
        {
            if (inmates <= 0) return 0;
            if (places <= 0) return 999;
            return (int)Math.Min(999, (long)inmates * 100 / places);
        }

        /// <summary>Deterrence, 0 to 100, from the backlog, the prisons' occupancy and the share of prison sentences suspended.</summary>
        public static int DeterrenceOf(int backlog, int casesPerMonth, int inmates, int places, int sentenced, int suspended)
        {
            int tenths = BacklogTenths(backlog, casesPerMonth);
            int backlogPenalty = Math.Min(JusticeRules.MaxBacklogPenalty,
                Math.Max(0, (tenths - JusticeRules.BacklogGraceTenths) * JusticeRules.BacklogPointsPerMonth / 10));
            int crowdPenalty = Math.Min(JusticeRules.MaxOvercrowdingPenalty, Math.Max(0, (Occupancy(inmates, places) - 100) / 2));
            int suspendedPenalty = sentenced > 0 ? (int)((long)Math.Max(0, suspended) * JusticeRules.MaxSuspendedPenalty / sentenced) : 0;
            return Math.Max(0, 100 - backlogPenalty - crowdPenalty - suspendedPenalty);
        }

        /// <summary>
        /// Shares <paramref name="total"/> out between buildings by their room,
        /// proportionally, the remainder one each to the first in order (for
        /// the buildings' <c>Load</c>: cases heard, prisoners held).
        /// </summary>
        public static int[] ShareOut(int total, IReadOnlyList<int> rooms)
        {
            var shares = new int[rooms.Count];
            long sum = 0;
            foreach (int r in rooms) sum += Math.Max(0, r);
            if (total <= 0 || sum <= 0) return shares;
            int given = 0;
            for (int i = 0; i < rooms.Count; i++)
            {
                shares[i] = (int)((long)total * Math.Max(0, rooms[i]) / sum);
                given += shares[i];
            }

            for (int i = 0; given < total && rooms.Count > 0; i = (i + 1) % rooms.Count)
            {
                if (rooms[i] <= 0) continue;
                shares[i]++;
                given++;
            }

            return shares;
        }

        public const int SaveVersion = 1;

        public void Write(BinaryWriter w)
        {
            w.Write(SaveVersion);
            w.Write(Month);
            w.Write(Backlog);
            w.Write(Inmates);
            w.Write(Deterrence);
            w.Write(m_FiledThisMonth);
            w.Write(m_BaselineCarry);
            w.Write(m_CustodyCarry);
            w.Write(TotalFiled);
            w.Write(TotalHeard);
            w.Write(TotalImprisoned);
            w.Write(TotalSuspended);
            w.Write(Last.Filed);
            w.Write(Last.Heard);
            w.Write(Last.Sentenced);
            w.Write(Last.Suspended);
            w.Write(Last.Released);
            w.Write(Last.CourtCases);
            w.Write(Last.PrisonPlaces);
            w.Write(Last.CourtStandIn);
            w.Write(Last.PrisonStandIn);
            w.Write(m_Releases.Count);
            foreach (KeyValuePair<int, int> kv in m_Releases)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }
        }

        public static JusticeLedger Read(BinaryReader r)
        {
            int version = r.ReadInt32();
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"justice: unknown version {version}");
            var j = new JusticeLedger
            {
                Month = r.ReadInt32(),
                Backlog = r.ReadInt32(),
                Inmates = r.ReadInt32(),
                Deterrence = r.ReadInt32(),
                m_FiledThisMonth = r.ReadInt32(),
                m_BaselineCarry = r.ReadInt32(),
                m_CustodyCarry = r.ReadInt32(),
                TotalFiled = r.ReadInt64(),
                TotalHeard = r.ReadInt64(),
                TotalImprisoned = r.ReadInt64(),
                TotalSuspended = r.ReadInt64(),
            };
            j.Last = new JusticeMonth
            {
                Filed = r.ReadInt32(),
                Heard = r.ReadInt32(),
                Sentenced = r.ReadInt32(),
                Suspended = r.ReadInt32(),
                Released = r.ReadInt32(),
                CourtCases = r.ReadInt32(),
                PrisonPlaces = r.ReadInt32(),
                CourtStandIn = r.ReadBoolean(),
                PrisonStandIn = r.ReadBoolean(),
            };
            int n = r.ReadInt32();
            if (n < 0 || n > 1_000_000) throw new InvalidDataException("justice: bad release count");
            for (int i = 0; i < n; i++)
            {
                int month = r.ReadInt32();
                j.m_Releases[month] = r.ReadInt32();
            }

            return j;
        }
    }
}
