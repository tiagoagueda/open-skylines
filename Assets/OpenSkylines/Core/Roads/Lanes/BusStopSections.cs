using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Transport
{
    /// <summary>What a bus stop's two rules read from a road's cross-section (issue #824).</summary>
    public sealed partial class BusStopRules
    {
        /// <summary>Whether a bus or tram can run along the road at all.</summary>
        public static bool CarriesBuses(CrossSection section) =>
            section.Network != TrackNetwork.Rail &&
            (section.Has(LaneType.Driving) || section.Has(LaneType.Bus) || section.Has(LaneType.LightRail));

        /// <summary>Rule 1 for a road as built: its lanes, its preset's say (<paramref name="preset"/>) and its class.</summary>
        public static bool StoppingAllowed(CrossSection section, BusStoppingRule preset) =>
            StoppingAllowed(CarriesBuses(section), section.Class, preset);

        /// <summary>Whether people can walk along some strip of the road.</summary>
        public static bool Walkable(CrossSection section) => HasWalkway(section, 0);

        /// <summary>
        /// Whether the road has a pavement, footway or shoulder people may use on
        /// one side of its centre line: +1 right (looking from Start to End), -1
        /// left, 0 either. A walkway on the centre line counts for both.
        /// </summary>
        public static bool HasWalkway(CrossSection section, int side)
        {
            if (PedestriansBarred(section.Class))
            {
                return false;
            }

            for (int i = 0; i < section.Lanes.Count; i++)
            {
                if (section.Lanes[i].Type.IsWalkable() && (side == 0 || section.LaneOffset(i) * side >= -0.01f))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
