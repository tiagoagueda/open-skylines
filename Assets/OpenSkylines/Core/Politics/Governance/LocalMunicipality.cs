using OpenSkylines.Core.Territory;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// The municipality the local player governs or plays in, for the top bar
    /// (issue #442): the governed one (single player, and everyone not seated
    /// in a neighbour), or a neighbour with a government of its own. For a
    /// neighbour: its name, its residents counted on its land (its census),
    /// and its own budget (<see cref="GovernanceSession.BudgetOf"/>).
    /// </summary>
    public static class LocalMunicipality
    {
        /// <summary>Its number on the territory layer.</summary>
        public static byte Number => GovernanceSession.LocalMunicipality;

        /// <summary>True when the local player belongs to a neighbour, not the governed municipality.</summary>
        public static bool IsNeighbour => Number != GovernanceSession.HomeMunicipality;

        /// <summary>The neighbour's name in <paramref name="neighbours"/>, or null (the governed municipality, an unnamed or unknown neighbour).</summary>
        public static string NeighbourName(NeighbourSet neighbours)
        {
            if (!IsNeighbour)
            {
                return null;
            }

            string name = neighbours?.Find(Number)?.Name;
            return string.IsNullOrEmpty(name) ? null : name;
        }

        /// <summary>
        /// The neighbour's residents: counted on its land by the full simulation
        /// (<see cref="GovernanceSession.CensusOf"/>) once a month has been
        /// counted, else as <paramref name="neighbours"/> kept them; -1 for the
        /// governed municipality, or not known.
        /// </summary>
        public static int NeighbourResidents(NeighbourSet neighbours)
        {
            if (!IsNeighbour)
            {
                return -1;
            }

            MunicipalCensus census = GovernanceSession.CensusOf(Number);
            return census != null && census.Day > 0 ? census.Residents : neighbours?.Find(Number)?.Population ?? -1;
        }
    }
}
