using OpenSkylines.Core.Networks;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// Singleton for the utility networks as a whole. <see cref="Version"/>
    /// changes on every edit (a line, a facility, an operator), so the solver
    /// knows to rebuild its graphs; road edits are tracked through
    /// <c>RoadNetwork.Version</c>.
    /// </summary>
    public struct UtilityNetworks : IComponentData
    {
        public uint Version;

        /// <summary>One bit per <see cref="UtilityLayer"/>: set when the municipality hands that layer to a concessionaire.</summary>
        public uint ConcessionBits;

        /// <summary>One bit per <see cref="UtilityLayer"/>: set once the operator was chosen in this game, so the ruleset's default no longer applies.</summary>
        public uint OperatorChosenBits;

        public readonly UtilityOperator Operator(UtilityLayer layer, UtilityRules rules)
        {
            uint bit = 1u << (int)layer;
            if ((OperatorChosenBits & bit) == 0)
            {
                return rules?.Layer(layer).DefaultOperator ?? UtilityOperator.Direct;
            }

            return (ConcessionBits & bit) != 0 ? UtilityOperator.Concession : UtilityOperator.Direct;
        }

        public void SetOperator(UtilityLayer layer, UtilityOperator op)
        {
            uint bit = 1u << (int)layer;
            OperatorChosenBits |= bit;
            ConcessionBits = op == UtilityOperator.Concession ? ConcessionBits | bit : ConcessionBits & ~bit;
        }
    }

    /// <summary>
    /// A connection point of a drawn utility network: a pole, a cable joint, a
    /// pipe junction, or one side of a facility. Lines run between points.
    /// </summary>
    public struct UtilityPoint : IComponentData
    {
        public float3 Position;
        public UtilityKind Kind;

        /// <summary>Power: voltage (units of 100 V). Water: 0, pipes of any size join.</summary>
        public ushort Rating;

        /// <summary>The road junction this point stands at, so it joins the road's underground modules there; Entity.Null if none.</summary>
        public Entity RoadNode;

        /// <summary>The facility this point belongs to, or Entity.Null for a plain junction.</summary>
        public Entity Facility;

        /// <summary>Which side of the facility: 0 the main (or high-voltage, or inlet) side, 1 the low-voltage or outlet side.</summary>
        public byte Side;
    }

    /// <summary>A drawn power line or water pipe between two points.</summary>
    public struct UtilityLine : IComponentData
    {
        public Entity A;
        public Entity B;

        /// <summary>Line type id from <see cref="UtilityCatalog"/>.</summary>
        public FixedString64Bytes Type;

        /// <summary>Metres along the ground, end to end.</summary>
        public float Length;
    }

    /// <summary>A placed utility facility: a plant, a substation, a reservoir, an outside connection.</summary>
    public struct UtilityFacility : IComponentData
    {
        /// <summary>Facility type id from <see cref="UtilityCatalog"/>.</summary>
        public FixedString64Bytes Type;

        public float3 Position;

        /// <summary>Rotation about the vertical, radians.</summary>
        public float Yaw;

        /// <summary>Points of the facility (<see cref="UtilityPoint"/> entities); B is Entity.Null for one-sided facilities.</summary>
        public Entity PointA;
        public Entity PointB;

        /// <summary>Outside connections: capacity agreed with the national or regional operator (watts or mL/s); 0 means the catalogue's.</summary>
        public long CapacityOverride;

        /// <summary>Reservoirs: water held now, litres.</summary>
        public long StoredLitres;
    }

    /// <summary>
    /// Anything that uses power and water: buildings (when zoning arrives) and,
    /// until then, the stand-in demand blocks. The utility system connects it to
    /// the nearest low-voltage line and water main within reach and writes what
    /// it gets into <see cref="UtilityService"/>.
    /// </summary>
    public struct UtilityConsumer : IComponentData
    {
        public float3 Position;
        public ConsumerCategory Category;

        /// <summary>Households or jobs.</summary>
        public int Units;

        /// <summary>Floors above ground, ground floor included; sets the water pressure the building needs.</summary>
        public int Floors;

        /// <summary>Higher is shed last in a power shortage (hospitals, water pumps).</summary>
        public int Priority;

        /// <summary>
        /// Where its service connections leave it: the middle of its plot's
        /// street front, so it joins whatever runs along or under that street.
        /// Only when <see cref="HasFront"/>; else <see cref="Position"/>.
        /// </summary>
        public float3 Front;
        public bool HasFront;

        /// <summary>The point its service connections are taken from.</summary>
        public readonly float3 ServicePoint => HasFront ? Front : Position;
    }

    /// <summary>What heats a building: district heating or gas where it is connected to them, else electricity.</summary>
    public enum HeatSource : byte
    {
        Electric,
        Gas,
        District,
    }

    /// <summary>What a consumer gets, written by the utility system after each solve.</summary>
    public struct UtilityService : IComponentData
    {
        /// <summary>Gas, district heat and fibre: served (On), cut (Shed or Tripped), or not connected, as for power.</summary>
        public PowerService Gas, Heat, Fibre;

        /// <summary>What heats it now (district heating first, then gas, else electricity).</summary>
        public HeatSource HeatedBy;

        /// <summary>Its heating is cut: the gas or district heat it relies on does not reach it.</summary>
        public readonly bool HeatCut => (HeatedBy == HeatSource.Gas && Gas != PowerService.On) || (HeatedBy == HeatSource.District && Heat != PowerService.On);

        public readonly bool HasFibre => Fibre == PowerService.On;

        /// <summary>Its telephone line: served, cut (the exchange or a cable over capacity), or not connected.</summary>
        public PowerService Copper;

        /// <summary>Its cable television line: served, cut (the headend down or a cable over capacity), or not connected.</summary>
        public PowerService Coax;

        /// <summary>Telecommunications: what its internet comes over and how fast it is at the busy hour, kbit/s.</summary>
        public TelecomTechnology Data;
        public long DataKbps;

        /// <summary>How it gets television, or None.</summary>
        public TelecomTechnology Television;

        /// <summary>Its internet is slower than people expect this year (<see cref="Telecom.ExpectedKbps"/>).</summary>
        public bool BroadbandShort;

        public PowerService Power;
        public WaterService Water;
        public int WaterPressureKpa;

        /// <summary>Where its wastewater goes: a sewer that takes it all, or not.</summary>
        public DrainService Sewage;

        /// <summary>Its roof and yard drains: a storm drain (or a combined sewer) that takes the rain, or not. Ok when it is dry.</summary>
        public DrainService Storm;

        /// <summary>Calendar time its sewage began backing up or having nowhere to go, or 0 while it drains.</summary>
        public long SewageOutageSinceMs;

        /// <summary>Calendar time the current power outage began, or 0 while powered.</summary>
        public long PowerOutageSinceMs;

        /// <summary>Calendar time the current water outage began, or 0 while supplied.</summary>
        public long WaterOutageSinceMs;

        /// <summary>What it used at the solve, for its utility bills (<see cref="UtilityTariffs"/>).</summary>
        public UtilityMeter Meter;

        public readonly bool HasPower => Power == PowerService.On;
        /// <summary>Its wastewater gets away (a building without water lets none out, so it has no problem either).</summary>
        public readonly bool HasSewage => Sewage == DrainService.Ok;

        public readonly bool HasWater => Water == WaterService.Ok || Water == WaterService.LowPressure || Water == WaterService.HighPressure || Water == WaterService.Short;
    }

    /// <summary>
    /// A building's connections to the electricity grid, water mains and sewers
    /// over its life (<see cref="HookupState"/>), so one never connected is told
    /// from one with an outage. The state is saved with the building; <see cref="Missing"/>
    /// is worked out again after each utility solve.
    /// </summary>
    public struct UtilityHookup : IComponentData
    {
        public HookupState State;

        /// <summary>The networks the city has that have never reached it, past the grace period, at the last solve.</summary>
        public HookupNetworks Missing;
    }
}
