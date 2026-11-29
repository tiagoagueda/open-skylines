using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Districts
{
    /// <summary>What districts are compared by.</summary>
    public enum DistrictMeasure : byte
    {
        Residents,
        Happiness,
        Crime,
        LandValue,
        Coverage,
    }

    /// <summary>One district beside the others. A figure there is nothing to measure it by is <see cref="double.NaN"/>.</summary>
    public sealed class DistrictRow
    {
        /// <summary>The district's number; <see cref="DistrictSet.None"/> for the whole municipality.</summary>
        public byte Id;

        /// <summary>The players' own name for it.</summary>
        public string Name;

        public int Residents;

        /// <summary>The households' average satisfaction, 0 to 100.</summary>
        public double Happiness = double.NaN;

        /// <summary>The crime index where its residents live, 0 to 100, a resident each.</summary>
        public double Crime = double.NaN;

        /// <summary>The average land value where its buildings stand, money per m².</summary>
        public double LandValue = double.NaN;

        /// <summary>The share of households served, 0 to 1, averaged over the services the city provides.</summary>
        public double Coverage = double.NaN;

        /// <summary>The share served per service (by the order given to <see cref="DistrictComparison.AddService"/>), NaN where not counted.</summary>
        public double[] ByService = Array.Empty<double>();

        public double this[DistrictMeasure measure] => measure switch
        {
            DistrictMeasure.Residents => Residents,
            DistrictMeasure.Happiness => Happiness,
            DistrictMeasure.Crime => Crime,
            DistrictMeasure.LandValue => LandValue,
            _ => Coverage,
        };
    }

    /// <summary>
    /// Districts side by side (issue #671): residents, happiness, crime, land
    /// value and service coverage. The caller reads the city and adds what it
    /// finds, each counted where it stands; this only adds up and ranks.
    /// Unity-free.
    /// </summary>
    public sealed class DistrictComparison
    {
        sealed class Sums
        {
            public int Residents, Households, Places;
            public double Satisfaction, Crime, LandValue;

            /// <summary>Households looked at and served, by service.</summary>
            public long[] Asked, Served;
        }

        readonly Sums[] m_ByValue = new Sums[256];
        readonly Sums m_All;
        readonly int m_Services;

        public DistrictComparison(int services)
        {
            m_Services = Math.Max(0, services);
            m_All = NewSums();
        }

        Sums NewSums() => new Sums { Asked = new long[m_Services], Served = new long[m_Services] };

        Sums Of(byte district) => m_ByValue[district] ??= NewSums();

        /// <summary>A household where it lives: its people, its satisfaction (0 to 100) and the crime index there.</summary>
        public void AddHousehold(byte district, int people, int satisfaction, float crime)
        {
            Add(Of(district), people, satisfaction, crime);
            Add(m_All, people, satisfaction, crime);
        }

        static void Add(Sums s, int people, int satisfaction, float crime)
        {
            s.Households++;
            s.Residents += people;
            s.Satisfaction += satisfaction;
            s.Crime += (double)crime * people;
        }

        /// <summary>The land value where a building stands; nothing where there is no building land (0).</summary>
        public void AddLandValue(byte district, float value)
        {
            if (!(value > 0f)) return;
            Sums s = Of(district);
            s.Places++;
            s.LandValue += value;
            m_All.Places++;
            m_All.LandValue += value;
        }

        /// <summary>Households of one home, and whether service number <paramref name="service"/> reaches them.</summary>
        public void AddService(byte district, int service, int households, bool served)
        {
            if (service < 0 || service >= m_Services || households <= 0) return;
            Sums s = Of(district);
            s.Asked[service] += households;
            m_All.Asked[service] += households;
            if (!served) return;
            s.Served[service] += households;
            m_All.Served[service] += households;
        }

        /// <summary>
        /// Whether a service counts towards coverage: it reaches some home in
        /// the city. One nobody has built, or one that serves the city as a
        /// whole rather than homes, would only lower every district alike.
        /// </summary>
        public bool Counts(int service) => service >= 0 && service < m_Services && m_All.Served[service] > 0;

        /// <summary>A district's row.</summary>
        public DistrictRow Row(byte district, string name) => Row(m_ByValue[district] ?? NewSums(), district, name);

        /// <summary>The whole municipality's, the land in no district included.</summary>
        public DistrictRow Total(string name) => Row(m_All, DistrictSet.None, name);

        DistrictRow Row(Sums s, byte id, string name)
        {
            var row = new DistrictRow { Id = id, Name = name, Residents = s.Residents, ByService = new double[m_Services] };
            if (s.Households > 0) row.Happiness = s.Satisfaction / s.Households;
            if (s.Residents > 0) row.Crime = s.Crime / s.Residents;
            if (s.Places > 0) row.LandValue = s.LandValue / s.Places;
            double sum = 0;
            int counted = 0;
            for (int i = 0; i < m_Services; i++)
            {
                row.ByService[i] = double.NaN;
                if (!Counts(i) || s.Asked[i] == 0) continue;
                row.ByService[i] = s.Served[i] / (double)s.Asked[i];
                sum += row.ByService[i];
                counted++;
            }

            if (counted > 0) row.Coverage = sum / counted;
            return row;
        }

        /// <summary>Whether less is better.</summary>
        public static bool LowerIsBetter(DistrictMeasure measure) => measure == DistrictMeasure.Crime;

        /// <summary>
        /// Orders the rows by a measure, the best first (most residents; least
        /// crime); rows without the figure last, ties by name.
        /// </summary>
        public static void Sort(List<DistrictRow> rows, DistrictMeasure by)
        {
            int sign = LowerIsBetter(by) ? 1 : -1;
            rows.Sort((a, b) =>
            {
                double x = a[by], y = b[by];
                if (double.IsNaN(x) != double.IsNaN(y)) return double.IsNaN(x) ? 1 : -1;
                int order = double.IsNaN(x) ? 0 : sign * x.CompareTo(y);
                if (order != 0) return order;
                order = string.CompareOrdinal(a.Name, b.Name);
                return order != 0 ? order : a.Id.CompareTo(b.Id);
            });
        }

        /// <summary>
        /// The best and worst districts of a measure, by number. Neither
        /// (<see cref="DistrictSet.None"/>) for residents, which are not better
        /// by being more, with fewer than two figures, or when all are alike.
        /// </summary>
        public static (byte best, byte worst) Extremes(IReadOnlyList<DistrictRow> rows, DistrictMeasure measure)
        {
            if (measure == DistrictMeasure.Residents) return (DistrictSet.None, DistrictSet.None);
            DistrictRow low = null, high = null;
            foreach (DistrictRow r in rows)
            {
                double v = r[measure];
                if (double.IsNaN(v)) continue;
                if (low == null || v < low[measure]) low = r;
                if (high == null || v > high[measure]) high = r;
            }

            if (low == null || low[measure] == high[measure]) return (DistrictSet.None, DistrictSet.None);
            return LowerIsBetter(measure) ? (low.Id, high.Id) : (high.Id, low.Id);
        }
    }
}
