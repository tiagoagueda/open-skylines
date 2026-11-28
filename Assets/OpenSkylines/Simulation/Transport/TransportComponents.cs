using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Singleton for car parks, depots, stops and bus lines as a whole.
    /// <see cref="Version"/> changes on every edit, so traffic knows to
    /// rebuild the parking supply and the bus runs.
    /// </summary>
    public struct TransportNetworks : IComponentData
    {
        public uint Version;

        /// <summary>Number the next bus line gets (1, 2, 3...).</summary>
        public int NextLineNumber;
    }

    /// <summary>A placed car park, bus or tram depot, or stop.</summary>
    public struct TransportFacility : IComponentData
    {
        /// <summary>Type id from <see cref="TransportCatalog"/>.</summary>
        public FixedString64Bytes Type;

        /// <summary>Centre of the footprint, on the ground.</summary>
        public float3 Position;

        /// <summary>Rotation about the vertical, radians; the front (the entrance) faces the rotated +Z.</summary>
        public float Yaw;

        /// <summary>Car parks: levels as built (basement levels for an underground car park).</summary>
        public byte Levels;

        /// <summary>What it cost to build, cents (0 when the editor placed it).</summary>
        public long CostCents;

        public readonly float2 Forward => new float2(math.sin(Yaw), math.cos(Yaw));

        /// <summary>The footprint on the map.</summary>
        public readonly Rect2 Footprint(TransportFacilityType type) =>
            new Rect2(Position.xz, Forward, new float2(type.Width, type.Depth) * 0.5f);

        /// <summary>Where vehicles and people go in and out: the middle of the front edge.</summary>
        public readonly float2 Entrance(TransportFacilityType type) => Position.xz + Forward * (type.Depth * 0.5f);

        /// <summary>Freight yards (#208): where lorries go in and out, the middle of the back edge (the front faces the railway).</summary>
        public readonly float2 LorryGate(TransportFacilityType type) => Position.xz - Forward * (type.Depth * 0.5f);
    }

    /// <summary>
    /// A line of buses, trolleybuses or trams (its vehicle type decides; a
    /// tram line starts from a tram depot): vehicles leave a depot and run through its stops in order,
    /// either round and round (<see cref="LineShape.Loop"/>, the default:
    /// from the last stop back to the first) or out and back
    /// (<see cref="LineShape.TwoWay"/>: through the stops, then back through
    /// them in reverse). The player sets how many buses run, the timetable,
    /// the bus type and who operates it; see docs/TRANSIT.md.
    /// </summary>
    public struct BusLine : IComponentData
    {
        /// <summary>Shown to the player: line 1, line 2...</summary>
        public int Number;

        public Entity Depot;

        /// <summary>Buses the line runs, at most what its depot has free.</summary>
        public int Buses;

        /// <summary>A <see cref="LineShape"/>.</summary>
        public byte Shape;

        /// <summary><see cref="TransitVehicleType.Id"/>; empty means the city bus.</summary>
        public FixedString32Bytes VehicleType;

        /// <summary><see cref="TransitOperator.Id"/>; empty means the rules' default for buses.</summary>
        public FixedString32Bytes Operator;

        /// <summary>
        /// The timetable: minutes between buses in the weekday peaks (7-10,
        /// 16-20) and at other times (6 to midnight, and all weekend). Both 0:
        /// the standard urban timetable (<see cref="Timetable.UrbanDefault"/>).
        /// </summary>
        public ushort PeakMinutes;
        public ushort OffPeakMinutes;

        /// <summary>
        /// The colour the player chose, 0xRRGGBB; 0 for none, when the line
        /// takes its number's (<see cref="LineColours"/>).
        /// </summary>
        public int Colour;

        /// <summary>
        /// Lines that leave the map: coaches by a road (issue #185), commuter,
        /// intercity and high-speed trains by a railway (#211). Where on the map
        /// edge (the road or railway end nearest it, within <see cref="CoachLinks.SnapMetres"/>)
        /// and how many km beyond it the town at the other end is. 0 km: the
        /// line stays in town. See <see cref="OutsideLinks"/>.
        /// </summary>
        public float2 OutsideAt;
        public ushort OutsideKm;

        /// <summary>Whether the line runs out of the map through an external connection.</summary>
        public readonly bool LeavesMap => OutsideKm > 0;

        /// <summary>The line's colour on the map and in the lines panel, 0xRRGGBB.</summary>
        public readonly int ColourRgb => LineColours.Of(Colour, Number);

        public readonly string VehicleTypeId => VehicleType.IsEmpty ? "bus.city" : VehicleType.ToString();

        public readonly string OperatorId => Operator.IsEmpty ? TransitRules.Current.DefaultOperatorFor(Mode).Id : Operator.ToString();

        /// <summary>Bus, trolleybus or tram, from the vehicle type.</summary>
        public readonly TransitMode Mode => TransitVehicleCatalog.Type(VehicleTypeId)?.Mode ?? TransitMode.Bus;

        /// <summary>The line's timetable.</summary>
        public readonly Timetable MakeTimetable()
        {
            if (PeakMinutes == 0 && OffPeakMinutes == 0)
            {
                return Timetable.UrbanDefault();
            }

            int peak = (PeakMinutes > 0 ? PeakMinutes : OffPeakMinutes) * 60;
            int off = (OffPeakMinutes > 0 ? OffPeakMinutes : PeakMinutes) * 60;
            var t = new Timetable();
            t.SetPeriods(ServiceDay.Weekday, new[]
            {
                new ServicePeriod(6 * 60, 7 * 60, off),
                new ServicePeriod(7 * 60, 10 * 60, peak),
                new ServicePeriod(10 * 60, 16 * 60, off),
                new ServicePeriod(16 * 60, 20 * 60, peak),
                new ServicePeriod(20 * 60, 24 * 60, off),
            });
            t.SetPeriods(ServiceDay.Saturday, new[] { new ServicePeriod(6 * 60, 24 * 60, off) });
            t.SetPeriods(ServiceDay.Sunday, new[] { new ServicePeriod(6 * 60, 24 * 60, off) });
            return t;
        }
    }

    /// <summary>
    /// A line's own timetable, one element per service period (see
    /// <see cref="ServicePeriod"/>), set in the lines panel. A line with none
    /// uses <see cref="BusLine.PeakMinutes"/> and <see cref="BusLine.OffPeakMinutes"/>
    /// (or the standard timetable); with any, days without periods have no service.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct BusLinePeriod : IBufferElementData
    {
        /// <summary>A <see cref="ServiceDay"/>.</summary>
        public byte Day;

        /// <summary>Clock-face departures (<see cref="TimetableKind.ClockFace"/>) rather than a headway; the same on every element.</summary>
        public bool ClockFace;

        public ushort StartMinute;
        public ushort EndMinute;
        public int HeadwaySeconds;

        /// <summary>A line's timetable from its periods, or null when it has none.</summary>
        public static Timetable ToTimetable(DynamicBuffer<BusLinePeriod> periods)
        {
            if (periods.Length == 0)
            {
                return null;
            }

            var byDay = new[] { new System.Collections.Generic.List<ServicePeriod>(), new System.Collections.Generic.List<ServicePeriod>(), new System.Collections.Generic.List<ServicePeriod>() };
            var t = new Timetable();
            foreach (BusLinePeriod p in periods)
            {
                if (p.Day < 3)
                {
                    byDay[p.Day].Add(new ServicePeriod(p.StartMinute, p.EndMinute, p.HeadwaySeconds));
                }

                if (p.ClockFace)
                {
                    t.Kind = TimetableKind.ClockFace;
                }
            }

            for (int d = 0; d < 3; d++)
            {
                t.SetPeriods((ServiceDay)d, byDay[d]);
            }

            return t;
        }

        /// <summary>Writes a timetable into a line's periods (empty for null).</summary>
        public static void Write(DynamicBuffer<BusLinePeriod> periods, Timetable t)
        {
            periods.Clear();
            if (t == null)
            {
                return;
            }

            for (int d = 0; d < 3; d++)
            {
                foreach (ServicePeriod p in t.Periods((ServiceDay)d))
                {
                    periods.Add(new BusLinePeriod
                    {
                        Day = (byte)d, ClockFace = t.Kind == TimetableKind.ClockFace,
                        StartMinute = (ushort)p.StartMinute, EndMinute = (ushort)p.EndMinute, HeadwaySeconds = p.HeadwaySeconds,
                    });
                }
            }

            // A timetable with no service at all still needs one element to say so.
            if (periods.Length == 0)
            {
                periods.Add(new BusLinePeriod { Day = 255 });
            }
        }
    }

    /// <summary>The stops of a <see cref="BusLine"/>, in order.</summary>
    [InternalBufferCapacity(8)]
    public struct BusLineStop : IBufferElementData
    {
        public Entity Stop;
    }

    /// <summary>
    /// A mixed fleet (issue #190): the other vehicle types a <see cref="BusLine"/>
    /// runs besides its own (<see cref="BusLine.VehicleType"/>) and how many of
    /// each, in order; its own type runs the rest of <see cref="BusLine.Buses"/>
    /// (<see cref="Core.Transit.FleetMix.Split"/>). None: all of its own type.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct BusLineVehicleMix : IBufferElementData
    {
        public FixedString32Bytes VehicleType;
        public int Count;

        /// <summary>A line's mix as the fleet takes it, or null when it has none.</summary>
        public static Core.Transit.FleetShare[] ToShares(DynamicBuffer<BusLineVehicleMix> mix)
        {
            if (mix.Length == 0)
            {
                return null;
            }

            var shares = new Core.Transit.FleetShare[mix.Length];
            for (int i = 0; i < mix.Length; i++)
            {
                shares[i] = new Core.Transit.FleetShare(mix[i].VehicleType.ToString(), mix[i].Count);
            }

            return shares;
        }
    }
}
