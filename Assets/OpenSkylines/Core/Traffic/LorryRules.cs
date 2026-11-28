using System;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// Where lorries may drive (issue #166; see docs/design/TRAFFIC.md, "Lorries"). Lorries
    /// (goods vehicles over 3.5 t) drive in the car lanes as their own class,
    /// <see cref="VehicleClasses.Lorry"/>: turn bans can name them (issue #161), they keep to
    /// the road class's <c>heavy_speed_limit</c>, and a road class can keep them out of the
    /// overtaking lane: with <c>lorry_offside_ban_from</c> lanes or more one way, the lane on
    /// the drivers' offside (the leftmost where traffic keeps right) loses
    /// <see cref="VehicleMask.Lorry"/> in the lane graph (<see cref="AllowedOn"/>), so no route
    /// or lane change takes a lorry into it. Pure data from the ruleset in force, read when
    /// the lane network is made, so it is the same on every machine.
    /// </summary>
    public sealed class LorryRules
    {
        const int ClassCount = 8;

        readonly int[] m_OffsideBanFrom = new int[ClassCount];

        /// <summary>The rules of the ruleset in force; null when none is (tests, before a game starts): lorries may use every car lane.</summary>
        public static LorryRules Current { get; set; }

        /// <summary>
        /// Rules from a ruleset: <paramref name="offsideBanFrom"/> gives, for a kind of road, how
        /// many lanes one way keep lorries out of the offside lane (0 or null: none do).
        /// Footways never have one.
        /// </summary>
        public static LorryRules From(Func<RoadClass, int?> offsideBanFrom)
        {
            var rules = new LorryRules();
            if (offsideBanFrom == null)
            {
                return rules;
            }

            for (int i = 0; i < ClassCount; i++)
            {
                var c = (RoadClass)i;
                if (c == RoadClass.Footway)
                {
                    continue;
                }

                int? lanes = offsideBanFrom(c);
                rules.m_OffsideBanFrom[i] = lanes.HasValue && lanes.Value >= 2 ? lanes.Value : 0;
            }

            return rules;
        }

        /// <summary>Lanes one way from which lorries keep out of the offside lane on a road of this kind; 0 for never.</summary>
        public int OffsideBanFrom(RoadClass roadClass)
        {
            int i = (int)roadClass;
            return i >= 0 && i < ClassCount ? m_OffsideBanFrom[i] : 0;
        }

        /// <summary>
        /// Whether lorries keep out of a driving lane: it is the offside one
        /// (<paramref name="fromOffside"/> 0, counting the driving lanes going its way from the
        /// overtaking side) of <paramref name="lanesThatWay"/>, at least the class's
        /// <see cref="OffsideBanFrom"/>.
        /// </summary>
        public bool KeepsOut(RoadClass roadClass, int fromOffside, int lanesThatWay)
        {
            int from = OffsideBanFrom(roadClass);
            return from > 0 && lanesThatWay >= from && fromOffside == 0;
        }

        /// <summary>
        /// Who may use a driving lane once lorries are kept out where the rules in force say
        /// (<see cref="Current"/>; none: <paramref name="allowed"/> unchanged).
        /// </summary>
        public static VehicleMask AllowedOn(VehicleMask allowed, LaneType type, RoadClass roadClass, int fromOffside, int lanesThatWay) =>
            type == LaneType.Driving && Current != null && Current.KeepsOut(roadClass, fromOffside, lanesThatWay)
                ? allowed & ~VehicleMask.Lorry
                : allowed;
    }
}
