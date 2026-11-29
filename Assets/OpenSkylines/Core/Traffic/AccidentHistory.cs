using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>One road incident remembered for the accident blackspots: where, what and how bad.</summary>
    public readonly struct AccidentRecord
    {
        public readonly float X, Z;
        public readonly RoadIncidentKind Kind;
        public readonly RoadIncidentSeverity Severity;

        /// <summary>The movement-clock tick it happened at.</summary>
        public readonly ulong Tick;

        public AccidentRecord(float x, float z, RoadIncidentKind kind, RoadIncidentSeverity severity, ulong tick)
        {
            X = x;
            Z = z;
            Kind = kind;
            Severity = severity;
            Tick = tick;
        }
    }

    /// <summary>A place where one or more incidents happened close together.</summary>
    public struct AccidentSpot
    {
        /// <summary>The mean of where its incidents happened, world X/Z.</summary>
        public float X, Z;

        /// <summary>All its incidents; of them the crashes and the stalls in flood water.</summary>
        public int Count, Crashes, FloodStalls;

        /// <summary>Of the crashes, those that hurt or killed someone, and those that killed.</summary>
        public int WithInjuries, Fatal;
    }

    /// <summary>How much of a blackspot a place is.</summary>
    public enum AccidentSpotLevel : byte
    {
        /// <summary>One incident: it can happen anywhere.</summary>
        Once = 0,

        /// <summary>Two or three: worth a look.</summary>
        Repeated = 1,

        /// <summary>Four or more: a blackspot.</summary>
        Blackspot = 2,
    }

    /// <summary>
    /// The last <see cref="Capacity"/> road incidents (issue #683,
    /// docs/design/DISASTERS.md "Accident blackspots"): what the incident model
    /// (<see cref="RoadIncidentLog"/>) has done and where, kept after the
    /// vehicles are gone. The oldest make way for new ones, so a street made
    /// safer fades from the map in time. Saved with the incidents.
    /// </summary>
    public sealed class AccidentHistory
    {
        public const int Capacity = 2000;

        /// <summary>Incidents this close to a spot's first one belong to it, metres: a junction and its approaches.</summary>
        public const float SpotRadius = 40f;

        public const int RepeatedFrom = 2, BlackspotFrom = 4;

        readonly Queue<AccidentRecord> m_Records = new Queue<AccidentRecord>();

        /// <summary>Changes with every incident added.</summary>
        public uint Revision { get; private set; }

        public int Count => m_Records.Count;

        /// <summary>The incidents remembered, oldest first.</summary>
        public IEnumerable<AccidentRecord> Records => m_Records;

        public void Add(in AccidentRecord record)
        {
            while (m_Records.Count >= Capacity) m_Records.Dequeue();
            m_Records.Enqueue(record);
            Revision++;
        }

        public static AccidentSpotLevel LevelOf(int count) =>
            count >= BlackspotFrom ? AccidentSpotLevel.Blackspot : count >= RepeatedFrom ? AccidentSpotLevel.Repeated : AccidentSpotLevel.Once;

        /// <summary>
        /// The places the incidents happened at: each, oldest first, joins the
        /// first spot begun within <see cref="SpotRadius"/> of it, or begins
        /// one. The worst come first: by count, then deaths, then injuries,
        /// then the order they began.
        /// </summary>
        public List<AccidentSpot> Spots()
        {
            var anchors = new List<(float x, float z)>();
            var spots = new List<AccidentSpot>();
            var byCell = new Dictionary<(int, int), List<int>>();
            var sums = new List<(double x, double z)>();
            foreach (AccidentRecord r in m_Records)
            {
                int cx = (int)Math.Floor(r.X / SpotRadius), cz = (int)Math.Floor(r.Z / SpotRadius);
                int found = -1;
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!byCell.TryGetValue((cx + dx, cz + dz), out List<int> near)) continue;
                        foreach (int i in near)
                        {
                            float ax = anchors[i].x - r.X, az = anchors[i].z - r.Z;
                            if (ax * ax + az * az <= SpotRadius * SpotRadius && (found < 0 || i < found)) found = i;
                        }
                    }
                }

                if (found < 0)
                {
                    found = spots.Count;
                    anchors.Add((r.X, r.Z));
                    spots.Add(default);
                    sums.Add((0, 0));
                    if (!byCell.TryGetValue((cx, cz), out List<int> cell)) byCell[(cx, cz)] = cell = new List<int>();
                    cell.Add(found);
                }

                AccidentSpot spot = spots[found];
                spot.Count++;
                if (r.Kind == RoadIncidentKind.Crash)
                {
                    spot.Crashes++;
                    if (r.Severity >= RoadIncidentSeverity.Injury) spot.WithInjuries++;
                    if (r.Severity == RoadIncidentSeverity.Fatal) spot.Fatal++;
                }
                else
                {
                    spot.FloodStalls++;
                }

                sums[found] = (sums[found].x + r.X, sums[found].z + r.Z);
                spot.X = (float)(sums[found].x / spot.Count);
                spot.Z = (float)(sums[found].z / spot.Count);
                spots[found] = spot;
            }

            var order = new List<int>(spots.Count);
            for (int i = 0; i < spots.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                AccidentSpot p = spots[a], q = spots[b];
                int by = q.Count.CompareTo(p.Count);
                if (by == 0) by = q.Fatal.CompareTo(p.Fatal);
                if (by == 0) by = q.WithInjuries.CompareTo(p.WithInjuries);
                return by != 0 ? by : a.CompareTo(b);
            });

            var sorted = new List<AccidentSpot>(spots.Count);
            foreach (int i in order) sorted.Add(spots[i]);
            return sorted;
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(m_Records.Count);
            foreach (AccidentRecord r in m_Records)
            {
                w.Write(r.X);
                w.Write(r.Z);
                w.Write((byte)r.Kind);
                w.Write((byte)r.Severity);
                w.Write(r.Tick);
            }
        }

        internal void Read(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > Capacity) throw new InvalidDataException("The road incidents' history is damaged.");
            m_Records.Clear();
            for (int k = 0; k < n; k++)
            {
                float x = r.ReadSingle(), z = r.ReadSingle();
                var kind = (RoadIncidentKind)r.ReadByte();
                var severity = (RoadIncidentSeverity)r.ReadByte();
                ulong tick = r.ReadUInt64();
                if (kind > RoadIncidentKind.FloodStall || severity > RoadIncidentSeverity.Fatal) throw new InvalidDataException("A past road incident is damaged.");
                m_Records.Enqueue(new AccidentRecord(x, z, kind, severity, tick));
            }

            Revision++;
        }
    }
}
