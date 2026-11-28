namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>The kinds of modal filter the junction panel offers (issue #168).</summary>
    public enum ModalFilterKind : byte
    {
        /// <summary>No filter: every vehicle passes.</summary>
        None,

        /// <summary>Bollards: people and bicycles pass; cars, taxis, lorries and buses do not.</summary>
        Bollards,

        /// <summary>A bus gate: buses, people and bicycles pass; cars, taxis and lorries do not.</summary>
        BusGate,

        /// <summary>Closed to every vehicle (planters, a pocket square): only people pass.</summary>
        Closed,

        /// <summary>A filter for some other set of vehicles (a policy's, a mod's).</summary>
        Custom,
    }

    /// <summary>
    /// Modal filters (issue #168): bollards, bus gates and closures where a road meets a
    /// junction, which stop through traffic for some modes and let others by, as in a
    /// low-traffic neighbourhood. A filter is kept per road end as the vehicles it stops
    /// (a <see cref="VehicleMask"/>); the lane network builder takes those vehicles off
    /// every turn into or out of that road at that junction, and lets them turn back at
    /// the filter instead (a U-turn there, as at a dead end), so the road's homes and
    /// shops are still reached from its other end. People always pass; trams and trains
    /// are never stopped. Taxis drive as cars, so a filter that stops cars stops them too.
    /// Plain .NET and deterministic.
    /// </summary>
    public static class ModalFilters
    {
        /// <summary>The vehicles a filter can stop: road vehicles only.</summary>
        public const VehicleMask Stoppable = VehicleMask.RoadVehicles;

        /// <summary>What bollards stop: every motor vehicle.</summary>
        public const VehicleMask Bollards = VehicleMask.Car | VehicleMask.Taxi | VehicleMask.Lorry | VehicleMask.Bus;

        /// <summary>What a bus gate stops: every motor vehicle but buses.</summary>
        public const VehicleMask BusGate = VehicleMask.Car | VehicleMask.Taxi | VehicleMask.Lorry;

        /// <summary>What a closure stops: every road vehicle, bicycles too.</summary>
        public const VehicleMask Closed = VehicleMask.RoadVehicles;

        /// <summary>
        /// The vehicles a filter stops as stored: road vehicles only, and taxis with cars
        /// (they drive as cars, so one is never stopped without the other).
        /// </summary>
        public static VehicleMask Normalize(VehicleMask stopped)
        {
            stopped &= Stoppable;
            if ((stopped & (VehicleMask.Car | VehicleMask.Taxi)) != 0)
            {
                stopped |= VehicleMask.Car | VehicleMask.Taxi;
            }

            return stopped;
        }

        /// <summary>The vehicles a kind of filter stops; none for <see cref="ModalFilterKind.None"/> and <see cref="ModalFilterKind.Custom"/>.</summary>
        public static VehicleMask Stops(ModalFilterKind kind) => kind switch
        {
            ModalFilterKind.Bollards => Bollards,
            ModalFilterKind.BusGate => BusGate,
            ModalFilterKind.Closed => Closed,
            _ => VehicleMask.None,
        };

        /// <summary>The kind of filter that stops these vehicles.</summary>
        public static ModalFilterKind KindOf(VehicleMask stopped)
        {
            stopped = Normalize(stopped);
            return stopped switch
            {
                VehicleMask.None => ModalFilterKind.None,
                Bollards => ModalFilterKind.Bollards,
                BusGate => ModalFilterKind.BusGate,
                Closed => ModalFilterKind.Closed,
                _ => ModalFilterKind.Custom,
            };
        }

        /// <summary>The kind the junction panel's button goes to next: none, bollards, bus gate, closed, none again.</summary>
        public static ModalFilterKind Next(ModalFilterKind kind) => kind switch
        {
            ModalFilterKind.None => ModalFilterKind.Bollards,
            ModalFilterKind.Bollards => ModalFilterKind.BusGate,
            ModalFilterKind.BusGate => ModalFilterKind.Closed,
            _ => ModalFilterKind.None,
        };

        /// <summary>
        /// What a turn across a junction may still carry where filters stop
        /// <paramref name="stoppedIn"/> on the road it comes from and <paramref name="stoppedOut"/>
        /// on the road it goes to (at that junction): its vehicles less those. A U-turn
        /// back onto the same road does not pass the filter: give none for both.
        /// </summary>
        public static VehicleMask Through(VehicleMask allowed, VehicleMask stoppedIn, VehicleMask stoppedOut) =>
            allowed & ~(Normalize(stoppedIn) | Normalize(stoppedOut));

        /// <summary>Whether a turn that allows <paramref name="allowed"/> still carries any vehicle.</summary>
        public static bool CarriesAny(VehicleMask allowed) => (allowed & ~VehicleMask.Pedestrian) != VehicleMask.None;

        /// <summary>
        /// Whether a road with these lanes can take a filter: it needs lanes both ways for the
        /// vehicles turned back at it, or those would be caught between the filter and the
        /// road's other end. A one-way road is closed by turn bans or made two-way first.
        /// </summary>
        public static bool CanFilter(System.Collections.Generic.IEnumerable<(LaneType Type, LaneDirection Direction)> lanes)
        {
            if (lanes == null)
            {
                return false;
            }

            bool forward = false, backward = false;
            foreach ((LaneType Type, LaneDirection Direction) lane in lanes)
            {
                if (lane.Type != LaneType.Driving && lane.Type != LaneType.Bus && lane.Type != LaneType.Biking)
                {
                    continue;
                }

                forward |= lane.Direction != LaneDirection.Backward;
                backward |= lane.Direction != LaneDirection.Forward;
            }

            return forward && backward;
        }
    }
}
