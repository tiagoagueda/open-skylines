using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>How a line, cable, pipe or road module did at the last solve.</summary>
    public struct LineStatus
    {
        /// <summary>Watts or millilitres per second, either way.</summary>
        public long Flow;

        /// <summary>Thousandths of capacity.</summary>
        public int LoadPermille;

        public bool Tripped;

        /// <summary>Water: pressure at the line's middle, kilopascals (0 when dry).</summary>
        public int PressureKpa;

        /// <summary>Whether anything flows or is supplied through it at all.</summary>
        public bool Live;

        /// <summary>Sewers and drains: it cannot run either way, the ground rises too much for its fall.</summary>
        public bool NoFall;
    }

    /// <summary>A wind turbine at the last solve (issue #246): its wind and its farm.</summary>
    public struct WindTurbineStatus
    {
        /// <summary>The farm substation its array cables reach, or Entity.Null.</summary>
        public Entity Farm;

        public WindTurbineReading Reading;

        /// <summary>Its site's height above the ground round it, metres (0 offshore); see <see cref="WindFarms.Relief"/>.</summary>
        public float ReliefMetres;
    }

    /// <summary>How a facility did at the last solve.</summary>
    public struct FacilityStatus
    {
        /// <summary>Watts or millilitres per second produced, passed through, or (reservoirs) given out (negative while filling).</summary>
        public long Output;

        /// <summary>The most it could have given now (after sun, river flow and power).</summary>
        public long Available;

        /// <summary>For facilities that need electricity (pumps, treatment, desalination).</summary>
        public bool NeedsPower;
        public bool Powered;

        /// <summary>Watts of electricity it draws.</summary>
        public long PowerDraw;

        public bool Tripped;

        /// <summary>Treatment works: millilitres per second spilled untreated.</summary>
        public long Overflow;

        /// <summary>Wells: how the groundwater under it is doing.</summary>
        public WellState Well;

        public bool IsWell;

        /// <summary>Retention basins: millilitres per second let out of what it holds, and where to (issue #241).</summary>
        public long Released;
        public BasinOutlet ReleasedTo;
    }

    /// <summary>Where a retention basin lets out what it holds (issue #241).</summary>
    public enum BasinOutlet : byte
    {
        /// <summary>It holds nothing, or nothing can take it.</summary>
        None,
        /// <summary>Straight into the river, lake or sea it stands by.</summary>
        Water,
        /// <summary>Through the storm drains to an outfall (or a works).</summary>
        Drains,
        /// <summary>Into a sewer within reach, to the treatment works.</summary>
        Sewer,
        /// <summary>Only soaking through its floor into the ground: slowly.</summary>
        Ground,
    }

    /// <summary>Charging bays at the kerb, from the roads' parking layouts, at the last solve.</summary>
    public struct ChargerTotals
    {
        /// <summary>Charge points on roads.</summary>
        public int Bays;

        /// <summary>Charge points with power.</summary>
        public int Powered;

        /// <summary>Charge points on roads without a suitable cable (low voltage; medium voltage for 150 kW).</summary>
        public int NotConnected;

        /// <summary>Average watts they draw.</summary>
        public long Watts;
    }

    /// <summary>Totals of one utility.</summary>
    public struct UtilityTotals
    {
        public long Demand;
        public long Served;
        public long Capacity;
        public int Consumers;
        public int Ok;
        /// <summary>Consumers with a problem (see the per-kind counts in <see cref="UtilityStatus"/>).</summary>
        public int Problems;
        public int NotConnected;

        /// <summary>Power: what the lines lose carrying it, watts, lower the higher their voltage (<see cref="Core.Utilities.Transmission"/>, issue #249).</summary>
        public long Losses;
    }

    /// <summary>
    /// The outcome of the last utility solve, for overlays, panels and the
    /// console. Written by <see cref="UtilitySystem"/> only; read-only for
    /// everyone else. Not saved: it is rebuilt by the next solve.
    /// </summary>
    public static class UtilityStatus
    {
        public static readonly Dictionary<Entity, LineStatus> Lines = new Dictionary<Entity, LineStatus>();

        /// <summary>Road modules, by segment and kind (power modules of different voltages are told apart by rating).</summary>
        public static readonly Dictionary<(Entity segment, UtilityKind kind, ushort rating), LineStatus> Modules = new Dictionary<(Entity, UtilityKind, ushort), LineStatus>();

        public static readonly Dictionary<Entity, FacilityStatus> Facilities = new Dictionary<Entity, FacilityStatus>();

        /// <summary>Wind farms by their substation (issue #43): the turbines its array cables reach and what they give now.</summary>
        public static readonly Dictionary<Entity, WindFarmSummary> WindFarms = new Dictionary<Entity, WindFarmSummary>();

        /// <summary>Wind turbines (issue #246): their wind this hour and the farm substation their array cables reach (Entity.Null for none).</summary>
        public static readonly Dictionary<Entity, WindTurbineStatus> WindTurbines = new Dictionary<Entity, WindTurbineStatus>();

        /// <summary>The wind the turbines were solved with: the hour's mean wind, or the stand-in without a sky.</summary>
        public static OpenSkylines.Core.Sky.WeatherState Wind;

        public static UtilityTotals Power;
        public static UtilityTotals Water;
        public static ChargerTotals Chargers;

        /// <summary>Roads with charging bays: whether their chargers have power.</summary>
        public static readonly Dictionary<Entity, bool> ChargerPower = new Dictionary<Entity, bool>();

        public static int Tripped;
        public static int Shed;
        public static int Dry;
        public static int LowPressure;
        public static int HighPressure;
        public static int Short;

        /// <summary>Gas (watts burned), district heat (watts of heat) and fibre (premises lit), as for power.</summary>
        public static UtilityTotals Gas, Heat, Fibre;

        /// <summary>Telephone lines (pairs in use), as for fibre.</summary>
        public static UtilityTotals Copper;

        /// <summary>Cable television taps in use, as for fibre.</summary>
        public static UtilityTotals Coax;

        /// <summary>What buildings get from the telecommunications network as a whole: by technology, speed and television.</summary>
        public static TelecomTotals Telecom;

        /// <summary>Mobile coverage and capacity anywhere as the last solve left the cells, for the street coverage map mode (#578); null before the first.</summary>
        public static TelecomCoverage PhoneCoverage;

        /// <summary>Buildings whose gas or district heat is cut while it is cold enough to need it.</summary>
        public static int HeatCut;

        /// <summary>Heat the district heating pipes lost to the ground at the last solve, watts (issue #251).</summary>
        public static long HeatLoss;

        public static UtilityTotals Sewage;
        public static UtilityTotals Storm;

        /// <summary>Buildings whose sewage backs up, or that are on sewers leading nowhere.</summary>
        public static int SewageBackedUp;
        public static int SewageNoOutlet;

        /// <summary>Millilitres per second of sewage treated, and spilled untreated by full or unpowered works.</summary>
        public static long SewageTreated;
        public static long SewageOverflow;

        /// <summary>Millilitres per second of wastewater soaking into the ground (no sewer, or backing up).</summary>
        public static long SewageLeaking;

        /// <summary>Millilitres per second of rain reaching drains, sewers or the street, and what the drains could not carry.</summary>
        public static long StormRunoff;
        public static long StormBackedUp;

        /// <summary>Buildings flooded by rain the drains cannot take, and road segments with water standing on them (at least <see cref="StreetFlooding.DampMm"/>).</summary>
        public static int FloodedBuildings;
        public static readonly HashSet<Entity> FloodedSegments = new HashSet<Entity>();

        /// <summary>Road segments under so much water that cars cannot use them (see <see cref="StreetWater"/>).</summary>
        public static int ClosedSegments;

        public static int WellsLow;
        public static int WellsPolluted;
        public static int WellsClosed;
        public static int WellsDry;

        public static WeatherSample Weather;
        public static int SolarPermille;

        /// <summary>Homes with rooftop solar and what their panels made at the last solve (issue #36).</summary>
        public static RooftopSolarTotals Rooftop;
        public static int RiverPermille;

        /// <summary>Calendar time of the last solve; 0 before the first.</summary>
        public static long SolvedAtMs;

        /// <summary>Changes after every solve, so views know to refresh.</summary>
        public static uint Revision;

        /// <summary>
        /// Each network's graph at the last solve, with its flows (null for water): what the selected card's checklist
        /// looks into (issue #609). Nodes and links are tagged with entity indices; sources with their facility's.
        /// </summary>
        public static readonly Dictionary<UtilityKind, (UtilityGraph graph, PowerResult result)> Graphs =
            new Dictionary<UtilityKind, (UtilityGraph, PowerResult)>();

        /// <summary>What a district's electricity or water hangs on alone (issue #738).</summary>
        public static readonly List<DistrictSinglePoint> SinglePoints = new List<DistrictSinglePoint>();

        public static void Clear()
        {
            Graphs.Clear();
            SinglePoints.Clear();
            Lines.Clear();
            Modules.Clear();
            Facilities.Clear();
            WindFarms.Clear();
            WindTurbines.Clear();
            Wind = default;
            Power = default;
            Water = default;
            Chargers = default;
            ChargerPower.Clear();
            Sewage = default;
            Storm = default;
            Gas = Heat = Fibre = Copper = Coax = default;
            Telecom = default;
            PhoneCoverage = null;
            HeatCut = 0;
            HeatLoss = 0;
            SewageBackedUp = SewageNoOutlet = FloodedBuildings = 0;
            SewageTreated = SewageOverflow = SewageLeaking = StormRunoff = StormBackedUp = 0;
            WellsLow = WellsPolluted = WellsClosed = WellsDry = 0;
            FloodedSegments.Clear();
            ClosedSegments = 0;
            Tripped = Shed = Dry = LowPressure = HighPressure = Short = 0;
            Weather = default;
            SolarPermille = RiverPermille = 0;
            SolvedAtMs = 0;
            Revision++;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }
}
