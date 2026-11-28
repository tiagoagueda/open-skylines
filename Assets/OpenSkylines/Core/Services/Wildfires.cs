using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Services
{
    /// <summary>The weather a wildfire burns in this step (<see cref="Wildfires.Step"/>).</summary>
    public struct WildfireWeather
    {
        /// <summary>Fire danger, 0 to 1 (<see cref="FireRisk.Danger(in WeatherState, float)"/>).</summary>
        public float Danger;

        /// <summary>Where the wind blows from, degrees clockwise from north, and its mean speed, m/s.</summary>
        public float WindFrom;
        public float WindSpeed;

        /// <summary>Rain falling now, mm an hour.</summary>
        public float RainMmPerHour;

        /// <summary>The weather now, with the drought's strength (0 to 1).</summary>
        public static WildfireWeather Of(in WeatherState w, float drought) => new WildfireWeather
        {
            Danger = FireRisk.Danger(w, drought),
            WindFrom = float.IsNaN(w.WindFrom) ? 0f : w.WindFrom,
            WindSpeed = Math.Max(0f, w.WindSpeed),
            RainMmPerHour = w.PrecipitationKind == PrecipitationKind.Rain || w.PrecipitationKind == PrecipitationKind.Sleet ? Math.Max(0f, w.PrecipitationRate) : 0f,
        };
    }

    /// <summary>
    /// Wildfires, the numbers (issue #347, docs/design/SERVICES.md "Wildfire").
    /// A wildfire burns cell by cell through the vegetation fuel layer
    /// (<see cref="FireRisk.FuelLayer"/>, 16 m cells): each burning cell may
    /// catch its eight neighbours every <see cref="StepSeconds"/>, by their
    /// fuel, the fire danger, the wind and the slope, and burns out after a
    /// time that grows with its fuel; burnt ground holds no fuel until it
    /// grows back (<see cref="RegrowDays"/>).
    /// </summary>
    public static class WildfireRules
    {
        /// <summary>The handler key of a wildfire's fire engine calls (the fire stations' category answers them).</summary>
        public const string Kind = "fire.wildfire";

        /// <summary>A wildfire moves on every this many seconds of the movement clock.</summary>
        public const int StepSeconds = 10;

        /// <summary>Chance a step, out of 10 000, that a burning cell catches a neighbour with full fuel at full danger, still air, flat ground.</summary>
        public const int BaseSpreadPer10000 = 3500;

        /// <summary>Ground with less fuel than this does not burn (bare, paved, water).</summary>
        public const float MinFuel = 0.08f;

        /// <summary>A diagonal neighbour's chance against a side one's, per cent (it is further).</summary>
        public const int DiagonalPercent = 70;

        /// <summary>How much faster a fire runs downwind per m/s of wind (and slower upwind), and the limits.</summary>
        public const float WindPerMetrePerSecond = 0.15f;
        public const float MinWindFactor = 0.15f;
        public const float MaxWindFactor = 4f;

        /// <summary>How much faster a fire runs uphill per unit of slope (rise over run), and the limits.</summary>
        public const float UphillPerSlope = 3f;
        public const float MinSlopeFactor = 0.4f;
        public const float MaxSlopeFactor = 3f;

        /// <summary>Seconds a cell burns: this, and more for more fuel (grass flashes by, a wood smoulders).</summary>
        public const int MinBurnSeconds = 60;
        public const int BurnSecondsPerFuel = 300;

        /// <summary>Chance a step, out of 10 000, that a burning cell of full fuel sets a building it touches alight.</summary>
        public const int BuildingCatchPer10000 = 2000;

        /// <summary>A building catches from a burning cell whose edge is within this of its footprint, metres (embers, radiant heat).</summary>
        public const float BuildingReachMetres = 6f;

        /// <summary>Days burnt ground takes to hold its fuel again (it grows back evenly).</summary>
        public const int RegrowDays = 730;

        /// <summary>A crew puts out the burning cells within this of where it works, metres, over <see cref="FightSeconds"/>.</summary>
        public const float FightRadiusMetres = 40f;
        public const int FightSeconds = 180;

        /// <summary>Fire engines a wildfire calls: one per this many burning cells, at most <see cref="MaxEngines"/>.</summary>
        public const int CellsPerEngine = 10;
        public const int MaxEngines = 8;

        /// <summary>How long an engine call waits for a free engine, seconds.</summary>
        public const int CallExpirySeconds = 900;

        /// <summary>After a fire with no engine to call, how long before asking again, seconds.</summary>
        public const int NoFleetRetrySeconds = 60;

        /// <summary>
        /// Seconds from the start until the regional and national means (water
        /// bombers, crews from round about) are there; from then they put out
        /// <see cref="RegionalCellsPerStep"/> cells at the head of the fire each step.
        /// </summary>
        public const int RegionalResponseSeconds = 1800;
        public const int RegionalCellsPerStep = 2;

        /// <summary>Rain this heavy puts burning cells out: each, a step, with this chance out of 10 000.</summary>
        public const float RainOutMmPerHour = 2f;
        public const int RainOutPer10000 = 2500;

        /// <summary>A wildfire is only set off where the fuel is at least this.</summary>
        public const float IgnitionMinFuel = 0.3f;

        /// <summary>How much faster the fire runs towards a direction (unit dx, dz: X east, Z north) with this wind.</summary>
        public static float WindFactor(float dirX, float dirZ, float windFrom, float windSpeed)
        {
            if (!(windSpeed > 0f)) return 1f;
            GreenCover.SinCosDegrees(windFrom, out float sin, out float cos);
            // Blowing from (sin, cos), so towards (-sin, -cos).
            float along = -(dirX * sin + dirZ * cos);
            return Clamp(1f + WindPerMetrePerSecond * windSpeed * along, MinWindFactor, MaxWindFactor);
        }

        /// <summary>How much faster a fire runs up a slope of this rise over this run (slower downhill).</summary>
        public static float SlopeFactor(float rise, float run)
        {
            if (!(run > 0f) || float.IsNaN(rise)) return 1f;
            float slope = Clamp(rise / run, -0.5f, 0.5f);
            return Clamp(1f + UphillPerSlope * slope, MinSlopeFactor, MaxSlopeFactor);
        }

        /// <summary>
        /// The chance a step, out of 10 000, that a burning cell catches a
        /// neighbour of <paramref name="fuel"/>: the base, times the fuel, the
        /// danger squared (fires die out on damp days and run on dry ones), the
        /// wind and slope factors, and less for a diagonal.
        /// </summary>
        public static int SpreadChancePer10000(float fuel, float danger, float wind, float slope, bool diagonal)
        {
            if (!(fuel >= MinFuel)) return 0;
            float d = Clamp(danger, 0f, 1f);
            double c = BaseSpreadPer10000 * (double)Math.Min(1f, fuel) * d * d * Math.Max(0f, wind) * Math.Max(0f, slope);
            if (diagonal) c = c * DiagonalPercent / 100.0;
            return (int)Math.Min(9500, Math.Round(c));
        }

        /// <summary>Seconds a cell of this fuel burns.</summary>
        public static int BurnSeconds(float fuel) => MinBurnSeconds + (int)Math.Round(BurnSecondsPerFuel * Clamp(fuel, 0f, 1f));

        /// <summary>The share of its fuel burnt ground holds again after this many days, 0 to 1.</summary>
        public static float FuelLeftAfter(long days) => days <= 0 ? 0f : days >= RegrowDays ? 1f : days / (float)RegrowDays;

        /// <summary>Engines a fire of this many burning cells calls.</summary>
        public static int EnginesFor(int burningCells) =>
            burningCells <= 0 ? 0 : Math.Min(MaxEngines, (burningCells + CellsPerEngine - 1) / CellsPerEngine);

        internal static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }

    /// <summary>One burning cell of a wildfire. Read only outside <see cref="Wildfires"/>.</summary>
    public sealed class WildfireCell
    {
        public int I { get; internal set; }
        public int J { get; internal set; }

        /// <summary>Its centre, map metres.</summary>
        public float X { get; internal set; }
        public float Z { get; internal set; }

        /// <summary>The wildfire it belongs to (<see cref="WildfireIncident.Id"/>).</summary>
        public int Incident { get; internal set; }

        /// <summary>Movement-clock tick it caught, and how long it burns, seconds.</summary>
        public ulong StartTick { get; internal set; }
        public int BurnSeconds { get; internal set; }

        /// <summary>Its fuel when it caught, 0 to 1.</summary>
        public float Fuel { get; internal set; }

        /// <summary>A crew fights it until this tick (it does not spread meanwhile); 0 when none has.</summary>
        public ulong FoughtUntil { get; internal set; }

        /// <summary>Put out (by a crew, the region or rain): it ends at the next step.</summary>
        public bool Out { get; internal set; }

        public long Key => Wildfires.Key(I, J);
    }

    /// <summary>An engine sent to a wildfire: its call, and where it works.</summary>
    public struct WildfireCrew
    {
        public long Job;
        public float X, Z;
    }

    /// <summary>One wildfire: where it started, its cells, what it did. Read only outside <see cref="Wildfires"/>.</summary>
    public sealed class WildfireIncident
    {
        public int Id { get; internal set; }

        /// <summary>The disaster it is (the scheduler's id, issue #342), or 0 (set off otherwise: a building fire's sparks, the console).</summary>
        public int DisasterId { get; internal set; }

        /// <summary>Where it started, map metres.</summary>
        public float X { get; internal set; }
        public float Z { get; internal set; }

        public ulong StartTick { get; internal set; }

        /// <summary>The tick it went out, 0 while it burns.</summary>
        public ulong EndTick { get; internal set; }

        /// <summary>Cells burning now (worked out each step).</summary>
        public int Burning { get; internal set; }

        /// <summary>Cells burnt in all, and the hectares that is (<see cref="CellHectares"/> each).</summary>
        public int CellsBurnt { get; internal set; }
        public float CellHectares { get; internal set; }
        public float Hectares => CellsBurnt * CellHectares;

        /// <summary>The bounds of what it burnt and burns, map metres (its reach, for warnings and evacuation).</summary>
        public float MinX { get; internal set; }
        public float MinZ { get; internal set; }
        public float MaxX { get; internal set; }
        public float MaxZ { get; internal set; }

        /// <summary>The buildings it set alight, by persistent id, in the order they caught.</summary>
        public List<ulong> Buildings { get; } = new List<ulong>();

        /// <summary>It reached the city: it set a building alight.</summary>
        public bool ReachedCity => Buildings.Count > 0;

        /// <summary>The engines sent to it now.</summary>
        public List<WildfireCrew> Crews { get; } = new List<WildfireCrew>();

        /// <summary>No engine to call before this tick (the city has none).</summary>
        public ulong NoFleetUntil { get; internal set; }

        /// <summary>Cells the regional means put out.</summary>
        public int RegionalCells { get; internal set; }

        public bool Active => EndTick == 0;

        /// <summary>Its reach from where it started, metres (at least a cell).</summary>
        public float RadiusMetres
        {
            get
            {
                float r = 0f;
                r = Math.Max(r, Math.Abs(MinX - X));
                r = Math.Max(r, Math.Abs(MaxX - X));
                r = Math.Max(r, Math.Abs(MinZ - Z));
                r = Math.Max(r, Math.Abs(MaxZ - Z));
                return Math.Max(FireRisk.CellMetres, r * 1.42f);
            }
        }
    }

    /// <summary>What happened in a wildfire step.</summary>
    public enum WildfireEventKind : byte
    {
        /// <summary>A wildfire started (<see cref="WildfireEvent.Incident"/>).</summary>
        Started = 0,

        /// <summary>A cell caught fire.</summary>
        CellCaught = 1,

        /// <summary>A cell burnt out or was put out (<see cref="WildfireEvent.BurntShare"/>: how much of its fuel went).</summary>
        CellBurnt = 2,

        /// <summary>A building caught fire from it (<see cref="WildfireEvent.Building"/>): light it as a building fire.</summary>
        BuildingCaught = 3,

        /// <summary>It set its first building alight: it is in the city.</summary>
        ReachedCity = 4,

        /// <summary>It is out.</summary>
        Out = 5,
    }

    public struct WildfireEvent
    {
        public WildfireEventKind Kind;
        public int Incident;
        public int I, J;

        /// <summary>The cell's centre, map metres.</summary>
        public float X, Z;

        /// <summary>For <see cref="WildfireEventKind.CellBurnt"/>: the share of the cell's fuel burnt, 0 to 1.</summary>
        public float BurntShare;

        /// <summary>For <see cref="WildfireEventKind.BuildingCaught"/>: the building's persistent id.</summary>
        public ulong Building;
    }

    /// <summary>What wildfires have done since the game started (saved).</summary>
    public sealed class WildfireStats
    {
        public int Started;
        public int Out;
        public int CellsBurnt;
        public int BuildingsCaught;

        /// <summary>Cells crews of the city put out, and the regional means.</summary>
        public int CellsFought;
        public int RegionalCells;
    }

    /// <summary>
    /// The wildfires of a game (issue #347): the burning cells, the burnt
    /// ground growing back, and each fire (<see cref="WildfireIncident"/>).
    /// <see cref="Step"/> moves them on every <see cref="WildfireRules.StepSeconds"/>
    /// of the movement clock; a fire calls the fire engines (category
    /// <see cref="FireRules.Category"/>, kind <see cref="WildfireRules.Kind"/>,
    /// emergencies) to its head, and this is also those calls' handler: a crew
    /// that gets there holds the cells round it and puts them out. Cells are
    /// the fuel layer's (<see cref="FireRisk.Fuel"/>); keys are
    /// <see cref="Key"/>, so every walk is in row order. Pure and
    /// deterministic (rolls from <see cref="FireRules.Roll"/> keyed by the
    /// step and the cells); saved (<see cref="Write"/>).
    /// </summary>
    public sealed class Wildfires : ServiceJobHandler
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const int SaveVersion = 1;

        /// <summary>Random streams. Never reuse them for something else.</summary>
        public const uint SpreadStream = 0xF12E0347u;
        public const uint BuildingStream = 0xF12E1347u;
        public const uint RainStream = 0xF12E2347u;

        /// <summary>Fires that are out kept for their totals (the disaster's toll reads them), newest last.</summary>
        public const int HistoryLength = 16;

        readonly SortedDictionary<long, WildfireCell> m_Burning = new SortedDictionary<long, WildfireCell>();
        readonly SortedDictionary<long, long> m_Scars = new SortedDictionary<long, long>();
        readonly SortedDictionary<int, WildfireIncident> m_Incidents = new SortedDictionary<int, WildfireIncident>();
        readonly List<WildfireIncident> m_History = new List<WildfireIncident>();
        int m_NextIncident = 1;

        /// <summary>Seeds the rolls (the world seed).</summary>
        public uint Seed;

        public WildfireStats Stats { get; private set; } = new WildfireStats();

        /// <summary>Changes whenever burnt ground is added or grows back fully (the fire risk layer follows); not saved.</summary>
        public uint ScarRevision { get; private set; } = 1;

        /// <summary>The cells burning, in row order.</summary>
        public IEnumerable<WildfireCell> Cells => m_Burning.Values;

        public int BurningCount => m_Burning.Count;

        /// <summary>The fires burning, by id.</summary>
        public IEnumerable<WildfireIncident> Incidents => m_Incidents.Values;

        public int ActiveCount => m_Incidents.Count;

        /// <summary>The last fires that went out, oldest first.</summary>
        public IReadOnlyList<WildfireIncident> History => m_History;

        /// <summary>Patches of burnt ground (cells) still growing back.</summary>
        public int ScarCount => m_Scars.Count;

        /// <summary>A cell's key: its row in the high half, its column in the low (row order when sorted).</summary>
        public static long Key(int i, int j) => ((long)j << 32) | (uint)i;

        static int KeyI(long key) => (int)(uint)(key & 0xFFFFFFFFL);

        static int KeyJ(long key) => (int)(key >> 32);

        /// <summary>A fire, burning or among the last out, or null.</summary>
        public WildfireIncident Incident(int id)
        {
            if (m_Incidents.TryGetValue(id, out WildfireIncident f)) return f;
            foreach (WildfireIncident h in m_History)
            {
                if (h.Id == id) return h;
            }

            return null;
        }

        public bool IsBurning(int i, int j) => m_Burning.ContainsKey(Key(i, j));

        // The fuel layer's grid as last seen (Start, Step): for looking cells up by position. Not saved: cells hold their centres.
        float m_GridX, m_GridZ, m_GridCell;

        /// <summary>The burning cell nearest a point, within half a cell, or null.</summary>
        public WildfireCell CellAt(float x, float z)
        {
            if (m_Burning.Count == 0) return null;
            if (m_GridCell > 0f)
            {
                int i = (int)Math.Floor((x - m_GridX) / m_GridCell + 0.5f);
                int j = (int)Math.Floor((z - m_GridZ) / m_GridCell + 0.5f);
                return m_Burning.TryGetValue(Key(i, j), out WildfireCell c) ? c : null;
            }

            float half = FireRisk.CellMetres * 0.5f;
            foreach (WildfireCell c in m_Burning.Values)
            {
                if (Math.Abs(c.X - x) <= half && Math.Abs(c.Z - z) <= half) return c;
            }

            return null;
        }

        void SeeGrid(NumberLayer fuel)
        {
            m_GridX = fuel.OriginX;
            m_GridZ = fuel.OriginZ;
            m_GridCell = fuel.CellSize;
        }

        public WildfireCell Cell(int i, int j) => m_Burning.TryGetValue(Key(i, j), out WildfireCell c) ? c : null;

        /// <summary>The share of its fuel a cell holds on a day, 0 to 1: 1 unless a wildfire burnt it, then growing back.</summary>
        public float FuelLeft(int i, int j, long today) =>
            m_Scars.TryGetValue(Key(i, j), out long day) ? WildfireRules.FuelLeftAfter(today - day) : 1f;

        /// <summary><see cref="FuelLeft(int, int, long)"/> at a world point of the fuel layer.</summary>
        public float FuelLeftAt(NumberLayer fuel, float x, float z, long today)
        {
            if (m_Scars.Count == 0 || fuel == null) return 1f;
            fuel.CellOf(x, z, out int i, out int j);
            return FuelLeft(i, j, today);
        }

        /// <summary>The fuel there is to burn in a cell today: the layer's, less what burnt.</summary>
        public float FuelAt(NumberLayer fuel, int i, int j, long today)
        {
            if (fuel == null) return 0f;
            if ((uint)i >= (uint)fuel.CellsX || (uint)j >= (uint)fuel.CellsZ) return 0f;
            float f = fuel.Get(i, j);
            return f > 0f ? f * FuelLeft(i, j, today) : 0f;
        }

        public void Clear()
        {
            m_Burning.Clear();
            m_Scars.Clear();
            m_Incidents.Clear();
            m_History.Clear();
            m_NextIncident = 1;
            Stats = new WildfireStats();
            ScarRevision++;
        }

        /// <summary>
        /// Sets a wildfire off at a point: the cell there and, for a bigger
        /// one, its neighbours within <paramref name="radiusCells"/> that have
        /// fuel. Returns the fire's id, or 0 when nothing there can burn
        /// (fuel below <see cref="WildfireRules.MinFuel"/>, or the cell burns already).
        /// </summary>
        public int Start(NumberLayer fuel, float x, float z, ulong tick, long today, int radiusCells = 0, int disasterId = 0)
        {
            if (fuel == null || fuel.IsEmpty) return 0;
            SeeGrid(fuel);
            fuel.CellOf(x, z, out int ci, out int cj);
            if (m_Burning.ContainsKey(Key(ci, cj)) || FuelAt(fuel, ci, cj, today) < WildfireRules.MinFuel) return 0;
            var incident = new WildfireIncident
            {
                Id = m_NextIncident++, DisasterId = disasterId, X = fuel.CellX(ci), Z = fuel.CellZ(cj), StartTick = Math.Max(1UL, tick),
                CellHectares = fuel.CellSize * fuel.CellSize / 10_000f,
                MinX = fuel.CellX(ci), MaxX = fuel.CellX(ci), MinZ = fuel.CellZ(cj), MaxZ = fuel.CellZ(cj),
            };
            m_Incidents[incident.Id] = incident;
            Stats.Started++;
            int r = Math.Max(0, Math.Min(4, radiusCells));
            for (int b = -r; b <= r; b++)
            {
                for (int a = -r; a <= r; a++)
                {
                    if (a * a + b * b > r * r) continue;
                    int i = ci + a, j = cj + b;
                    float f = FuelAt(fuel, i, j, today);
                    if (f < WildfireRules.MinFuel || m_Burning.ContainsKey(Key(i, j))) continue;
                    Catch(fuel, incident, i, j, f, tick);
                }
            }

            incident.Burning = CountBurning(incident.Id);
            return incident.Id;
        }

        void Catch(NumberLayer fuel, WildfireIncident incident, int i, int j, float f, ulong tick)
        {
            float x = fuel.CellX(i), z = fuel.CellZ(j);
            var cell = new WildfireCell { I = i, J = j, X = x, Z = z, Incident = incident.Id, StartTick = Math.Max(1UL, tick), BurnSeconds = WildfireRules.BurnSeconds(f), Fuel = f };
            m_Burning[cell.Key] = cell;
            incident.MinX = Math.Min(incident.MinX, x);
            incident.MaxX = Math.Max(incident.MaxX, x);
            incident.MinZ = Math.Min(incident.MinZ, z);
            incident.MaxZ = Math.Max(incident.MaxZ, z);
        }

        int CountBurning(int incident)
        {
            int n = 0;
            foreach (WildfireCell c in m_Burning.Values)
            {
                if (c.Incident == incident) n++;
            }

            return n;
        }

        /// <summary>
        /// Picks where a wildfire would start: a cell with at least
        /// <see cref="WildfireRules.IgnitionMinFuel"/>, chosen with weight
        /// fuel squared, by a roll (0 to 1) of the caller's; cells in row
        /// order, so the same roll gives the same cell everywhere. False when
        /// nothing on the map can burn. Within <paramref name="near"/>'s square
        /// of <paramref name="radius"/> metres when given.
        /// </summary>
        public bool PickIgnition(NumberLayer fuel, long today, double roll, out float x, out float z, float nearX = float.NaN, float nearZ = float.NaN, float radius = 0f)
        {
            x = z = 0f;
            if (fuel == null || fuel.IsEmpty) return false;
            int i0 = 0, j0 = 0, i1 = fuel.CellsX - 1, j1 = fuel.CellsZ - 1;
            if (!float.IsNaN(nearX) && !float.IsNaN(nearZ) && radius > 0f)
            {
                fuel.CellOf(nearX - radius, nearZ - radius, out i0, out j0);
                fuel.CellOf(nearX + radius, nearZ + radius, out i1, out j1);
            }

            double total = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                double target = roll * total, sum = 0;
                for (int j = j0; j <= j1; j++)
                {
                    int tj = j >> NumberLayer.TileShift;
                    for (int i = i0; i <= i1; i++)
                    {
                        if (!fuel.HasTile(i >> NumberLayer.TileShift, tj))
                        {
                            i |= NumberLayer.TileMask; // skip the rest of an empty tile
                            continue;
                        }

                        float f = FuelAt(fuel, i, j, today);
                        if (f < WildfireRules.IgnitionMinFuel || m_Burning.ContainsKey(Key(i, j))) continue;
                        double w = (double)f * f;
                        sum += w;
                        if (pass == 1 && sum > target)
                        {
                            x = fuel.CellX(i);
                            z = fuel.CellZ(j);
                            return true;
                        }
                    }
                }

                if (pass == 0)
                {
                    if (!(sum > 0)) return false;
                    total = sum;
                    roll = Math.Max(0d, Math.Min(0.999999999d, roll));
                }
            }

            return false;
        }

        // ---------- Moving on ----------

        static readonly int[] s_Di = { 1, -1, 0, 0, 1, 1, -1, -1 };
        static readonly int[] s_Dj = { 0, 0, 1, -1, 1, -1, 1, -1 };

        /// <summary>
        /// Moves every wildfire on, on whole <see cref="WildfireRules.StepSeconds"/>
        /// of the movement clock (other ticks do nothing): rain puts cells out,
        /// cells that burnt their time (or were put out) end as burnt ground,
        /// the rest may catch their neighbours (<paramref name="fuel"/>, the
        /// <paramref name="weather"/>, <paramref name="heightAt"/>'s slope: null
        /// for flat) and set alight the <paramref name="sites"/> they touch;
        /// then each fire calls the engines it needs on <paramref name="dispatcher"/>,
        /// the regional means help once there, and fires with nothing left
        /// burning are out. What happened goes to <paramref name="events"/>, in order.
        /// </summary>
        public void Step(ulong tick, long today, NumberLayer fuel, Func<float, float, float> heightAt, in WildfireWeather weather,
            IReadOnlyList<FireSite> sites, ServiceDispatcher dispatcher, List<WildfireEvent> events)
        {
            ulong period = (ulong)WildfireRules.StepSeconds * SimConstants.TicksPerSecond;
            if (m_Incidents.Count == 0 || tick % period != 0 || fuel == null) return;
            long step = (long)(tick / period);
            SeeGrid(fuel);
            float cell = fuel.CellSize;
            bool rain = weather.RainMmPerHour >= WildfireRules.RainOutMmPerHour;
            float danger = WildfireRules.Clamp(weather.Danger, 0f, 1f);

            Dictionary<long, List<int>> near = SitesNear(fuel, sites);
            var ended = new List<WildfireCell>();
            var caught = new List<(int i, int j, float fuel, int incident)>();
            var caughtKeys = new HashSet<long>();
            var buildings = new List<(int site, int incident, long cell)>();
            var buildingIds = new HashSet<ulong>();

            foreach (WildfireCell c in m_Burning.Values)
            {
                long key = c.Key;
                ulong elapsed = tick > c.StartTick ? (tick - c.StartTick) / SimConstants.TicksPerSecond : 0;
                if (!c.Out && rain && FireRules.Roll(Seed, RainStream, step, (ulong)key) % 10_000 < WildfireRules.RainOutPer10000) c.Out = true;
                if (c.Out || elapsed >= (ulong)c.BurnSeconds)
                {
                    ended.Add(c);
                    continue;
                }

                if (c.FoughtUntil > tick) continue;
                float cx = fuel.CellX(c.I), cz = fuel.CellZ(c.J);
                float hHere = heightAt != null ? heightAt(cx, cz) : 0f;
                for (int n = 0; n < 8; n++)
                {
                    int ni = c.I + s_Di[n], nj = c.J + s_Dj[n];
                    if ((uint)ni >= (uint)fuel.CellsX || (uint)nj >= (uint)fuel.CellsZ) continue;
                    long nk = Key(ni, nj);
                    if (m_Burning.ContainsKey(nk) || caughtKeys.Contains(nk)) continue;
                    float f = FuelAt(fuel, ni, nj, today);
                    if (f < WildfireRules.MinFuel) continue;
                    bool diagonal = n >= 4;
                    float inv = diagonal ? 0.70710678f : 1f;
                    float wind = WildfireRules.WindFactor(s_Di[n] * inv, s_Dj[n] * inv, weather.WindFrom, weather.WindSpeed);
                    float slope = 1f;
                    if (heightAt != null)
                    {
                        float run = diagonal ? cell * 1.41421356f : cell;
                        slope = WildfireRules.SlopeFactor(heightAt(fuel.CellX(ni), fuel.CellZ(nj)) - hHere, run);
                    }

                    int chance = WildfireRules.SpreadChancePer10000(f, danger, wind, slope, diagonal);
                    if (chance <= 0) continue;
                    int roll = FireRules.Roll(Seed, SpreadStream, step, (ulong)key * 0x9E3779B1UL ^ (ulong)nk) % 10_000;
                    if (roll >= chance) continue;
                    caught.Add((ni, nj, f, c.Incident));
                    caughtKeys.Add(nk);
                }

                if (near != null && near.TryGetValue(key, out List<int> touching))
                {
                    int chance = (int)Math.Round(WildfireRules.BuildingCatchPer10000 * Math.Min(1f, c.Fuel * 2f) * Math.Max(0.25f, danger));
                    m_Incidents.TryGetValue(c.Incident, out WildfireIncident own);
                    foreach (int s in touching)
                    {
                        ulong id = sites[s].Id;
                        // Once set alight by this fire, a building is the building fires' (the caller leaves burning ones out of the sites).
                        if (buildingIds.Contains(id) || (own != null && own.Buildings.Contains(id))) continue;
                        int roll = FireRules.Roll(Seed, BuildingStream, step, (ulong)key * 0x9E3779B1UL ^ id) % 10_000;
                        if (roll >= chance) continue;
                        buildings.Add((s, c.Incident, key));
                        buildingIds.Add(id);
                    }
                }
            }

            foreach (WildfireCell c in ended)
            {
                m_Burning.Remove(c.Key);
                ulong elapsed = tick > c.StartTick ? (tick - c.StartTick) / SimConstants.TicksPerSecond : 0;
                float share = c.BurnSeconds > 0 ? Math.Min(1f, (float)elapsed / c.BurnSeconds) : 1f;
                // Ground put out early still burnt: count it burnt from today, with what is left in it then.
                long scarDay = today - (long)Math.Round((1f - Math.Max(share, 0.25f)) * WildfireRules.RegrowDays);
                if (!m_Scars.TryGetValue(c.Key, out long had) || had < scarDay) m_Scars[c.Key] = scarDay;
                Stats.CellsBurnt++;
                if (m_Incidents.TryGetValue(c.Incident, out WildfireIncident inc)) inc.CellsBurnt++;
                events.Add(new WildfireEvent
                {
                    Kind = WildfireEventKind.CellBurnt, Incident = c.Incident, I = c.I, J = c.J, X = fuel.CellX(c.I), Z = fuel.CellZ(c.J),
                    BurntShare = Math.Max(share, 0.25f),
                });
            }

            if (ended.Count > 0) ScarRevision++;

            foreach ((int i, int j, float f, int incident) in caught)
            {
                if (!m_Incidents.TryGetValue(incident, out WildfireIncident inc)) continue;
                Catch(fuel, inc, i, j, f, tick);
                events.Add(new WildfireEvent { Kind = WildfireEventKind.CellCaught, Incident = incident, I = i, J = j, X = fuel.CellX(i), Z = fuel.CellZ(j) });
            }

            foreach ((int s, int incident, long key) in buildings)
            {
                if (!m_Incidents.TryGetValue(incident, out WildfireIncident inc)) continue;
                bool first = !inc.ReachedCity;
                inc.Buildings.Add(sites[s].Id);
                Stats.BuildingsCaught++;
                events.Add(new WildfireEvent
                {
                    Kind = WildfireEventKind.BuildingCaught, Incident = incident, I = KeyI(key), J = KeyJ(key), X = sites[s].X, Z = sites[s].Z, Building = sites[s].Id,
                });
                if (first) events.Add(new WildfireEvent { Kind = WildfireEventKind.ReachedCity, Incident = incident, X = sites[s].X, Z = sites[s].Z, Building = sites[s].Id });
            }

            // The response, fire by fire; then fires with nothing burning are out.
            var outs = new List<WildfireIncident>();
            foreach (WildfireIncident inc in m_Incidents.Values)
            {
                inc.Burning = CountBurning(inc.Id);
                if (inc.Burning == 0)
                {
                    outs.Add(inc);
                    continue;
                }

                Regional(inc, tick, fuel, weather);
                CallEngines(inc, tick, fuel, weather, dispatcher);
            }

            foreach (WildfireIncident inc in outs)
            {
                m_Incidents.Remove(inc.Id);
                inc.EndTick = Math.Max(1UL, tick);
                foreach (WildfireCrew crew in inc.Crews) dispatcher?.Cancel(crew.Job, tick);
                inc.Crews.Clear();
                m_History.Add(inc);
                if (m_History.Count > HistoryLength) m_History.RemoveAt(0);
                Stats.Out++;
                events.Add(new WildfireEvent { Kind = WildfireEventKind.Out, Incident = inc.Id, X = inc.X, Z = inc.Z });
            }
        }

        /// <summary>For each cell, the sites (indices) a fire there can reach; null without sites.</summary>
        Dictionary<long, List<int>> SitesNear(NumberLayer fuel, IReadOnlyList<FireSite> sites)
        {
            if (sites == null || sites.Count == 0 || m_Burning.Count == 0) return null;
            float half = fuel.CellSize * 0.5f;
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            foreach (WildfireCell c in m_Burning.Values)
            {
                float x = fuel.CellX(c.I), z = fuel.CellZ(c.J);
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minZ = Math.Min(minZ, z);
                maxZ = Math.Max(maxZ, z);
            }

            Dictionary<long, List<int>> near = null;
            for (int s = 0; s < sites.Count; s++)
            {
                FireSite site = sites[s];
                float reach = Math.Max(0f, site.Radius) + WildfireRules.BuildingReachMetres + half;
                if (site.X + reach < minX - half || site.X - reach > maxX + half || site.Z + reach < minZ - half || site.Z - reach > maxZ + half) continue;
                fuel.CellOf(site.X - reach, site.Z - reach, out int i0, out int j0);
                fuel.CellOf(site.X + reach, site.Z + reach, out int i1, out int j1);
                for (int j = j0; j <= j1; j++)
                {
                    for (int i = i0; i <= i1; i++)
                    {
                        long k = Key(i, j);
                        if (!m_Burning.TryGetValue(k, out WildfireCell c)) continue;
                        // The gap from the cell's edge to the footprint (a disc of the site's radius).
                        float gap = Math.Max(Math.Abs(c.X - site.X), Math.Abs(c.Z - site.Z)) - half - Math.Max(0f, site.Radius);
                        if (gap > WildfireRules.BuildingReachMetres) continue;
                        near ??= new Dictionary<long, List<int>>();
                        if (!near.TryGetValue(k, out List<int> list)) near[k] = list = new List<int>();
                        list.Add(s);
                    }
                }
            }

            return near;
        }

        /// <summary>How far down the wind a cell is (the head of the fire is furthest); ties go to the lower key.</summary>
        static float Downwind(WildfireCell c, in WildfireWeather weather)
        {
            GreenCover.SinCosDegrees(weather.WindFrom, out float sin, out float cos);
            return -(c.X * sin + c.Z * cos);
        }

        /// <summary>The cell at the head of a fire not already held by a crew (nor near one sent), or null.</summary>
        WildfireCell Head(WildfireIncident inc, ulong tick, NumberLayer fuel, in WildfireWeather weather, bool awayFromCrews)
        {
            WildfireCell best = null;
            float bestScore = float.MinValue;
            float r2 = WildfireRules.FightRadiusMetres * WildfireRules.FightRadiusMetres;
            foreach (WildfireCell c in m_Burning.Values)
            {
                if (c.Incident != inc.Id || c.Out || c.FoughtUntil > tick) continue;
                if (awayFromCrews)
                {
                    bool covered = false;
                    foreach (WildfireCrew crew in inc.Crews)
                    {
                        float dx = c.X - crew.X, dz = c.Z - crew.Z;
                        if (dx * dx + dz * dz <= r2)
                        {
                            covered = true;
                            break;
                        }
                    }

                    if (covered) continue;
                }

                float score = Downwind(c, weather);
                if (best == null || score > bestScore)
                {
                    best = c;
                    bestScore = score;
                }
            }

            return best;
        }

        /// <summary>Once there, the regional means put out cells at the head each step.</summary>
        void Regional(WildfireIncident inc, ulong tick, NumberLayer fuel, in WildfireWeather weather)
        {
            if (tick < inc.StartTick + (ulong)WildfireRules.RegionalResponseSeconds * SimConstants.TicksPerSecond) return;
            for (int k = 0; k < WildfireRules.RegionalCellsPerStep; k++)
            {
                WildfireCell head = Head(inc, tick, fuel, weather, false);
                if (head == null) return;
                head.Out = true;
                inc.RegionalCells++;
                Stats.RegionalCells++;
            }
        }

        /// <summary>Calls engines to the head of the fire until it has as many as its size wants.</summary>
        void CallEngines(WildfireIncident inc, ulong tick, NumberLayer fuel, in WildfireWeather weather, ServiceDispatcher dispatcher)
        {
            if (dispatcher == null || tick < inc.NoFleetUntil) return;
            int wanted = WildfireRules.EnginesFor(inc.Burning);
            if (inc.Crews.Count >= wanted) return;
            if (!dispatcher.HasFleet(FireRules.Category))
            {
                inc.NoFleetUntil = tick + (ulong)WildfireRules.NoFleetRetrySeconds * SimConstants.TicksPerSecond;
                return;
            }

            while (inc.Crews.Count < wanted)
            {
                WildfireCell head = Head(inc, tick, fuel, weather, true);
                if (head == null) return;
                // Answered at the dispatcher's next update, never at once.
                long job = dispatcher.Call(new ServiceCall
                {
                    Category = FireRules.Category, Kind = WildfireRules.Kind, X = head.X, Z = head.Z, Emergency = true,
                    ServiceSeconds = WildfireRules.FightSeconds, Target = inc.Id,
                    ExpiresAfterTicks = (ulong)WildfireRules.CallExpirySeconds * SimConstants.TicksPerSecond,
                }, tick);
                inc.Crews.Add(new WildfireCrew { Job = job, X = head.X, Z = head.Z });
            }
        }

        // ---------- The fire engines' call handler ----------

        WildfireIncident IncidentOf(ServiceJob job, out int crew)
        {
            crew = -1;
            if (!m_Incidents.TryGetValue((int)job.Call.Target, out WildfireIncident inc)) return null;
            for (int k = 0; k < inc.Crews.Count; k++)
            {
                if (inc.Crews[k].Job == job.Id)
                {
                    crew = k;
                    return inc;
                }
            }

            return null;
        }

        /// <summary>The burning cells of a fire within the crew's reach of a point.</summary>
        IEnumerable<WildfireCell> CellsNear(int incident, float x, float z)
        {
            float r2 = WildfireRules.FightRadiusMetres * WildfireRules.FightRadiusMetres;
            foreach (WildfireCell c in m_Burning.Values)
            {
                if (c.Incident != incident || c.Out) continue;
                float dx = c.X - x, dz = c.Z - z;
                if (dx * dx + dz * dz <= r2) yield return c;
            }
        }

        /// <summary>The engine is there: its crew holds the cells round it (they stop spreading) for the call's service time.</summary>
        public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            WildfireIncident inc = IncidentOf(job, out _);
            if (inc == null) return;
            int seconds = job.Call.ServiceSeconds > 0 ? job.Call.ServiceSeconds : WildfireRules.FightSeconds;
            ulong until = tick + (ulong)seconds * SimConstants.TicksPerSecond + 1;
            foreach (WildfireCell c in CellsNear(inc.Id, job.Call.X, job.Call.Z)) c.FoughtUntil = Math.Max(c.FoughtUntil, until);
        }

        /// <summary>The crew is done: the cells round it are out, and it is free for another call.</summary>
        public override void Completed(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            WildfireIncident inc = IncidentOf(job, out int crew);
            if (inc == null) return;
            foreach (WildfireCell c in CellsNear(inc.Id, job.Call.X, job.Call.Z))
            {
                c.Out = true;
                Stats.CellsFought++;
            }

            inc.Crews.RemoveAt(crew);
        }

        /// <summary>No engine came (none in the city, none free in time, called off): the call is dropped; the fire asks again.</summary>
        public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick)
        {
            WildfireIncident inc = IncidentOf(job, out int crew);
            if (inc == null) return;
            inc.Crews.RemoveAt(crew);
            if (why == ServiceJobEnd.NoFleet) inc.NoFleetUntil = tick + (ulong)WildfireRules.NoFleetRetrySeconds * SimConstants.TicksPerSecond;
        }

        // ---------- Burnt ground ----------

        /// <summary>A day: burnt ground that has grown back fully is forgotten. Returns whether any was.</summary>
        public bool Regrow(long today)
        {
            List<long> done = null;
            foreach (KeyValuePair<long, long> s in m_Scars)
            {
                if (today - s.Value >= WildfireRules.RegrowDays) (done ??= new List<long>()).Add(s.Key);
            }

            if (done == null) return false;
            foreach (long k in done) m_Scars.Remove(k);
            ScarRevision++;
            return true;
        }

        /// <summary>
        /// Paints a display layer of the fuel layer's cells: 1 where it burns,
        /// and burnt ground at half the share of its fuel still missing.
        /// </summary>
        public void Paint(NumberLayer display, long today)
        {
            if (display == null) return;
            display.Clear();
            foreach (KeyValuePair<long, long> s in m_Scars)
            {
                display.Set(KeyI(s.Key), KeyJ(s.Key), 0.5f * (1f - WildfireRules.FuelLeftAfter(today - s.Value)));
            }

            foreach (WildfireCell c in m_Burning.Values) display.Set(c.I, c.J, 1f);
            display.Flush();
        }

        // ---------- Saves ----------

        /// <summary>The totals, the next id, every fire (burning, then the last out), every burning cell and every patch of burnt ground, in key order.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Stats.Started);
            w.Write(Stats.Out);
            w.Write(Stats.CellsBurnt);
            w.Write(Stats.BuildingsCaught);
            w.Write(Stats.CellsFought);
            w.Write(Stats.RegionalCells);
            w.Write(m_NextIncident);
            w.Write(m_Incidents.Count);
            foreach (WildfireIncident inc in m_Incidents.Values) WriteIncident(w, inc);
            w.Write(m_History.Count);
            foreach (WildfireIncident inc in m_History) WriteIncident(w, inc);
            w.Write(m_Burning.Count);
            foreach (WildfireCell c in m_Burning.Values)
            {
                w.Write(c.I);
                w.Write(c.J);
                w.Write(c.X);
                w.Write(c.Z);
                w.Write(c.Incident);
                w.Write(c.StartTick);
                w.Write(c.BurnSeconds);
                w.Write(c.Fuel);
                w.Write(c.FoughtUntil);
                w.Write(c.Out);
            }

            w.Write(m_Scars.Count);
            foreach (KeyValuePair<long, long> s in m_Scars)
            {
                w.Write(s.Key);
                w.Write(s.Value);
            }
        }

        static void WriteIncident(BinaryWriter w, WildfireIncident inc)
        {
            w.Write(inc.Id);
            w.Write(inc.DisasterId);
            w.Write(inc.X);
            w.Write(inc.Z);
            w.Write(inc.StartTick);
            w.Write(inc.EndTick);
            w.Write(inc.CellsBurnt);
            w.Write(inc.CellHectares);
            w.Write(inc.MinX);
            w.Write(inc.MinZ);
            w.Write(inc.MaxX);
            w.Write(inc.MaxZ);
            w.Write(inc.NoFleetUntil);
            w.Write(inc.RegionalCells);
            w.Write(inc.Buildings.Count);
            foreach (ulong b in inc.Buildings) w.Write(b);
            w.Write(inc.Crews.Count);
            foreach (WildfireCrew c in inc.Crews)
            {
                w.Write(c.Job);
                w.Write(c.X);
                w.Write(c.Z);
            }
        }

        static WildfireIncident ReadIncident(BinaryReader r)
        {
            var inc = new WildfireIncident
            {
                Id = r.ReadInt32(), DisasterId = r.ReadInt32(), X = r.ReadSingle(), Z = r.ReadSingle(), StartTick = r.ReadUInt64(), EndTick = r.ReadUInt64(),
                CellsBurnt = r.ReadInt32(), CellHectares = r.ReadSingle(), MinX = r.ReadSingle(), MinZ = r.ReadSingle(), MaxX = r.ReadSingle(), MaxZ = r.ReadSingle(),
                NoFleetUntil = r.ReadUInt64(), RegionalCells = r.ReadInt32(),
            };
            int buildings = r.ReadInt32();
            for (int k = 0; k < buildings; k++) inc.Buildings.Add(r.ReadUInt64());
            int crews = r.ReadInt32();
            for (int k = 0; k < crews; k++) inc.Crews.Add(new WildfireCrew { Job = r.ReadInt64(), X = r.ReadSingle(), Z = r.ReadSingle() });
            return inc;
        }

        public void Read(BinaryReader r, int version)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"wildfires: unknown layout {version}");
            Clear();
            Stats = new WildfireStats
            {
                Started = r.ReadInt32(), Out = r.ReadInt32(), CellsBurnt = r.ReadInt32(), BuildingsCaught = r.ReadInt32(),
                CellsFought = r.ReadInt32(), RegionalCells = r.ReadInt32(),
            };
            m_NextIncident = Math.Max(1, r.ReadInt32());
            int active = r.ReadInt32();
            for (int k = 0; k < active; k++)
            {
                WildfireIncident inc = ReadIncident(r);
                m_Incidents[inc.Id] = inc;
            }

            int history = r.ReadInt32();
            for (int k = 0; k < history; k++) m_History.Add(ReadIncident(r));
            int cells = r.ReadInt32();
            for (int k = 0; k < cells; k++)
            {
                var c = new WildfireCell
                {
                    I = r.ReadInt32(), J = r.ReadInt32(), X = r.ReadSingle(), Z = r.ReadSingle(), Incident = r.ReadInt32(), StartTick = r.ReadUInt64(), BurnSeconds = r.ReadInt32(),
                    Fuel = r.ReadSingle(), FoughtUntil = r.ReadUInt64(), Out = r.ReadBoolean(),
                };
                m_Burning[c.Key] = c;
            }

            int scars = r.ReadInt32();
            for (int k = 0; k < scars; k++)
            {
                long key = r.ReadInt64();
                m_Scars[key] = r.ReadInt64();
            }

            foreach (WildfireIncident inc in m_Incidents.Values) inc.Burning = CountBurning(inc.Id);
            ScarRevision++;
        }
    }
}
