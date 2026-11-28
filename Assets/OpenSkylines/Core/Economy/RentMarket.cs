using System;
using System.IO;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// The city's rent and price levels (issue #273; docs/design/LAND.md, "Rents
    /// and prices"). Every rent is a base for its size or floor area on an
    /// ordinary plot, scaled by what the plot is worth (land value, issue #109),
    /// by the building's quality (its condition, issue #269) and by the
    /// segment's market index, which follows demand: once a month it moves
    /// towards scarcity when few homes or premises stand empty and down when
    /// many do, a little at a time and not at all near the natural vacancy
    /// (rents are sticky). Prices for sales are the rent times a number of
    /// months. Integer arithmetic only, so deterministic; the indices are
    /// saved (<see cref="Write"/>).
    ///
    /// <para>Asking rents and prices for one home or one premises come from
    /// <see cref="Rent"/> and <see cref="Price"/>: the housing market and the
    /// firm sites use them, and so can owners (issue #274) and home sales
    /// (issue #275).</para>
    /// </summary>
    public sealed class RentMarket
    {
        /// <summary>Segments, numbered as <c>Core.Zoning.BuildingUse</c>: homes, shops, offices, industry, farming.</summary>
        public const int Housing = 0, Shops = 1, Offices = 2, Industry = 3, Farming = 4;

        public const int SegmentCount = 5;

        /// <summary>An index of 1000 is the base rents (a new game, or a save from before rents moved).</summary>
        public const int Neutral = 1000;

        /// <summary>How low and how high an index can go, thousandths.</summary>
        public const int MinIndex = 500, MaxIndex = 3000;

        /// <summary>The most an index moves in a month, thousandths of itself (2 %).</summary>
        public const int MaxStepPermille = 20;

        /// <summary>No change while the vacancy is this close to the natural one, thousandths (stickiness).</summary>
        public const int DeadBandPermille = 10;

        /// <summary>The share of homes or floor area that stands empty in a balanced market, thousandths, by segment.</summary>
        public static readonly int[] NaturalVacancyPermille = { 50, 80, 80, 100, 100 };

        /// <summary>Price for a sale in months of rent, by segment (homes about 17 years' rent, a gross yield near 6 %).</summary>
        public static readonly int[] PriceMonths = { 200, 125, 150, 150, 200 };

        readonly int[] m_Index = new int[SegmentCount];
        readonly int[] m_Vacancy = new int[SegmentCount];

        public RentMarket() => Reset();

        /// <summary>Changes whenever an index moves or is loaded, for caches of rents.</summary>
        public uint Revision { get; private set; }

        /// <summary>Back to base rents and unknown vacancy.</summary>
        public void Reset()
        {
            for (int s = 0; s < SegmentCount; s++)
            {
                m_Index[s] = Neutral;
                m_Vacancy[s] = -1;
            }

            Revision++;
        }

        /// <summary>A segment's index, thousandths of the base rents.</summary>
        public int IndexPermille(int segment) => (uint)segment < SegmentCount ? m_Index[segment] : Neutral;

        /// <summary>The segment's vacancy at the last monthly step, thousandths; -1 before any (or with nothing to let).</summary>
        public int VacancyPermille(int segment) => (uint)segment < SegmentCount ? m_Vacancy[segment] : -1;

        /// <summary>Sets an index (tests, scenarios), within its bounds.</summary>
        public void SetIndex(int segment, int permille)
        {
            if ((uint)segment >= SegmentCount) return;
            m_Index[segment] = Clamp(permille, MinIndex, MaxIndex);
            Revision++;
        }

        /// <summary>
        /// One month of a segment: <paramref name="vacant"/> of <paramref name="units"/>
        /// (homes, or square metres of floor) stand empty. With nothing to let
        /// the index stays. Returns the change in thousandths.
        /// </summary>
        public int Step(int segment, long units, long vacant)
        {
            if ((uint)segment >= SegmentCount) return 0;
            if (units <= 0)
            {
                m_Vacancy[segment] = -1;
                return 0;
            }

            int vacancy = (int)(Math.Min(Math.Max(vacant, 0), units) * 1000 / units);
            m_Vacancy[segment] = vacancy;
            int change = StepPermille(vacancy, NaturalVacancyPermille[segment]);
            if (change == 0) return 0;
            int before = m_Index[segment];
            m_Index[segment] = Clamp((int)LandValue.Scale(before, 1000 + change), MinIndex, MaxIndex);
            if (m_Index[segment] != before) Revision++;
            return change;
        }

        /// <summary>
        /// The month's change of an index for this vacancy, thousandths: half
        /// the gap to the natural vacancy, at most <see cref="MaxStepPermille"/>
        /// either way, none inside the dead band.
        /// </summary>
        public static int StepPermille(int vacancyPermille, int naturalPermille)
        {
            int gap = naturalPermille - vacancyPermille;
            if (Math.Abs(gap) <= DeadBandPermille) return 0;
            return Clamp(gap / 2, -MaxStepPermille, MaxStepPermille);
        }

        /// <summary>
        /// What a building's state does to its rent and price, thousandths, from
        /// its home quality (<c>BuildingAgeing.HomeQuality</c>, 30 derelict to 70
        /// new): a new building pays in full, a derelict one 20 % less.
        /// </summary>
        public static int QualityPermille(int quality) => Clamp(1000 - (70 - quality) * 5, 700, 1000);

        /// <summary>
        /// The asking rent of a home or premises, cents a month: the base for an
        /// ordinary plot and a new building, times the plot's land value,
        /// the building's quality and the segment's index (each thousandths).
        /// </summary>
        public long Rent(int segment, long baseCents, int plotPermille, int qualityPermille) =>
            LandValue.Scale(LandValue.Scale(LandValue.Scale(baseCents, plotPermille), qualityPermille), IndexPermille(segment));

        /// <summary>The asking price for a sale of something let at this rent, cents.</summary>
        public static long Price(int segment, long rentCents) =>
            rentCents * ((uint)segment < SegmentCount ? PriceMonths[segment] : PriceMonths[Housing]);

        public void Write(BinaryWriter w)
        {
            w.Write((byte)1);
            w.Write((byte)SegmentCount);
            for (int s = 0; s < SegmentCount; s++)
            {
                w.Write(m_Index[s]);
                w.Write(m_Vacancy[s]);
            }
        }

        public void Read(BinaryReader r)
        {
            r.ReadByte();
            int count = r.ReadByte();
            Reset();
            for (int s = 0; s < count; s++)
            {
                int index = r.ReadInt32();
                int vacancy = r.ReadInt32();
                if (s >= SegmentCount) continue;
                m_Index[s] = Clamp(index, MinIndex, MaxIndex);
                m_Vacancy[s] = vacancy;
            }

            Revision++;
        }

        static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }
}
