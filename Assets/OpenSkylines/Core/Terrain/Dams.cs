using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>The kind of wall a dam is (issue #394); kept in saves, so values never change.</summary>
    public enum DamType : byte
    {
        /// <summary>Earth or rockfill: wide valleys and weak ground, a great deal of material.</summary>
        Embankment = 1,

        /// <summary>Concrete (or, before 1900, masonry) gravity: needs sound rock under it.</summary>
        Gravity = 2,

        /// <summary>Concrete arch: a narrow gorge with hard rock on both sides, the least concrete; from the 1930s.</summary>
        Arch = 3,

        /// <summary>A low wall with little storage, for run-of-river plants and intakes.</summary>
        Weir = 4,
    }

    /// <summary>Where a dam is in its life (issue #394); kept in saves, so values never change.</summary>
    public enum DamStage : byte
    {
        /// <summary>Building: the river is led round the site.</summary>
        Diverting = 1,

        /// <summary>Building: the foundations are dug down to sound ground.</summary>
        Foundations = 2,

        /// <summary>Building: the wall rises.</summary>
        Rising = 3,

        /// <summary>Built; the reservoir fills for the first time at the pace of the river.</summary>
        Filling = 4,

        /// <summary>Full once; working.</summary>
        Operating = 5,

        /// <summary>Being removed: the reservoir empties through the bottom outlet, then the wall comes down.</summary>
        Emptying = 6,
    }

    /// <summary>What a reservoir's water is for, in the order it is shared when short (issue #395); kept in saves, so values never change.</summary>
    public enum DamPurpose : byte
    {
        /// <summary>Drinking water intakes (#397): taken out of the river system.</summary>
        Drinking = 1,

        /// <summary>The minimum flow the river below must keep (the ruleset's share of the natural flow).</summary>
        MinimumFlow = 2,

        /// <summary>Irrigation outlets (#398): taken out of the river system.</summary>
        Irrigation = 3,

        /// <summary>Turbines (#396): the water goes on down the river below.</summary>
        Power = 4,

        /// <summary>Pumps (pumped storage, #396): water lifted from below into the reservoir; its draw's demand comes in, not out, and is never short.</summary>
        Pumping = 5,
    }

    /// <summary>How a dam is operated (issue #395); kept in saves, so values never change.</summary>
    public enum DamMode : byte
    {
        /// <summary>Follows the target level of each month (the rule curve): releases what stands above it, keeps what is below.</summary>
        Automatic = 1,

        /// <summary>Saves water: only the minimum flow and the draws (power cut to <see cref="DamRules.PowerBelowTargetPermille"/>) go out; it spills when full.</summary>
        Conserve = 2,

        /// <summary>Keeps flood space all year: the rule curve, but never above <see cref="DamRules.FloodSpacePermille"/>.</summary>
        FloodSpace = 3,

        /// <summary>The player sets the release through the bottom outlet (<see cref="DamRules.ManualReleaseM3s"/>, at least the minimum flow).</summary>
        Manual = 4,
    }

    /// <summary>The weather over a reservoir for a step of its water account (issue #395).</summary>
    public readonly struct DamWeather
    {
        /// <summary>Rain (and melting snow) falling, mm an hour.</summary>
        public readonly double RainMmPerHour;

        /// <summary>Air temperature, °C.</summary>
        public readonly double TemperatureC;

        /// <summary>Relative humidity, 0 to 1.</summary>
        public readonly double Humidity;

        /// <summary>Mean wind, m/s.</summary>
        public readonly double WindMs;

        /// <summary>Whether there is weather at all: <see cref="None"/> has neither rain nor evaporation.</summary>
        public readonly bool Known;

        public DamWeather(double rainMmPerHour, double temperatureC, double humidity, double windMs)
        {
            RainMmPerHour = Math.Max(0, rainMmPerHour);
            TemperatureC = temperatureC;
            Humidity = Math.Max(0, Math.Min(1, humidity));
            WindMs = Math.Max(0, windMs);
            Known = true;
        }

        /// <summary>No weather: no rain on the reservoir and no evaporation (tests, the old account).</summary>
        public static DamWeather None => default;

        /// <summary>
        /// Evaporation from open water, mm a day: more in hot, dry and windy
        /// weather. A rule of thumb fitted to Iberian reservoirs: about 7 mm a
        /// day on a hot summer day (25 °C, 40 %, 3 m/s), about 1 mm in winter.
        /// </summary>
        public double EvaporationMmPerDay =>
            !Known ? 0 : Math.Max(0, (0.5 + 0.25 * Math.Max(0, TemperatureC)) * (1.2 - Humidity) * (1 + 0.1 * WindMs));
    }

    /// <summary>
    /// A dam's operating rules (issue #395), set by the player or left
    /// automatic: the mode, the order of purposes when water is short, the
    /// target level of each month (the rule curve, thousandths of the full
    /// volume), the release in manual mode, how much power to make below the
    /// target, and the dead storage under the lowest intake. Saved with the dam.
    /// </summary>
    public sealed class DamRules
    {
        /// <summary>
        /// The default rule curve, thousandths of full for the first day of each
        /// month from January: lower before and through the wet season to keep
        /// flood space (October to February), full by early summer (May,
        /// June), drawn on through the dry summer. For the northern hemisphere.
        /// </summary>
        public static readonly short[] DefaultTargets = { 850, 850, 900, 950, 1000, 1000, 950, 900, 850, 800, 800, 850 };

        /// <summary>The default order when water is short: drinking water, minimum river flow, irrigation, power.</summary>
        public static readonly DamPurpose[] DefaultOrder = { DamPurpose.Drinking, DamPurpose.MinimumFlow, DamPurpose.Irrigation, DamPurpose.Power };

        public DamMode Mode = DamMode.Automatic;

        readonly DamPurpose[] m_Order = (DamPurpose[])DefaultOrder.Clone();
        readonly short[] m_Targets = (short[])DefaultTargets.Clone();

        /// <summary>The release through the bottom outlet in <see cref="DamMode.Manual"/>, m³/s (the minimum flow counts within it).</summary>
        public double ManualReleaseM3s;

        /// <summary>Below the target (and always when conserving), turbines get this share of what they ask, thousandths: power now against water saved for later.</summary>
        public int PowerBelowTargetPermille = 500;

        /// <summary>Dead storage: water below the lowest intake, thousandths of the full volume; draws cannot take it (the bottom outlet can).</summary>
        public int DeadPermille = 50;

        /// <summary><see cref="DamMode.FloodSpace"/> keeps the reservoir at most this full, thousandths.</summary>
        public const int FloodSpacePermille = 700;

        public IReadOnlyList<DamPurpose> Order => m_Order;

        /// <summary>The target for the first day of a month (1 to 12), thousandths of full.</summary>
        public int Target(int month) => m_Targets[(Math.Max(1, Math.Min(12, month)) - 1)];

        /// <summary>Sets the target of a month (1 to 12), thousandths of full (clamped to the dead storage and full).</summary>
        public void SetTarget(int month, int permille)
        {
            if (month < 1 || month > 12) throw new ArgumentOutOfRangeException(nameof(month));
            m_Targets[month - 1] = (short)Math.Max(0, Math.Min(1000, permille));
        }

        /// <summary>Sets every month's target to one value (a flat rule curve).</summary>
        public void SetTargets(int permille)
        {
            for (int m = 1; m <= 12; m++) SetTarget(m, permille);
        }

        /// <summary>Sets the order of purposes when short: every purpose once. False (and nothing changed) otherwise.</summary>
        public bool SetOrder(IReadOnlyList<DamPurpose> order)
        {
            if (order == null || order.Count != m_Order.Length) return false;
            var seen = new HashSet<DamPurpose>(order);
            foreach (DamPurpose p in DefaultOrder)
            {
                if (!seen.Contains(p)) return false;
            }

            for (int k = 0; k < m_Order.Length; k++) m_Order[k] = order[k];
            return true;
        }

        /// <summary>
        /// The target at a calendar time, thousandths of full: the rule curve
        /// between the first days of this month and the next, held under the
        /// flood space in <see cref="DamMode.FloodSpace"/>.
        /// </summary>
        public int TargetAt(long nowMs)
        {
            Calendar.CalendarDate date = Calendar.GameCalendar.ToDate(nowMs);
            int a = Target(date.Month), b = Target(date.Month % 12 + 1);
            int days = Calendar.GameCalendar.DaysInMonth(date.Year, date.Month);
            int t = a + (int)Math.Round((b - a) * (date.Day - 1) / (double)days);
            if (Mode == DamMode.FloodSpace) t = Math.Min(t, FloodSpacePermille);
            return Math.Max(DeadPermille, t);
        }

        internal void Write(BinaryWriter w)
        {
            w.Write((byte)Mode);
            w.Write((byte)m_Order.Length);
            foreach (DamPurpose p in m_Order) w.Write((byte)p);
            foreach (short t in m_Targets) w.Write(t);
            w.Write(ManualReleaseM3s);
            w.Write(PowerBelowTargetPermille);
            w.Write(DeadPermille);
        }

        internal void Read(BinaryReader r)
        {
            Mode = (DamMode)r.ReadByte();
            int n = r.ReadByte();
            var order = new DamPurpose[n];
            for (int k = 0; k < n; k++) order[k] = (DamPurpose)r.ReadByte();
            if (!SetOrder(order)) SetOrder(DefaultOrder);
            for (int k = 0; k < 12; k++) m_Targets[k] = r.ReadInt16();
            ManualReleaseM3s = r.ReadDouble();
            PowerBelowTargetPermille = r.ReadInt32();
            DeadPermille = r.ReadInt32();
        }
    }

    /// <summary>
    /// One draw on a reservoir (issue #395's withdrawal hook): an intake or
    /// outlet asks for a flow for a purpose each step, and the account says
    /// what it got (<see cref="SuppliedM3s"/>), sharing short water in the
    /// dam's order of purposes. Drinking water (#397) and irrigation (#398)
    /// leave the river system; turbines (#396) send theirs on down the river.
    /// </summary>
    public sealed class DamDraw
    {
        internal DamDraw(string key) => Key = key;

        /// <summary>Who draws, unique on the dam (for example a facility's id).</summary>
        public string Key { get; }

        public DamPurpose Purpose { get; internal set; }

        /// <summary>What it asks for, m³/s.</summary>
        public double DemandM3s { get; internal set; }

        /// <summary>The intake's level, metres above sea level (NaN: at the dead storage); it cannot draw water from below it.</summary>
        public float IntakeLevel { get; internal set; } = float.NaN;

        /// <summary>What it got at the last step, m³/s.</summary>
        public double SuppliedM3s { get; internal set; }

        /// <summary>The water goes on down the river below the dam (turbines).</summary>
        public bool ToRiver => Purpose == DamPurpose.Power;
    }

    /// <summary>
    /// The engineering rules of dams (issue #394): what each type needs of the
    /// site, its cross-section, what it costs and how fast it is built. Today's
    /// euros, as the utility catalogue. Figures are round, from typical
    /// practice: embankment slopes 1:2.5 upstream and 1:2 downstream, a
    /// gravity section about 0.8 times as wide at the base as it is high, an
    /// arch a fifth.
    /// </summary>
    public static class DamDesign
    {
        /// <summary>
        /// The permission that removing a dam asks for, by who keeps it (issue #827): the state's office
        /// (<c>state.grid</c>) for a dam the state keeps, else the town's <c>utilities.remove</c>. The scenario
        /// editor sets the scene, so it asks only the latter.
        /// </summary>
        public static string RemovePermission(bool stateOwned, bool editor) =>
            stateOwned && !editor ? Politics.Permissions.StateGrid : Politics.Permissions.UtilitiesRemove;

        /// <summary>The highest a weir stands above the river bed, metres.</summary>
        public const float WeirMaxHeightM = 6f;

        /// <summary>Lowest and highest crest above the bed, metres.</summary>
        public const float MinHeightM = 1.5f;
        public const float MaxHeightM = 250f;

        /// <summary>Shortest and longest wall, metres along its line.</summary>
        public const float MinLengthM = 15f;
        public const float MaxLengthM = 3000f;

        /// <summary>The game carries a drawn end on at most this far to meet ground above the crest, metres.</summary>
        public const float MaxEndExtensionM = 400f;

        /// <summary>A large dam (ICOLD): 15 m or more high, or 5 m to 15 m holding more than 3 million m³. The state's, by default.</summary>
        public const float LargeHeightM = 15f;
        public const float LargeLowHeightM = 5f;
        public const double LargeVolumeM3 = 3e6;

        /// <summary>A concrete gravity dam's foundation may be dug at most this deep to reach rock (soft or hard), metres.</summary>
        public const float GravityMaxRockDepthM = 12f;

        /// <summary>An arch needs hard rock at most this deep, under it and at both abutments, metres.</summary>
        public const float ArchMaxRockDepthM = 6f;

        /// <summary>An arch suits a gorge at most this many times as long (along the crest) as it is high.</summary>
        public const float ArchMaxLengthPerHeight = 5f;

        /// <summary>How deep the geology is read under the wall, metres.</summary>
        public const float ProbeDepthM = 40f;

        /// <summary>Furthest a reservoir is worked out from its wall, metres.</summary>
        public const float MaxReservoirM = 8000f;

        /// <summary>The share of the river's mean flow a filling reservoir must still let through (a stand-in for the ruleset's minimum flow, #395).</summary>
        public const double MinReleaseShare = 0.1;

        /// <summary>Upkeep each year, thousandths of what it cost.</summary>
        public const int UpkeepPermillePerYear = 5;

        /// <summary>
        /// Water seeping through and under the wall each day, a share of what
        /// is stored (it reaches the river below): an embankment about 0.7 % a
        /// year, concrete on rock a quarter of that.
        /// </summary>
        public static double SeepagePerDay(DamType type) => type == DamType.Gravity || type == DamType.Arch ? 5e-6 : 2e-5;

        /// <summary>Releases bring the reservoir down to its target over at least this many days (#395).</summary>
        public const double RuleDays = 5;

        /// <summary>A drought warning when the reservoir is this far below its target, thousandths of full (#395).</summary>
        public const int DroughtPermille = 300;

        /// <summary>The drought warning's notice ends only once the reservoir is this far above the warning's threshold again, thousandths of full (#581).</summary>
        public const int DroughtRecoverPermille = 50;

        /// <summary>
        /// The drought notice's state after a step (#581): on when a working reservoir is <see cref="DroughtPermille"/>
        /// or more below its target; once on, off only when it is back within
        /// <see cref="DroughtPermille"/> less <see cref="DroughtRecoverPermille"/> of the target, or no longer working.
        /// </summary>
        public static bool DroughtNotice(bool noticed, bool operating, int fullPermille, int targetPermille)
        {
            if (!operating) return false;
            int threshold = targetPermille - DroughtPermille;
            return noticed ? fullPermille < threshold + DroughtRecoverPermille : fullPermille < threshold;
        }

        /// <summary>The first year a type may be built (#31): masonry gravity dams long before, concrete arches from the 1930s.</summary>
        public static int IntroducedYear(DamType type) => type switch
        {
            DamType.Gravity => 1850,
            DamType.Arch => 1930,
            _ => int.MinValue,
        };

        /// <summary>The full level stands this far below the crest, metres: a weir's full level is its crest.</summary>
        public static float FreeboardM(DamType type, float heightM) =>
            type == DamType.Weir ? 0f : Math.Min(3f, Math.Max(1f, 0.05f * heightM));

        /// <summary>Width along the top, metres (room for a road on the crest above a weir).</summary>
        public static double CrestWidthM(DamType type) => type switch
        {
            DamType.Embankment => 8,
            DamType.Gravity => 6,
            DamType.Arch => 4,
            _ => 2,
        };

        /// <summary>Width at the foot of a wall this high, metres.</summary>
        public static double BaseWidthM(DamType type, double heightM)
        {
            double h = Math.Max(0, heightM);
            return type switch
            {
                DamType.Embankment => CrestWidthM(type) + 4.5 * h,
                DamType.Gravity => CrestWidthM(type) + 0.8 * h,
                DamType.Arch => CrestWidthM(type) + 0.2 * h,
                _ => CrestWidthM(type) + 0.9 * h,
            };
        }

        /// <summary>Cross-section of the wall at a height above the ground, square metres.</summary>
        public static double SectionM2(DamType type, double heightM)
        {
            double h = Math.Max(0, heightM);
            return 0.5 * (CrestWidthM(type) + BaseWidthM(type, h)) * h;
        }

        /// <summary>Placing a cubic metre of the wall, cents.</summary>
        public static long MaterialCentsPerM3(DamType type) => type switch
        {
            DamType.Embankment => 1_500,
            DamType.Gravity => 15_000,
            DamType.Arch => 26_000,
            _ => 20_000,
        };

        /// <summary>Digging a cubic metre of foundation, cents.</summary>
        public static long ExcavationCentsPerM3(DigClass ground) => ground switch
        {
            DigClass.Soil => 1_000,
            DigClass.SoftRock => 3_000,
            _ => 6_000,
        };

        /// <summary>The spillway, the bottom outlet and leading the river round the site, cents, before the share of the wall's cost.</summary>
        public static long FixedWorksCents(DamType type) => type == DamType.Weir ? 50_000_000 : 300_000_000;

        /// <summary>The spillway and bottom outlet cost this share of the wall too, thousandths.</summary>
        public const int OutletPermilleOfWall = 100;

        /// <summary>Wall placed in a day, cubic metres.</summary>
        public static double PlacedM3PerDay(DamType type) => type switch
        {
            DamType.Embankment => 6_000,
            DamType.Gravity => 1_000,
            DamType.Arch => 600,
            _ => 400,
        };

        /// <summary>Foundation dug in a day, cubic metres.</summary>
        public const double DugM3PerDay = 2_000;

        /// <summary>Days to lead the river round the site.</summary>
        public static int DiversionDays(DamType type) => type == DamType.Weir ? 20 : 90;

        /// <summary>Whether a dam this high, holding this much, is a large dam (the state's to build by default).</summary>
        public static bool IsLarge(float heightM, double storedM3) =>
            heightM >= LargeHeightM || (heightM >= LargeLowHeightM && storedM3 > LargeVolumeM3);

        public static string Name(DamType type) => type switch
        {
            DamType.Embankment => Translations.Mark("Embankment dam"),
            DamType.Gravity => Translations.Mark("Concrete gravity dam"),
            DamType.Arch => Translations.Mark("Arch dam"),
            _ => Translations.Mark("Weir"),
        };

        public static string StageName(DamStage stage) => stage switch
        {
            DamStage.Diverting => Translations.Mark("Leading the river round the site"),
            DamStage.Foundations => Translations.Mark("Digging the foundations"),
            DamStage.Rising => Translations.Mark("The wall is rising"),
            DamStage.Filling => Translations.Mark("Filling"),
            DamStage.Operating => Translations.Mark("Working"),
            _ => Translations.Mark("Emptying"),
        };

        /// <summary>Every type, cheapest first by rule of thumb (the plan orders them by its own costs).</summary>
        public static readonly DamType[] Types = { DamType.Weir, DamType.Embankment, DamType.Gravity, DamType.Arch };
    }

    /// <summary>What the player asks for (issue #394): the wall's line, the crest, and the type if chosen.</summary>
    public sealed class DamRequest
    {
        /// <summary>The wall's line from bank to bank, metres east and north (two points for a straight wall, more for a curve).</summary>
        public float[] Xs, Zs;

        /// <summary>The top of the wall, metres above sea level.</summary>
        public float CrestLevel;

        /// <summary>The type wanted, or null for the cheapest that fits.</summary>
        public DamType? Type;

        /// <summary>The game year (types come by date); int.MaxValue for any.</summary>
        public int Year = int.MaxValue;

        /// <summary>The river's mean flow at the wall, m³/s (#393), or NaN when there is no river line here.</summary>
        public double MeanInflowM3s = double.NaN;

        /// <summary>The way the river flows at the wall (any length), or NaN: which side is upstream.</summary>
        public float FlowX = float.NaN, FlowZ = float.NaN;
    }

    /// <summary>
    /// A dam worked out from the terrain (issue #394, <see cref="DamPlanner.Plan"/>):
    /// the wall, its foundation, the types the site allows, the reservoir at
    /// full level, the cost and the time to build and fill. The preview and
    /// the build read the same plan.
    /// </summary>
    public sealed class DamPlan
    {
        /// <summary>Why it cannot be built (English, marked for translation), or null.</summary>
        public string Reason;

        public DamType Type;

        /// <summary>The cheapest type the site allows.</summary>
        public DamType Suggested;

        readonly string[] m_WhyNot = new string[5];
        readonly long[] m_Cost = new long[5];

        /// <summary>Why the site does not allow a type, or null when it does.</summary>
        public string WhyNot(DamType type) => m_WhyNot[(int)type];

        public bool Allows(DamType type) => m_WhyNot[(int)type] == null;

        /// <summary>What a type would cost here, cents (0 when the wall could not be worked out).</summary>
        public long CostOf(DamType type) => m_Cost[(int)type];

        internal void Set(DamType type, string whyNot, long cost)
        {
            m_WhyNot[(int)type] = whyNot;
            m_Cost[(int)type] = cost;
        }

        public float[] Xs, Zs;
        public float CrestLevel, FullLevel;

        /// <summary>The lowest ground under the wall (the river bed), its level and where.</summary>
        public float BedLevel, BedX, BedZ;

        /// <summary>Unit vector from the wall towards the reservoir.</summary>
        public float UpX, UpZ;

        /// <summary>Along the wall's line, metres; crest above the bed, metres.</summary>
        public float LengthM, HeightM;

        /// <summary>Deepest dig to rock (soft or hard) and to hard rock under the standing wall, metres (<see cref="DamDesign.ProbeDepthM"/> when deeper).</summary>
        public float DepthToRockM, DepthToHardRockM;

        /// <summary>The wall's material and the foundation dug, cubic metres, for <see cref="Type"/>.</summary>
        public double WallM3, ExcavationM3;

        public long CostCents;

        /// <summary>Days to build: leading the river round, the foundations, the wall.</summary>
        public int DiversionDays, FoundationDays, BuildDays;

        /// <summary>The wall's samples (the reservoir's barrier), along the line.</summary>
        public List<(int i, int j)> Wall = new List<(int i, int j)>();

        /// <summary>The reservoir body's seed and extent (samples), as <see cref="PlayWater.Add"/> takes them.</summary>
        public int SeedI, SeedJ, MinI, MinJ, MaxI, MaxJ;

        /// <summary>The reservoir at full level: wet area (m²), water held (m³), furthest reach from the wall (m).</summary>
        public double AreaM2, StoredM3;
        public float ReachUpstreamM;

        /// <summary>The reservoir reaches the edge of the area worked out (or of the map): it may be larger.</summary>
        public bool ReachesEdge;

        /// <summary>Mean river flow assumed, m³/s (the river's, else a stand-in from the reservoir's size).</summary>
        public double MeanInflowM3s;

        /// <summary>Days to fill at the mean flow, keeping the minimum flow below; NaN when it never would.</summary>
        public double FillDays;

        /// <summary>A large dam (<see cref="DamDesign.IsLarge"/>).</summary>
        public bool Large;

        /// <summary>
        /// The spillway as the builder chose it (issue #584): its design flood, a once in so many years (0: the
        /// type's default, <see cref="DamFloodDesign.DefaultReturnYears"/>), and gates on it, worked by
        /// <see cref="GateMode"/>. Set before the spillway is priced.
        /// </summary>
        public int DesignReturnYears;
        public bool Gated;
        public DamGateMode GateMode;

        /// <summary>Once priced: the design flood's rarity in force and its peak at the wall (the spillway's capacity), m³/s, and what the spillway and its gates add to the cost, cents.</summary>
        public int SpillwayYears;
        public double DesignPeakM3s;
        public long SpillwayExtraCents;

        /// <summary>The reservoir at full level, on a layer of its own (not the map's): for drawing the preview and counting what it drowns.</summary>
        public PlayWater Preview;
        public int PreviewBody;

        /// <summary>Whether the reservoir would cover sample (i, j) at full level.</summary>
        public bool Drowns(int i, int j)
        {
            if (Preview == null || PreviewBody == 0) return false;
            float fill = Preview.FillLevelAt(i, j, out int owner);
            return owner == PreviewBody && fill < FullLevel;
        }

        /// <summary>Whether the reservoir would cover a point (world X/Z) to a level above <paramref name="y"/>.</summary>
        public bool Drowns(float x, float z, float y = float.NegativeInfinity) =>
            Preview != null && y < FullLevel && Drowns(Preview.CellX(x), Preview.CellZ(z));
    }

    /// <summary>
    /// Works a dam out from the ground (issue #394): the wall drawn across a
    /// valley at a crest level gives the wall's samples (a barrier for the
    /// play-time water, #392), its height over the river bed, the foundation
    /// from the geology, the types the site allows and the reservoir behind
    /// it (on a scratch <see cref="PlayWater"/> over the same grid). Pure and
    /// deterministic.
    /// </summary>
    public static class DamPlanner
    {
        /// <summary>Plans a dam on a grid of samples read with <paramref name="ground"/> (layers 0 + 1), with the geology under it.</summary>
        public static DamPlan Plan(DamRequest request, int samplesX, int samplesZ, float originX, float originZ, float cellSize,
            Func<int, int, float> ground, IGroundModel geology)
        {
            var plan = new DamPlan { Xs = request.Xs, Zs = request.Zs, CrestLevel = request.CrestLevel, FillDays = double.NaN };
            int n = request.Xs?.Length ?? 0;
            if (n < 2 || request.Zs == null || request.Zs.Length != n)
            {
                plan.Reason = Translations.Mark("Draw the wall from one bank to the other.");
                return plan;
            }

            double length = 0;
            for (int k = 1; k < n; k++)
            {
                length += Math.Sqrt(Sq(request.Xs[k] - request.Xs[k - 1]) + Sq(request.Zs[k] - request.Zs[k - 1]));
            }

            plan.LengthM = (float)length;
            if (length < DamDesign.MinLengthM)
            {
                plan.Reason = Translations.Mark("The wall is too short.");
                return plan;
            }

            int CellX(float x) => Math.Max(0, Math.Min(samplesX - 1, (int)Math.Round((x - originX) / cellSize)));
            int CellZ(float z) => Math.Max(0, Math.Min(samplesZ - 1, (int)Math.Round((z - originZ) / cellSize)));

            // The game carries each end on into the valley side until it meets ground above the crest.
            var xs = (float[])request.Xs.Clone();
            var zs = (float[])request.Zs.Clone();
            Extend(xs, zs, 0, 1);
            Extend(xs, zs, n - 1, n - 2);
            plan.Xs = xs;
            plan.Zs = zs;
            length = 0;
            for (int k = 1; k < n; k++)
            {
                length += Math.Sqrt(Sq(xs[k] - xs[k - 1]) + Sq(zs[k] - zs[k - 1]));
            }

            plan.LengthM = (float)length;
            if (length > DamDesign.MaxLengthM)
            {
                plan.Reason = Translations.T("The wall is too long: at most {0}.", Setup.DisplayUnits.Length(DamDesign.MaxLengthM));
                return plan;
            }

            void Extend(float[] ex, float[] ez, int end, int next)
            {
                double dx = ex[end] - ex[next], dz = ez[end] - ez[next], len = Math.Sqrt(dx * dx + dz * dz);
                if (len < 1e-3) return;
                dx /= len;
                dz /= len;
                for (double s = 0; s <= DamDesign.MaxEndExtensionM; s += cellSize * 0.5)
                {
                    float x = (float)(ex[end] + dx * s), z = (float)(ez[end] + dz * s);
                    if (ground(CellX(x), CellZ(z)) >= request.CrestLevel)
                    {
                        ex[end] = x;
                        ez[end] = z;
                        return;
                    }
                }
            }

            // The wall's samples, 4-connected so no water slips through on a diagonal.
            var seen = new HashSet<long>();
            void AddCell(int i, int j)
            {
                if (seen.Add(((long)j << 32) | (uint)i)) plan.Wall.Add((i, j));
            }

            int pi = CellX(xs[0]), pj = CellZ(zs[0]);
            AddCell(pi, pj);
            for (int k = 1; k < n; k++)
            {
                double dx = xs[k] - xs[k - 1], dz = zs[k] - zs[k - 1];
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz) / (cellSize * 0.25)));
                for (int s = 1; s <= steps; s++)
                {
                    double t = s / (double)steps;
                    int ci = CellX((float)(xs[k - 1] + dx * t)), cj = CellZ((float)(zs[k - 1] + dz * t));
                    if (ci == pi && cj == pj) continue;
                    if (ci != pi && cj != pj) AddCell(ci, pj);
                    AddCell(ci, cj);
                    pi = ci;
                    pj = cj;
                }
            }

            // The bed: the lowest ground under the wall.
            int bed = 0;
            var heights = new double[plan.Wall.Count];
            for (int k = 0; k < plan.Wall.Count; k++)
            {
                float g = ground(plan.Wall[k].i, plan.Wall[k].j);
                heights[k] = g;
                if (g < heights[bed]) bed = k;
            }

            plan.BedLevel = (float)heights[bed];
            plan.BedX = originX + plan.Wall[bed].i * cellSize;
            plan.BedZ = originZ + plan.Wall[bed].j * cellSize;
            plan.HeightM = request.CrestLevel - plan.BedLevel;
            for (int k = 0; k < heights.Length; k++)
            {
                heights[k] = Math.Max(0, request.CrestLevel - heights[k]);
            }

            if (!(plan.HeightM >= DamDesign.MinHeightM))
            {
                plan.Reason = Translations.Mark("Raise the crest: it must stand above the river bed.");
                return plan;
            }

            if (plan.HeightM > DamDesign.MaxHeightM)
            {
                plan.Reason = Translations.T("The crest is too high: at most {0} above the river bed.", Setup.DisplayUnits.Height(DamDesign.MaxHeightM));
                return plan;
            }

            if (heights[0] > 0.01 || heights[heights.Length - 1] > 0.01)
            {
                plan.Reason = Translations.Mark("Draw the wall from bank to bank: both ends must reach ground above the crest.");
                return plan;
            }

            Geology(plan, heights, originX, originZ, cellSize, geology, out DigClass soilClass, out DigClass rockClass);
            Types(plan, request, heights, length, soilClass, rockClass);
            if (plan.Reason != null) return plan;

            Reservoir(plan, request, samplesX, samplesZ, originX, originZ, cellSize, ground, bed);
            if (plan.Reason != null) return plan;

            plan.Large = DamDesign.IsLarge(plan.HeightM, plan.StoredM3);
            plan.MeanInflowM3s = !double.IsNaN(request.MeanInflowM3s) && request.MeanInflowM3s >= 0 ? request.MeanInflowM3s : StandInMeanM3s(plan.AreaM2);
            double net = plan.MeanInflowM3s * (1 - DamDesign.MinReleaseShare);
            plan.FillDays = net > 1e-9 ? plan.StoredM3 / (net * 86_400d) : double.NaN;
            return plan;
        }

        /// <summary>
        /// A stand-in mean flow where no river line gives one, m³/s: a
        /// catchment twenty times the reservoir's area running off 300 mm a year.
        /// </summary>
        public static double StandInMeanM3s(double reservoirAreaM2) => reservoirAreaM2 * 20d * 0.3 / (365.25 * 86_400d);

        static double Sq(double v) => v * v;

        /// <summary>The ground under the wall: how deep rock and hard rock lie where it stands, and how hard the dig is.</summary>
        static void Geology(DamPlan plan, double[] heights, float originX, float originZ, float cellSize, IGroundModel geology,
            out DigClass soilClass, out DigClass rockClass)
        {
            float rock = 0f, hard = 0f;
            soilClass = DigClass.Soil;
            rockClass = DigClass.SoftRock;
            int count = plan.Wall.Count;
            int stride = Math.Max(1, count / 96);
            for (int k = 0; k < count; k += stride)
            {
                // The abutments count too: an arch bears on them.
                bool abutment = k < Math.Max(1, count / 10) || k >= count - Math.Max(1, count / 10);
                if (heights[k] <= 0.5 && !abutment) continue;
                float x = originX + plan.Wall[k].i * cellSize, z = originZ + plan.Wall[k].j * cellSize;
                float toRock = DamDesign.ProbeDepthM, toHard = DamDesign.ProbeDepthM;
                for (float d = 0.5f; d < DamDesign.ProbeDepthM; d += 1f)
                {
                    DigClass c = geology.DigClassAt(x, z, d);
                    if (c != DigClass.Soil && toRock >= DamDesign.ProbeDepthM)
                    {
                        toRock = d - 0.5f;
                        if (c > rockClass) rockClass = c;
                    }

                    if (c == DigClass.HardRock)
                    {
                        toHard = d - 0.5f;
                        rockClass = DigClass.HardRock;
                        break;
                    }
                }

                rock = Math.Max(rock, toRock);
                hard = Math.Max(hard, toHard);
            }

            plan.DepthToRockM = rock;
            plan.DepthToHardRockM = hard;
        }

        /// <summary>The wall, foundation, cost and time of every type; which the site allows; the one chosen.</summary>
        static void Types(DamPlan plan, DamRequest request, double[] heights, double length, DigClass soilClass, DigClass rockClass)
        {
            double dl = length / Math.Max(1, heights.Length);
            long best = long.MaxValue;
            var wall = new double[5];
            var dig = new double[5];
            var days = new (int diversion, int foundation, int total)[5];
            foreach (DamType t in DamDesign.Types)
            {
                // A foundation to sound ground: an embankment's cut-off trench (2 m), concrete down to rock and a metre into it.
                double digDepth = t == DamType.Embankment || t == DamType.Weir ? 2.0 : plan.DepthToRockM + 1.0;
                double w = 0, e = 0;
                for (int k = 0; k < heights.Length; k++)
                {
                    if (heights[k] <= 0) continue;
                    w += dl * DamDesign.SectionM2(t, heights[k]);
                    e += dl * DamDesign.BaseWidthM(t, heights[k]) * digDepth;
                }

                double soilShare = digDepth <= 0 ? 1 : Math.Min(1.0, (t == DamType.Embankment || t == DamType.Weir ? Math.Min(2.0, plan.DepthToRockM) : plan.DepthToRockM) / digDepth);
                double digCents = e * (soilShare * DamDesign.ExcavationCentsPerM3(soilClass) + (1 - soilShare) * DamDesign.ExcavationCentsPerM3(rockClass));
                double wallCents = w * DamDesign.MaterialCentsPerM3(t);
                long cost = DamDesign.FixedWorksCents(t) + (long)Math.Round(wallCents * (1 + DamDesign.OutletPermilleOfWall / 1000.0) + digCents);
                wall[(int)t] = w;
                dig[(int)t] = e;
                int diversion = DamDesign.DiversionDays(t);
                int foundation = (int)Math.Ceiling(e / DamDesign.DugM3PerDay);
                int total = diversion + foundation + Math.Max(10, (int)Math.Ceiling(w / DamDesign.PlacedM3PerDay(t)));
                days[(int)t] = (diversion, foundation, total);

                string why = null;
                if (request.Year < DamDesign.IntroducedYear(t))
                {
                    why = t == DamType.Arch ? Translations.Mark("Arch dams come in the 1930s.") : Translations.Mark("Not built yet in this year.");
                }
                else if (t == DamType.Weir && plan.HeightM > DamDesign.WeirMaxHeightM)
                {
                    why = Translations.T("A weir stands at most {0} above the river bed.", Setup.DisplayUnits.Height(DamDesign.WeirMaxHeightM));
                }
                else if (t == DamType.Gravity && plan.DepthToRockM > DamDesign.GravityMaxRockDepthM)
                {
                    why = Translations.Mark("A concrete dam needs sound rock under it, and here it lies too deep.");
                }
                else if (t == DamType.Arch && plan.DepthToHardRockM > DamDesign.ArchMaxRockDepthM)
                {
                    why = Translations.Mark("An arch dam needs hard rock under it and on both sides.");
                }
                else if (t == DamType.Arch && length > DamDesign.ArchMaxLengthPerHeight * plan.HeightM)
                {
                    why = Translations.Mark("An arch dam needs a narrow gorge: the valley is too wide for its height.");
                }

                plan.Set(t, why, cost);
                if (why == null && cost < best)
                {
                    best = cost;
                    plan.Suggested = t;
                }
            }

            if (best == long.MaxValue)
            {
                plan.Reason = Translations.Mark("No type of dam suits this site.");
                return;
            }

            DamType chosen = request.Type ?? plan.Suggested;
            if (!plan.Allows(chosen))
            {
                plan.Type = chosen;
                plan.Reason = plan.WhyNot(chosen);
                return;
            }

            plan.Type = chosen;
            plan.WallM3 = wall[(int)chosen];
            plan.ExcavationM3 = dig[(int)chosen];
            plan.CostCents = plan.CostOf(chosen);
            // The stages at the game's construction speed (#633); the wall keeps at least a day of its own.
            Setup.ConstructionSpeed speed = Setup.GameSetup.Current.ConstructionSpeed;
            (int diversionDays, int foundationDays, int buildDays) = days[(int)chosen];
            plan.DiversionDays = Setup.ConstructionSpeeds.Days(diversionDays, speed);
            plan.FoundationDays = Setup.ConstructionSpeeds.Days(foundationDays, speed);
            plan.BuildDays = Math.Max(Setup.ConstructionSpeeds.Days(buildDays, speed), plan.DiversionDays + plan.FoundationDays + 1);
            plan.FullLevel = plan.CrestLevel - DamDesign.FreeboardM(chosen, plan.HeightM);
        }

        /// <summary>Which side is upstream, the reservoir's seed and extent, and the reservoir at full level.</summary>
        static void Reservoir(DamPlan plan, DamRequest request, int samplesX, int samplesZ, float originX, float originZ, float cellSize,
            Func<int, int, float> ground, int bed)
        {
            int n = plan.Xs.Length;
            double ax = plan.Xs[n - 1] - plan.Xs[0], az = plan.Zs[n - 1] - plan.Zs[0];
            double alen = Math.Sqrt(ax * ax + az * az);
            if (alen < 1e-3)
            {
                plan.Reason = Translations.Mark("Draw the wall from one bank to the other.");
                return;
            }

            // Across the wall's chord; upstream is against the river's flow, else the side whose valley floor rises.
            double nx = -az / alen, nz = ax / alen;
            (int bi, int bj) = plan.Wall[bed];
            int Clamp(int v, int max) => Math.Max(0, Math.Min(max, v));
            float GroundOff(double sx, double sz) => ground(Clamp((int)Math.Round(bi + sx / cellSize), samplesX - 1), Clamp((int)Math.Round(bj + sz / cellSize), samplesZ - 1));
            double side;
            if (!float.IsNaN(request.FlowX) && !float.IsNaN(request.FlowZ) && Math.Abs(request.FlowX) + Math.Abs(request.FlowZ) > 1e-6f)
            {
                side = -(nx * request.FlowX + nz * request.FlowZ);
            }
            else
            {
                side = 0;
                for (int s = 1; s <= 10; s++)
                {
                    double d = s * Math.Max(cellSize * 2, 30.0);
                    side += GroundOff(nx * d, nz * d) - GroundOff(-nx * d, -nz * d);
                }
            }

            if (side < 0)
            {
                nx = -nx;
                nz = -nz;
            }

            plan.UpX = (float)nx;
            plan.UpZ = (float)nz;

            var wallSet = new HashSet<long>();
            int minI = int.MaxValue, minJ = int.MaxValue, maxI = int.MinValue, maxJ = int.MinValue;
            foreach ((int i, int j) in plan.Wall)
            {
                wallSet.Add(((long)j << 32) | (uint)i);
                minI = Math.Min(minI, i);
                maxI = Math.Max(maxI, i);
                minJ = Math.Min(minJ, j);
                maxJ = Math.Max(maxJ, j);
            }

            // The seed: a little upstream of the bed, off the wall.
            int seedI = bi, seedJ = bj;
            for (int s = 2; s <= 8; s++)
            {
                int ci = Clamp((int)Math.Round(bi + nx * s), samplesX - 1), cj = Clamp((int)Math.Round(bj + nz * s), samplesZ - 1);
                if (!wallSet.Contains(((long)cj << 32) | (uint)ci))
                {
                    seedI = ci;
                    seedJ = cj;
                    break;
                }
            }

            int side2 = (int)Math.Sqrt(PlayWater.MaxExtentSamples) - 2;
            int reach = (int)Math.Min(DamDesign.MaxReservoirM / cellSize, side2 / 2);
            int x0 = Math.Min(minI, bi - reach), x1 = Math.Max(maxI, bi + reach);
            int z0 = Math.Min(minJ, bj - reach), z1 = Math.Max(maxJ, bj + reach);
            x0 = Math.Max(0, x0);
            z0 = Math.Max(0, z0);
            x1 = Math.Min(samplesX - 1, x1);
            z1 = Math.Min(samplesZ - 1, z1);
            if (x1 - x0 + 1 > side2) { x0 = Math.Max(0, bi - side2 / 2); x1 = Math.Min(samplesX - 1, x0 + side2 - 1); }
            if (z1 - z0 + 1 > side2) { z0 = Math.Max(0, bj - side2 / 2); z1 = Math.Min(samplesZ - 1, z0 + side2 - 1); }
            plan.SeedI = seedI;
            plan.SeedJ = seedJ;
            plan.MinI = x0;
            plan.MinJ = z0;
            plan.MaxI = x1;
            plan.MaxJ = z1;

            var water = new PlayWater(samplesX, samplesZ, originX, originZ, cellSize, ground);
            WaterBody body = water.Add(WaterBodyKind.Reservoir, seedI, seedJ, x0, z0, x1, z1, plan.FullLevel, plan.FullLevel, plan.Wall);
            plan.Preview = water;
            plan.PreviewBody = body.Id;
            if (body.FullCells == 0)
            {
                plan.Reason = Translations.Mark("No valley to hold water behind this wall.");
                return;
            }

            // Water that reaches the river below the wall has gone round its ends.
            for (int s = 2; s <= 8; s++)
            {
                int ci = Clamp((int)Math.Round(bi - nx * s), samplesX - 1), cj = Clamp((int)Math.Round(bj - nz * s), samplesZ - 1);
                if (wallSet.Contains(((long)cj << 32) | (uint)ci)) continue;
                if (plan.Drowns(ci, cj))
                {
                    plan.Reason = Translations.Mark("Water would run round the ends of the wall: draw it from bank to bank, higher up the valley sides.");
                    return;
                }

                break;
            }

            plan.AreaM2 = body.Table.AreaAt(plan.FullLevel);
            plan.StoredM3 = body.Table.FullVolume;
            float far = 0f;
            bool edge = false;
            foreach ((int i, int j, float _) in water.CellsOf(body.Id))
            {
                float d = (float)Math.Sqrt(Sq(i - bi) + Sq(j - bj)) * cellSize;
                if (d > far) far = d;
                if (i == x0 || i == x1 || j == z0 || j == z1) edge = true;
            }

            plan.ReachUpstreamM = far;
            plan.ReachesEdge = edge;
        }
    }

    /// <summary>
    /// One dam (issue #394): its wall as planned, where it is in its life, and
    /// the reservoir body (#392) it holds once built. Kept by <see cref="DamWorks"/>.
    /// </summary>
    public sealed class Dam
    {
        internal Dam(int id) => Id = id;

        /// <summary>Persistent id, from 1; never reused in a game.</summary>
        public int Id { get; }

        public DamType Type { get; internal set; }
        public DamStage Stage { get; internal set; }

        /// <summary>The wall's line, metres east and north.</summary>
        public float[] Xs { get; internal set; }
        public float[] Zs { get; internal set; }

        public float CrestLevel { get; internal set; }
        public float FullLevel { get; internal set; }
        public float BedLevel { get; internal set; }
        public float BedX { get; internal set; }
        public float BedZ { get; internal set; }
        public float UpX { get; internal set; }
        public float UpZ { get; internal set; }
        public float LengthM { get; internal set; }
        public float HeightM { get; internal set; }
        public double WallM3 { get; internal set; }

        /// <summary>The wall's samples: the reservoir's barrier.</summary>
        public List<(int i, int j)> Wall { get; } = new List<(int i, int j)>();

        public int SeedI { get; internal set; }
        public int SeedJ { get; internal set; }
        public int MinI { get; internal set; }
        public int MinJ { get; internal set; }
        public int MaxI { get; internal set; }
        public int MaxJ { get; internal set; }

        /// <summary>What it cost to build, cents: upkeep is a share of it.</summary>
        public long CostCents { get; internal set; }

        public bool Large { get; internal set; }

        /// <summary>Calendar time building started, ms; days of each stage.</summary>
        public long StartMs { get; internal set; }
        public int DiversionDays { get; internal set; }
        public int FoundationDays { get; internal set; }
        public int BuildDays { get; internal set; }

        /// <summary>The mean flow assumed where no river line is near, m³/s.</summary>
        public double StandInMeanM3s { get; internal set; }

        /// <summary>The reservoir body in <see cref="TerrainMap.PlayWater"/>, 0 until built.</summary>
        public int BodyId { get; internal set; }

        /// <summary>Water held, m³ (the reservoir's level follows from it).</summary>
        public double VolumeM3 { get; internal set; }

        /// <summary>At the last step: the river flowing in and all the dam let into the river below (minimum flow, turbines, releases, spill, seepage), m³/s.</summary>
        public double InflowM3s { get; internal set; }
        public double ReleaseM3s { get; internal set; }

        // ---- the water account (issue #395), each the last step's, m³/s

        /// <summary>Rain on the reservoir's surface.</summary>
        public double RainM3s { get; internal set; }

        /// <summary>Evaporation from the surface.</summary>
        public double EvaporationM3s { get; internal set; }

        /// <summary>Seepage through and under the wall (it goes on down the river).</summary>
        public double SeepageM3s { get; internal set; }

        /// <summary>The minimum flow the river below must keep now (the ruleset's share of the mean flow, never more than comes in), and what was let out for it.</summary>
        public double MinimumM3s { get; internal set; }
        public double MinimumReleasedM3s { get; internal set; }

        /// <summary>Drinking water and irrigation drawn (out of the river system).</summary>
        public double DrawnM3s { get; internal set; }

        /// <summary>Through the turbines (on down the river).</summary>
        public double PowerM3s { get; internal set; }

        /// <summary>Water pumped up into the reservoir at the last step (pumped storage, #396), m³/s: the <see cref="DamPurpose.Pumping"/> draws.</summary>
        public double PumpedM3s
        {
            get
            {
                double sum = 0;
                foreach (DamDraw d in m_Draws)
                {
                    if (d.Purpose == DamPurpose.Pumping) sum += d.SuppliedM3s;
                }

                return sum;
            }
        }

        /// <summary>Released through the bottom outlet beyond the minimum: to come down to the target, or the player's manual release.</summary>
        public double RuleReleaseM3s { get; internal set; }

        /// <summary>Over the spillway, above the full level.</summary>
        public double SpillM3s { get; internal set; }

        /// <summary>The target at the last step, thousandths of full.</summary>
        public int TargetPermille { get; internal set; }

        /// <summary>The reservoir's volume at full level, m³ (0 until built).</summary>
        public double FullVolumeM3 { get; internal set; }

        /// <summary>Water the river below went without since the month began, m³: the minimum flow not kept (fines, harm to the river).</summary>
        public double ShortM3 { get; internal set; }

        /// <summary>The operating rules.</summary>
        public DamRules Rules { get; } = new DamRules();

        /// <summary>The spillway, condition and floods (issue #401), linked by <see cref="DamSafetyWorks.Attach"/> and saved there; null: floods spill at once (#395's account).</summary>
        public DamSafety Safety { get; internal set; }

        /// <summary>
        /// The reservoir may not fill yet (issue #399): the land below its
        /// full level is still being cleared and its people resettled; the
        /// river passes through. Set each step by whoever keeps the clearing
        /// (<c>DamClearing</c>, which saves it); not saved here.
        /// </summary>
        public bool HoldFilling { get; set; }

        readonly List<DamDraw> m_Draws = new List<DamDraw>();

        /// <summary>The draws on the reservoir, in the order set.</summary>
        public IReadOnlyList<DamDraw> Draws => m_Draws;

        /// <summary>
        /// Asks for <paramref name="demandM3s"/> for <paramref name="purpose"/>
        /// from the next step on (the withdrawal hook for #396, #397, #398):
        /// adds the draw or changes it. <paramref name="intakeLevel"/>: the
        /// intake's level (NaN: the dead storage's).
        /// </summary>
        public DamDraw SetDraw(string key, DamPurpose purpose, double demandM3s, float intakeLevel = float.NaN)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("A draw needs a key", nameof(key));
            if (purpose == DamPurpose.MinimumFlow) throw new ArgumentException("The minimum flow is the ruleset's, not a draw", nameof(purpose));
            DamDraw draw = Draw(key);
            if (draw == null)
            {
                draw = new DamDraw(key);
                m_Draws.Add(draw);
            }

            draw.Purpose = purpose;
            draw.DemandM3s = double.IsNaN(demandM3s) ? 0 : Math.Max(0, demandM3s);
            draw.IntakeLevel = intakeLevel;
            return draw;
        }

        public DamDraw Draw(string key)
        {
            foreach (DamDraw d in m_Draws)
            {
                if (d.Key == key) return d;
            }

            return null;
        }

        /// <summary>Stops a draw; false when there was none.</summary>
        public bool ClearDraw(string key)
        {
            DamDraw d = Draw(key);
            return d != null && m_Draws.Remove(d);
        }

        /// <summary>What the draws of a purpose ask for, m³/s.</summary>
        public double DemandOf(DamPurpose purpose)
        {
            double sum = 0;
            foreach (DamDraw d in m_Draws)
            {
                if (d.Purpose == purpose) sum += d.DemandM3s;
            }

            return sum;
        }

        /// <summary>Dead storage: below the lowest intake, m³.</summary>
        public double DeadVolumeM3 => FullVolumeM3 * Rules.DeadPermille / 1000d;

        /// <summary>How full, thousandths.</summary>
        public int FullPermille => FullVolumeM3 > 0 ? (int)Math.Round(Math.Min(1, VolumeM3 / FullVolumeM3) * 1000) : 0;

        /// <summary>A crest road lands this far onto each bank beyond the wall's ends, metres (issue #582).</summary>
        public const float CrestRoadOnBankM = 10f;

        /// <summary>
        /// A road along the crest (issue #582): from one bank to the other over the wall's ends (which meet ground
        /// above the crest), <see cref="CrestRoadOnBankM"/> onto each bank so it joins the roads there; through
        /// the wall's middle point when it is drawn curved. World X/Z: start, middle (the control of a quadratic
        /// curve, the straight line's midpoint for a straight wall) and end. Built with an even grade on structures
        /// (the road tools' elevated mode), it rides the crest.
        /// </summary>
        public (float ax, float az, float mx, float mz, float bx, float bz) CrestRoad()
        {
            int n = Xs?.Length ?? 0;
            if (n < 2) return (BedX, BedZ, BedX, BedZ, BedX, BedZ);
            float ax = Xs[0], az = Zs[0], bx = Xs[n - 1], bz = Zs[n - 1];
            float dx = bx - ax, dz = bz - az, len = (float)Math.Sqrt(dx * dx + dz * dz);
            if (len > 1e-3f)
            {
                dx /= len;
                dz /= len;
                ax -= dx * CrestRoadOnBankM;
                az -= dz * CrestRoadOnBankM;
                bx += dx * CrestRoadOnBankM;
                bz += dz * CrestRoadOnBankM;
            }

            float mx = (ax + bx) * 0.5f, mz = (az + bz) * 0.5f;
            if (n > 2)
            {
                // A quadratic through the wall's middle point at its half: control = 2·middle - (start + end)/2.
                float wx = Xs[n / 2], wz = Zs[n / 2];
                mx = 2 * wx - mx;
                mz = 2 * wz - mz;
            }

            return (ax, az, mx, mz, bx, bz);
        }

        /// <summary>A drought warning: working, and far below its target (<see cref="DamDesign.DroughtPermille"/>).</summary>
        public bool Drought => Stage == DamStage.Operating && FullPermille < TargetPermille - DamDesign.DroughtPermille;

        /// <summary>
        /// Whether the drought warning's notice stands after this step (issue #581), with hysteresis so a
        /// reservoir hovering at the threshold does not post again and again: it starts when the reservoir is in
        /// <see cref="Drought"/>, and ends only once it is <see cref="DamDesign.DroughtRecoverPermille"/> above the
        /// threshold again (or no longer working). <paramref name="noticed"/>: whether it stood before.
        /// </summary>
        public bool DroughtNoticeAfter(bool noticed) =>
            DamDesign.DroughtNotice(noticed, Stage == DamStage.Operating, FullPermille, TargetPermille);

        /// <summary>
        /// Days until the water above the dead storage is gone at the last
        /// step's use (draws, turbines, minimum flow, evaporation and seepage
        /// less what comes in); infinity when it is not going down.
        /// </summary>
        public double DaysOfSupply
        {
            get
            {
                double use = DrawnM3s + PowerM3s + MinimumReleasedM3s + RuleReleaseM3s + EvaporationM3s + SeepageM3s - InflowM3s - RainM3s;
                double active = Math.Max(0, VolumeM3 - DeadVolumeM3);
                return use > 1e-9 ? active / use / 86_400d : double.PositiveInfinity;
            }
        }

        // ---- the past year, a sample a day

        /// <summary>Days kept: a year.</summary>
        public const int HistoryDays = 366;

        readonly short[] m_History = new short[HistoryDays];
        readonly bool[] m_HistoryShort = new bool[HistoryDays];
        int m_HistoryCount, m_HistoryHead;
        internal long HistoryDay = long.MinValue;
        internal bool ShortToday;

        /// <summary>Days recorded so far (at most <see cref="HistoryDays"/>).</summary>
        public int HistoryCount => m_HistoryCount;

        /// <summary>How full the reservoir was <paramref name="daysAgo"/> days ago (0: the latest day recorded), thousandths; and whether the minimum flow was missed that day.</summary>
        public (int permille, bool shortOfMinimum) History(int daysAgo)
        {
            if (daysAgo < 0 || daysAgo >= m_HistoryCount) throw new ArgumentOutOfRangeException(nameof(daysAgo));
            int k = ((m_HistoryHead - 1 - daysAgo) % HistoryDays + HistoryDays) % HistoryDays;
            return (m_History[k], m_HistoryShort[k]);
        }

        /// <summary>Days in the past year the river below went short of its minimum flow.</summary>
        public int ShortDays
        {
            get
            {
                int n = 0;
                for (int k = 0; k < m_HistoryCount; k++)
                {
                    if (History(k).shortOfMinimum) n++;
                }

                return n;
            }
        }

        internal void PushHistory(int permille, bool shortOfMinimum)
        {
            m_History[m_HistoryHead] = (short)permille;
            m_HistoryShort[m_HistoryHead] = shortOfMinimum;
            m_HistoryHead = (m_HistoryHead + 1) % HistoryDays;
            if (m_HistoryCount < HistoryDays) m_HistoryCount++;
        }

        internal void WriteAccount(BinaryWriter w)
        {
            w.Write(RainM3s);
            w.Write(EvaporationM3s);
            w.Write(SeepageM3s);
            w.Write(MinimumM3s);
            w.Write(MinimumReleasedM3s);
            w.Write(DrawnM3s);
            w.Write(PowerM3s);
            w.Write(RuleReleaseM3s);
            w.Write(SpillM3s);
            w.Write(TargetPermille);
            w.Write(FullVolumeM3);
            w.Write(ShortM3);
            Rules.Write(w);
            w.Write(m_Draws.Count);
            foreach (DamDraw d in m_Draws)
            {
                w.Write(d.Key);
                w.Write((byte)d.Purpose);
                w.Write(d.DemandM3s);
                w.Write(d.IntakeLevel);
                w.Write(d.SuppliedM3s);
            }

            w.Write(HistoryDay);
            w.Write(ShortToday);
            w.Write(m_HistoryCount);
            for (int k = m_HistoryCount - 1; k >= 0; k--)
            {
                (int p, bool s) = History(k);
                w.Write((short)p);
                w.Write(s);
            }
        }

        internal void ReadAccount(BinaryReader r)
        {
            RainM3s = r.ReadDouble();
            EvaporationM3s = r.ReadDouble();
            SeepageM3s = r.ReadDouble();
            MinimumM3s = r.ReadDouble();
            MinimumReleasedM3s = r.ReadDouble();
            DrawnM3s = r.ReadDouble();
            PowerM3s = r.ReadDouble();
            RuleReleaseM3s = r.ReadDouble();
            SpillM3s = r.ReadDouble();
            TargetPermille = r.ReadInt32();
            FullVolumeM3 = r.ReadDouble();
            ShortM3 = r.ReadDouble();
            Rules.Read(r);
            int draws = r.ReadInt32();
            m_Draws.Clear();
            for (int k = 0; k < draws; k++)
            {
                var d = new DamDraw(r.ReadString()) { Purpose = (DamPurpose)r.ReadByte(), DemandM3s = r.ReadDouble(), IntakeLevel = r.ReadSingle(), SuppliedM3s = r.ReadDouble() };
                m_Draws.Add(d);
            }

            HistoryDay = r.ReadInt64();
            ShortToday = r.ReadBoolean();
            int count = r.ReadInt32();
            m_HistoryCount = m_HistoryHead = 0;
            for (int k = 0; k < count; k++) PushHistory(r.ReadInt16(), r.ReadBoolean());
        }

        public bool Built => Stage >= DamStage.Filling;

        /// <summary>The calendar time the wall is finished, ms.</summary>
        public long DoneMs => StartMs + BuildDays * Calendar.GameCalendar.MsPerDay;

        /// <summary>The building stage at a time (the stage itself once built).</summary>
        public DamStage StageAt(long nowMs)
        {
            if (Built) return Stage;
            long days = (nowMs - StartMs) / Calendar.GameCalendar.MsPerDay;
            return days < DiversionDays ? DamStage.Diverting : days < DiversionDays + FoundationDays ? DamStage.Foundations : DamStage.Rising;
        }

        /// <summary>How far the wall has risen, 0 to 1.</summary>
        public float WallShare(long nowMs)
        {
            if (Built) return 1f;
            double start = StartMs + (DiversionDays + FoundationDays) * (double)Calendar.GameCalendar.MsPerDay;
            double span = DoneMs - start;
            return span <= 0 ? (nowMs >= DoneMs ? 1f : 0f) : (float)Math.Max(0, Math.Min(1, (nowMs - start) / span));
        }

        /// <summary>Whole days of building left.</summary>
        public int DaysLeft(long nowMs) =>
            nowMs >= DoneMs ? 0 : (int)((DoneMs - nowMs + Calendar.GameCalendar.MsPerDay - 1) / Calendar.GameCalendar.MsPerDay);

        /// <summary>Upkeep each month, cents.</summary>
        public long UpkeepCentsPerMonth => CostCents * DamDesign.UpkeepPermillePerYear / 12_000;

        /// <summary>
        /// A dam still being built takes the new construction speed (#633) for
        /// what is left: the share done stays, and so does the stage.
        /// </summary>
        public void Reschedule(long nowMs, Setup.ConstructionSpeed from, Setup.ConstructionSpeed to)
        {
            if (Built || from == to || BuildDays <= 0 || nowMs >= DoneMs) return;
            long start = StartMs;
            int days = BuildDays;
            Setup.ConstructionSpeeds.Rescale(ref start, ref days, nowMs, from, to);
            // The first two stages keep their shares of the whole.
            int diversion = Math.Max(1, (int)((long)DiversionDays * days / BuildDays));
            int foundation = Math.Max(1, (int)((long)FoundationDays * days / BuildDays));
            days = Math.Max(days, diversion + foundation + 1);
            StartMs = start;
            DiversionDays = diversion;
            FoundationDays = foundation;
            BuildDays = days;
        }
    }

    /// <summary>
    /// The dams of a game (issue #394) and the water account of their
    /// reservoirs (#395): built in stages over the calendar, then filled by
    /// the river with the outflow cut to the minimum flow until working
    /// level; then each step inflow and rain in, evaporation, seepage, the
    /// draws and the minimum flow out in the dam's order of purposes, releases
    /// to follow the rule curve or the player's mode, and spill over the
    /// spillway above full level. Dams on one stretch of river form a chain:
    /// each takes what the one above lets out, and only the lowest sets the
    /// stretch's release. Removed by emptying through the bottom outlet first.
    /// Deterministic; saved by <c>utilities.dams</c> (<see cref="Write"/>).
    /// </summary>
    public sealed class DamWorks
    {
        const byte FormatVersion = 2;

        /// <summary>The minimum flow the river below a dam must keep, a share of its mean flow (the ruleset's, #395).</summary>
        public double MinimumFlowShare { get; set; } = DamDesign.MinReleaseShare;

        long m_ShortMonth = long.MinValue;

        /// <summary>The bottom outlet empties a reservoir in at least this many days.</summary>
        public const double EmptyDays = 120;

        readonly List<Dam> m_Dams = new List<Dam>();
        int m_NextId = 1;

        public IReadOnlyList<Dam> Dams => m_Dams;

        /// <summary>Goes up when a dam is added, changes stage or goes: views redraw.</summary>
        public uint Revision { get; private set; }

        public Dam Get(int id)
        {
            foreach (Dam d in m_Dams)
            {
                if (d.Id == id) return d;
            }

            return null;
        }

        /// <summary>The dam whose wall passes nearest a point, within a distance, or null.</summary>
        public Dam At(float x, float z, float within)
        {
            Dam best = null;
            double bestD = within;
            foreach (Dam d in m_Dams)
            {
                for (int k = 1; k < d.Xs.Length; k++)
                {
                    double dist = DistanceToSegment(x, z, d.Xs[k - 1], d.Zs[k - 1], d.Xs[k], d.Zs[k]);
                    if (dist <= bestD)
                    {
                        bestD = dist;
                        best = d;
                    }
                }
            }

            return best;
        }

        static double DistanceToSegment(double px, double pz, double ax, double az, double bx, double bz)
        {
            double dx = bx - ax, dz = bz - az, len = dx * dx + dz * dz;
            double t = len > 0 ? Math.Max(0, Math.Min(1, ((px - ax) * dx + (pz - az) * dz) / len)) : 0;
            double cx = ax + dx * t - px, cz = az + dz * t - pz;
            return Math.Sqrt(cx * cx + cz * cz);
        }

        /// <summary>
        /// Starts building a planned dam at <paramref name="nowMs"/>. The plan
        /// must have no reason against it. <paramref name="startFull"/>: its
        /// reservoir starts full once built (the scenario editor, real maps' dams, #400).
        /// </summary>
        public Dam Add(DamPlan plan, long nowMs, bool startFull = false)
        {
            if (plan == null || plan.Reason != null) throw new ArgumentException("The plan cannot be built", nameof(plan));
            var d = new Dam(m_NextId++)
            {
                Type = plan.Type, Stage = DamStage.Diverting, Xs = (float[])plan.Xs.Clone(), Zs = (float[])plan.Zs.Clone(),
                CrestLevel = plan.CrestLevel, FullLevel = plan.FullLevel, BedLevel = plan.BedLevel, BedX = plan.BedX, BedZ = plan.BedZ,
                UpX = plan.UpX, UpZ = plan.UpZ, LengthM = plan.LengthM, HeightM = plan.HeightM, WallM3 = plan.WallM3,
                SeedI = plan.SeedI, SeedJ = plan.SeedJ, MinI = plan.MinI, MinJ = plan.MinJ, MaxI = plan.MaxI, MaxJ = plan.MaxJ,
                CostCents = plan.CostCents, Large = plan.Large, StartMs = nowMs,
                DiversionDays = plan.DiversionDays, FoundationDays = plan.FoundationDays, BuildDays = plan.BuildDays,
                StandInMeanM3s = DamPlanner.StandInMeanM3s(plan.AreaM2),
                VolumeM3 = startFull ? double.MaxValue : 0,
            };
            d.Wall.AddRange(plan.Wall);
            m_Dams.Add(d);
            Revision++;
            return d;
        }

        /// <summary>
        /// Removes a dam: one still being built goes at once; a built one
        /// starts emptying and goes when its reservoir is empty. False when there is no such dam.
        /// </summary>
        public bool Remove(int id, PlayWater water, Action<Dam> released = null)
        {
            Dam d = Get(id);
            if (d == null) return false;
            if (!d.Built || d.BodyId == 0 || d.VolumeM3 <= 0)
            {
                Drop(d, water, released);
                return true;
            }

            d.Stage = DamStage.Emptying;
            Revision++;
            return true;
        }

        /// <summary>Takes a dam and its reservoir away at once, without emptying (a dam break, #401: the water goes as a <see cref="DamBreakWave"/>). False when there is no such dam.</summary>
        public bool Break(int id, PlayWater water, Action<Dam> released = null)
        {
            Dam d = Get(id);
            if (d == null) return false;
            Drop(d, water, released);
            return true;
        }

        void Drop(Dam d, PlayWater water, Action<Dam> released)
        {
            if (d.BodyId != 0) water?.Remove(d.BodyId);
            d.BodyId = 0;
            m_Dams.Remove(d);
            released?.Invoke(d);
            Revision++;
        }

        /// <summary>
        /// Moves the dams on by <paramref name="seconds"/> to <paramref name="nowMs"/>
        /// without weather and with each dam on its own (the account of #394's tests).
        /// </summary>
        public void Step(long nowMs, double seconds, PlayWater water, Func<Dam, (double inflow, double mean)> river,
            Action<Dam, double> setRelease, Action<Dam> released = null) =>
            Step(nowMs, seconds, water, river, setRelease, released, DamWeather.None, null);

        /// <summary>
        /// Moves the dams on by <paramref name="seconds"/> to <paramref name="nowMs"/>:
        /// stages of building; a finished wall makes its reservoir body (empty);
        /// then the water account of each reservoir (<see cref="Dam"/>'s
        /// figures). <paramref name="river"/> gives each dam's natural inflow
        /// now and the river's mean flow there (m³/s); <paramref name="weather"/>
        /// the rain on and evaporation from the reservoirs; <paramref name="chain"/>
        /// the stretch of river each dam stands on and how far along it (m from
        /// its upstream end), or (-1, 0): dams on one stretch take what the one
        /// above lets out, and only the lowest is told the stretch's release.
        /// <paramref name="setRelease"/> is told what goes on down the river
        /// (NaN: the river runs free, as while it is led round the site);
        /// <paramref name="released"/> hears of dams that are gone.
        /// </summary>
        public void Step(long nowMs, double seconds, PlayWater water, Func<Dam, (double inflow, double mean)> river,
            Action<Dam, double> setRelease, Action<Dam> released, DamWeather weather, Func<Dam, (int reach, double along)> chain)
        {
            if (seconds < 0) seconds = 0;
            var gone = new List<Dam>();
            foreach (List<Dam> group in Chains(chain))
            {
                double passing = double.NaN;
                for (int k = 0; k < group.Count; k++)
                {
                    Dam d = group[k];
                    (double inflow, double mean) = river != null ? river(d) : (0, 0);
                    if (k > 0 && !double.IsNaN(passing)) inflow = passing;   // what the dam above lets out
                    double release = StepOne(d, nowMs, seconds, water, Math.Max(0, inflow), Math.Max(0, mean), weather, out bool empty);
                    if (!double.IsNaN(release)) passing = release;
                    if (empty) gone.Add(d);
                }

                Dam lowest = null;
                for (int k = group.Count - 1; k >= 0 && lowest == null; k--)
                {
                    if (!gone.Contains(group[k])) lowest = group[k];
                }

                foreach (Dam d in group)
                {
                    if (!gone.Contains(d)) continue;
                    setRelease?.Invoke(d, double.NaN);
                    Drop(d, water, released);
                }

                if (lowest != null) setRelease?.Invoke(lowest, passing);
            }
        }

        /// <summary>The dams in chains: those on one stretch together, upstream first; each other dam alone. In order of the first dam's id.</summary>
        List<List<Dam>> Chains(Func<Dam, (int reach, double along)> chain)
        {
            var groups = new List<List<Dam>>();
            var byReach = new Dictionary<int, List<Dam>>();
            var along = new Dictionary<Dam, double>();
            foreach (Dam d in m_Dams)
            {
                (int reach, double at) = chain != null ? chain(d) : (-1, 0d);
                if (reach < 0)
                {
                    groups.Add(new List<Dam> { d });
                    continue;
                }

                along[d] = at;
                if (!byReach.TryGetValue(reach, out List<Dam> group))
                {
                    group = new List<Dam>();
                    byReach[reach] = group;
                    groups.Add(group);
                }

                group.Add(d);
            }

            foreach (List<Dam> group in byReach.Values)
            {
                group.Sort((a, b) => along[a] != along[b] ? along[a].CompareTo(along[b]) : a.Id.CompareTo(b.Id));
            }

            return groups;
        }

        /// <summary>One dam's step; what it lets into the river below, m³/s (NaN while the river is led round the site). <paramref name="empty"/>: emptied, to go.</summary>
        double StepOne(Dam d, long nowMs, double seconds, PlayWater water, double inflow, double mean, in DamWeather weather, out bool empty)
        {
            empty = false;
            if (!d.Built)
            {
                DamStage stage = d.StageAt(nowMs);
                if (nowMs < d.DoneMs)
                {
                    if (stage != d.Stage) Revision++;
                    d.Stage = stage;
                    d.InflowM3s = d.ReleaseM3s = 0;
                    return double.NaN;
                }

                d.Stage = DamStage.Filling;
                MakeBody(d, water);
                Revision++;
            }

            if (d.BodyId == 0 || water.Get(d.BodyId) == null) MakeBody(d, water);
            WaterBody body = water.Get(d.BodyId);
            LevelVolumeTable table = body.Table;
            double full = table.FullVolume;
            d.FullVolumeM3 = full;
            d.InflowM3s = inflow;
            if (seconds <= 0) return d.ReleaseM3s;
            if (d.HoldFilling && d.Stage == DamStage.Filling)
            {
                // #399: not until those it drowns are resettled; the river passes through the bottom outlet.
                d.ReleaseM3s = inflow;
                return inflow;
            }

            double s = seconds;
            DamSafety safety = d.Safety;   // #401: a flood may stand above full; the outlet has a fixed capacity
            double v = Math.Min(d.VolumeM3, full + (safety?.SurchargeM3 ?? 0)), v0 = v;
            double area = body.Area;
            double outlet = safety != null && safety.OutletM3s > 0 ? safety.OutletM3s : Math.Max(2 * Math.Max(mean, inflow), full / (EmptyDays * 86_400d));

            double rain = weather.RainMmPerHour * area / 1000d / 3_600d;
            double evaporation = weather.EvaporationMmPerDay * area / 1000d / 86_400d;
            double seepage = DamDesign.SeepagePerDay(d.Type) * v / 86_400d;
            v += (inflow + rain) * s;
            v += PumpIn(d) * s;   // pumped storage (#396)
            evaporation = Math.Min(evaporation, v / s);
            v -= evaporation * s;
            seepage = Math.Min(seepage, v / s);
            v -= seepage * s;

            // Takes up to `want` m³/s, leaving at least `floor` m³.
            double Take(double want, double floor)
            {
                double give = Math.Max(0, Math.Min(want, (v - floor) / s));
                v -= give * s;
                if (floor > 0 && Math.Abs(v - floor) < 1e-6) v = floor;
                return give;
            }

            double release, drawn = 0, power = 0, minimumOut = 0, rule = 0, spill = 0;
            double minimum = Math.Min(inflow, MinimumFlowShare * mean);
            int target = d.Rules.TargetAt(nowMs);
            if (d.Stage == DamStage.Emptying)
            {
                foreach (DamDraw draw in d.Draws) draw.SuppliedM3s = 0;
                rule = Take(outlet, 0);
                release = rule + seepage;
                minimumOut = Math.Min(minimum, release);
                empty = v <= 1e-6;
            }
            else
            {
                DamRules rules = d.Rules;
                double targetV = full * target / 1000d;
                double dead = d.DeadVolumeM3;
                bool filling = d.Stage == DamStage.Filling;
                bool saving = rules.Mode == DamMode.Conserve || (v < targetV && rules.Mode != DamMode.Manual);
                foreach (DamPurpose purpose in rules.Order)
                {
                    if (purpose == DamPurpose.MinimumFlow)
                    {
                        minimumOut = Take(minimum, 0);   // the bottom outlet reaches the dead storage
                        continue;
                    }

                    foreach (DamDraw draw in d.Draws)
                    {
                        if (draw.Purpose != purpose) continue;
                        double want = draw.DemandM3s;
                        if (purpose == DamPurpose.Power)
                        {
                            // First filling: nothing but the minimum goes down the river.
                            if (filling) want = 0;
                            else if (saving) want *= rules.PowerBelowTargetPermille / 1000d;
                        }

                        double floor = float.IsNaN(draw.IntakeLevel) ? dead : Math.Max(dead, table.VolumeAt(draw.IntakeLevel));
                        double give = Take(want, floor);
                        draw.SuppliedM3s = give;
                        if (draw.ToRiver) power += give;
                        else drawn += give;
                    }
                }

                if (!filling)
                {
                    if (rules.Mode == DamMode.Manual)
                    {
                        rule = Take(Math.Min(outlet, Math.Max(0, rules.ManualReleaseM3s - minimumOut)), 0);
                    }
                    else if (rules.Mode != DamMode.Conserve && v > targetV)
                    {
                        // What came in this step above the target goes on at once; what stood above it before, over a few days.
                        double want = Math.Max(0, v - Math.Max(v0, targetV)) / s + Math.Max(0, v0 - targetV) / Math.Max(s, DamDesign.RuleDays * 86_400d);
                        rule = Take(Math.Min(outlet, want), targetV);
                    }
                }

                if (safety != null)
                {
                    spill = safety.Route(ref v, full, area, s, d.CrestLevel - d.FullLevel, d.LengthM, inflow);   // gates ahead of a flood (#584)   // #401: the spillway's capacity, overtopping
                }
                else if (v > full)
                {
                    spill = (v - full) / s;   // over the spillway
                    v = full;
                }

                // Working level: the target (or full) reached once.
                if (filling && v >= Math.Min(full, targetV) - 1e-6)
                {
                    d.Stage = DamStage.Operating;
                    Revision++;
                }

                release = minimumOut + power + rule + spill + seepage;
            }

            d.VolumeM3 = Math.Max(0, v);
            d.RainM3s = rain;
            d.EvaporationM3s = evaporation;
            d.SeepageM3s = seepage;
            d.MinimumM3s = minimum;
            d.MinimumReleasedM3s = minimumOut;
            d.DrawnM3s = drawn;
            d.PowerM3s = power;
            d.RuleReleaseM3s = rule;
            d.SpillM3s = spill;
            d.TargetPermille = target;
            d.ReleaseM3s = release;

            // What the river below went without: the minimum not let out (the release counts, whatever it went through).
            double shortM3s = Math.Max(0, minimum - Math.Max(minimumOut, release - seepage));
            if (shortM3s > 1e-9)
            {
                d.ShortM3 += shortM3s * s;
                d.ShortToday = true;
            }

            long day = Calendar.GameCalendar.DayNumber(nowMs);
            if (d.HistoryDay != day)
            {
                if (d.HistoryDay != long.MinValue) d.PushHistory(d.FullPermille, d.ShortToday);
                d.HistoryDay = day;
                d.ShortToday = false;
            }

            if (!empty) water.SetVolume(d.BodyId, d.VolumeM3);
            return release;
        }

        /// <summary>Water the pumps lift into a reservoir this step (#396), m³/s: what the <see cref="DamPurpose.Pumping"/> draws ask, none while it is emptied.</summary>
        static double PumpIn(Dam d)
        {
            double sum = 0;
            foreach (DamDraw draw in d.Draws)
            {
                if (draw.Purpose != DamPurpose.Pumping) continue;
                draw.SuppliedM3s = d.Stage == DamStage.Emptying ? 0 : draw.DemandM3s;
                sum += draw.SuppliedM3s;
            }

            return sum;
        }

        /// <summary>
        /// At the first call in a new calendar month: the water the rivers
        /// below the dams went without since the last month's turn (m³,
        /// <see cref="Dam.ShortM3"/>), for the dams <paramref name="counts"/>
        /// says (null: all), and starts counting again. 0 otherwise.
        /// </summary>
        public double TakeShortfall(long nowMs, Func<Dam, bool> counts = null)
        {
            long month = Calendar.GameCalendar.MonthNumber(nowMs);
            if (m_ShortMonth == long.MinValue) m_ShortMonth = month;
            if (month == m_ShortMonth) return 0;
            m_ShortMonth = month;
            double sum = 0;
            foreach (Dam d in m_Dams)
            {
                if (counts == null || counts(d)) sum += d.ShortM3;
                d.ShortM3 = 0;
            }

            return sum;
        }

        /// <summary>How far along a stretch of river a point lies, metres from its upstream end (for chains of dams).</summary>
        public static double AlongReach(RiverReach reach, float x, float z)
        {
            if (reach?.Xs == null || reach.Xs.Length == 0) return 0;
            double best = double.MaxValue, at = 0, run = 0;
            for (int k = 1; k < reach.Xs.Length; k++)
            {
                double ax = reach.Xs[k - 1], az = reach.Zs[k - 1], dx = reach.Xs[k] - ax, dz = reach.Zs[k] - az;
                double len2 = dx * dx + dz * dz, len = Math.Sqrt(len2);
                double t = len2 > 0 ? Math.Max(0, Math.Min(1, ((x - ax) * dx + (z - az) * dz) / len2)) : 0;
                double cx = ax + dx * t - x, cz = az + dz * t - z, dist = cx * cx + cz * cz;
                if (dist < best)
                {
                    best = dist;
                    at = run + t * len;
                }

                run += len;
            }

            return at;
        }

        static void MakeBody(Dam d, PlayWater water)
        {
            WaterBody body = water.Add(WaterBodyKind.Reservoir, d.SeedI, d.SeedJ, d.MinI, d.MinJ, d.MaxI, d.MaxJ, d.FullLevel, float.NaN, d.Wall);
            d.BodyId = body.Id;
            d.VolumeM3 = Math.Min(d.VolumeM3, body.Table.FullVolume);
            water.SetVolume(body.Id, d.VolumeM3);
        }

        /// <summary>No dams (a new game).</summary>
        public void Clear()
        {
            m_Dams.Clear();
            m_NextId = 1;
            m_ShortMonth = long.MinValue;
            Revision++;
        }

        // ------------------------------------------------------------------ saving

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_NextId);
            w.Write(m_Dams.Count);
            foreach (Dam d in m_Dams)
            {
                w.Write(d.Id);
                w.Write((byte)d.Type);
                w.Write((byte)d.Stage);
                w.Write(d.Xs.Length);
                for (int k = 0; k < d.Xs.Length; k++)
                {
                    w.Write(d.Xs[k]);
                    w.Write(d.Zs[k]);
                }

                w.Write(d.CrestLevel);
                w.Write(d.FullLevel);
                w.Write(d.BedLevel);
                w.Write(d.BedX);
                w.Write(d.BedZ);
                w.Write(d.UpX);
                w.Write(d.UpZ);
                w.Write(d.LengthM);
                w.Write(d.HeightM);
                w.Write(d.WallM3);
                w.Write(d.Wall.Count);
                foreach ((int i, int j) in d.Wall)
                {
                    w.Write(i);
                    w.Write(j);
                }

                w.Write(d.SeedI);
                w.Write(d.SeedJ);
                w.Write(d.MinI);
                w.Write(d.MinJ);
                w.Write(d.MaxI);
                w.Write(d.MaxJ);
                w.Write(d.CostCents);
                w.Write(d.Large);
                w.Write(d.StartMs);
                w.Write(d.DiversionDays);
                w.Write(d.FoundationDays);
                w.Write(d.BuildDays);
                w.Write(d.StandInMeanM3s);
                w.Write(d.BodyId);
                w.Write(d.VolumeM3);
                w.Write(d.InflowM3s);
                w.Write(d.ReleaseM3s);
                d.WriteAccount(w);   // version 2 (#395)
            }

            w.Write(m_ShortMonth);
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing every dam. Their reservoir bodies come back with the play-time water (read before).</summary>
        public void Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Dams format " + version + " is newer than this game reads");
            m_Dams.Clear();
            m_NextId = r.ReadInt32();
            int count = r.ReadInt32();
            for (int c = 0; c < count; c++)
            {
                var d = new Dam(r.ReadInt32()) { Type = (DamType)r.ReadByte(), Stage = (DamStage)r.ReadByte() };
                int points = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 8, what: "a dam wall");
                d.Xs = new float[points];
                d.Zs = new float[points];
                for (int k = 0; k < points; k++)
                {
                    d.Xs[k] = r.ReadSingle();
                    d.Zs[k] = r.ReadSingle();
                }

                d.CrestLevel = r.ReadSingle();
                d.FullLevel = r.ReadSingle();
                d.BedLevel = r.ReadSingle();
                d.BedX = r.ReadSingle();
                d.BedZ = r.ReadSingle();
                d.UpX = r.ReadSingle();
                d.UpZ = r.ReadSingle();
                d.LengthM = r.ReadSingle();
                d.HeightM = r.ReadSingle();
                d.WallM3 = r.ReadDouble();
                int cells = r.ReadInt32();
                for (int k = 0; k < cells; k++)
                {
                    d.Wall.Add((r.ReadInt32(), r.ReadInt32()));
                }

                d.SeedI = r.ReadInt32();
                d.SeedJ = r.ReadInt32();
                d.MinI = r.ReadInt32();
                d.MinJ = r.ReadInt32();
                d.MaxI = r.ReadInt32();
                d.MaxJ = r.ReadInt32();
                d.CostCents = r.ReadInt64();
                d.Large = r.ReadBoolean();
                d.StartMs = r.ReadInt64();
                d.DiversionDays = r.ReadInt32();
                d.FoundationDays = r.ReadInt32();
                d.BuildDays = r.ReadInt32();
                d.StandInMeanM3s = r.ReadDouble();
                d.BodyId = r.ReadInt32();
                d.VolumeM3 = r.ReadDouble();
                d.InflowM3s = r.ReadDouble();
                d.ReleaseM3s = r.ReadDouble();
                if (version >= 2) d.ReadAccount(r);
                m_Dams.Add(d);
                m_NextId = Math.Max(m_NextId, d.Id + 1);
            }

            m_ShortMonth = version >= 2 ? r.ReadInt64() : long.MinValue;
            m_Dams.Sort((a, b) => a.Id.CompareTo(b.Id));
            Revision++;
        }
    }

    /// <summary>
    /// A dam's water account in words (issue #395): the info readout of the
    /// dam tool's hover and the <c>dam</c> console command. Translated.
    /// </summary>
    public static class DamReadout
    {
        public static string ModeName(DamMode mode) => mode switch
        {
            DamMode.Conserve => Translations.Mark("saving water"),
            DamMode.FloodSpace => Translations.Mark("keeping flood space"),
            DamMode.Manual => Translations.Mark("manual release"),
            _ => Translations.Mark("automatic (rule curve)"),
        };

        public static string PurposeName(DamPurpose purpose) => purpose switch
        {
            DamPurpose.Drinking => Translations.Mark("drinking water"),
            DamPurpose.MinimumFlow => Translations.Mark("minimum river flow"),
            DamPurpose.Irrigation => Translations.Mark("irrigation"),
            DamPurpose.Pumping => Translations.Mark("pumping"),
            _ => Translations.Mark("power"),
        };

        static string Flow(double m3s) => Setup.DisplayUnits.Flow(m3s, "0.###");

        /// <summary>The order the purposes are served in when water is short, as a line (issue #582).</summary>
        public static string Order(DamRules rules)
        {
            if (rules == null) return string.Empty;
            var names = new List<string>();
            foreach (DamPurpose p in rules.Order) names.Add(Translations.T(PurposeName(p)));
            return Translations.T("When water is short: {0}.", string.Join(", ", names));
        }

        /// <summary>Several lines: the dam and its stage; level, volume and how full against the target; inflow and each outflow; days of supply; the warnings.</summary>
        public static string Describe(Dam d, float level)
        {
            string head = Translations.T("{0} {1}: {2}.", Translations.T(DamDesign.Name(d.Type)), d.Id, Translations.T(DamDesign.StageName(d.Stage)));
            if (!d.Built) return head;

            string store = Translations.T("Level {0} (full {1}); {2} held of {3}, {4} full (target {5}); operated: {6}.",
                Setup.DisplayUnits.Height(level), Setup.DisplayUnits.Height(d.FullLevel), Setup.DisplayUnits.Volume(d.VolumeM3),
                Setup.DisplayUnits.Volume(d.FullVolumeM3), Setup.DisplayUnits.Permille(d.FullPermille), Setup.DisplayUnits.Permille(d.TargetPermille),
                Translations.T(ModeName(d.Rules.Mode)));
            string inflow = Translations.T("In: river {0}, rain {1}.", Flow(d.InflowM3s), Flow(d.RainM3s));
            string outflow = Translations.T("Out: minimum flow {0} of {1}, drinking water and irrigation {2}, turbines {3}, released {4}, spilled {5}, evaporation {6}, seepage {7}.",
                Flow(d.MinimumReleasedM3s), Flow(d.MinimumM3s), Flow(d.DrawnM3s), Flow(d.PowerM3s), Flow(d.RuleReleaseM3s), Flow(d.SpillM3s),
                Flow(d.EvaporationM3s), Flow(d.SeepageM3s));
            string below = Translations.T("The river below carries {0}.", Flow(d.ReleaseM3s));
            double days = d.DaysOfSupply;
            string supply = double.IsInfinity(days) ? Translations.T("The reservoir is not going down.")
                : Translations.T("{0} days of water left at this use.", Setup.DisplayUnits.Count((long)Math.Floor(days)));
            string text = head + "\n" + store + "\n" + inflow + "\n" + outflow + "\n" + below + " " + supply;
            if (d.Drought) text += "\n" + Translations.T("Drought: the reservoir is far below its target.");
            if (d.ShortDays > 0) text += "\n" + Translations.T("The river below went short of its minimum flow on {0} days of the past year.", Setup.DisplayUnits.Count(d.ShortDays));
            return text;
        }

        /// <summary>How full the reservoir was over the past year, a figure a month (thousandths of full), oldest first: the chart's line.</summary>
        public static string Year(Dam d)
        {
            if (d.HistoryCount == 0) return string.Empty;
            var parts = new List<string>();
            for (int ago = Math.Min(d.HistoryCount - 1, 330); ago >= 0; ago -= 30)
            {
                parts.Add(Setup.DisplayUnits.Permille(d.History(ago).permille));
            }

            return Translations.T("The past year, a month apart: {0}.", string.Join(" ", parts));
        }
    }
}
