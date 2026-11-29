using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Services
{
    /// <summary>One emergency call as it was answered, or given up on (issue #741).</summary>
    public struct ResponseSample
    {
        /// <summary>Where the call was, map metres.</summary>
        public float X;
        public float Z;

        /// <summary>Seconds from the call to the first vehicle there (movement clock); <see cref="ResponseLog.NeverCame"/> when none came.</summary>
        public int Seconds;

        /// <summary>The service category called.</summary>
        public string Category;

        public bool Answered => Seconds >= 0;
    }

    /// <summary>
    /// The city's latest emergency calls, where each was and how long the first
    /// vehicle took (issue #741, docs/design/SERVICES.md "Response times").
    /// Places are kept, not districts, so districts drawn or redrawn later
    /// count the same calls. The <see cref="ServiceDispatcher"/> fills it and
    /// saves it with its own state.
    /// </summary>
    public sealed class ResponseLog
    {
        /// <summary>The most calls kept; older ones are forgotten.</summary>
        public const int Kept = 2000;

        /// <summary><see cref="ResponseSample.Seconds"/> of a call no vehicle came to (no fleet, or none free in time).</summary>
        public const int NeverCame = -1;

        readonly Queue<ResponseSample> m_Samples = new Queue<ResponseSample>();

        /// <summary>The calls kept, oldest first.</summary>
        public IEnumerable<ResponseSample> Samples => m_Samples;

        public int Count => m_Samples.Count;

        /// <summary>Goes up whenever a call is added or the log is replaced, for caches. Not saved.</summary>
        public int Revision { get; private set; }

        public void Add(float x, float z, int seconds, string category)
        {
            m_Samples.Enqueue(new ResponseSample { X = x, Z = z, Seconds = Math.Max(NeverCame, seconds), Category = category ?? string.Empty });
            while (m_Samples.Count > Kept) m_Samples.Dequeue();
            Revision++;
        }

        public void Clear()
        {
            m_Samples.Clear();
            Revision++;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(m_Samples.Count);
            foreach (ResponseSample s in m_Samples)
            {
                w.Write(s.X);
                w.Write(s.Z);
                w.Write(s.Seconds);
                w.Write(s.Category);
            }
        }

        public void Read(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > Kept) throw new InvalidDataException($"response log: {n} calls, at most {Kept}");
            Clear();
            for (int i = 0; i < n; i++)
            {
                m_Samples.Enqueue(new ResponseSample { X = r.ReadSingle(), Z = r.ReadSingle(), Seconds = r.ReadInt32(), Category = r.ReadString() });
            }
        }
    }

    /// <summary>The response times of some calls added up.</summary>
    public struct ResponseFigures
    {
        public int Answered;
        public int Unanswered;
        public long TotalSeconds;
        public int SlowestSeconds;

        public int Calls => Answered + Unanswered;

        /// <summary>The mean of the answered calls, seconds; 0 when none was answered.</summary>
        public double MeanSeconds => Answered == 0 ? 0.0 : TotalSeconds / (double)Answered;

        public double MeanMinutes => MeanSeconds / 60.0;

        public void Add(int seconds)
        {
            if (seconds < 0)
            {
                Unanswered++;
                return;
            }

            Answered++;
            TotalSeconds += seconds;
            SlowestSeconds = Math.Max(SlowestSeconds, seconds);
        }
    }

    /// <summary>
    /// Response times by district and by service (issue #741): each call counts
    /// in the district its place is in (0 for land in none), under its service
    /// category, and in the totals of both.
    /// </summary>
    public sealed class ResponseReport
    {
        readonly Dictionary<(int district, string category), ResponseFigures> m_Figures = new Dictionary<(int, string), ResponseFigures>();
        readonly SortedSet<string> m_Categories = new SortedSet<string>(StringComparer.Ordinal);
        readonly SortedSet<int> m_Districts = new SortedSet<int>();

        /// <summary>Stands for every district, and for every service (as a null category).</summary>
        public const int Everywhere = -1;

        /// <summary>The services called, by id.</summary>
        public IEnumerable<string> Categories => m_Categories;

        /// <summary>The district numbers calls were in, rising; 0 is land in no district.</summary>
        public IEnumerable<int> Districts => m_Districts;

        /// <summary>The figures of a district (or <see cref="Everywhere"/>) and a service (or null for all).</summary>
        public ResponseFigures Of(int district, string category = null) =>
            m_Figures.TryGetValue((district, category ?? string.Empty), out ResponseFigures f) ? f : default;

        /// <param name="districtAt">The district number at a place; null: every call is in none.</param>
        public static ResponseReport Of(IEnumerable<ResponseSample> samples, Func<float, float, int> districtAt)
        {
            var report = new ResponseReport();
            if (samples == null) return report;
            foreach (ResponseSample s in samples)
            {
                int district = districtAt?.Invoke(s.X, s.Z) ?? 0;
                string category = s.Category ?? string.Empty;
                report.m_Categories.Add(category);
                report.m_Districts.Add(district);
                report.Add(district, category, s.Seconds);
                report.Add(district, string.Empty, s.Seconds);
                report.Add(Everywhere, category, s.Seconds);
                report.Add(Everywhere, string.Empty, s.Seconds);
            }

            return report;
        }

        void Add(int district, string category, int seconds)
        {
            m_Figures.TryGetValue((district, category), out ResponseFigures f);
            f.Add(seconds);
            m_Figures[(district, category)] = f;
        }
    }
}
