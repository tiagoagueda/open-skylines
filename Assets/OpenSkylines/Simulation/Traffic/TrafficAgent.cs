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

        /// <summary>The vehicle asset to draw (&lt;package&gt;/&lt;asset&gt;), when the agent is one particular model (a line's bus); null: any of <see cref="Role"/>.</summary>
        public string Model;

        /// <summary>The vehicle role it is drawn as when <see cref="Model"/> is missing; null: from the shared profiles.</summary>
        public string Role;

        public static readonly AgentProfile Car = new() { Length = 4.5f, MaxSpeed = 16.7f, Accel = 1.5f, Decel = 2.5f, MinGap = 2f, Headway = 1.2f };
        public static readonly AgentProfile Truck = new() { Length = 10f, MaxSpeed = 22.2f, Accel = 0.8f, Decel = 2f, MinGap = 2.5f, Headway = 1.6f };
        public static readonly AgentProfile Bus = new() { Length = 12f, MaxSpeed = 13.9f, Accel = 1f, Decel = 2f, MinGap = 2.5f, Headway = 1.5f };
        public static readonly AgentProfile Bike = new() { Length = 1.8f, MaxSpeed = 5.5f, Accel = 1f, Decel = 2f, MinGap = 1f, Headway = 1f };
        public static readonly AgentProfile Pedestrian = new() { Length = 0.5f, MaxSpeed = 1.4f, Accel = 1f, Decel = 1f, MinGap = 0f, Headway = 0f };

        public static AgentProfile For(TravelMode mode) => mode switch
        {
            TravelMode.Bus => Bus,
            TravelMode.Bike => Bike,
            TravelMode.Walk => Pedestrian,
            _ => Car,
        };

        /// <summary>Lane space a stopped vehicle takes, used for "don't block the box".</summary>
        public float Footprint => Length + MinGap;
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
        public ulong SpawnTick { get; internal set; }

        /// <summary>The turn the agent asked for, or -1.</summary>
        public int RequestedTurn { get; internal set; } = -1;

        public bool Granted { get; internal set; }
        public WaitReason Waiting { get; internal set; }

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
    }
}
