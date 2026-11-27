using System;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// Prices roads from their cross-sections with the rules in force
    /// (<see cref="RoadCostRules.Current"/>): building, keeping, rebuilding
    /// and removing them, and who owns them. The commands and the road tool
    /// both use it, so the preview shows what the build charges.
    /// </summary>
    public static class RoadCosts
    {
        /// <summary>The road network's length and upkeep by owner, as last measured by the simulation.</summary>
        public static RoadTotals Totals = new RoadTotals();

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Totals = new RoadTotals();

        /// <summary>What <paramref name="metres"/> of road with this cross-section hold.</summary>
        public static RoadCostQuantities Quantities(CrossSection section, double metres)
        {
            var q = new RoadCostQuantities { Class = section?.Class ?? RoadClass.Local, Length = Math.Max(0.0, metres) };
            if (section == null || metres <= 0.0)
            {
                return q;
            }

            int tram = 0, parking = 0;
            bool forward = false, backward = false;
            foreach (LaneSpec lane in section.Lanes)
            {
                q.AddArea(lane.Type, lane.Surface, lane.Width * metres);
                switch (lane.Type)
                {
                    case LaneType.LightRail: tram++; break;
                    case LaneType.Parking: parking++; break;
                }

                if (lane.Type == LaneType.Driving || lane.Type == LaneType.Bus)
                {
                    forward |= lane.Direction != LaneDirection.Backward;
                    backward |= lane.Direction != LaneDirection.Forward;
                }
            }

            foreach (UndergroundModule m in section.Modules)
            {
                q.AddLine(m.Kind, m.Kind == UtilityKind.Power && m.Rating >= 10, metres);
            }

            q.TramTrack = tram * metres;
            if ((section.Overhead & OverheadWires.TramCatenary) != 0)
            {
                q.TramWire = tram * metres;
            }

            if ((section.Overhead & OverheadWires.Trolleybus) != 0)
            {
                q.TrolleybusWire = ((forward ? 1 : 0) + (backward ? 1 : 0)) * metres;
            }

            int walls = ((section.NoiseWalls & NoiseWallSides.Left) != 0 ? 1 : 0) + ((section.NoiseWalls & NoiseWallSides.Right) != 0 ? 1 : 0);
            q.NoiseWallArea = walls * section.NoiseWallHeightOrDefault * metres;

            if (parking > 0 && section.Kerb.EvCharging > 0)
            {
                q.ChargePoints = (int)Math.Round(section.Kerb.EvCharging * parking * metres / 100.0);
                q.Charger = section.Kerb.Charger;
            }

            return q;
        }

        /// <summary>
        /// The price of building <paramref name="metres"/> of this road (earthworks
        /// and viaducts apart). A railway is priced by the rail rules per track
        /// metre, its electrification included, with the pipes and cables under it.
        /// </summary>
        public static RoadCostEstimate Build(CrossSection section, double metres)
        {
            if (section?.Id == RailSections.GaugeChangerId)
            {
                RoadCostEstimate changer = new RoadCostEstimate();
                changer.Add(RoadCostItem.Railway, (long)Math.Round(RailSections.GaugeChangerCentsPerMetre * Math.Max(0.0, metres)));
                return changer;
            }

            Rail.RailCrossSection rail = RailSections.RailOf(section);
            if (rail == null) return RoadCostRules.Current.Build(Quantities(section, metres));
            RoadCostEstimate e = RoadCostRules.Current.Build(Quantities(RailExtras(section), metres));
            e.Add(RoadCostItem.Railway, (long)Math.Round(Rail.RailRules.Current.CostPerMetreCents(rail) * Math.Max(0.0, metres)));
            return e;
        }

        /// <summary>The price of keeping <paramref name="metres"/> of this road (or railway) for a year.</summary>
        public static RoadCostEstimate UpkeepPerYear(CrossSection section, double metres)
        {
            Rail.RailCrossSection rail = RailSections.RailOf(section);
            if (rail == null) return RoadCostRules.Current.UpkeepPerYear(Quantities(section, metres));
            RoadCostEstimate e = RoadCostRules.Current.UpkeepPerYear(Quantities(RailExtras(section), metres));
            e.Add(RoadCostItem.Railway, (long)Math.Round(Rail.RailRules.Current.UpkeepPerKmCents(rail) * Math.Max(0.0, metres) / 1000.0));
            return e;
        }

        /// <summary>The price of rebuilding <paramref name="metres"/> of road from one cross-section to another.</summary>
        public static RoadCostEstimate Upgrade(CrossSection from, CrossSection to, double metres)
        {
            bool layoutChanged = from == null || to == null || from.Lanes.Count != to.Lanes.Count;
            for (int i = 0; !layoutChanged && i < from.Lanes.Count; i++)
            {
                layoutChanged = !from.Lanes[i].Equals(to.Lanes[i]);
            }

            if (to != null && from != null && to.Class != from.Class)
            {
                layoutChanged = true;
            }

            return RoadCostRules.Current.Upgrade(Quantities(from, metres), Quantities(to, metres), layoutChanged);
        }

        /// <summary>What a railway's price adds to its track: the pipes and cables under it and its noise walls.</summary>
        static CrossSection RailExtras(CrossSection section)
        {
            CrossSection extras = new CrossSection().WithModulesOf(section);
            extras.NoiseWalls = section.NoiseWalls;
            extras.NoiseWallHeight = section.NoiseWallHeight;
            return extras;
        }

        /// <summary>Who owns roads like this, or for a railway, lines of its kind (the ruleset's <c>networks.rail</c>).</summary>
        public static TransportOwner OwnerOf(CrossSection section) =>
            section?.Id == RailSections.GaugeChangerId ? Rail.RailRules.Current.OwnerOf(Rail.RailKind.HighSpeed)
            : RailSections.RailOf(section) is Rail.RailCrossSection rail
                ? Rail.RailRules.Current.OwnerOf(rail.Kind)
                : RoadCostRules.Current.OwnerOf(section?.Class ?? RoadClass.Local);

        /// <summary>True when roads like this are the state's: only the central government (god mode) builds, changes or removes them.</summary>
        public static bool IsState(CrossSection section) => OwnerOf(section) == TransportOwner.State;
    }

    /// <summary>The road network by owner: the municipality's, and everyone else's (the state's above all).</summary>
    public sealed class RoadTotals
    {
        public double MunicipalMetres;
        public long MunicipalUpkeepPerYearCents;
        public double OtherMetres;
        public long OtherUpkeepPerYearCents;
    }
}
