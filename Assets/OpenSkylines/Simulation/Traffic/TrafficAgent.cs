using System;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>Size and driving style of an agent. Content definitions will supply these per vehicle type.</summary>
    public sealed class AgentProfile
    {
        public float Length;

        /// <summary>Metres per second.</summary>
        public float MaxSpeed;

        /// <summary>Comfortable acceleration and braking, in metres per second squared.</summary>
        public float Accel;
        public float Decel;

        /// <summary>Bumper-to-bumper gap kept when stopped, in metres.</summary>
        public float MinGap;

        /// <summary>Time headway kept while moving, in seconds.</summary>
        public float Headway;

        /// <summary>
        /// Metro trains on moving blocks (#205): metres kept behind the train ahead beyond
        /// the braking distance, instead of <see cref="MinGap"/> and <see cref="Headway"/>
        /// (<see cref="Core.Rail.MovingBlock.DesiredGap"/>); 0 for everyone else. Not saved:
        /// the transport system sets its lines' profiles again on load.
        /// </summary>
        public float MovingBlockMargin;

        /// <summary>
        /// Lanes it may use beyond what its travel mode allows, or null for
        /// all of them: a tram keeps to track of its gauge, a trolleybus to
        /// the wires. Every route the agent takes, first or rerouted, obeys it.
        /// </summary>
        public Func<Lane, bool> LaneFilter;

        /// <summary>
        /// How much longer it counts a second on a road of each class (<see cref="Lane.RoadClass"/>,
        /// by class number, each at least 1) when it finds its way, or null for none: coaches
        /// keep to motorways and main roads (issue #431, <see cref="Core.Transit.CoachLinks.RoadClassCost"/>).
        /// Only the choice of route: the route's seconds are the real ones. Not saved, as
        /// <see cref="LaneFilter"/>: the transport system sets its lines' profiles again on load.
        /// </summary>
        public float[] RoadClassCost;

        /// <summary>The vehicle model it is drawn as (package id/asset id), or null to pick one of its kind.</summary>
        public string AssetKey;

        /// <summary>The vehicle role it is drawn as when <see cref="AssetKey"/> is not set (bus, tram, trolleybus), or null for the default by profile.</summary>
        public string Role;

        /// <summary>Trains: cars in the consist (Length is the whole train's), how many at the ends are <see cref="AssetKey"/> (two, or one locomotive), and the model of those between (null: the same).</summary>
        public int Cars = 1;
        public int EndCars = 2;
        public string MiddleAssetKey;

        /// <summary>
        /// The kind of road vehicle it is (issue #166): <see cref="VehicleClasses.Lorry"/> for a goods
        /// vehicle over 3.5 t, <see cref="VehicleClasses.Car"/> for a car or van; none to tell by the
        /// travel mode and, driving as a car, by length (<see cref="HeavyFromLength"/>). Lorries keep to
        /// the lanes and turns open to lorries, the heavy-vehicle speed limits, and count as heavy for
        /// road wear and noise. Saved with the profile (traffic.agents version 9).
        /// </summary>
        public VehicleClasses Class;

        /// <summary>A copy to change for one line's vehicles.</summary>
        public AgentProfile Clone() => (AgentProfile)MemberwiseClone();

        public static readonly AgentProfile Car = new() { Length = 4.5f, MaxSpeed = 16.7f, Accel = 1.5f, Decel = 2.5f, MinGap = 2f, Headway = 1.2f };
        /// <summary>An 18 t rigid lorry.</summary>
        public static readonly AgentProfile Truck = new() { Length = 10f, MaxSpeed = 22.2f, Accel = 0.8f, Decel = 2f, MinGap = 2.5f, Headway = 1.6f, Class = VehicleClasses.Lorry };
        public static readonly AgentProfile Bus = new() { Length = 12f, MaxSpeed = 13.9f, Accel = 1f, Decel = 2f, MinGap = 2.5f, Headway = 1.5f };
        /// <summary>A 30 m low-floor tram.</summary>
        public static readonly AgentProfile Tram = new() { Length = 30f, MaxSpeed = 19.4f, Accel = 1.2f, Decel = 1.2f, MinGap = 3f, Headway = 2f, Role = "tram" };
        public static readonly AgentProfile Train = new() { Length = 100f, MaxSpeed = 44.4f, Accel = 0.8f, Decel = 0.9f, MinGap = 20f, Headway = 4f, Role = "train" };
        public static readonly AgentProfile Bike = new() { Length = 1.8f, MaxSpeed = 5.5f, Accel = 1f, Decel = 2f, MinGap = 1f, Headway = 1f };
        public static readonly AgentProfile Pedestrian = new() { Length = 0.5f, MaxSpeed = 1.4f, Accel = 1f, Decel = 1f, MinGap = 0f, Headway = 0f };

        public static AgentProfile For(TravelMode mode) => mode switch
        {
            TravelMode.Bus => Bus,
            TravelMode.Tram => Tram,
            TravelMode.Train => Train,
            TravelMode.Bike => Bike,
            TravelMode.Walk => Pedestrian,
            _ => Car,
        };

        /// <summary>Lane space a stopped vehicle takes, used for "don't block the box".</summary>
        public float Footprint => Length + MinGap;

        /// <summary>
        /// A road vehicle at least this long counts as heavy (a lorry over 3.5 t): vans
        /// and cars are shorter, rigid lorries and articulated ones longer. Metres.
        /// </summary>
        public const float HeavyFromLength = 7.5f;

        /// <summary>
        /// Whether it keeps to the road class's lower limit for heavy vehicles and counts as
        /// heavy for road wear and noise: buses, trolleybuses and coaches, and lorries
        /// (<see cref="ClassFor"/>).
        /// </summary>
        public bool IsHeavy(TravelMode mode) => mode == TravelMode.Bus || (ClassFor(mode) & VehicleClasses.Lorry) != 0;

        /// <summary>
        /// The kind of vehicle it is for turn bans and lanes closed to some (issues #161 and #166,
        /// <see cref="Turn.ClosedTo"/>, <see cref="Lane.ClosedTo"/>): driving as a car, its
        /// <see cref="Class"/> when set, else a lorry when it is at least <see cref="HeavyFromLength"/>
        /// long; otherwise the mode's usual class.
        /// </summary>
        public VehicleClasses ClassFor(TravelMode mode) =>
            mode != TravelMode.Car ? TrafficNetwork.ClassOf(mode)
            : Class != VehicleClasses.None ? Class
            : Length >= HeavyFromLength ? VehicleClasses.Lorry : VehicleClasses.Car;
    }

    /// <summary>Why an agent waiting at a junction has not been let through.</summary>
    public enum WaitReason : byte
    {
        None,
        Signal,
        GiveWay,
        StopSign,
        Conflict,

        /// <summary>The lane after the junction is full: going now would block the box.</summary>
        NoRoom,

        /// <summary>A level crossing's barriers are down for a train.</summary>
        Barrier,
    }

    /// <summary>
    /// A vehicle or pedestrian on a trip. Moved by <see cref="TrafficSim"/>, read
    /// by presentation; nothing else writes it.
    /// </summary>
    public sealed class TrafficAgent
    {
        public int Id { get; internal set; }
        public TravelMode Mode { get; internal set; }
        public AgentProfile Profile { get; internal set; }
        public Route Route { get; internal set; }

        /// <summary>Index into <see cref="Route"/>'s steps.</summary>
        public int Step { get; internal set; }

        /// <summary>
        /// Metres along the current step in the direction of travel. Exact for
        /// agents moved every tick; for agents moved by events, use
        /// <see cref="TrafficSim.CurrentDistance"/>.
        /// </summary>
        public float Distance { get; internal set; }

        /// <summary>Metres per second.</summary>
        public float Speed { get; internal set; }

        /// <summary>
        /// Metres per second it is going now, in either mode: an agent moved by
        /// events keeps its free-run speed in <see cref="Speed"/> while it waits
        /// at the end of the run, so it counts as standing then. Read only (the
        /// traffic map mode).
        /// </summary>
        public float CurrentSpeed => !Ticked && Queued ? 0f : Speed;

        /// <summary>True while moved every tick, false while moved by events.</summary>
        public bool Ticked { get; internal set; }

        public bool Spawned { get; internal set; }
        public bool Finished { get; internal set; }

        /// <summary>Finished by reaching its destination (not removed).</summary>
        public bool Arrived { get; internal set; }
        public bool IsVehicle => Mode != TravelMode.Walk;

        public int EndLane { get; internal set; }
        public float EndDistance { get; internal set; }
        public ulong DepartTick { get; internal set; }

        /// <summary>When it first set off: a retry after a gridlock keeps it, so the trip's time counts the wait.</summary>
        public ulong SpawnTick { get; internal set; }

        /// <summary>
        /// Times it was taken off in a gridlock and queued to go again from where it was
        /// (<see cref="OpenSkylines.Core.Traffic.GridlockLog"/>). While it waits it is pending,
        /// not finished: <see cref="TrafficSim.TripEnded"/> is raised once, with the trip's real end.
        /// </summary>
        public int GridlockRetries { get; internal set; }

        /// <summary>
        /// Driving beyond the governed municipality as part of the summed flows
        /// (<see cref="TrafficSim.Outside"/>), not as an agent: pending, not on any lane,
        /// with its route from where it was handed over; it comes back at the first
        /// governed lane after the stretch, or arrives there if its trip ends outside.
        /// </summary>
        public bool Beyond { get; internal set; }

        /// <summary>
        /// A van or lorry loading at the kerb with no bay (issue #182): the tick until which it stands
        /// in its lane at its destination, a standing obstacle the traffic behind queues at or changes
        /// lanes round (<see cref="TrafficSim.StandAtEnd"/>); its trip ends then. 0 when it does not
        /// stand. Saved (traffic.agents version 10).
        /// </summary>
        public ulong StandingUntil { get; internal set; }

        /// <summary>Standing in its lane at its destination (<see cref="StandingUntil"/>).</summary>
        public bool Standing => StandingUntil != 0 && !Finished;

        /// <summary>Times it was handed over to the summed flows beyond the municipality on this trip.</summary>
        public int HandOvers { get; internal set; }

        /// <summary>The turn the agent asked for, or -1.</summary>
        public int RequestedTurn { get; internal set; } = -1;

        public bool Granted { get; internal set; }
        public WaitReason Waiting { get; internal set; }

        /// <summary>
        /// The lane it last changed from, or -1 (never changed, or put back after a road edit).
        /// With <see cref="LaneChangeTick"/>, drawing slides it across, and it waits a while
        /// before choosing to change again (<see cref="TrafficSim"/>, lane changes).
        /// </summary>
        public int LaneChangedFrom { get; internal set; } = -1;

        /// <summary>The tick of its last lane change (meaningful while <see cref="LaneChangedFrom"/> is set).</summary>
        public ulong LaneChangeTick { get; internal set; }

        /// <summary>
        /// The tick its trip ended (meaningful once <see cref="Finished"/>). A finished agent is
        /// kept for <see cref="TrafficSim.FinishedKeptTicks"/> after it, then forgotten: its id
        /// then reads as a bare finished agent (<see cref="TrafficSim.Agents"/>).
        /// </summary>
        public ulong FinishTick { get; internal set; }

        public RouteStep CurrentStep => Route.Steps[Step];
        public bool OnLastStep => Step == Route.Steps.Count - 1;

        // Event mode.
        internal ulong EnterTick;
        internal float EnterDistance;
        internal ulong FreeExitTick;
        internal int EventGeneration;

        /// <summary>Event mode: reached the end of its free run and waits (behind a leader, or at the line).</summary>
        internal bool Queued;

        internal ulong RequestTick;
        internal ulong StoppedSince = ulong.MaxValue;
        internal int BlockedLane = -1;
        internal ulong LastProgressTick;

        /// <summary>
        /// Its place in the queue of its lane or turn (#553): kept by the traffic as vehicles join
        /// and leave, and checked before use (TrafficSim.QueueIndex), so a stale one only costs a
        /// search. Not saved: worked out again from the queues.
        /// </summary>
        internal int QueueIndex = -1;

        /// <summary>
        /// Drawing only (#554): where it was drawn along its step, worked out for its whole queue
        /// at once, and the draw generation that was for (TrafficSim.DrawDistance). Never read by the simulation.
        /// </summary>
        internal float DrawDistance;
        internal long DrawStamp = -1;
    }
}
