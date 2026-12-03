using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>A structure drawn along a line at the ground or the water (issue #38); kept in saves, so values never change.</summary>
    public enum WallKind : byte
    {
        /// <summary>Holds a step in the ground instead of a slope.</summary>
        Retaining = 1,

        /// <summary>A concrete wall with a crest: water does not cross it below the crest.</summary>
        FloodWall = 2,

        /// <summary>An earth bank with a crest: cheap and wide, washes away sooner when overtopped.</summary>
        Levee = 3,

        /// <summary>A vertical wall at the water's edge, dredged to a depth that sets what can moor there.</summary>
        Quay = 4,
    }

    /// <summary>How a retaining wall holds its step (issue #38).</summary>
    public enum RetainingType : byte
    {
        /// <summary>Mass concrete or masonry: holds by its weight; low walls.</summary>
        Gravity = 0,

        /// <summary>Reinforced concrete on a footing: the usual wall up to about 10 m.</summary>
        Cantilever = 1,

        /// <summary>Steel sheet piles driven into the ground: quick, but not into hard rock.</summary>
        SheetPile = 2,
    }

    /// <summary>A canal's banks (issue #38).</summary>
    public enum CanalBank : byte
    {
        /// <summary>Earth banks: cheap, but they take land and need the bank raised where the water stands above the ground.</summary>
        Earth = 0,

        /// <summary>Walled both sides: vertical, so the canal takes only its width.</summary>
        Walled = 1,
    }

    /// <summary>What a canal is for (issue #38). Only <see cref="Navigation"/> canals carry boats and have locks; the others step down at weirs.</summary>
    public enum CanalUse : byte
    {
        Navigation = 0,
        Drainage = 1,
        Irrigation = 2,
        MillRace = 3,

        /// <summary>A storm channel: also carries floodwater.</summary>
        StormChannel = 4,
    }

    /// <summary>Where a high water comes from (issue #38).</summary>
    public enum HighWaterKind : byte
    {
        /// <summary>The sea raised by a storm, on top of the tide.</summary>
        StormSurge = 1,

        /// <summary>A river over its banks.</summary>
        RiverFlood = 2,
    }

    /// <summary>What happened at a step of the waterworks, for notices.</summary>
    public enum WaterworksEventKind : byte
    {
        HighWaterRising,
        HighWaterOver,
        Overtopped,
        Breached,
    }

    /// <summary>One thing that happened at a step (<see cref="Waterworks.TakeEvents"/>).</summary>
    public struct WaterworksEvent
    {
        public WaterworksEventKind Kind;

        /// <summary>The wall or the high water it is about.</summary>
        public int Id;

        public WallKind Wall;
        public float X, Z;

        /// <summary>Water over the crest (overtopping, breaches) or the rise (high water), metres.</summary>
        public float DepthM;
    }

    /// <summary>A gate in a flood wall or levee (issue #38): open, water passes it as if there were no wall; closed, it holds as the wall does.</summary>
    public sealed class WallGate
    {
        /// <summary>Metres along the wall's line.</summary>
        public float Along;

        public float WidthM;
        public bool Closed;
    }

    /// <summary>
    /// A retaining wall, flood wall, levee or quay (issue #38), drawn along a
    /// line of map points (x, z). Flood walls, levees and quays hold water
    /// below their crest (<see cref="PlayWater.SetCrests"/>); a retaining
    /// wall holds a step in the ground, written to layer 1 and adaptive detail when built.
    /// </summary>
    public sealed class WaterWall
    {
        public int Id;
        public WallKind Kind;
        public RetainingType Type;
        public float[] Xs, Zs;

        /// <summary>The crest (flood walls, levees, quays) or the top of the retained ground (retaining walls), metres.</summary>
        public float TopY;

        /// <summary>A retaining wall's low side, metres (NaN: the ground was left there); a quay's dredged bed.</summary>
        public float FootY;

        /// <summary>A retaining wall holds its high ground on the left of the line (seen from its first point).</summary>
        public bool HighSideLeft;

        /// <summary>A quay: the mean water surface in front of it and how far the tide falls below it, metres.</summary>
        public float WaterY, TideFallM;

        public float LengthM, MaxHeightM, MeanHeightM, FoundationDepthM;
        public DigClass Ground;
        public long CostCents;

        /// <summary>The ruleset gives this kind of work to the state: the city pays neither its building nor its upkeep.</summary>
        public bool StateOwned;

        public long BuiltMs;
        public int Bollards;

        public readonly List<WallGate> Gates = new List<WallGate>();

        /// <summary>Where it broke, metres along the line (NaN: whole), and how wide the gap is.</summary>
        public float BreachAlong = float.NaN, BreachWidthM;

        /// <summary>Seconds overtopped in the high water now; the deepest overtopping of its life, metres.</summary>
        public double OvertopS;
        public float OvertopM, MaxOvertopM;
        public bool OvertopNoticed;

        public bool Breached => !float.IsNaN(BreachAlong);

        /// <summary>
        /// A retaining wall built with a road or a building pad (issue #571):
        /// the top and the foot at each point of its line, metres (null: one
        /// <see cref="TopY"/> and <see cref="FootY"/> for the whole wall).
        /// </summary>
        public float[] Tops, Feet;

        /// <summary>A developer's wall, built with a building's pad: the city neither paid for it nor keeps it.</summary>
        public bool Private;

        /// <summary>The road segment (its persistent id) whose cutting or embankment this wall holds (issue #571); 0 for none. It comes down with the road.</summary>
        public ulong RoadId;

        /// <summary>The top at point <paramref name="k"/> of the line.</summary>
        public float TopAt(int k) => Tops != null && k >= 0 && k < Tops.Length ? Tops[k] : TopY;

        /// <summary>The foot at point <paramref name="k"/> of the line (NaN: the ground).</summary>
        public float FootAt(int k) => Feet != null && k >= 0 && k < Feet.Length ? Feet[k] : FootY;

        /// <summary>Flood walls, levees and quays hold water back; retaining walls hold ground.</summary>
        public bool HoldsWater => Kind == WallKind.FloodWall || Kind == WallKind.Levee || Kind == WallKind.Quay;

        /// <summary>Upkeep, cents a month (none for a developer's wall).</summary>
        public long UpkeepCentsPerMonth => Private ? 0 : CostCents * WaterworksDesign.UpkeepPermillePerYear / 12_000;

        /// <summary>A quay: water in front of it at a tide (metres above or below mean sea level; 0 where there is none), metres.</summary>
        public float DepthAt(float tideOffset) => Kind == WallKind.Quay ? WaterY + tideOffset - FootY : 0f;

        /// <summary>A quay: the least water in front of it, at the lowest tide, metres.</summary>
        public float LeastDepthM => DepthAt(-TideFallM);

        /// <summary>Whether a vessel of this draught can lie at the quay at a tide, with <see cref="WaterworksDesign.UnderKeelM"/> under its keel.</summary>
        public bool CanMoor(float draughtM, float tideOffset) => Kind == WallKind.Quay && !Breached && DepthAt(tideOffset) - WaterworksDesign.UnderKeelM >= draughtM;

        /// <summary>The deepest-drawing vessel that can always lie here, whatever the tide, metres.</summary>
        public float MaxDraughtM => Kind == WallKind.Quay ? Math.Max(0f, LeastDepthM - WaterworksDesign.UnderKeelM) : 0f;

        internal List<(int i, int j, float along)> Cells;
    }

    /// <summary>A reach of a canal at one level, between locks or weirs (issue #38): one <see cref="WaterBodyKind.Canal"/> body of play-time water.</summary>
    public sealed class CanalPound
    {
        public float Level;

        /// <summary>Metres along the canal's line where it starts and ends.</summary>
        public float FromAlong, ToAlong;

        /// <summary>Its body in <see cref="PlayWater"/>, 0 when none.</summary>
        public int BodyId;
    }

    /// <summary>A lock (navigable canals) or weir (the others) where a canal steps from one level to the next (issue #38).</summary>
    public sealed class CanalLock
    {
        public float X, Z, Along;

        /// <summary>The water above and below it, metres.</summary>
        public float Upper, Lower;

        /// <summary>A lock boats pass through; false for a weir or drop.</summary>
        public bool Navigable;

        public float RiseM => Math.Abs(Upper - Lower);
    }

    /// <summary>
    /// A canal (issue #38): dug along a line at the width and depth the
    /// player chose at each point, with earth or walled banks, in pounds at
    /// one level each joined by locks or weirs where the ground climbs.
    /// </summary>
    public sealed class WaterCanal
    {
        public int Id;
        public float[] Xs, Zs, Widths, Depths;
        public CanalBank Bank;
        public CanalUse Use;
        public float LengthM, MinWidthM, MinDepthM;

        /// <summary>The water it fills from at its first point (a river, lake or the sea), metres; NaN when it starts dry.</summary>
        public float SourceLevel = float.NaN;

        public long CostCents;
        public bool StateOwned;
        public long BuiltMs;
        public readonly List<CanalPound> Pounds = new List<CanalPound>();
        public readonly List<CanalLock> Locks = new List<CanalLock>();

        public bool Navigable => Use == CanalUse.Navigation;

        /// <summary>Upkeep, cents a month.</summary>
        public long UpkeepCentsPerMonth => CostCents * WaterworksDesign.UpkeepPermillePerYear / 12_000;

        /// <summary>The widest boat it carries, metres (0 for a canal that is not navigable).</summary>
        public float MaxBeamM => Navigable ? Math.Max(0f, Math.Min(MinWidthM - 2f * WaterworksDesign.BankClearanceM, WaterworksDesign.LockChamberWidthM)) : 0f;

        /// <summary>The deepest-drawing boat it carries, metres (0 when not navigable).</summary>
        public float MaxDraughtM => Navigable ? Math.Max(0f, MinDepthM - WaterworksDesign.UnderKeelM) : 0f;

        /// <summary>The highest boat above the water it carries (bridges over it, issue #35), metres; NaN while nothing is known to cross it.</summary>
        public float MaxAirDraughtM = float.NaN;

        /// <summary>
        /// Storm water the drains let into it at the last drainage solve, m³/s
        /// (drainage and storm channels, issue #571); carried to its last point
        /// and into the river there. Worked out each solve, not saved.
        /// </summary>
        public double StormM3s;

        /// <summary>Its waterway class (CEMT, 0 for small craft only) from <see cref="MaxBeamM"/> and <see cref="MaxDraughtM"/>.</summary>
        public int WaterwayClass => WaterworksDesign.CemtClass(MaxBeamM, MaxDraughtM);

        /// <summary>Whether a boat of this beam, draught and height above the water can use the whole canal.</summary>
        public bool Carries(float beamM, float draughtM, float airDraughtM = 0f) =>
            Navigable && beamM <= MaxBeamM && draughtM <= MaxDraughtM && (float.IsNaN(MaxAirDraughtM) || airDraughtM <= MaxAirDraughtM);

        /// <summary>The pound (index) at a distance along the line.</summary>
        public int PoundAt(float along)
        {
            for (int k = 0; k < Pounds.Count; k++)
            {
                if (along <= Pounds[k].ToAlong) return k;
            }

            return Pounds.Count - 1;
        }
    }

    /// <summary>One place a high water raises: a <see cref="WaterBodyKind.Flood"/> body there while it stands.</summary>
    public sealed class HighWaterStation
    {
        public float X, Z;
        public int I, J;

        /// <summary>The water's own level there before it rose (a river's surface, the mean sea level), metres.</summary>
        public float BaseLevel;

        /// <summary>The flood body, 0 before the water reaches it, -1 after it has gone.</summary>
        public int BodyId;
    }

    /// <summary>
    /// A high water (issue #38): a storm surge on the sea (on top of the
    /// tide) or a river over its banks, rising by <see cref="RiseM"/> over
    /// <see cref="RiseS"/>, standing <see cref="HoldS"/>, then going down over
    /// <see cref="RecedeS"/>. Each station is a <see cref="WaterBodyKind.Flood"/>
    /// body, so flood walls, levees and quays hold it below their crests and
    /// flood damage reads it as any flood.
    /// </summary>
    public sealed class HighWater
    {
        public int Id;
        public HighWaterKind Kind;
        public long StartMs;
        public float RiseM;
        public double RiseS, HoldS, RecedeS;

        /// <summary>Half the side of each station's extent, samples.</summary>
        public int Radius;

        /// <summary>The highest the tide rises above mean sea level (a storm surge's peak comes on top of it), metres.</summary>
        public float TideRiseM;

        public readonly List<HighWaterStation> Stations = new List<HighWaterStation>();

        public double DurationS => RiseS + HoldS + RecedeS;

        /// <summary>The share of the rise standing at a time: up over the rise, held, then down; 0 before and after.</summary>
        public double ShareAt(long nowMs)
        {
            double t = (nowMs - StartMs) / 1000d;
            if (t <= 0) return 0;
            if (t < RiseS) return RiseS > 0 ? t / RiseS : 1;
            t -= RiseS;
            if (t < HoldS) return 1;
            t -= HoldS;
            return t < RecedeS ? 1 - t / RecedeS : 0;
        }

        /// <summary>The level at a station at a time, with the tide now (storm surges only), metres.</summary>
        public float LevelAt(HighWaterStation s, long nowMs, float tideNow) =>
            s.BaseLevel + (Kind == HighWaterKind.StormSurge ? tideNow : 0f) + (float)(RiseM * ShareAt(nowMs));

        /// <summary>The highest it can stand at a station, metres.</summary>
        public float PeakLevel(HighWaterStation s) => s.BaseLevel + (Kind == HighWaterKind.StormSurge ? TideRiseM : 0f) + RiseM;
    }

    /// <summary>What building a wall would do and cost (<see cref="Waterworks.PlanWall"/>).</summary>
    public sealed class WallPlan
    {
        public WallKind Kind;
        public RetainingType Type;
        public float[] Xs, Zs;
        public float TopY, FootY = float.NaN;
        public bool HighSideLeft;
        public float WaterY, TideFallM;
        public float LengthM, MaxHeightM, MeanHeightM, FoundationDepthM;
        public DigClass Ground;
        public float EarthBandM;
        public int Bollards;

        /// <summary>A wall along a road or a pad (issue #571, <see cref="Waterworks.PlanStepWalls"/>): top and foot at each point; null for one of each.</summary>
        public float[] Tops, Feet;

        /// <summary>Earth dug, filled and dredged, cubic metres.</summary>
        public double CutM3, FillM3, DredgeM3;

        public long CostCents;

        /// <summary>The changes to layer 1 (sample, new delta), in sample order.</summary>
        public readonly List<(int i, int j, float delta)> Changes = new List<(int i, int j, float delta)>();

        /// <summary>Why it cannot be built (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason;
    }

    /// <summary>What digging a canal would do and cost (<see cref="Waterworks.PlanCanal"/>).</summary>
    public sealed class CanalPlan
    {
        public float[] Xs, Zs, Widths, Depths;
        public CanalBank Bank;
        public CanalUse Use;
        public float LengthM, MinWidthM, MinDepthM;
        public float SourceLevel = float.NaN;
        public double CutM3, FillM3;
        public long CostCents;
        public readonly List<CanalPound> Pounds = new List<CanalPound>();
        public readonly List<CanalLock> Locks = new List<CanalLock>();
        public readonly List<(int i, int j, float delta)> Changes = new List<(int i, int j, float delta)>();

        /// <summary>Each pound's channel and the samples that hold it in (banks, the gates to the next pound), in sample order.</summary>
        public readonly List<List<(int i, int j)>> Channels = new List<List<(int i, int j)>>();
        public readonly List<List<(int i, int j)>> Barriers = new List<List<(int i, int j)>>();

        // Wet bank cells stay open to the source water during fine grading too.
        internal Func<int, int, float> BankWaterAt;

        public string Reason;
    }

    /// <summary>
    /// Figures for walls, levees, quays and canals (issue #38): sizes,
    /// limits and costs in cents, round figures from typical practice.
    /// </summary>
    public static class WaterworksDesign
    {
        /// <summary>Most points in a drawn line; longest wall and canal, metres.</summary>
        public const int MaxPoints = 512;
        public const float MaxWallLengthM = 20_000f;
        public const float MaxCanalLengthM = 50_000f;
        public const float MinLengthM = 5f;

        /// <summary>Tallest retaining wall of each type, metres.</summary>
        public static float MaxRetainingHeightM(RetainingType t) => t switch
        {
            RetainingType.Gravity => 6f,
            RetainingType.Cantilever => 10f,
            _ => 8f,
        };

        /// <summary>A step lower than this needs no wall, metres.</summary>
        public const float MinStepM = 0.3f;

        /// <summary>Tallest flood wall and levee above the ground, metres; a levee's crest width and side slopes (1:3).</summary>
        public const float MaxFloodWallHeightM = 8f, MaxLeveeHeightM = 10f, LeveeCrestWidthM = 3f, LeveeSlope = 3f;

        /// <summary>Retaining walls level the ground this far either side of the line by default, metres.</summary>
        public const float DefaultBandM = 16f;

        /// <summary>A quay's water in front is dredged this far out by default; its deepest berth, metres.</summary>
        public const float DefaultBerthWidthM = 24f, MaxBerthDepthM = 25f;

        /// <summary>A quay's crest stands at least this far above high water, metres.</summary>
        public const float QuayFreeboardM = 1f;

        /// <summary>One bollard every this many metres of quay.</summary>
        public const float BollardSpacingM = 20f;

        /// <summary>Water kept under a vessel's keel, metres.</summary>
        public const float UnderKeelM = 0.3f;

        /// <summary>A canal's water stands this far below its banks, metres.</summary>
        public const float FreeboardM = 0.5f;

        /// <summary>Narrowest and widest canal; shallowest and deepest, metres.</summary>
        public const float MinCanalWidthM = 1f, MaxCanalWidthM = 200f, MinCanalDepthM = 0.3f, MaxCanalDepthM = 15f;

        /// <summary>A canal is dug at most this deep below its banks before a lock (or weir) takes it up; stands at most this far above the ground on banks before it steps down, metres.</summary>
        public const float MaxCuttingM = 6f, MaxEmbankmentM = 2f;

        /// <summary>Highest rise of one lock or weir; shortest pound between two, metres.</summary>
        public const float MaxLockRiseM = 12f, MinPoundM = 150f;

        /// <summary>Deepest cutting and highest embankment a canal accepts anywhere, metres.</summary>
        public const float RefuseCuttingM = 25f, RefuseEmbankmentM = 10f;

        /// <summary>Clearance a boat keeps from each bank; the widest lock chamber, metres.</summary>
        public const float BankClearanceM = 1f, LockChamberWidthM = 25f;

        /// <summary>Canals and the rivers (issue #571): a lock chamber's water surface, m², and lockings a day; what a canal loses, mm a day over its water.</summary>
        public const double LockChamberM2 = 1_500d, LockingsPerDay = 12d, CanalLossMmPerDay = 10d;

        /// <summary>How fast water runs along a mill race, an irrigation canal and a drainage or storm channel at its least cross-section, m/s.</summary>
        public const double MillRaceSpeedMps = 0.5d, IrrigationSpeedMps = 0.3d, StormChannelSpeedMps = 1d;

        /// <summary>Upkeep a year, thousandths of the building cost.</summary>
        public const long UpkeepPermillePerYear = 10;

        /// <summary>A levee overtopped this long, or this deep, washes out; a flood wall when overtopped this deep for this long (its toe scoured).</summary>
        public const double LeveeBreachS = 1_800, WallBreachS = 3 * 3_600;
        public const float LeveeBreachM = 0.5f, WallBreachM = 1f;

        /// <summary>The gap a breach opens, metres.</summary>
        public const float LeveeBreachWidthM = 40f, WallBreachWidthM = 12f;

        /// <summary>Placing earth in a bank or levee, cents a cubic metre.</summary>
        public const long FillCentsPerM3 = 1_500;

        /// <summary>A retaining wall, cents a metre of length, by type and height (plus its foundation).</summary>
        public static long RetainingCentsPerM(RetainingType t, float h, float embed) => t switch
        {
            RetainingType.Gravity => (long)Math.Round(20_000 * h * h + 40_000 * h),
            RetainingType.Cantilever => (long)Math.Round(9_000 * h * h + 60_000 * h),
            _ => (long)Math.Round(45_000 * (h + embed)),
        };

        /// <summary>How deep a retaining wall goes into the ground below its foot, metres.</summary>
        public static float RetainingEmbedM(RetainingType t, float h) => t switch
        {
            RetainingType.Gravity => 0.3f * h + 0.6f,
            RetainingType.Cantilever => 0.25f * h + 1f,
            _ => h + 1f,
        };

        /// <summary>The width dug for a wall's foundation, metres.</summary>
        public static float FoundationWidthM(WallKind kind, RetainingType t, float h) => kind switch
        {
            WallKind.Retaining => t == RetainingType.SheetPile ? 0.5f : t == RetainingType.Gravity ? 0.5f * h + 0.5f : 0.6f * h + 0.5f,
            WallKind.FloodWall => 0.5f * h + 1f,
            WallKind.Levee => 2f,   // its clay cut-off trench; the bank's earth is in its cost a metre
            _ => 0.5f * h + 1f,
        };

        /// <summary>A flood wall's seepage cut-off below the ground, metres.</summary>
        public static float CutOffM(float h) => Math.Max(3f, 1.5f * h);

        /// <summary>A flood wall, cents a metre (wall and its sheet-pile cut-off).</summary>
        public static long FloodWallCentsPerM(float h) => (long)Math.Round(70_000 * h + 12_000 * h * h + 30_000 * CutOffM(h));

        /// <summary>Earth in a metre of levee, cubic metres.</summary>
        public static double LeveeM3PerM(float h) => (LeveeCrestWidthM + LeveeSlope * h) * h;

        /// <summary>A levee, cents a metre (its earth and a 2 m clay cut-off trench).</summary>
        public static long LeveeCentsPerM(float h) => (long)Math.Round(LeveeM3PerM(h) * FillCentsPerM3 + 20_000);

        /// <summary>A quay wall, cents a metre of its height from bed to crest; a bollard, cents.</summary>
        public const long QuayCentsPerMPerM = 150_000, BollardCents = 50_000;

        /// <summary>A canal's walled bank, cents a metre of length a metre of height, each side; an earth bank's lining, cents a metre.</summary>
        public const long WalledBankCentsPerMPerM = 45_000, EarthLiningCentsPerM = 2_000;

        /// <summary>A lock, cents: the fixed works and each metre of rise; a weir.</summary>
        public static long LockCents(bool navigable, float rise) => navigable
            ? 300_000_000 + (long)Math.Round(30_000_000 * rise)
            : 10_000_000 + (long)Math.Round(4_000_000 * rise);

        /// <summary>Foundations cost more in harder ground: thousandths.</summary>
        public static long HardnessPermille(DigClass ground) => ground switch
        {
            DigClass.Soil => 1_000,
            DigClass.SoftRock => 1_300,
            _ => 1_800,
        };

        /// <summary>
        /// The European inland waterway class (CEMT, 1992) a canal of this
        /// beam and draught carries, by its motor vessels: I (Freycinet
        /// péniche, 5.05 m, 1.8 m) to VIa (pushed convoys two barges wide,
        /// 22.8 m, 2.8 m); 0 for small craft only.
        /// </summary>
        public static int CemtClass(float beamM, float draughtM)
        {
            float[] beams = { 5.05f, 6.6f, 8.2f, 9.5f, 11.4f, 22.8f };
            float[] draughts = { 1.8f, 2.5f, 2.5f, 2.5f, 2.8f, 2.8f };
            int cls = 0;
            for (int k = 0; k < beams.Length; k++)
            {
                if (beamM >= beams[k] && draughtM >= draughts[k]) cls = k + 1;
            }

            return cls;
        }
    }

    /// <summary>
    /// The player's walls, levees, quays and canals (issue #38) and the high
    /// waters they hold back. Pure and deterministic: lists in id order, no
    /// time or random input but what the caller passes; saved by
    /// <c>utilities.waterworks</c> (<see cref="Write"/>). The ground is read
    /// and changed through an <see cref="IPitGround"/> (layer 1 over the
    /// original ground), the water through its <see cref="PlayWater"/>.
    /// </summary>
    public sealed partial class Waterworks
    {
        // 2: walls along roads and pads (#571): their tops and feet at each point, and developers' walls.
        // 3: the road each wall holds (#571) and the roads built with walls.
        // 4: coarse and fine terrain restoration records (#624).
        const byte FormatVersion = 4;

        readonly List<WaterWall> m_Walls = new List<WaterWall>();
        readonly List<WaterCanal> m_Canals = new List<WaterCanal>();
        readonly List<HighWater> m_HighWaters = new List<HighWater>();
        readonly List<WaterworksEvent> m_Events = new List<WaterworksEvent>();
        int m_NextId = 1, m_NextHighWater = 1;

        // Road segments (persistent ids) built with retaining walls instead of slopes (#571): widened, they get walls again.
        readonly SortedSet<ulong> m_WalledRoads = new SortedSet<ulong>();

        public IReadOnlyList<WaterWall> Walls => m_Walls;
        public IReadOnlyList<WaterCanal> Canals => m_Canals;
        public IReadOnlyList<HighWater> HighWaters => m_HighWaters;

        public WaterWall Wall(int id) => m_Walls.Find(w => w.Id == id);
        public WaterCanal Canal(int id) => m_Canals.Find(c => c.Id == id);

        /// <summary>Navigable canals, for boats (#214) and ports (#213).</summary>
        public IEnumerable<WaterCanal> NavigableCanals
        {
            get
            {
                foreach (WaterCanal c in m_Canals)
                {
                    if (c.Navigable) yield return c;
                }
            }
        }

        /// <summary>Quays, for ports, ferry piers and marinas.</summary>
        public IEnumerable<WaterWall> Quays
        {
            get
            {
                foreach (WaterWall w in m_Walls)
                {
                    if (w.Kind == WallKind.Quay) yield return w;
                }
            }
        }

        /// <summary>The wall whose line passes nearest a point, within <paramref name="within"/> metres; null when none does.</summary>
        public WaterWall WallAt(float x, float z, float within, WallKind? kind = null)
        {
            WaterWall best = null;
            float bestD = within;
            foreach (WaterWall w in m_Walls)
            {
                if (kind.HasValue && w.Kind != kind.Value) continue;
                WorksLine.Nearest(w.Xs, w.Zs, x, z, out float d, out _, out _);
                if (d <= bestD)
                {
                    bestD = d;
                    best = w;
                }
            }

            return best;
        }

        /// <summary>The canal whose line passes nearest a point, within <paramref name="within"/> metres; null when none does.</summary>
        public WaterCanal CanalAt(float x, float z, float within)
        {
            WaterCanal best = null;
            float bestD = within;
            foreach (WaterCanal c in m_Canals)
            {
                WorksLine.Nearest(c.Xs, c.Zs, x, z, out float d, out _, out _);
                if (d <= bestD)
                {
                    bestD = d;
                    best = c;
                }
            }

            return best;
        }

        /// <summary>Takes the events since the last call.</summary>
        public List<WaterworksEvent> TakeEvents()
        {
            var e = new List<WaterworksEvent>(m_Events);
            m_Events.Clear();
            return e;
        }

        /// <summary>Upkeep of the works <paramref name="counts"/> says (null: those the city owns), cents a month.</summary>
        public long UpkeepCentsPerMonth(Func<bool, bool> counts = null)
        {
            long sum = 0;
            foreach (WaterWall w in m_Walls)
            {
                if (counts == null ? !w.StateOwned : counts(w.StateOwned)) sum += w.UpkeepCentsPerMonth;
            }

            foreach (WaterCanal c in m_Canals)
            {
                if (counts == null ? !c.StateOwned : counts(c.StateOwned)) sum += c.UpkeepCentsPerMonth;
            }

            return sum;
        }

        // ------------------------------------------------------------------ walls

        /// <summary>
        /// The crest a flood wall or levee needs to stand <paramref name="heightM"/>
        /// above the highest ground under its line, metres.
        /// </summary>
        public static float CrestFor(IPitGround g, float[] xs, float[] zs, float heightM)
        {
            float top = float.MinValue;
            foreach ((float x, float z, float _, float _, float _) in WorksLine.Along(xs, zs, g.CellSize))
            {
                top = Math.Max(top, Ground(g, x, z));
            }

            return top == float.MinValue ? float.NaN : top + heightM;
        }

        /// <summary>
        /// Works out a wall along a line (map points): for a retaining wall
        /// the ground on its high side levelled to <paramref name="top"/> and,
        /// if given, its low side to <paramref name="foot"/> within
        /// <paramref name="bandM"/> of the line (NaN: the highest ground on
        /// the high side, the ground left on the low side), of
        /// <paramref name="type"/> or the cheapest type that stands that high;
        /// for a flood wall or levee a crest at <paramref name="top"/>; for a
        /// quay a crest at <paramref name="top"/> (NaN: the higher of the land
        /// behind and high water plus a metre) with the water in front dredged
        /// <paramref name="foot"/> metres below low water within
        /// <paramref name="bandM"/>. <paramref name="waterAt"/> gives the
        /// water's surface at a sample (NaN where dry); <paramref name="tideFallM"/>
        /// how far the tide falls below it. Priced by the geology
        /// (<paramref name="geology"/>, the stand-in without one); nothing when
        /// <paramref name="free"/>.
        /// </summary>
        public static WallPlan PlanWall(IPitGround g, IGroundModel geology, WallKind kind, RetainingType? type, float[] xs, float[] zs,
            float top, float foot = float.NaN, bool highSideLeft = true, float bandM = float.NaN, Func<int, int, float> waterAt = null,
            float tideFallM = 0f, bool free = false)
        {
            var plan = new WallPlan { Kind = kind, Type = type ?? RetainingType.Cantilever, HighSideLeft = highSideLeft, TopY = top, FootY = float.NaN };
            geology ??= new StandInGround();
            if (!WorksLine.Valid(xs, zs, out string reason))
            {
                plan.Reason = reason;
                return plan;
            }

            plan.Xs = (float[])xs.Clone();
            plan.Zs = (float[])zs.Clone();
            plan.LengthM = WorksLine.Length(xs, zs);
            if (plan.LengthM < WaterworksDesign.MinLengthM)
            {
                plan.Reason = Translations.Mark("Draw a longer line.");
                return plan;
            }

            if (plan.LengthM > WaterworksDesign.MaxWallLengthM)
            {
                plan.Reason = Translations.Mark("That wall is too long.");
                return plan;
            }

            float cell = g.CellSize;
            switch (kind)
            {
                case WallKind.Retaining:
                    PlanRetaining(g, plan, type, foot, float.IsNaN(bandM) ? WaterworksDesign.DefaultBandM : bandM);
                    break;
                case WallKind.FloodWall:
                case WallKind.Levee:
                    PlanFloodWall(g, plan);
                    break;
                case WallKind.Quay:
                    PlanQuay(g, plan, foot, float.IsNaN(bandM) ? WaterworksDesign.DefaultBerthWidthM : bandM, waterAt, tideFallM);
                    break;
                default:
                    plan.Reason = Translations.Mark("Unknown kind of wall.");
                    break;
            }

            if (plan.Reason != null) return plan;

            // The ground under the foundation: the hardest class met down to its depth, at points along the line.
            plan.Ground = DigClass.Soil;
            foreach ((float x, float z, float _, float _, float _) in WorksLine.Along(xs, zs, Math.Max(cell, plan.LengthM / 64f)))
            {
                for (float d = 0.5f; d <= Math.Max(0.5f, plan.FoundationDepthM); d += 1f)
                {
                    DigClass c = geology.DigClassAt(x, z, d);
                    if (c > plan.Ground) plan.Ground = c;
                }
            }

            if (kind == WallKind.Retaining && plan.Type == RetainingType.SheetPile && plan.Ground == DigClass.HardRock)
            {
                plan.Reason = Translations.Mark("Sheet piles cannot be driven into hard rock: build a gravity or cantilever wall.");
                return plan;
            }

            Price(plan, free);
            return plan;
        }

        static void PlanRetaining(IPitGround g, WallPlan plan, RetainingType? type, float foot, float band)
        {
            float cell = g.CellSize;
            float side = plan.HighSideLeft ? 1f : -1f;
            band = Math.Max(cell, band);
            plan.EarthBandM = band;

            // The step: the high side's top (the highest ground behind the line by default) over the low side's ground or foot.
            float top = plan.TopY;
            if (float.IsNaN(top))
            {
                top = float.MinValue;
                foreach ((float x, float z, float _, float dx, float dz) in WorksLine.Along(plan.Xs, plan.Zs, cell))
                {
                    top = Math.Max(top, Ground(g, x - dz * cell * side, z + dx * cell * side));
                }
            }

            plan.TopY = top;
            plan.FootY = foot;
            float max = 0f, sum = 0f;
            int n = 0;
            foreach ((float x, float z, float _, float dx, float dz) in WorksLine.Along(plan.Xs, plan.Zs, cell))
            {
                float low = float.IsNaN(foot) ? Ground(g, x + dz * cell * side, z - dx * cell * side) : foot;
                float h = Math.Max(0f, top - low);
                max = Math.Max(max, h);
                sum += h;
                n++;
            }

            plan.MaxHeightM = max;
            plan.MeanHeightM = n > 0 ? sum / n : 0f;
            if (max < WaterworksDesign.MinStepM)
            {
                plan.Reason = Translations.Mark("The ground there needs no wall: the step is too low.");
                return;
            }

            if (type.HasValue)
            {
                if (max > WaterworksDesign.MaxRetainingHeightM(type.Value))
                {
                    plan.Reason = Translations.Mark("That step is too high for this type of wall.");
                    return;
                }

                plan.Type = type.Value;
            }
            else
            {
                // The cheapest type that stands that high.
                long best = long.MaxValue;
                foreach (RetainingType t in new[] { RetainingType.Gravity, RetainingType.Cantilever, RetainingType.SheetPile })
                {
                    if (max > WaterworksDesign.MaxRetainingHeightM(t)) continue;
                    long c = WaterworksDesign.RetainingCentsPerM(t, plan.MeanHeightM, WaterworksDesign.RetainingEmbedM(t, plan.MeanHeightM));
                    if (c < best)
                    {
                        best = c;
                        plan.Type = t;
                    }
                }

                if (best == long.MaxValue)
                {
                    plan.Reason = Translations.Mark("That step is too high for a retaining wall.");
                    return;
                }
            }

            plan.FoundationDepthM = WaterworksDesign.RetainingEmbedM(plan.Type, max);

            // The ground levelled either side of the line.
            foreach (LineCell c in WorksLine.CellsNear(g.SamplesX, g.SamplesZ, g.MinX, g.MinZ, cell, plan.Xs, plan.Zs, band))
            {
                bool high = c.Left == plan.HighSideLeft;
                float now = g.OriginalY(c.I, c.J) + g.Delta(c.I, c.J);
                float target = high ? top : foot;
                if (float.IsNaN(target) || Math.Abs(target - now) < 0.01f) continue;
                double v = (target - now) * (double)cell * cell;
                if (v > 0) plan.FillM3 += v;
                else plan.CutM3 -= v;
                plan.Changes.Add((c.I, c.J, target - g.OriginalY(c.I, c.J)));
            }
        }

        static void PlanFloodWall(IPitGround g, WallPlan plan)
        {
            if (float.IsNaN(plan.TopY))
            {
                plan.Reason = Translations.Mark("Give the wall a crest height.");
                return;
            }

            float max = 0f, sum = 0f;
            int n = 0;
            foreach ((float x, float z, float _, float _, float _) in WorksLine.Along(plan.Xs, plan.Zs, g.CellSize))
            {
                float h = Math.Max(0f, plan.TopY - Ground(g, x, z));
                max = Math.Max(max, h);
                sum += h;
                n++;
            }

            plan.MaxHeightM = max;
            plan.MeanHeightM = n > 0 ? sum / n : 0f;
            if (max < WaterworksDesign.MinStepM)
            {
                plan.Reason = Translations.Mark("The crest is below the ground: raise it.");
                return;
            }

            float limit = plan.Kind == WallKind.Levee ? WaterworksDesign.MaxLeveeHeightM : WaterworksDesign.MaxFloodWallHeightM;
            if (max > limit)
            {
                plan.Reason = plan.Kind == WallKind.Levee ? Translations.Mark("That levee would be too high.") : Translations.Mark("That flood wall would be too high.");
                return;
            }

            plan.FoundationDepthM = plan.Kind == WallKind.Levee ? 2f : WaterworksDesign.CutOffM(max);
        }

        static void PlanQuay(IPitGround g, WallPlan plan, float berthDepth, float berthWidth, Func<int, int, float> waterAt, float tideFallM)
        {
            float cell = g.CellSize;
            plan.EarthBandM = Math.Max(cell, berthWidth);
            if (waterAt == null)
            {
                plan.Reason = Translations.Mark("A quay is built at the water's edge.");
                return;
            }

            // Which side the water is on: where more of the points a cell and a half out are wet.
            int left = 0, right = 0;
            float waterSum = 0f;
            int waterN = 0;
            foreach ((float x, float z, float _, float dx, float dz) in WorksLine.Along(plan.Xs, plan.Zs, cell))
            {
                float off = cell * 1.5f;
                float wl = waterAt(CellOf(g.MinX, cell, g.SamplesX, x - dz * off), CellOf(g.MinZ, cell, g.SamplesZ, z + dx * off));
                float wr = waterAt(CellOf(g.MinX, cell, g.SamplesX, x + dz * off), CellOf(g.MinZ, cell, g.SamplesZ, z - dx * off));
                if (!float.IsNaN(wl)) { left++; waterSum += wl; waterN++; }
                if (!float.IsNaN(wr)) { right++; waterSum += wr; waterN++; }
            }

            if (left == 0 && right == 0)
            {
                plan.Reason = Translations.Mark("A quay is built at the water's edge.");
                return;
            }

            bool waterLeft = left >= right;
            plan.HighSideLeft = !waterLeft;   // the land is the high side
            plan.WaterY = waterSum / waterN;
            plan.TideFallM = Math.Max(0f, tideFallM);
            if (float.IsNaN(berthDepth)) berthDepth = 5f;
            berthDepth = Math.Max(1f, Math.Min(WaterworksDesign.MaxBerthDepthM, berthDepth));
            plan.FootY = plan.WaterY - plan.TideFallM - berthDepth;

            if (float.IsNaN(plan.TopY))
            {
                float land = float.MinValue;
                foreach ((float x, float z, float _, float dx, float dz) in WorksLine.Along(plan.Xs, plan.Zs, cell))
                {
                    float s = waterLeft ? -1f : 1f;
                    land = Math.Max(land, Ground(g, x - dz * cell * s, z + dx * cell * s));
                }

                plan.TopY = Math.Max(land, plan.WaterY + plan.TideFallM + WaterworksDesign.QuayFreeboardM);
            }

            if (plan.TopY < plan.WaterY + plan.TideFallM)
            {
                plan.Reason = Translations.Mark("A quay's crest must stand above high water.");
                return;
            }

            plan.MaxHeightM = plan.MeanHeightM = plan.TopY - plan.FootY;
            plan.FoundationDepthM = 0.5f * plan.MaxHeightM;
            plan.Bollards = (int)(plan.LengthM / WaterworksDesign.BollardSpacingM) + 1;

            // Dredge the water side to the bed; fill the land side's apron to the crest.
            foreach (LineCell c in WorksLine.CellsNear(g.SamplesX, g.SamplesZ, g.MinX, g.MinZ, cell, plan.Xs, plan.Zs, Math.Max(cell, berthWidth)))
            {
                float now = g.OriginalY(c.I, c.J) + g.Delta(c.I, c.J);
                if (c.Left == waterLeft)
                {
                    if (now <= plan.FootY + 0.01f) continue;
                    plan.DredgeM3 += (now - plan.FootY) * (double)cell * cell;
                    plan.Changes.Add((c.I, c.J, plan.FootY - g.OriginalY(c.I, c.J)));
                }
                else if (c.Dist <= cell * 1.01f && now < plan.TopY - 0.01f)
                {
                    plan.FillM3 += (plan.TopY - now) * (double)cell * cell;
                    plan.Changes.Add((c.I, c.J, plan.TopY - g.OriginalY(c.I, c.J)));
                }
            }
        }

        static void Price(WallPlan plan, bool free)
        {
            if (free)
            {
                plan.CostCents = 0;
                return;
            }

            float h = plan.MeanHeightM;
            long hard = WaterworksDesign.HardnessPermille(plan.Ground);
            double perM = plan.Kind switch
            {
                WallKind.Retaining => WaterworksDesign.RetainingCentsPerM(plan.Type, h, WaterworksDesign.RetainingEmbedM(plan.Type, h)),
                WallKind.FloodWall => WaterworksDesign.FloodWallCentsPerM(h),
                WallKind.Levee => WaterworksDesign.LeveeCentsPerM(h),
                _ => WaterworksDesign.QuayCentsPerMPerM * (double)plan.MaxHeightM,
            };

            // The foundation, dearer in harder ground; the earthworks.
            double dig = plan.FoundationDepthM * WaterworksDesign.FoundationWidthM(plan.Kind, plan.Type, h) * DamDesign.ExcavationCentsPerM3(plan.Ground);
            double cents = (perM * hard / 1000.0 + dig) * plan.LengthM;
            cents += plan.CutM3 * DamDesign.ExcavationCentsPerM3(DigClass.Soil) + plan.FillM3 * WaterworksDesign.FillCentsPerM3;
            cents += plan.DredgeM3 * DamDesign.ExcavationCentsPerM3(DigClass.Soil);
            cents += plan.Bollards * (double)WaterworksDesign.BollardCents;
            plan.CostCents = (long)Math.Round(cents);
        }

        /// <summary>
        /// Builds a planned wall (<see cref="PlanWall"/> with no refusal):
        /// writes its ground changes and, for one that holds water, its crest
        /// into the play-time water. Returns it.
        /// </summary>
        public WaterWall BuildWall(WallPlan plan, IPitGround g, long nowMs, bool stateOwned) => BuildWall(plan, g, nowMs, stateOwned, false);

        /// <summary>
        /// As <see cref="BuildWall(WallPlan, IPitGround, long, bool)"/>;
        /// <paramref name="g"/> may be null for a wall whose ground was
        /// graded already (a road's or a pad's, #571), and
        /// <paramref name="privateWall"/> marks a developer's wall.
        /// </summary>
        public WaterWall BuildWall(WallPlan plan, IPitGround g, long nowMs, bool stateOwned, bool privateWall)
        {
            if (plan == null || plan.Reason != null) throw new ArgumentException("The wall's plan was refused", nameof(plan));
            var wall = new WaterWall
            {
                Id = m_NextId++,
                Kind = plan.Kind,
                Type = plan.Type,
                Xs = plan.Xs,
                Zs = plan.Zs,
                TopY = plan.TopY,
                FootY = plan.FootY,
                HighSideLeft = plan.HighSideLeft,
                WaterY = plan.WaterY,
                TideFallM = plan.TideFallM,
                LengthM = plan.LengthM,
                MaxHeightM = plan.MaxHeightM,
                MeanHeightM = plan.MeanHeightM,
                FoundationDepthM = plan.FoundationDepthM,
                Ground = plan.Ground,
                CostCents = plan.CostCents,
                StateOwned = stateOwned,
                BuiltMs = nowMs,
                Bollards = plan.Bollards,
                Tops = plan.Tops,
                Feet = plan.Feet,
                Private = privateWall,
            };

            if (g != null) GradeWall(wall.Id, plan, g);
            m_Walls.Add(wall);
            if (wall.HoldsWater) RefreshCrests(g?.Water);
            return wall;
        }

        // ------------------------------------------------------------------ walls along roads and pads (#571)

        /// <summary>Most steps a road or pad wall stands instead of a slope, metres (the tallest cantilever wall); beyond, the slope stays.</summary>
        public static float MaxStepWallM => WaterworksDesign.MaxRetainingHeightM(RetainingType.Cantilever);

        /// <summary>How far outside the road's edge its walls stand, metres: half the wall's thickness.</summary>
        public const float RoadWallOffsetM = 0.3f;

        /// <summary>
        /// Retaining walls along a line holding a step between an inner level
        /// (a road, a building's pad) and the ground outside it (issue #571):
        /// <paramref name="inner"/> and <paramref name="outer"/> at each point,
        /// the outer ground on the left of the line when
        /// <paramref name="outerLeft"/>. Each run of points whose step is at
        /// least <see cref="WaterworksDesign.MinStepM"/> one way (a cutting:
        /// the ground outside higher; an embankment: the inner level higher)
        /// and at most <see cref="MaxStepWallM"/> is one wall, of the cheapest
        /// type that stands its highest step, priced by the geology under it
        /// as any retaining wall (the earth itself is the grading's). Only
        /// cuttings when <paramref name="cutsOnly"/>. In line order.
        /// </summary>
        public static List<WallPlan> PlanStepWalls(float[] xs, float[] zs, float[] inner, float[] outer, bool outerLeft, IGroundModel geology,
            bool free = false, bool cutsOnly = false)
        {
            var plans = new List<WallPlan>();
            if (xs == null || zs == null || inner == null || outer == null) return plans;
            int n = Math.Min(Math.Min(xs.Length, zs.Length), Math.Min(inner.Length, outer.Length));
            geology ??= new StandInGround();
            int start = -1, sign = 0;
            for (int k = 0; k <= n; k++)
            {
                int s = 0;
                if (k < n)
                {
                    float step = outer[k] - inner[k];
                    if (!float.IsNaN(step) && Math.Abs(step) >= WaterworksDesign.MinStepM && Math.Abs(step) <= MaxStepWallM) s = step > 0 ? 1 : -1;
                    if (cutsOnly && s < 0) s = 0;
                }

                if (s != 0 && start < 0)
                {
                    start = k;
                    sign = s;
                    continue;
                }

                if (start >= 0 && s != sign)
                {
                    if (k - start >= 2)
                    {
                        WallPlan plan = StepWall(xs, zs, inner, outer, start, k, sign > 0 ? outerLeft : !outerLeft, geology, free);
                        if (plan != null) plans.Add(plan);
                    }

                    start = s != 0 ? k : -1;
                    sign = s;
                }
            }

            return plans;
        }

        static WallPlan StepWall(float[] xs, float[] zs, float[] inner, float[] outer, int from, int to, bool highLeft, IGroundModel geology, bool free)
        {
            int m = to - from;
            var plan = new WallPlan
            {
                Kind = WallKind.Retaining, HighSideLeft = highLeft,
                Xs = new float[m], Zs = new float[m], Tops = new float[m], Feet = new float[m],
                TopY = float.MinValue, FootY = float.MaxValue,
            };

            float sum = 0f;
            for (int k = 0; k < m; k++)
            {
                plan.Xs[k] = xs[from + k];
                plan.Zs[k] = zs[from + k];
                float a = inner[from + k], b = outer[from + k];
                plan.Tops[k] = Math.Max(a, b);
                plan.Feet[k] = Math.Min(a, b);
                float h = plan.Tops[k] - plan.Feet[k];
                plan.MaxHeightM = Math.Max(plan.MaxHeightM, h);
                plan.TopY = Math.Max(plan.TopY, plan.Tops[k]);
                plan.FootY = Math.Min(plan.FootY, plan.Feet[k]);
                sum += h;
            }

            plan.MeanHeightM = sum / m;
            plan.LengthM = WorksLine.Length(plan.Xs, plan.Zs);
            if (plan.LengthM < 1f) return null;

            long best = long.MaxValue;
            foreach (RetainingType t in new[] { RetainingType.Gravity, RetainingType.Cantilever, RetainingType.SheetPile })
            {
                if (plan.MaxHeightM > WaterworksDesign.MaxRetainingHeightM(t)) continue;
                long c = WaterworksDesign.RetainingCentsPerM(t, plan.MeanHeightM, WaterworksDesign.RetainingEmbedM(t, plan.MeanHeightM));
                if (c < best)
                {
                    best = c;
                    plan.Type = t;
                }
            }

            if (best == long.MaxValue) return null;
            plan.FoundationDepthM = WaterworksDesign.RetainingEmbedM(plan.Type, plan.MaxHeightM);
            plan.Ground = DigClass.Soil;
            foreach ((float x, float z, float _, float _, float _) in WorksLine.Along(plan.Xs, plan.Zs, Math.Max(4f, plan.LengthM / 64f)))
            {
                for (float d = 0.5f; d <= Math.Max(0.5f, plan.FoundationDepthM); d += 1f)
                {
                    DigClass c = geology.DigClassAt(x, z, d);
                    if (c > plan.Ground) plan.Ground = c;
                }
            }

            // Sheet piles are not driven into hard rock: the next cheapest that stands it.
            if (plan.Type == RetainingType.SheetPile && plan.Ground == DigClass.HardRock) plan.Type = RetainingType.Cantilever;
            Price(plan, free);
            return plan;
        }

        /// <summary>
        /// The walls a road holds its cuttings and embankments with instead of
        /// slopes (issue #571): along each side, <paramref name="halfWidth"/>
        /// plus <see cref="RoadWallOffsetM"/> from its centre line
        /// (<paramref name="xs"/>, <paramref name="zs"/> at heights
        /// <paramref name="ys"/>), between the road and
        /// <paramref name="groundAt"/> (the ground before grading, at a map
        /// point) a metre beyond. Left side first.
        /// </summary>
        public static List<WallPlan> PlanRoadWalls(float[] xs, float[] zs, float[] ys, float halfWidth, Func<float, float, float> groundAt,
            IGroundModel geology, bool free = false)
        {
            var plans = new List<WallPlan>();
            if (xs == null || zs == null || ys == null || groundAt == null) return plans;
            int n = Math.Min(Math.Min(xs.Length, zs.Length), ys.Length);
            if (n < 2) return plans;
            float off = halfWidth + RoadWallOffsetM;
            foreach (float side in new[] { 1f, -1f })
            {
                var wx = new float[n];
                var wz = new float[n];
                var inner = new float[n];
                var outer = new float[n];
                for (int k = 0; k < n; k++)
                {
                    int a = Math.Max(0, k - 1), b = Math.Min(n - 1, k + 1);
                    float dx = xs[b] - xs[a], dz = zs[b] - zs[a];
                    float len = (float)Math.Sqrt((double)dx * dx + (double)dz * dz);
                    if (len < 1e-4f)
                    {
                        dx = 1f;
                        dz = 0f;
                        len = 1f;
                    }

                    // The left of the line is (-dz, dx).
                    float nx = -dz / len * side, nz = dx / len * side;
                    wx[k] = xs[k] + nx * off;
                    wz[k] = zs[k] + nz * off;
                    inner[k] = ys[k];
                    outer[k] = groundAt(wx[k] + nx, wz[k] + nz);
                }

                plans.AddRange(PlanStepWalls(wx, wz, inner, outer, side > 0, geology, free));
            }

            return plans;
        }

        // ------------------------------------------------------------------ the roads' walls (#571)

        /// <summary>Whether the road segment (persistent id) was built with retaining walls instead of slopes.</summary>
        public bool IsWalledRoad(ulong roadId) => roadId != 0 && m_WalledRoads.Contains(roadId);

        /// <summary>Marks or unmarks a road segment as built with walls.</summary>
        public void MarkWalledRoad(ulong roadId, bool walled)
        {
            if (roadId == 0) return;
            if (walled) m_WalledRoads.Add(roadId);
            else m_WalledRoads.Remove(roadId);
        }

        /// <summary>The walls holding a road segment's cuttings and embankments, by id.</summary>
        public List<WaterWall> RoadWallsOf(ulong roadId)
        {
            var result = new List<WaterWall>();
            if (roadId == 0) return result;
            foreach (WaterWall w in m_Walls)
            {
                if (w.RoadId == roadId) result.Add(w);
            }

            return result;
        }

        /// <summary>Takes a road segment's walls away (the road removed, or widened and walled again); <paramref name="forget"/> unmarks it too. Returns how many went.</summary>
        public int RemoveRoadWalls(ulong roadId, bool forget)
        {
            if (forget) MarkWalledRoad(roadId, false);
            return roadId == 0 ? 0 : m_Walls.RemoveAll(w => w.RoadId == roadId);
        }

        /// <summary>
        /// A road segment split in pieces (a junction made on it): each of its
        /// walls is cut where <paramref name="pieceAt"/> (the piece nearest a
        /// map point) changes, each run going to its piece with its share of the
        /// cost (by length); a road built with walls passes that on to
        /// <paramref name="pieces"/>. Runs of a single point are dropped.
        /// </summary>
        public void SplitRoadWalls(ulong roadId, IReadOnlyList<ulong> pieces, Func<float, float, ulong> pieceAt)
        {
            if (roadId == 0 || pieceAt == null) return;
            if (m_WalledRoads.Remove(roadId) && pieces != null)
            {
                foreach (ulong p in pieces) MarkWalledRoad(p, true);
            }

            var added = new List<WaterWall>();
            foreach (WaterWall w in RoadWallsOf(roadId))
            {
                m_Walls.Remove(w);
                int n = Math.Min(w.Xs.Length, w.Zs.Length), start = 0;
                for (int i = 1; i <= n; i++)
                {
                    ulong at = pieceAt(w.Xs[start], w.Zs[start]);
                    if (i < n && pieceAt(w.Xs[i], w.Zs[i]) == at) continue;
                    if (i - start >= 2) added.Add(Piece(w, start, i, at));
                    start = i;
                }
            }

            foreach (WaterWall w in added)
            {
                w.Id = m_NextId++;
                m_Walls.Add(w);
            }
        }

        static WaterWall Piece(WaterWall w, int from, int to, ulong roadId)
        {
            int m = to - from;
            float[] Sub(float[] v) => v == null ? null : SubArray(v, from, m);
            var p = new WaterWall
            {
                Id = w.Id, Kind = w.Kind, Type = w.Type, Xs = Sub(w.Xs), Zs = Sub(w.Zs), Tops = Sub(w.Tops), Feet = Sub(w.Feet),
                TopY = w.TopY, FootY = w.FootY, HighSideLeft = w.HighSideLeft, WaterY = w.WaterY, TideFallM = w.TideFallM,
                MaxHeightM = w.MaxHeightM, MeanHeightM = w.MeanHeightM, FoundationDepthM = w.FoundationDepthM, Ground = w.Ground,
                StateOwned = w.StateOwned, BuiltMs = w.BuiltMs, Private = w.Private, RoadId = roadId,
            };

            p.LengthM = WorksLine.Length(p.Xs, p.Zs);
            p.CostCents = w.LengthM > 0f ? (long)Math.Round(w.CostCents * (double)Math.Min(1f, p.LengthM / w.LengthM)) : 0;
            return p;
        }

        static float[] SubArray(float[] v, int from, int count)
        {
            var r = new float[Math.Max(0, Math.Min(count, v.Length - from))];
            Array.Copy(v, from, r, 0, r.Length);
            return r;
        }

        /// <summary>Takes a wall away and restores its recorded earthworks when ground is supplied; held water may spread.</summary>
        public bool RemoveWall(int id, PlayWater water, IPitGround ground = null)
        {
            int k = m_Walls.FindIndex(w => w.Id == id);
            if (k < 0) return false;
            m_Walls.RemoveAt(k);
            RestoreGrading(id, ground);
            RefreshCrests(water);
            return true;
        }

        /// <summary>Adds a gate to a flood wall or levee, centred on the point of its line nearest (x, z), open; returns its index, -1 when refused.</summary>
        public int AddGate(int wallId, float x, float z, float widthM, PlayWater water)
        {
            WaterWall w = Wall(wallId);
            if (w == null || (w.Kind != WallKind.FloodWall && w.Kind != WallKind.Levee)) return -1;
            WorksLine.Nearest(w.Xs, w.Zs, x, z, out _, out float along, out _);
            w.Gates.Add(new WallGate { Along = along, WidthM = Math.Max(2f, Math.Min(100f, widthM)), Closed = false });
            w.Gates.Sort((a, b) => a.Along.CompareTo(b.Along));
            RefreshCrests(water);
            UpdateLeveeOpening(w);
            return w.Gates.FindIndex(gt => gt.Along == along);
        }

        /// <summary>Opens or closes a wall's gate (by index, or every gate for -1).</summary>
        public bool SetGate(int wallId, int gate, bool closed, PlayWater water)
        {
            WaterWall w = Wall(wallId);
            if (w == null || w.Gates.Count == 0 || gate >= w.Gates.Count) return false;
            for (int k = 0; k < w.Gates.Count; k++)
            {
                if (gate < 0 || k == gate) w.Gates[k].Closed = closed;
            }

            RefreshCrests(water);
            UpdateLeveeOpening(w);
            return true;
        }

        /// <summary>What mending a breach costs: the gap rebuilt, cents (0 for a whole wall).</summary>
        public static long RepairCents(WaterWall w) =>
            w == null || !w.Breached || w.LengthM <= 0 ? 0 : (long)Math.Round(w.CostCents * Math.Min(1.0, w.BreachWidthM / w.LengthM) * 1.5);

        /// <summary>Mends a breached wall; returns what it cost (0 when it was whole).</summary>
        public long RepairBreach(int wallId, PlayWater water)
        {
            WaterWall w = Wall(wallId);
            long cents = RepairCents(w);
            if (w == null || !w.Breached) return 0;
            w.BreachAlong = float.NaN;
            w.BreachWidthM = 0f;
            w.OvertopS = 0;
            RefreshCrests(water);
            UpdateLeveeOpening(w);
            return cents;
        }

        /// <summary>Writes every water-holding wall's crest into the play-time water (gates open and breaches let water through).</summary>
        public void RefreshCrests(PlayWater water)
        {
            if (water == null) return;
            water.SetDefences(Defences(water));
            water.SetCrests(Crests(water));
        }

        /// <summary>The samples of every flood wall and levee, gates and breaches too: flood water left against them stays as a pond (#571).</summary>
        IEnumerable<(int i, int j)> Defences(PlayWater water)
        {
            foreach (WaterWall w in m_Walls)
            {
                if (w.Kind != WallKind.FloodWall && w.Kind != WallKind.Levee) continue;
                foreach ((int i, int j, float _) in CellsOf(w, water)) yield return (i, j);
            }
        }

        IEnumerable<(int i, int j, float crest)> Crests(PlayWater water)
        {
            foreach (WaterWall w in m_Walls)
            {
                if (!w.HoldsWater) continue;
                foreach ((int i, int j, float along) in CellsOf(w, water))
                {
                    if (Open(w, along, water.CellSize)) continue;
                    yield return (i, j, w.TopY);
                }
            }
        }

        static bool Open(WaterWall w, float along, float cell)
        {
            float slack = cell * 0.5f;
            if (w.Breached && Math.Abs(along - w.BreachAlong) <= w.BreachWidthM * 0.5f + slack) return true;
            foreach (WallGate gt in w.Gates)
            {
                if (!gt.Closed && Math.Abs(along - gt.Along) <= gt.WidthM * 0.5f + slack) return true;
            }

            return false;
        }

        /// <summary>The samples along a wall's line that carry its crest (an unbroken chain water cannot slip between), with how far along the line each is.</summary>
        internal static List<(int i, int j, float along)> CellsOf(WaterWall w, PlayWater water)
        {
            if (w.Cells != null) return w.Cells;
            var cells = new List<(int i, int j, float along)>();
            foreach (LineCell c in WorksLine.CellsNear(water.SamplesX, water.SamplesZ, water.OriginX, water.OriginZ, water.CellSize, w.Xs, w.Zs, water.CellSize * 0.71f))
            {
                cells.Add((c.I, c.J, c.Along));
            }

            w.Cells = cells;
            return cells;
        }

        // ------------------------------------------------------------------ canals

        /// <summary>
        /// Works out a canal along a line (map points) at the width and depth
        /// given at each point (one value for all, or one per point), with
        /// <paramref name="bank"/> banks, for <paramref name="use"/>. It fills
        /// from the water at its first point (<paramref name="waterAt"/>; NaN
        /// where dry), else it starts half a metre below the ground; its level
        /// holds along the line, a lock (navigable) or weir taking it up or
        /// down where the ground climbs more than
        /// <see cref="WaterworksDesign.MaxCuttingM"/> above it or falls more
        /// than <see cref="WaterworksDesign.MaxEmbankmentM"/> below it. The
        /// channel is dug to the level less the depth; banks lower than the
        /// water plus <see cref="WaterworksDesign.FreeboardM"/> are raised.
        /// </summary>
        public static CanalPlan PlanCanal(IPitGround g, IGroundModel geology, float[] xs, float[] zs, float[] widths, float[] depths,
            CanalBank bank, CanalUse use, Func<int, int, float> waterAt = null, bool free = false)
        {
            var plan = new CanalPlan { Bank = bank, Use = use };
            geology ??= new StandInGround();
            if (!WorksLine.Valid(xs, zs, out string reason))
            {
                plan.Reason = reason;
                return plan;
            }

            int n = xs.Length;
            plan.Xs = (float[])xs.Clone();
            plan.Zs = (float[])zs.Clone();
            plan.Widths = PerPoint(widths, n, 10f, WaterworksDesign.MinCanalWidthM, WaterworksDesign.MaxCanalWidthM);
            plan.Depths = PerPoint(depths, n, 2f, WaterworksDesign.MinCanalDepthM, WaterworksDesign.MaxCanalDepthM);
            plan.LengthM = WorksLine.Length(xs, zs);
            if (plan.LengthM < WaterworksDesign.MinLengthM)
            {
                plan.Reason = Translations.Mark("Draw a longer line.");
                return plan;
            }

            if (plan.LengthM > WaterworksDesign.MaxCanalLengthM)
            {
                plan.Reason = Translations.Mark("That canal is too long.");
                return plan;
            }

            plan.MinWidthM = Min(plan.Widths);
            plan.MinDepthM = Min(plan.Depths);
            bool navigable = use == CanalUse.Navigation;
            if (navigable && (plan.MinDepthM - WaterworksDesign.UnderKeelM < 0.5f || plan.MinWidthM - 2f * WaterworksDesign.BankClearanceM < 2f))
            {
                plan.Reason = Translations.T("Too narrow or too shallow for boats: make it at least {0} wide and {1} deep.", Setup.DisplayUnits.Height(4), Setup.DisplayUnits.Height(0.8));
                return plan;
            }

            float cell = g.CellSize;
            float[] along = WorksLine.Cumulative(xs, zs);

            // The level along the line: pounds, and locks or weirs between them.
            float x0 = xs[0], z0 = zs[0];
            float source = waterAt != null ? waterAt(CellOf(g.MinX, cell, g.SamplesX, x0), CellOf(g.MinZ, cell, g.SamplesZ, z0)) : float.NaN;
            plan.SourceLevel = source;
            float level = float.IsNaN(source) ? Ground(g, x0, z0) - WaterworksDesign.FreeboardM : source;
            float poundFrom = 0f;
            float lastLock = float.NegativeInfinity;
            foreach ((float x, float z, float s, float _, float _) in WorksLine.Along(xs, zs, cell * 0.5f))
            {
                float ground = Ground(g, x, z);
                float ideal = ground - WaterworksDesign.FreeboardM;
                bool canStep = s - lastLock >= WaterworksDesign.MinPoundM && s - poundFrom >= WaterworksDesign.MinPoundM * 0.5f;
                float next = level;
                if (ideal - level > WaterworksDesign.MaxCuttingM && canStep) next = level + Math.Min(WaterworksDesign.MaxLockRiseM, ideal - level);
                else if (level - ideal > WaterworksDesign.MaxEmbankmentM && canStep) next = level - Math.Min(WaterworksDesign.MaxLockRiseM, level - ideal);

                if (next != level)
                {
                    plan.Pounds.Add(new CanalPound { Level = level, FromAlong = poundFrom, ToAlong = s });
                    plan.Locks.Add(new CanalLock { X = x, Z = z, Along = s, Upper = Math.Max(level, next), Lower = Math.Min(level, next), Navigable = navigable });
                    level = next;
                    poundFrom = s;
                    lastLock = s;
                }

                if (ground - level > WaterworksDesign.RefuseCuttingM)
                {
                    plan.Reason = Translations.Mark("The ground climbs too steeply for a canal there.");
                    return plan;
                }

                if (level - ground > WaterworksDesign.RefuseEmbankmentM)
                {
                    plan.Reason = Translations.Mark("The ground falls too steeply for a canal there.");
                    return plan;
                }
            }

            plan.Pounds.Add(new CanalPound { Level = level, FromAlong = poundFrom, ToAlong = plan.LengthM });
            double digCents = DigChannel(g, geology, plan, along, waterAt);
            if (free) return plan;

            double cents = digCents + plan.FillM3 * WaterworksDesign.FillCentsPerM3;
            if (bank == CanalBank.Walled)
            {
                cents += 2.0 * plan.LengthM * (Average(plan.Depths) + WaterworksDesign.FreeboardM) * WaterworksDesign.WalledBankCentsPerMPerM;
            }
            else
            {
                cents += plan.LengthM * (double)WaterworksDesign.EarthLiningCentsPerM;
            }

            foreach (CanalLock l in plan.Locks) cents += WaterworksDesign.LockCents(l.Navigable, l.RiseM);
            plan.CostCents = (long)Math.Round(cents);
            return plan;
        }

        /// <summary>
        /// Digs a canal's channel to its pounds' levels (<paramref name="plan"/>'s
        /// pounds, widths and depths along its line): the samples within half
        /// the width dug to the bed, the banks raised to the water plus the
        /// freeboard (not in the water it fills from, <paramref name="waterAt"/>).
        /// Writes the plan's changes, channels and barriers, cut and fill;
        /// returns the digging's price, cents.
        /// </summary>
        static double DigChannel(IPitGround g, IGroundModel geology, CanalPlan plan, float[] along, Func<int, int, float> waterAt)
        {
            plan.BankWaterAt = waterAt;
            float cell = g.CellSize;
            float[] xs = plan.Xs, zs = plan.Zs;

            // The channel:the samples within half the width of the line (an unbroken chain at least), each dug to its pound's bed.
            float maxHalf = Max(plan.Widths) * 0.5f;
            var channelOf = new Dictionary<long, int>();
            var channelCells = new List<LineCell>();
            foreach (LineCell c in WorksLine.CellsNear(g.SamplesX, g.SamplesZ, g.MinX, g.MinZ, cell, xs, zs, Math.Max(maxHalf, cell * 0.71f)))
            {
                float half = Math.Max(Interp(plan.Widths, along, c.Along) * 0.5f, cell * 0.71f);
                if (c.Dist > half) continue;
                int pound = PoundIndex(plan.Pounds, c.Along);
                channelOf[Key(c.I, c.J)] = pound;
                channelCells.Add(c);
            }

            for (int k = 0; k < plan.Pounds.Count; k++)
            {
                plan.Channels.Add(new List<(int i, int j)>());
                plan.Barriers.Add(new List<(int i, int j)>());
            }

            var changes = new SortedDictionary<long, (int i, int j, float delta)>();
            var bankTop = new SortedDictionary<long, float>();
            double cut = 0, fill = 0, digCents = 0;
            foreach (LineCell c in channelCells)
            {
                int pound = channelOf[Key(c.I, c.J)];
                plan.Channels[pound].Add((c.I, c.J));
                float bed = plan.Pounds[pound].Level - Interp(plan.Depths, along, c.Along);
                float now = g.OriginalY(c.I, c.J) + g.Delta(c.I, c.J);
                if (now > bed + 0.01f)
                {
                    double v = (now - bed) * (double)cell * cell;
                    cut += v;
                    DigClass dc = geology.DigClassAt(g.MinX + c.I * cell, g.MinZ + c.J * cell, Math.Max(0.5f, (now - bed) * 0.5f));
                    digCents += v * DamDesign.ExcavationCentsPerM3(dc);
                    changes[Key(c.I, c.J)] = (c.I, c.J, bed - g.OriginalY(c.I, c.J));
                }

                // The banks: every neighbour that is not channel holds the water in.
                for (int dj = -1; dj <= 1; dj++)
                {
                    for (int di = -1; di <= 1; di++)
                    {
                        int ni = c.I + di, nj = c.J + dj;
                        if ((di == 0 && dj == 0) || ni < 0 || nj < 0 || ni >= g.SamplesX || nj >= g.SamplesZ) continue;
                        long nk = Key(ni, nj);
                        if (channelOf.TryGetValue(nk, out int other))
                        {
                            if (other != pound) plan.Barriers[pound].Add((ni, nj));   // the gate to the next pound
                            continue;
                        }

                        plan.Barriers[pound].Add((ni, nj));
                        float top = plan.Pounds[pound].Level + WaterworksDesign.FreeboardM;
                        if (!bankTop.TryGetValue(nk, out float had) || top > had) bankTop[nk] = top;
                    }
                }
            }

            foreach (KeyValuePair<long, float> kv in bankTop)
            {
                int i = (int)(uint)kv.Key, j = (int)(kv.Key >> 32);
                float now = g.OriginalY(i, j) + g.Delta(i, j);
                if (now >= kv.Value - 0.01f) continue;

                // Where the bank stands in water (the river it fills from), it is a gate, not a bank: the river is not dammed.
                if (waterAt != null && !float.IsNaN(waterAt(i, j)))
                {
                    continue;
                }
                fill += (kv.Value - now) * (double)cell * cell;
                changes[kv.Key] = (i, j, kv.Value - g.OriginalY(i, j));
            }

            foreach ((int i, int j, float delta) in changes.Values) plan.Changes.Add((i, j, delta));
            for (int k = 0; k < plan.Barriers.Count; k++)
            {
                List<(int i, int j)> b = plan.Barriers[k];
                b.Sort();
                for (int m = b.Count - 1; m > 0; m--)
                {
                    if (b[m] == b[m - 1]) b.RemoveAt(m);
                }

                plan.Channels[k].Sort();
            }

            plan.CutM3 = cut;
            plan.FillM3 = fill;
            return digCents;
        }

        /// <summary>
        /// Digs a planned canal (<see cref="PlanCanal"/> with no refusal):
        /// writes the ground, then fills each pound as a <see cref="WaterBodyKind.Canal"/>
        /// body held in by its banks and gates. Returns it.
        /// </summary>
        public WaterCanal BuildCanal(CanalPlan plan, IPitGround g, long nowMs, bool stateOwned)
        {
            if (plan == null || plan.Reason != null) throw new ArgumentException("The canal's plan was refused", nameof(plan));
            var canal = new WaterCanal
            {
                Id = m_NextId++,
                Xs = plan.Xs,
                Zs = plan.Zs,
                Widths = plan.Widths,
                Depths = plan.Depths,
                Bank = plan.Bank,
                Use = plan.Use,
                LengthM = plan.LengthM,
                MinWidthM = plan.MinWidthM,
                MinDepthM = plan.MinDepthM,
                SourceLevel = plan.SourceLevel,
                CostCents = plan.CostCents,
                StateOwned = stateOwned,
                BuiltMs = nowMs,
            };

            GradeCanal(canal.Id, plan, g);
            FillPounds(canal, plan, g.Water);
            m_Canals.Add(canal);
            return canal;
        }

        /// <summary>Each pound of the plan as a <see cref="WaterBodyKind.Canal"/> body held in by its banks and gates, and the locks, onto the canal.</summary>
        static void FillPounds(WaterCanal canal, CanalPlan plan, PlayWater water)
        {
            canal.Pounds.Clear();
            canal.Locks.Clear();
            for (int k = 0; k < plan.Pounds.Count; k++)
            {
                CanalPound p = plan.Pounds[k];
                var pound = new CanalPound { Level = p.Level, FromAlong = p.FromAlong, ToAlong = p.ToAlong };
                List<(int i, int j)> channel = plan.Channels[k];
                if (water != null && channel.Count > 0)
                {
                    int minI = int.MaxValue, minJ = int.MaxValue, maxI = int.MinValue, maxJ = int.MinValue;
                    foreach ((int i, int j) in channel)
                    {
                        minI = Math.Min(minI, i);
                        minJ = Math.Min(minJ, j);
                        maxI = Math.Max(maxI, i);
                        maxJ = Math.Max(maxJ, j);
                    }

                    (int si, int sj) = channel[0];
                    WaterBody body = water.Add(WaterBodyKind.Canal, si, sj, minI - 1, minJ - 1, maxI + 1, maxJ + 1, p.Level, p.Level, plan.Barriers[k]);
                    pound.BodyId = body.Id;
                }

                canal.Pounds.Add(pound);
            }

            foreach (CanalLock l in plan.Locks)
            {
                canal.Locks.Add(new CanalLock { X = l.X, Z = l.Z, Along = l.Along, Upper = l.Upper, Lower = l.Lower, Navigable = l.Navigable });
            }
        }

        /// <summary>
        /// Works out a dug canal with a new width and depth at each point of
        /// its line (issue #571): its pounds, locks and levels stay; the
        /// channel is dug wider or deeper where it is now narrower or
        /// shallower, and where it gets narrower the old channel's edge is
        /// filled to the bank. Priced for the earth moved and, for walled
        /// banks, the extra height of wall; nothing when <paramref name="free"/>.
        /// Null for an unknown canal.
        /// </summary>
        public CanalPlan PlanReprofile(IPitGround g, IGroundModel geology, int canalId, float[] widths, float[] depths, Func<int, int, float> waterAt = null,
            bool free = false)
        {
            WaterCanal canal = Canal(canalId);
            if (canal == null) return null;
            geology ??= new StandInGround();
            int n = canal.Xs.Length;
            var plan = new CanalPlan
            {
                Bank = canal.Bank, Use = canal.Use, Xs = canal.Xs, Zs = canal.Zs, LengthM = canal.LengthM, SourceLevel = canal.SourceLevel,
                Widths = PerPoint(widths, n, 10f, WaterworksDesign.MinCanalWidthM, WaterworksDesign.MaxCanalWidthM),
                Depths = PerPoint(depths, n, 2f, WaterworksDesign.MinCanalDepthM, WaterworksDesign.MaxCanalDepthM),
            };

            plan.MinWidthM = Min(plan.Widths);
            plan.MinDepthM = Min(plan.Depths);
            if (canal.Navigable && (plan.MinDepthM - WaterworksDesign.UnderKeelM < 0.5f || plan.MinWidthM - 2f * WaterworksDesign.BankClearanceM < 2f))
            {
                plan.Reason = Translations.T("Too narrow or too shallow for boats: make it at least {0} wide and {1} deep.", Setup.DisplayUnits.Height(4), Setup.DisplayUnits.Height(0.8));
                return plan;
            }

            foreach (CanalPound p in canal.Pounds) plan.Pounds.Add(new CanalPound { Level = p.Level, FromAlong = p.FromAlong, ToAlong = p.ToAlong });
            foreach (CanalLock l in canal.Locks) plan.Locks.Add(new CanalLock { X = l.X, Z = l.Z, Along = l.Along, Upper = l.Upper, Lower = l.Lower, Navigable = l.Navigable });

            // Its own water is not the water it fills from: the old channel's edge is filled to the bank, not left as a gate.
            var own = new HashSet<int>();
            foreach (CanalPound p in canal.Pounds) own.Add(p.BodyId);
            PlayWater water = g.Water;
            Func<int, int, float> outside = waterAt == null ? null : (i, j) => water != null && own.Contains(water.BodyAt(i, j)) ? float.NaN : waterAt(i, j);
            float[] along = WorksLine.Cumulative(plan.Xs, plan.Zs);
            double digCents = DigChannel(g, geology, plan, along, outside);

            // The old channel beyond the new one (not already a bank) is filled to the bank's height.
            var kept = new HashSet<long>();
            foreach (List<(int i, int j)> ch in plan.Channels)
            {
                foreach ((int i, int j) in ch) kept.Add(Key(i, j));
            }

            var changed = new HashSet<long>();
            foreach ((int i, int j, float _) in plan.Changes) changed.Add(Key(i, j));
            float cell = g.CellSize;
            float oldHalf = Max(canal.Widths) * 0.5f;
            foreach (LineCell c in WorksLine.CellsNear(g.SamplesX, g.SamplesZ, g.MinX, g.MinZ, cell, plan.Xs, plan.Zs, Math.Max(oldHalf, cell * 0.71f)))
            {
                long key = Key(c.I, c.J);
                if (kept.Contains(key) || changed.Contains(key)) continue;
                if (c.Dist > Math.Max(Interp(canal.Widths, along, c.Along) * 0.5f, cell * 0.71f)) continue;
                float bank = plan.Pounds[PoundIndex(plan.Pounds, c.Along)].Level + WaterworksDesign.FreeboardM;
                float now = g.OriginalY(c.I, c.J) + g.Delta(c.I, c.J);
                if (now >= bank - 0.01f) continue;
                plan.FillM3 += (bank - now) * (double)cell * cell;
                plan.Changes.Add((c.I, c.J, bank - g.OriginalY(c.I, c.J)));
                changed.Add(key);
            }

            if (free) return plan;

            double cents = digCents + plan.FillM3 * WaterworksDesign.FillCentsPerM3;
            if (plan.Bank == CanalBank.Walled)
            {
                cents += 2.0 * plan.LengthM * Math.Max(0f, Average(plan.Depths) - Average(canal.Depths)) * WaterworksDesign.WalledBankCentsPerMPerM;
            }

            plan.CostCents = (long)Math.Round(cents);
            return plan;
        }

        /// <summary>
        /// Gives a dug canal the width and depth of a plan from
        /// <see cref="PlanReprofile"/> (not refused): its pounds' water comes
        /// out, the ground is dug and filled, and the pounds are filled again
        /// over the new channel. Adds the plan's cost to the canal's.
        /// </summary>
        public bool Reprofile(int canalId, CanalPlan plan, IPitGround g)
        {
            WaterCanal canal = Canal(canalId);
            if (canal == null || plan == null || plan.Reason != null) return false;
            PlayWater water = g.Water;
            foreach (CanalPound p in canal.Pounds)
            {
                if (p.BodyId > 0) water?.Remove(p.BodyId);
            }

            GradeCanal(canal.Id, plan, g);
            canal.Widths = plan.Widths;
            canal.Depths = plan.Depths;
            canal.MinWidthM = plan.MinWidthM;
            canal.MinDepthM = plan.MinDepthM;
            canal.CostCents += plan.CostCents;
            FillPounds(canal, plan, water);
            return true;
        }

        /// <summary>
        /// The widths and depths of a canal with the point of its line nearest
        /// (x, z) set to <paramref name="widthM"/> and <paramref name="depthM"/>
        /// (issue #571: the canal tool's reshaping click); the other points keep theirs.
        /// </summary>
        public static (float[] widths, float[] depths) WithPointProfile(WaterCanal canal, float x, float z, float widthM, float depthM)
        {
            var widths = (float[])canal.Widths.Clone();
            var depths = (float[])canal.Depths.Clone();
            int best = 0;
            double bestD = double.MaxValue;
            for (int k = 0; k < canal.Xs.Length; k++)
            {
                double dx = canal.Xs[k] - x, dz = canal.Zs[k] - z, d = dx * dx + dz * dz;
                if (d < bestD)
                {
                    bestD = d;
                    best = k;
                }
            }

            if (best < widths.Length) widths[best] = widthM;
            if (best < depths.Length) depths[best] = depthM;
            return (widths, depths);
        }

        // ------------------------------------------------------------------ canals and the rivers (#571)

        /// <summary>
        /// What a canal takes from the water it fills from, m³/s (issue #571):
        /// a navigable one its locks' water (each lock's rise over a chamber of
        /// <see cref="WaterworksDesign.LockChamberM2"/>, <see cref="WaterworksDesign.LockingsPerDay"/>
        /// times a day) and what it loses; a mill race or irrigation canal what
        /// runs along it (its least cross-section at <see cref="WaterworksDesign.MillRaceSpeedMps"/>
        /// or <see cref="WaterworksDesign.IrrigationSpeedMps"/>); drainage and
        /// storm channels nothing. Nothing for a canal that does not fill from water.
        /// </summary>
        public static double IntakeM3s(WaterCanal c)
        {
            if (c == null || float.IsNaN(c.SourceLevel)) return 0d;
            switch (c.Use)
            {
                case CanalUse.Navigation:
                {
                    double locks = 0d;
                    foreach (CanalLock l in c.Locks) locks += l.RiseM * WaterworksDesign.LockChamberM2 * WaterworksDesign.LockingsPerDay / 86_400d;
                    return locks + LossM3s(c);
                }
                case CanalUse.MillRace:
                    return (double)c.MinWidthM * c.MinDepthM * WaterworksDesign.MillRaceSpeedMps;
                case CanalUse.Irrigation:
                    return (double)c.MinWidthM * c.MinDepthM * WaterworksDesign.IrrigationSpeedMps;
                default:
                    return 0d;
            }
        }

        /// <summary>What a canal loses to the sun and the ground along its length, m³/s.</summary>
        public static double LossM3s(WaterCanal c) =>
            c == null ? 0d : c.LengthM * (double)Average(c.Widths) * WaterworksDesign.CanalLossMmPerDay / 1000d / 86_400d;

        /// <summary>
        /// What a canal lets out at its last point, m³/s: what it took less
        /// what it lost (navigation, mill races; an irrigation canal's water
        /// goes to its fields), and the storm water the drains let into it.
        /// </summary>
        public static double OutletM3s(WaterCanal c)
        {
            if (c == null) return 0d;
            double through = c.Use == CanalUse.Navigation || c.Use == CanalUse.MillRace ? Math.Max(0d, IntakeM3s(c) - LossM3s(c)) : 0d;
            return through + Math.Max(0d, c.StormM3s);
        }

        /// <summary>How much storm water a drainage or storm channel carries, m³/s: its least cross-section at <see cref="WaterworksDesign.StormChannelSpeedMps"/>; 0 for other canals.</summary>
        public static double StormCapacityM3s(WaterCanal c) =>
            c != null && (c.Use == CanalUse.Drainage || c.Use == CanalUse.StormChannel)
                ? (double)c.MinWidthM * c.MinDepthM * WaterworksDesign.StormChannelSpeedMps
                : 0d;

        /// <summary>
        /// The canals' exchanges with the rivers (issue #571): each takes its
        /// intake from the stretch at its first point and lets its outlet into
        /// the stretch at its last (<paramref name="reachAt"/>: the stretch at a
        /// map point, -1 where there is none; a canal ending in a lake or the
        /// sea gives nothing back to a river). Canals in id order.
        /// </summary>
        public void AddRiverExchanges(Func<float, float, int> reachAt, List<RiverExchange> into)
        {
            if (reachAt == null || into == null) return;
            foreach (WaterCanal c in m_Canals)
            {
                int n = c.Xs.Length;
                if (n < 2) continue;
                double take = IntakeM3s(c);
                if (take > 0d)
                {
                    int from = reachAt(c.Xs[0], c.Zs[0]);
                    if (from >= 0) into.Add(new RiverExchange(from, -take));   // from a lake or the sea: no river loses it
                }

                double give = OutletM3s(c);
                if (give > 0d)
                {
                    int to = reachAt(c.Xs[n - 1], c.Zs[n - 1]);
                    if (to >= 0) into.Add(new RiverExchange(to, give));
                }
            }
        }

        /// <summary>Takes a canal away: its water goes and recorded earthworks are restored when ground is supplied.</summary>
        public bool RemoveCanal(int id, PlayWater water, IPitGround ground = null)
        {
            int k = m_Canals.FindIndex(c => c.Id == id);
            if (k < 0) return false;
            foreach (CanalPound p in m_Canals[k].Pounds)
            {
                if (p.BodyId > 0) water?.Remove(p.BodyId);
            }

            m_Canals.RemoveAt(k);
            RestoreGrading(id, ground);
            return true;
        }

        // ------------------------------------------------------------------ boats

        /// <summary>The key a canal's nodes and lanes are added to the water network under (#214): never 0, apart from the facilities' keys.</summary>
        public static long ShippingKey(int canalId) => (38L << 40) | (uint)canalId;

        /// <summary>
        /// Puts a navigable canal on the boats' water network (issue #214): a
        /// lane along its line at its narrowest width and shallowest depth, at
        /// the network's canal speed, each end joined by fairways to the
        /// nearest water within <paramref name="reachM"/> (or a node of its
        /// own where none is), all under <see cref="ShippingKey"/>. Locks are
        /// passed without waiting. Returns the lane, -1 for a canal that is
        /// not navigable. The network saves what is added.
        /// </summary>
        public static int LinkToShipping(OpenSkylines.Core.Shipping.WaterwayNetwork net, WaterCanal canal, float reachM = 300f)
        {
            if (net == null || canal == null || !canal.Navigable || canal.Xs.Length < 2) return -1;
            long key = ShippingKey(canal.Id);
            net.RemoveAdded(key);
            int last = canal.Xs.Length - 1;
            var start = new System.Numerics.Vector2(canal.Xs[0], canal.Zs[0]);
            var end = new System.Numerics.Vector2(canal.Xs[last], canal.Zs[last]);
            float depth = canal.MinDepthM, width = canal.MinWidthM;
            int a = net.Attach(start, depth, key, reachM, 2, width);
            if (a < 0) a = net.AddNode(start, depth, key);
            int b = net.Attach(end, depth, key, reachM, 2, width);
            if (b < 0) b = net.AddNode(end, depth, key);
            var via = new List<System.Numerics.Vector2>();
            for (int k = 1; k < last; k++) via.Add(new System.Numerics.Vector2(canal.Xs[k], canal.Zs[k]));
            return net.AddLane(a, b, OpenSkylines.Core.Shipping.WaterwayKind.Canal, width, depth, net.Rules.CanalSpeed, via, key);
        }

        /// <summary>Takes a canal off the boats' water network.</summary>
        public static void UnlinkFromShipping(OpenSkylines.Core.Shipping.WaterwayNetwork net, int canalId) => net?.RemoveAdded(ShippingKey(canalId));

        // ------------------------------------------------------------------ high water

        /// <summary>
        /// Starts a high water: stations (x, z, the water's own level there)
        /// raised by <paramref name="riseM"/> over <paramref name="riseS"/>,
        /// held <paramref name="holdS"/>, going down over <paramref name="recedeS"/>,
        /// each flooding at most <paramref name="radiusM"/> around it.
        /// </summary>
        public HighWater StartHighWater(HighWaterKind kind, IReadOnlyList<(float x, float z, float baseLevel)> stations, float riseM,
            long nowMs, double riseS, double holdS, double recedeS, float radiusM, float tideRiseM, PlayWater water)
        {
            if (stations == null || stations.Count == 0 || water == null) return null;
            var hw = new HighWater
            {
                Id = m_NextHighWater++,
                Kind = kind,
                StartMs = nowMs,
                RiseM = Math.Max(0f, riseM),
                RiseS = Math.Max(0, riseS),
                HoldS = Math.Max(0, holdS),
                RecedeS = Math.Max(1, recedeS),
                Radius = Math.Max(2, Math.Min(1000, (int)Math.Ceiling(radiusM / water.CellSize))),
                TideRiseM = kind == HighWaterKind.StormSurge ? Math.Max(0f, tideRiseM) : 0f,
            };

            foreach ((float x, float z, float baseLevel) in stations)
            {
                hw.Stations.Add(new HighWaterStation { X = x, Z = z, I = water.CellX(x), J = water.CellZ(z), BaseLevel = baseLevel });
            }

            m_HighWaters.Add(hw);
            HighWaterStation first = hw.Stations[0];
            m_Events.Add(new WaterworksEvent { Kind = WaterworksEventKind.HighWaterRising, Id = hw.Id, X = first.X, Z = first.Z, DepthM = hw.RiseM });
            return hw;
        }

        /// <summary>Ends every high water at once, taking its water away.</summary>
        public void ClearHighWaters(PlayWater water)
        {
            foreach (HighWater hw in m_HighWaters)
            {
                foreach (HighWaterStation s in hw.Stations)
                {
                    if (s.BodyId > 0) water?.Remove(s.BodyId);
                    s.BodyId = -1;
                }
            }

            m_HighWaters.Clear();
        }

        /// <summary>Whether a high water stands anywhere now.</summary>
        public bool HasHighWater => m_HighWaters.Count > 0;

        /// <summary>
        /// Moves the high waters on to <paramref name="nowMs"/> (the tide now,
        /// metres above mean sea level, for storm surges), then checks every
        /// flood wall and levee against the flood water at its crest:
        /// overtopped walls are noticed, and wash out by the rules of
        /// <see cref="WaterworksDesign"/> (a breach lets the water through).
        /// </summary>
        public void Step(long nowMs, double seconds, PlayWater water, float tideNow = 0f)
        {
            if (water == null) return;
            for (int k = 0; k < m_HighWaters.Count; k++)
            {
                HighWater hw = m_HighWaters[k];
                double share = hw.ShareAt(nowMs);
                double t = (nowMs - hw.StartMs) / 1000d;
                bool any = false;
                foreach (HighWaterStation s in hw.Stations)
                {
                    if (s.BodyId < 0) continue;
                    if (share <= 0 && t > 0)
                    {
                        if (s.BodyId > 0) water.Remove(s.BodyId);
                        s.BodyId = -1;
                        continue;
                    }

                    any = true;
                    if (share <= 0) continue;
                    float level = hw.LevelAt(s, nowMs, tideNow);
                    if (s.BodyId == 0)
                    {
                        WaterBody body = water.Add(WaterBodyKind.Flood, s.I, s.J, s.I - hw.Radius, s.J - hw.Radius, s.I + hw.Radius, s.J + hw.Radius,
                            hw.PeakLevel(s), level);
                        s.BodyId = body.Id;
                    }
                    else if (water.Get(s.BodyId) != null)
                    {
                        water.SetLevel(s.BodyId, level);
                    }
                }

                if (!any)
                {
                    HighWaterStation first = hw.Stations[0];
                    m_Events.Add(new WaterworksEvent { Kind = WaterworksEventKind.HighWaterOver, Id = hw.Id, X = first.X, Z = first.Z, DepthM = hw.RiseM });
                    m_HighWaters.RemoveAt(k);
                    k--;
                }
            }

            bool broke = false;
            foreach (WaterWall w in m_Walls)
            {
                if (w.Kind != WallKind.FloodWall && w.Kind != WallKind.Levee) continue;
                float worst = 0f, worstAlong = 0f;
                int worstI = 0, worstJ = 0;
                foreach ((int i, int j, float along) in CellsOf(w, water))
                {
                    if (Open(w, along, water.CellSize)) continue;
                    int id = water.BodyAt(i, j);
                    if (id == 0) continue;
                    WaterBody body = water.Get(id);
                    if (body == null || body.Kind != WaterBodyKind.Flood) continue;
                    float over = body.Level - w.TopY;
                    if (over > worst)
                    {
                        worst = over;
                        worstAlong = along;
                        worstI = i;
                        worstJ = j;
                    }
                }

                w.OvertopM = worst;
                if (worst < 0.01f)
                {
                    w.OvertopS = 0;
                    w.OvertopNoticed = false;
                    continue;
                }

                w.OvertopS += seconds;
                w.MaxOvertopM = Math.Max(w.MaxOvertopM, worst);
                float x = water.OriginX + worstI * water.CellSize, z = water.OriginZ + worstJ * water.CellSize;
                if (!w.OvertopNoticed)
                {
                    w.OvertopNoticed = true;
                    m_Events.Add(new WaterworksEvent { Kind = WaterworksEventKind.Overtopped, Id = w.Id, Wall = w.Kind, X = x, Z = z, DepthM = worst });
                }

                if (w.Breached) continue;
                bool breach = w.Kind == WallKind.Levee
                    ? w.OvertopS >= WaterworksDesign.LeveeBreachS || worst >= WaterworksDesign.LeveeBreachM
                    : w.OvertopS >= WaterworksDesign.WallBreachS && worst >= WaterworksDesign.WallBreachM;
                if (!breach) continue;
                w.BreachAlong = worstAlong;
                w.BreachWidthM = w.Kind == WallKind.Levee ? WaterworksDesign.LeveeBreachWidthM : WaterworksDesign.WallBreachWidthM;
                m_Events.Add(new WaterworksEvent { Kind = WaterworksEventKind.Breached, Id = w.Id, Wall = w.Kind, X = x, Z = z, DepthM = worst });
                broke = true;
            }

            if (broke)
            {
                RefreshCrests(water);
                foreach (WaterWall w in m_Walls) if (w.Breached) UpdateLeveeOpening(w);
            }
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>The ground including detail at a map point; legacy ground adapters use their nearest coarse sample.</summary>
        static float Ground(IPitGround g, float x, float z)
        {
            if (g is IWaterworksDetailGround detailed) return CoarseAt(g, x, z) + detailed.Detail.ResidualAt(x, z);
            int i = CellOf(g.MinX, g.CellSize, g.SamplesX, x), j = CellOf(g.MinZ, g.CellSize, g.SamplesZ, z);
            return g.OriginalY(i, j) + g.Delta(i, j);
        }

        static int CellOf(float min, float cell, int samples, float v) => Math.Max(0, Math.Min(samples - 1, (int)Math.Round((v - min) / cell)));

        static long Key(int i, int j) => ((long)j << 32) | (uint)i;

        static int PoundIndex(List<CanalPound> pounds, float along)
        {
            for (int k = 0; k < pounds.Count; k++)
            {
                if (along <= pounds[k].ToAlong) return k;
            }

            return pounds.Count - 1;
        }

        static float[] PerPoint(float[] values, int n, float fallback, float min, float max)
        {
            var r = new float[n];
            for (int k = 0; k < n; k++)
            {
                float v = values == null || values.Length == 0 ? fallback : values.Length == n ? values[k] : values[Math.Min(k, values.Length - 1)];
                if (float.IsNaN(v)) v = fallback;
                r[k] = Math.Max(min, Math.Min(max, v));
            }

            return r;
        }

        static float Interp(float[] values, float[] along, float s)
        {
            if (values.Length == 1 || s <= along[0]) return values[0];
            for (int k = 1; k < along.Length; k++)
            {
                if (s <= along[k])
                {
                    float span = along[k] - along[k - 1];
                    float t = span > 0 ? (s - along[k - 1]) / span : 0f;
                    return values[k - 1] + t * (values[k] - values[k - 1]);
                }
            }

            return values[values.Length - 1];
        }

        static float Min(float[] v)
        {
            float m = float.MaxValue;
            foreach (float x in v) m = Math.Min(m, x);
            return m;
        }

        static float Max(float[] v)
        {
            float m = float.MinValue;
            foreach (float x in v) m = Math.Max(m, x);
            return m;
        }

        static float Average(float[] v)
        {
            double s = 0;
            foreach (float x in v) s += x;
            return v.Length > 0 ? (float)(s / v.Length) : 0f;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>The walls, canals and high waters, for <c>utilities.waterworks</c>; the crests and cells are worked out again.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_NextId);
            w.Write(m_NextHighWater);
            w.Write(m_Walls.Count);
            foreach (WaterWall x in m_Walls)
            {
                w.Write(x.Id);
                w.Write((byte)x.Kind);
                w.Write((byte)x.Type);
                WriteFloats(w, x.Xs);
                WriteFloats(w, x.Zs);
                w.Write(x.TopY);
                w.Write(x.FootY);
                w.Write(x.HighSideLeft);
                w.Write(x.WaterY);
                w.Write(x.TideFallM);
                w.Write(x.LengthM);
                w.Write(x.MaxHeightM);
                w.Write(x.MeanHeightM);
                w.Write(x.FoundationDepthM);
                w.Write((byte)x.Ground);
                w.Write(x.CostCents);
                w.Write(x.StateOwned);
                w.Write(x.BuiltMs);
                w.Write(x.Bollards);
                w.Write(x.Gates.Count);
                foreach (WallGate gt in x.Gates)
                {
                    w.Write(gt.Along);
                    w.Write(gt.WidthM);
                    w.Write(gt.Closed);
                }

                w.Write(x.BreachAlong);
                w.Write(x.BreachWidthM);
                w.Write(x.OvertopS);
                w.Write(x.OvertopM);
                w.Write(x.MaxOvertopM);
                w.Write(x.OvertopNoticed);

                // Version 2 (#571): a road's or pad's wall's top and foot at each point, and whether a developer built it.
                w.Write(x.Tops != null);
                if (x.Tops != null) WriteFloats(w, x.Tops);
                w.Write(x.Feet != null);
                if (x.Feet != null) WriteFloats(w, x.Feet);
                w.Write(x.Private);
                w.Write(x.RoadId);
            }

            w.Write(m_Canals.Count);
            foreach (WaterCanal c in m_Canals)
            {
                w.Write(c.Id);
                WriteFloats(w, c.Xs);
                WriteFloats(w, c.Zs);
                WriteFloats(w, c.Widths);
                WriteFloats(w, c.Depths);
                w.Write((byte)c.Bank);
                w.Write((byte)c.Use);
                w.Write(c.LengthM);
                w.Write(c.MinWidthM);
                w.Write(c.MinDepthM);
                w.Write(c.SourceLevel);
                w.Write(c.CostCents);
                w.Write(c.StateOwned);
                w.Write(c.BuiltMs);
                w.Write(c.MaxAirDraughtM);
                w.Write(c.Pounds.Count);
                foreach (CanalPound p in c.Pounds)
                {
                    w.Write(p.Level);
                    w.Write(p.FromAlong);
                    w.Write(p.ToAlong);
                    w.Write(p.BodyId);
                }

                w.Write(c.Locks.Count);
                foreach (CanalLock l in c.Locks)
                {
                    w.Write(l.X);
                    w.Write(l.Z);
                    w.Write(l.Along);
                    w.Write(l.Upper);
                    w.Write(l.Lower);
                    w.Write(l.Navigable);
                }
            }

            w.Write(m_HighWaters.Count);
            foreach (HighWater hw in m_HighWaters)
            {
                w.Write(hw.Id);
                w.Write((byte)hw.Kind);
                w.Write(hw.StartMs);
                w.Write(hw.RiseM);
                w.Write(hw.RiseS);
                w.Write(hw.HoldS);
                w.Write(hw.RecedeS);
                w.Write(hw.Radius);
                w.Write(hw.TideRiseM);
                w.Write(hw.Stations.Count);
                foreach (HighWaterStation s in hw.Stations)
                {
                    w.Write(s.X);
                    w.Write(s.Z);
                    w.Write(s.I);
                    w.Write(s.J);
                    w.Write(s.BaseLevel);
                    w.Write(s.BodyId);
                }
            }

            // Version 3 (#571): the roads built with walls.
            w.Write(m_WalledRoads.Count);
            foreach (ulong id in m_WalledRoads) w.Write(id);
            WriteGrading(w);
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing everything, and puts the crests back into the play-time water.</summary>
        public void Read(BinaryReader r, PlayWater water, IPitGround ground = null)
        {
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Waterworks format " + version + " is newer than this game reads");
            m_Walls.Clear();
            m_Canals.Clear();
            m_HighWaters.Clear();
            m_Events.Clear();
            m_NextId = r.ReadInt32();
            m_NextHighWater = r.ReadInt32();
            int walls = r.ReadInt32();
            for (int k = 0; k < walls; k++)
            {
                var x = new WaterWall
                {
                    Id = r.ReadInt32(),
                    Kind = (WallKind)r.ReadByte(),
                    Type = (RetainingType)r.ReadByte(),
                    Xs = ReadFloats(r),
                    Zs = ReadFloats(r),
                    TopY = r.ReadSingle(),
                    FootY = r.ReadSingle(),
                    HighSideLeft = r.ReadBoolean(),
                    WaterY = r.ReadSingle(),
                    TideFallM = r.ReadSingle(),
                    LengthM = r.ReadSingle(),
                    MaxHeightM = r.ReadSingle(),
                    MeanHeightM = r.ReadSingle(),
                    FoundationDepthM = r.ReadSingle(),
                    Ground = (DigClass)r.ReadByte(),
                    CostCents = r.ReadInt64(),
                    StateOwned = r.ReadBoolean(),
                    BuiltMs = r.ReadInt64(),
                    Bollards = r.ReadInt32(),
                };

                int gates = r.ReadInt32();
                for (int m = 0; m < gates; m++) x.Gates.Add(new WallGate { Along = r.ReadSingle(), WidthM = r.ReadSingle(), Closed = r.ReadBoolean() });
                x.BreachAlong = r.ReadSingle();
                x.BreachWidthM = r.ReadSingle();
                x.OvertopS = r.ReadDouble();
                x.OvertopM = r.ReadSingle();
                x.MaxOvertopM = r.ReadSingle();
                x.OvertopNoticed = r.ReadBoolean();
                if (version >= 2)
                {
                    if (r.ReadBoolean()) x.Tops = ReadFloats(r);
                    if (r.ReadBoolean()) x.Feet = ReadFloats(r);
                    x.Private = r.ReadBoolean();
                    if (version >= 3) x.RoadId = r.ReadUInt64();
                }

                m_Walls.Add(x);
            }

            int canals = r.ReadInt32();
            for (int k = 0; k < canals; k++)
            {
                var c = new WaterCanal
                {
                    Id = r.ReadInt32(),
                    Xs = ReadFloats(r),
                    Zs = ReadFloats(r),
                    Widths = ReadFloats(r),
                    Depths = ReadFloats(r),
                    Bank = (CanalBank)r.ReadByte(),
                    Use = (CanalUse)r.ReadByte(),
                    LengthM = r.ReadSingle(),
                    MinWidthM = r.ReadSingle(),
                    MinDepthM = r.ReadSingle(),
                    SourceLevel = r.ReadSingle(),
                    CostCents = r.ReadInt64(),
                    StateOwned = r.ReadBoolean(),
                    BuiltMs = r.ReadInt64(),
                    MaxAirDraughtM = r.ReadSingle(),
                };

                int pounds = r.ReadInt32();
                for (int m = 0; m < pounds; m++) c.Pounds.Add(new CanalPound { Level = r.ReadSingle(), FromAlong = r.ReadSingle(), ToAlong = r.ReadSingle(), BodyId = r.ReadInt32() });
                int locks = r.ReadInt32();
                for (int m = 0; m < locks; m++)
                {
                    c.Locks.Add(new CanalLock { X = r.ReadSingle(), Z = r.ReadSingle(), Along = r.ReadSingle(), Upper = r.ReadSingle(), Lower = r.ReadSingle(), Navigable = r.ReadBoolean() });
                }

                m_Canals.Add(c);
            }

            int highWaters = r.ReadInt32();
            for (int k = 0; k < highWaters; k++)
            {
                var hw = new HighWater
                {
                    Id = r.ReadInt32(),
                    Kind = (HighWaterKind)r.ReadByte(),
                    StartMs = r.ReadInt64(),
                    RiseM = r.ReadSingle(),
                    RiseS = r.ReadDouble(),
                    HoldS = r.ReadDouble(),
                    RecedeS = r.ReadDouble(),
                    Radius = r.ReadInt32(),
                    TideRiseM = r.ReadSingle(),
                };

                int stations = r.ReadInt32();
                for (int m = 0; m < stations; m++)
                {
                    hw.Stations.Add(new HighWaterStation { X = r.ReadSingle(), Z = r.ReadSingle(), I = r.ReadInt32(), J = r.ReadInt32(), BaseLevel = r.ReadSingle(), BodyId = r.ReadInt32() });
                }

                m_HighWaters.Add(hw);
            }

            m_WalledRoads.Clear();
            if (version >= 3)
            {
                int walled = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 8, what: "the roads built with walls");
                for (int k = 0; k < walled; k++) m_WalledRoads.Add(r.ReadUInt64());
            }

            m_Walls.Sort((a, b) => a.Id.CompareTo(b.Id));
            ReadGrading(r, version);
            m_GradingGround = ground;
            m_Canals.Sort((a, b) => a.Id.CompareTo(b.Id));
            m_HighWaters.Sort((a, b) => a.Id.CompareTo(b.Id));
            RefreshCrests(water);
        }

        /// <summary>No works and no high water (a new game, or a save without them); the crests are cleared.</summary>
        public void Clear(PlayWater water)
        {
            m_Walls.Clear();
            m_Canals.Clear();
            m_HighWaters.Clear();
            m_Events.Clear();
            m_NextId = 1;
            m_NextHighWater = 1;
            m_Grading.Clear();
            m_GradingGround = null;
            m_WalledRoads.Clear();
            water?.SetDefences(null);
            water?.SetCrests(null);
        }

        static void WriteFloats(BinaryWriter w, float[] v)
        {
            w.Write(v.Length);
            foreach (float f in v) w.Write(f);
        }

        static float[] ReadFloats(BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 1 << 20) throw new InvalidDataException("Bad waterworks line of " + n + " points");
            var v = new float[n];
            for (int k = 0; k < n; k++) v[k] = r.ReadSingle();
            return v;
        }
    }

    /// <summary>A sample near a line: how far from it, how far along it, and on which side.</summary>
    internal struct LineCell
    {
        public int I, J;
        public float Dist, Along;

        /// <summary>On the left of the line, seen from its first point.</summary>
        public bool Left;
    }

    /// <summary>Polylines of map points (x, z): lengths, nearest points, samples near them.</summary>
    internal static class WorksLine
    {
        public static bool Valid(float[] xs, float[] zs, out string reason)
        {
            reason = null;
            if (xs == null || zs == null || xs.Length < 2 || xs.Length != zs.Length)
            {
                reason = Translations.Mark("Draw a line of at least two points.");
                return false;
            }

            if (xs.Length > WaterworksDesign.MaxPoints)
            {
                reason = Translations.Mark("That line has too many points.");
                return false;
            }

            for (int k = 0; k < xs.Length; k++)
            {
                if (float.IsNaN(xs[k]) || float.IsNaN(zs[k]) || float.IsInfinity(xs[k]) || float.IsInfinity(zs[k]))
                {
                    reason = Translations.Mark("Draw a line of at least two points.");
                    return false;
                }
            }

            return true;
        }

        public static float Length(float[] xs, float[] zs)
        {
            double s = 0;
            for (int k = 1; k < xs.Length; k++) s += Hypot(xs[k] - xs[k - 1], zs[k] - zs[k - 1]);
            return (float)s;
        }

        /// <summary>Metres along the line at each point.</summary>
        public static float[] Cumulative(float[] xs, float[] zs)
        {
            var a = new float[xs.Length];
            double s = 0;
            for (int k = 1; k < xs.Length; k++)
            {
                s += Hypot(xs[k] - xs[k - 1], zs[k] - zs[k - 1]);
                a[k] = (float)s;
            }

            return a;
        }

        static float Hypot(float dx, float dz) => (float)Math.Sqrt((double)dx * dx + (double)dz * dz);

        /// <summary>The nearest point of the line to (x, z): its distance, how far along, and whether (x, z) is on the left.</summary>
        public static void Nearest(float[] xs, float[] zs, float x, float z, out float dist, out float along, out bool left)
        {
            dist = float.MaxValue;
            along = 0f;
            left = false;
            double acc = 0;
            for (int k = 1; k < xs.Length; k++)
            {
                float ax = xs[k - 1], az = zs[k - 1], dx = xs[k] - ax, dz = zs[k] - az;
                double len2 = (double)dx * dx + (double)dz * dz, len = Math.Sqrt(len2);
                double t = len2 > 0 ? Math.Max(0, Math.Min(1, ((x - ax) * (double)dx + (z - az) * (double)dz) / len2)) : 0;
                double px = ax + t * dx, pz = az + t * dz;
                float d = (float)Math.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
                if (d < dist)
                {
                    dist = d;
                    along = (float)(acc + t * len);
                    left = dx * (double)(z - az) - dz * (double)(x - ax) > 0;
                }

                acc += len;
            }
        }

        /// <summary>Points every <paramref name="step"/> metres along the line, from its first point to its last: position, distance along and the unit direction there.</summary>
        public static IEnumerable<(float x, float z, float along, float dx, float dz)> Along(float[] xs, float[] zs, float step)
        {
            step = Math.Max(0.25f, step);
            double acc = 0, next = 0;
            for (int k = 1; k < xs.Length; k++)
            {
                float ax = xs[k - 1], az = zs[k - 1], ddx = xs[k] - ax, ddz = zs[k] - az;
                double len = Math.Sqrt((double)ddx * ddx + (double)ddz * ddz);
                if (len <= 0) continue;
                float ux = (float)(ddx / len), uz = (float)(ddz / len);
                while (next <= acc + len)
                {
                    double t = (next - acc) / len;
                    yield return ((float)(ax + t * ddx), (float)(az + t * ddz), (float)next, ux, uz);
                    next += step;
                }

                acc += len;
            }

            // The last point, if the steps fell short of it.
            if (next - step < acc - 1e-3 && xs.Length >= 2)
            {
                int m = xs.Length - 1;
                float ddx = xs[m] - xs[m - 1], ddz = zs[m] - zs[m - 1];
                double len = Math.Max(1e-6, Math.Sqrt((double)ddx * ddx + (double)ddz * ddz));
                yield return (xs[m], zs[m], (float)acc, (float)(ddx / len), (float)(ddz / len));
            }
        }

        /// <summary>
        /// The samples of a grid within <paramref name="reach"/> metres of the
        /// line, in sample order (rows of j, then i), each with its distance,
        /// how far along and its side. Worked out segment by segment, so a long
        /// line costs only the samples near it.
        /// </summary>
        public static List<LineCell> CellsNear(int samplesX, int samplesZ, float minX, float minZ, float cell, float[] xs, float[] zs, float reach)
        {
            var best = new SortedDictionary<long, LineCell>();
            double acc = 0;
            for (int k = 1; k < xs.Length; k++)
            {
                float ax = xs[k - 1], az = zs[k - 1], dx = xs[k] - ax, dz = zs[k] - az;
                double len2 = (double)dx * dx + (double)dz * dz, len = Math.Sqrt(len2);
                int i0 = Math.Max(0, (int)Math.Floor((Math.Min(ax, xs[k]) - reach - minX) / cell));
                int i1 = Math.Min(samplesX - 1, (int)Math.Ceiling((Math.Max(ax, xs[k]) + reach - minX) / cell));
                int j0 = Math.Max(0, (int)Math.Floor((Math.Min(az, zs[k]) - reach - minZ) / cell));
                int j1 = Math.Min(samplesZ - 1, (int)Math.Ceiling((Math.Max(az, zs[k]) + reach - minZ) / cell));
                for (int j = j0; j <= j1; j++)
                {
                    float z = minZ + j * cell;
                    for (int i = i0; i <= i1; i++)
                    {
                        float x = minX + i * cell;
                        double t = len2 > 0 ? Math.Max(0, Math.Min(1, ((x - ax) * (double)dx + (z - az) * (double)dz) / len2)) : 0;
                        double px = ax + t * dx, pz = az + t * dz;
                        float d = (float)Math.Sqrt((x - px) * (x - px) + (z - pz) * (z - pz));
                        if (d > reach) continue;
                        long key = ((long)j << 32) | (uint)i;
                        if (best.TryGetValue(key, out LineCell had) && had.Dist <= d) continue;
                        best[key] = new LineCell
                        {
                            I = i,
                            J = j,
                            Dist = d,
                            Along = (float)(acc + t * len),
                            Left = dx * (double)(z - az) - dz * (double)(x - ax) > 0,
                        };
                    }
                }

                acc += len;
            }

            return new List<LineCell>(best.Values);
        }
    }
}
