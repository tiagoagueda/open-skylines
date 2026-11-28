namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// A cruise terminal's berths (issue #217, docs/ECONOMY.md "Cruise
    /// ships"): how many ships it takes at once, the longest one and the
    /// water at the quay, and what the city charges a passenger. From a
    /// service type's <c>cruise = { ... }</c> (<see cref="ServiceContentReader"/>);
    /// its open, staffed buildings are the terminals cruise ships call at
    /// (<c>CruiseCalls</c>). Whole numbers only.
    /// </summary>
    public sealed class CruiseBerthSpec
    {
        /// <summary>Ships alongside at once, 1 to <see cref="MaxBerths"/>.</summary>
        public int Berths = 1;

        /// <summary>The longest ship a berth takes, metres (the quay's length less the mooring room).</summary>
        public int LengthMetres = 300;

        /// <summary>Water at the berth at low tide, decimetres (a ship needs its draught and a metre under the keel).</summary>
        public int DepthDecimetres = 100;

        /// <summary>The city's charge for each passenger aboard a ship that calls, cents (port dues and the passenger fee together).</summary>
        public long FeeCentsPerPassenger = 800;

        public const int MaxBerths = 20;

        /// <summary>Null when sound, else why not (for content authors, not translated).</summary>
        public string Check(string owner)
        {
            if (Berths < 1 || Berths > MaxBerths) return $"{owner}: cruise berths must be 1 to {MaxBerths}";
            if (LengthMetres < 50 || LengthMetres > 600) return $"{owner}: cruise berth length must be 50 to 600 m";
            if (DepthDecimetres < 20 || DepthDecimetres > 300) return $"{owner}: cruise berth depth must be 2 to 30 m";
            if (FeeCentsPerPassenger < 0) return $"{owner}: cruise passenger fee must not be negative";
            return null;
        }
    }
}
