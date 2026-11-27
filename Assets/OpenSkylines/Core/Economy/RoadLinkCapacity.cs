using System;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// What a road leaving the map carries to and from the outside world, from
    /// its class and lanes (docs/design/TRAFFIC.md, "Roads at the map edge").
    /// Each class has a saturation flow per lane in vehicles an hour (about
    /// 1 900 on a motorway, 1 500 on a trunk road, 900 on a collector, 600 on a
    /// local street) and a share of lorries in that traffic. A day carries
    /// <see cref="DailyHours"/> hours at that flow; lorries carry
    /// <see cref="KgPerLorry"/> each. Commuters come in over the inbound lanes
    /// during a <see cref="PeakHours"/>-hour morning peak, in the cars that are
    /// not lorries, <see cref="PersonsPerCarMilli"/> thousandths of a person a car.
    /// Whole-number arithmetic only, so every machine gets the same numbers.
    /// </summary>
    public static class RoadLinkCapacity
    {
        /// <summary>A day's traffic is about this many peak hours' worth (daily flow is 10 to 12 times the peak hour).</summary>
        public const int DailyHours = 12;

        /// <summary>Average load of a lorry crossing the boundary, in kilograms.</summary>
        public const long KgPerLorry = 10_000;

        /// <summary>Hours of the morning peak in which in-commuters arrive.</summary>
        public const int PeakHours = 2;

        /// <summary>People in a commuting car, in thousandths.</summary>
        public const int PersonsPerCarMilli = 1200;

        /// <summary>Saturation flow of one lane of the class, in vehicles an hour; 0 for footways.</summary>
        public static int VehiclesPerHourPerLane(RoadClass roadClass) => roadClass switch
        {
            RoadClass.Motorway => 1900,
            RoadClass.Trunk => 1500,
            RoadClass.Arterial => 1200,
            RoadClass.Rural => 1100,
            RoadClass.Collector => 900,
            RoadClass.Local => 600,
            _ => 0,
        };

        /// <summary>Share of lorries in the class's traffic, in basis points (1/100 of a percent).</summary>
        public static int FreightShareBp(RoadClass roadClass) => roadClass switch
        {
            RoadClass.Motorway => 1500,
            RoadClass.Trunk => 1200,
            RoadClass.Rural => 1000,
            RoadClass.Arterial => 600,
            RoadClass.Collector => 400,
            RoadClass.Local => 200,
            _ => 0,
        };

        /// <summary>
        /// Freight a day both ways, in kilograms, over <paramref name="lanes"/> driving
        /// lanes (both directions together): imports and exports share it.
        /// </summary>
        public static long FreightKgPerDay(RoadClass roadClass, int lanes)
        {
            long lorriesPerDay = (long)Math.Max(0, lanes) * VehiclesPerHourPerLane(roadClass) * DailyHours * FreightShareBp(roadClass) / 10_000;
            return lorriesPerDay * KgPerLorry;
        }

        /// <summary>
        /// In-commuters it brings in each morning over <paramref name="inboundLanes"/>
        /// lanes; -1 when no lane comes in (a one-way road leaving the map), which
        /// <see cref="ExternalLinkView.CommutersPerDay"/> reads as "none".
        /// </summary>
        public static int CommutersPerDay(RoadClass roadClass, int inboundLanes)
        {
            if (inboundLanes <= 0 || VehiclesPerHourPerLane(roadClass) == 0)
            {
                return -1;
            }

            long cars = (long)inboundLanes * VehiclesPerHourPerLane(roadClass) * (10_000 - FreightShareBp(roadClass)) / 10_000 * PeakHours;
            return (int)Math.Min(int.MaxValue, cars * PersonsPerCarMilli / 1000);
        }

        /// <summary>
        /// How full a link is, for the map: the larger of the freight carried today
        /// against its capacity and its in-commuters against theirs (0 to 1 and over;
        /// a capacity of 0 or less counts as no limit).
        /// </summary>
        public static float UseShare(ExternalLink link)
        {
            float freight = link.View.CapacityKgPerDay > 0 ? link.UsedKgToday / (float)link.View.CapacityKgPerDay : 0f;
            float commuters = link.View.CommutersPerDay > 0 ? link.Commuters / (float)link.View.CommutersPerDay : 0f;
            return Math.Max(freight, commuters);
        }

        /// <summary>The link view's capacities for a road of the class with these driving lanes in and out.</summary>
        public static void Apply(ref ExternalLinkView view, RoadClass roadClass, int inboundLanes, int outboundLanes)
        {
            view.CapacityKgPerDay = FreightKgPerDay(roadClass, inboundLanes + outboundLanes);
            view.CommutersPerDay = CommutersPerDay(roadClass, inboundLanes);
        }
    }
}
