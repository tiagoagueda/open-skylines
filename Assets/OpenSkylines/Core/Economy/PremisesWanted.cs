using System;
using System.IO;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// Firms looking for premises they could not find (issue #258): the floor
    /// area of every founding and every move to bigger premises that found no
    /// site at the last month's end, by the use of floor area it needs, numbered
    /// as <c>BuildingUse</c> (shops, offices, industry, farming; housing stays
    /// 0). Developers read it as demand for business floor space. Industries
    /// that need a natural resource no site reaches are left out: building
    /// more of their land would not help them. Saved (economy version 5).
    /// </summary>
    public sealed partial class EconomyWorld
    {
        public const int PremisesUseCount = 5;
        public const int PremisesShops = 1, PremisesOffices = 2, PremisesIndustry = 3, PremisesFarming = 4;

        readonly long[] m_PremisesWantedM2 = new long[PremisesUseCount];

        /// <summary>Floor area firms wanted and did not find at the last month's end, m², by use (see the class summary).</summary>
        public long PremisesWantedM2(int use) => use >= 0 && use < PremisesUseCount ? m_PremisesWantedM2[use] : 0;

        /// <summary>Which use of floor area an industry's premises are: farms on agricultural or natural land, offices, shops for shops and services, industry for the rest.</summary>
        public static int PremisesUse(IndustryDef industry)
        {
            if (industry.LandUse == "agricultural" || industry.LandUse == "natural") return PremisesFarming;
            return industry.Kind switch
            {
                IndustryKind.Office => PremisesOffices,
                IndustryKind.Retail => PremisesShops,
                IndustryKind.Service => PremisesShops,
                _ => PremisesIndustry,
            };
        }

        void WantPremises(IndustryDef industry, int areaM2)
        {
            if (areaM2 <= 0 || ResourceNeeded(industry) != null) return;
            m_PremisesWantedM2[PremisesUse(industry)] += areaM2;
        }

        void ClearPremisesWanted() => Array.Clear(m_PremisesWantedM2, 0, m_PremisesWantedM2.Length);

        void WritePremisesWanted(BinaryWriter w)
        {
            w.Write(PremisesUseCount);
            foreach (long m2 in m_PremisesWantedM2) w.Write(m2);
        }

        void ReadPremisesWanted(BinaryReader r)
        {
            ClearPremisesWanted();
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                long m2 = r.ReadInt64();
                if (i < PremisesUseCount) m_PremisesWantedM2[i] = m2;
            }
        }
    }
}
