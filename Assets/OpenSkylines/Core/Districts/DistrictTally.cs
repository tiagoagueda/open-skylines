namespace OpenSkylines.Core.Districts
{
    /// <summary>What one district (or the land in none) holds, counted at one moment.</summary>
    public struct DistrictFigures
    {
        public int Residents;
        public int Households;

        /// <summary>Dwellings in its buildings.</summary>
        public int Homes;

        /// <summary>Workplaces in its buildings.</summary>
        public int Jobs;

        /// <summary>Buildings, finished or being built.</summary>
        public int Buildings;

        /// <summary>Of <see cref="Buildings"/>, those still being built.</summary>
        public int BuildingSites;

        /// <summary>District layer cells it covers.</summary>
        public int Cells;

        public static DistrictFigures operator +(DistrictFigures a, DistrictFigures b) => new DistrictFigures
        {
            Residents = a.Residents + b.Residents,
            Households = a.Households + b.Households,
            Homes = a.Homes + b.Homes,
            Jobs = a.Jobs + b.Jobs,
            Buildings = a.Buildings + b.Buildings,
            BuildingSites = a.BuildingSites + b.BuildingSites,
            Cells = a.Cells + b.Cells,
        };
    }

    /// <summary>
    /// Statistics by district: households, residents, buildings, homes and
    /// jobs, each counted where it stands (its district layer value). The
    /// caller reads the layer; this only adds up.
    /// </summary>
    public sealed class DistrictTally
    {
        readonly DistrictFigures[] m_ByValue = new DistrictFigures[256];

        public void AddHousehold(byte district, int residents)
        {
            m_ByValue[district].Households++;
            m_ByValue[district].Residents += residents;
        }

        public void AddBuilding(byte district, int homes, int jobs, bool underConstruction)
        {
            m_ByValue[district].Buildings++;
            m_ByValue[district].Homes += homes;
            m_ByValue[district].Jobs += jobs;
            if (underConstruction) m_ByValue[district].BuildingSites++;
        }

        public void AddCells(byte district, int cells) => m_ByValue[district].Cells += cells;

        /// <summary>The figures of one district, or of the land in none (<see cref="DistrictSet.None"/>).</summary>
        public DistrictFigures this[byte district] => m_ByValue[district];

        /// <summary>The whole municipality: every district and the land in none.</summary>
        public DistrictFigures Total
        {
            get
            {
                var sum = new DistrictFigures();
                for (int v = 0; v <= DistrictSet.MaxDistricts; v++) sum += m_ByValue[v];
                return sum;
            }
        }

        /// <summary>Share (0 to 1) of the municipality's residents living in a district; 0 when nobody lives anywhere.</summary>
        public double ResidentShare(byte district)
        {
            int total = Total.Residents;
            return total <= 0 ? 0.0 : m_ByValue[district].Residents / (double)total;
        }
    }
}
