using System;
using System.Collections.Generic;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// What the ground says about digging below the water table and pumping
    /// it down (issue #234): how much water pours into an excavation and how
    /// far soft ground sinks when the table under it is lowered. The geology
    /// answers it (<see cref="GeologySettlement"/>); without geology
    /// <see cref="StandInSettlement"/> does.
    /// </summary>
    public interface ISettlementGeology
    {
        /// <summary>
        /// How far the ground here sinks, once fully consolidated, for each
        /// metre the water table under it is lowered, micrometres. Peat and soft
        /// clay sink a lot; sand a little; rock not at all.
        /// </summary>
        long SettlementUmPerM(float x, float z);

        /// <summary>How long the ground takes to sink most of the way (time constant), seconds: weeks in sand, a year in clay.</summary>
        long ConsolidationSeconds(float x, float z);

        /// <summary>How easily water flows through the ground between two elevations (metres), millimetres a day.</summary>
        int ConductivityMmPerDay(float x, float z, float topY, float bottomY);
    }

    /// <summary>
    /// The settlement side of the stand-in groundwater (<see cref="StandInGroundwater"/>):
    /// one uniform sandy aquifer, 9 mm of settlement per metre of drawdown,
    /// a fortnight to consolidate, 10 m a day of conductivity.
    /// </summary>
    public sealed class StandInSettlement : ISettlementGeology
    {
        public long UmPerM = 9_000;
        public long Seconds = 14L * 86_400;
        public int Conductivity = 10_000;

        public long SettlementUmPerM(float x, float z) => UmPerM;
        public long ConsolidationSeconds(float x, float z) => Seconds;
        public int ConductivityMmPerDay(float x, float z, float topY, float bottomY) => Conductivity;
    }

    /// <summary>
    /// Settlement and inflow read from the map's geology: the layers between
    /// the natural water table and <see cref="CompressibleDepth"/> below the
    /// ground, each sinking by its material's <see cref="CompressionUmPerMPerM"/>.
    /// </summary>
    public sealed class GeologySettlement : ISettlementGeology
    {
        /// <summary>Layers deeper than this below the ground are not counted, metres.</summary>
        public const float CompressibleDepth = 30f;

        public readonly GeologyModel Model;

        GroundColumn m_Last;
        float m_LastX = float.NaN, m_LastZ = float.NaN;

        public GeologySettlement(GeologyModel model)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
        }

        GroundColumn Column(float x, float z)
        {
            if (m_Last == null || x != m_LastX || z != m_LastZ)
            {
                m_Last = Model.ColumnAt(x, z);
                m_LastX = x;
                m_LastZ = z;
            }

            return m_Last;
        }

        /// <summary>
        /// Settlement of one metre of a layer for each metre of drawdown,
        /// micrometres (one metre of drawdown adds about 10 kPa of effective
        /// stress; times the layer's compressibility). Peat 15 mm, soft clay
        /// 5 mm, silt 3 mm, made ground 2 mm, sand 0.3 mm; rock nothing.
        /// </summary>
        public static int CompressionUmPerMPerM(GroundMaterial m) => m switch
        {
            GroundMaterial.Peat => 15_000,
            GroundMaterial.Clay => 5_000,
            GroundMaterial.Silt => 3_000,
            GroundMaterial.MadeGround => 2_000,
            GroundMaterial.Topsoil => 2_000,
            GroundMaterial.Till => 500,
            GroundMaterial.Sand => 300,
            GroundMaterial.Marl => 300,
            GroundMaterial.Chalk => 200,
            GroundMaterial.Mudstone => 200,
            GroundMaterial.Gravel => 100,
            _ => 0,
        };

        /// <summary>
        /// Settlement per metre of drawdown of a column, micrometres, and the
        /// time it takes: a week where only free-draining layers sink, a year
        /// where it is all fine-grained (clay, peat, silt).
        /// </summary>
        public static long Compressibility(GroundColumn column, out long consolidationSeconds)
        {
            float top = Math.Min(column.SurfaceY, column.WaterTableY);
            float bottom = column.SurfaceY - CompressibleDepth;
            double total = 0, slow = 0;
            foreach (Stratum s in column.Strata)
            {
                float a = Math.Min(s.TopY, top);
                float b = Math.Max(s.BottomY, bottom);
                if (a <= b) continue;
                double part = (a - b) * (double)CompressionUmPerMPerM(s.Material);
                total += part;
                if (s.Props.ConductivityMmPerDay <= 100) slow += part;
            }

            consolidationSeconds = GroundwaterWorks.FastConsolidationSeconds
                + (long)((GroundwaterWorks.SlowConsolidationSeconds - GroundwaterWorks.FastConsolidationSeconds) * (total > 0 ? slow / total : 0));
            return (long)Math.Round(total);
        }

        /// <summary>Thickness-weighted conductivity of the layers between two elevations (at least one metre), millimetres a day.</summary>
        public static int Conductivity(GroundColumn column, float topY, float bottomY)
        {
            if (topY - bottomY < 1f) bottomY = topY - 1f;
            double total = 0, thick = 0;
            foreach (Stratum s in column.Strata)
            {
                float a = Math.Min(s.TopY, topY);
                float b = Math.Max(s.BottomY, bottomY);
                if (a <= b) continue;
                total += (a - b) * (double)s.Props.ConductivityMmPerDay;
                thick += a - b;
            }

            return thick > 0 ? (int)Math.Round(total / thick) : 0;
        }

        public long SettlementUmPerM(float x, float z) => Compressibility(Column(x, z), out _);

        public long ConsolidationSeconds(float x, float z)
        {
            Compressibility(Column(x, z), out long seconds);
            return seconds;
        }

        public int ConductivityMmPerDay(float x, float z, float topY, float bottomY) => Conductivity(Column(x, z), topY, bottomY);
    }

    /// <summary>How badly the ground has sunk under a place (<see cref="GroundwaterWorks.ClassOf"/>).</summary>
    public enum SettlementClass : byte
    {
        None = 0,
        /// <summary>10 to 25 mm: measurable, harmless.</summary>
        Settling = 1,
        /// <summary>25 to 50 mm: hairline cracks in walls and paving.</summary>
        Slight = 2,
        /// <summary>50 to 100 mm: cracked walls, sticking doors, broken kerbs and pipes.</summary>
        Moderate = 3,
        /// <summary>100 mm or more: structural damage, roads need rebuilding.</summary>
        Severe = 4,
    }

    /// <summary>What happens to an underground work in wet ground.</summary>
    public enum WorksWaterState : byte
    {
        /// <summary>Above the water table.</summary>
        Dry = 0,
        /// <summary>Being dug below the table: pumped dry while it is built.</summary>
        Dewatering = 1,
        /// <summary>Finished below the table, its sump pumps keeping it dry.</summary>
        Drained = 2,
        /// <summary>Below the table with no pumping: water seeping in.</summary>
        Seeping = 3,
        /// <summary>Flooded: water standing in it.</summary>
        Flooded = 4,
    }

    /// <summary>One underground work as the simulation sees it this step (<see cref="GroundwaterWorks.Pump"/>).</summary>
    public struct WorksSite
    {
        /// <summary>Stable over saves and the same on every machine (a building's plot key, or the work's place and depth).</summary>
        public ulong Key;
        public UndergroundKind Kind;
        public float X, Z;

        /// <summary>Bottom of the dig, absolute elevation, metres.</summary>
        public float BottomY;

        public float AreaM2;
        public float PerimeterM;

        /// <summary>Still being built: dug open and pumped dry while it is, for this many seconds more (0 when finished).</summary>
        public long BuildSecondsLeft;

        /// <summary>Its pumps have power (and someone to run them).</summary>
        public bool Powered;
    }

    /// <summary>Something worth telling the player (<see cref="GroundwaterWorks.Events"/>).</summary>
    public readonly struct WorksEvent
    {
        public readonly WorksEventKind Kind;
        public readonly float X, Z;
        public readonly ulong Key;

        public WorksEvent(WorksEventKind kind, float x, float z, ulong key)
        {
            Kind = kind;
            X = x;
            Z = z;
            Key = key;
        }
    }

    public enum WorksEventKind : byte
    {
        /// <summary>A dig below the water table started pumping.</summary>
        DewateringStarted,
        /// <summary>Water stands in a basement or underground work.</summary>
        Flooded,
        /// <summary>A flooded work is dry again.</summary>
        Dried,
        /// <summary>The ground under a place sank past a damage class (<see cref="SettlementClass.Slight"/> or worse).</summary>
        SettlementDamage,
    }

    /// <summary>
    /// Digging below the water table, and what it does (issue #234):
    /// <list type="bullet">
    /// <item><b>Dewatering.</b> A dig below the table is pumped dry while it is
    /// built. Water pours in through its sides in proportion to the ground's
    /// conductivity, the wet depth and the perimeter
    /// (<see cref="InflowMlPerS"/>); the pumping goes into the
    /// <see cref="GroundwaterField"/> as a well would, lowering the table
    /// around. Where open pumping would be hopeless (deep in sand or gravel)
    /// the dig is boxed in a diaphragm wall that cuts the inflow
    /// (<see cref="NeedsCutOffWall"/>); bored tunnels are lined and count as walled.
    /// The money and the days are already in the price of wet digging
    /// (<see cref="Excavation.GroundFactorBp"/>, <see cref="Groundworks"/>).</item>
    /// <item><b>Drained works.</b> A work finished below the table keeps sump
    /// pumps for what still seeps in (<see cref="SeepagePermille"/> of the
    /// open inflow); they keep lowering the table a little. Works finished
    /// in dry ground have none.</item>
    /// <item><b>Flooding.</b> When the pumps stop (no power) or the table
    /// rises above a work that has none (rain, or the table recovering after
    /// nearby pumping stops), water seeps in and stands; past
    /// <see cref="FloodedMm"/> the work is flooded, until it is pumped or
    /// drains out.</item>
    /// <item><b>Settlement.</b> Wherever the table is lowered (by these works or
    /// by wells), the ground over soft layers consolidates and sinks:
    /// <see cref="ISettlementGeology.SettlementUmPerM"/> for each metre of the
    /// deepest drawdown so far (it does not come back when the table rises),
    /// approached over the ground's consolidation time. Buildings and streets
    /// on sunken ground are damaged by <see cref="ClassOf"/>.</item>
    /// </list>
    /// Kept sparse on the groundwater field's cells, in integers, stepped in
    /// key and cell order, so every machine agrees. Saved by the simulation.
    /// </summary>
    public sealed class GroundwaterWorks
    {
        /// <summary>Consolidation time of free-draining ground (sand, gravel), seconds.</summary>
        public const long FastConsolidationSeconds = 7L * 86_400;

        /// <summary>Consolidation time of fine-grained ground (clay, peat, silt), seconds.</summary>
        public const long SlowConsolidationSeconds = 365L * 86_400;

        /// <summary>Share of the open inflow a finished, sealed work still lets in, thousandths.</summary>
        public const int SeepagePermille = 100;

        /// <summary>Share of the inflow a diaphragm wall (or a tunnel's lining) lets through, thousandths.</summary>
        public const int CutOffPermille = 100;

        /// <summary>Most one site pumps, mL/s (a big dewatering scheme).</summary>
        public const long MaxInflowMlPerS = 300_000;

        /// <summary>Water standing in a work past which it counts as flooded, millimetres.</summary>
        public const long FloodedMm = 300;

        /// <summary>Below this a flooded work counts as dry again, millimetres.</summary>
        public const long DriedMm = 50;

        /// <summary>How fast pumps empty a flooded work, millimetres an hour.</summary>
        public const long PumpOutMmPerHour = 200;

        /// <summary>How fast standing water drains away once the table is below the work, millimetres a day.</summary>
        public const long DrainAwayMmPerDay = 100;

        /// <summary>How long a work other than a building is dug open (works without a construction site of their own), seconds.</summary>
        public const long DefaultDigSeconds = 90L * 86_400;

        /// <summary>Settlement below this is not stored, micrometres (1 mm).</summary>
        public const long StoreUm = 1_000;

        sealed class Cell
        {
            public long MaxDrawdownMm;
            public long TargetUm;
            public long SettlementUm;
            public long ConsolidationSeconds;
        }

        sealed class Site
        {
            public bool HasPumps;
            public bool Flooded;
            public long WaterMm;
            public long DigSecondsLeft;
            public WorksWaterState State;
            public float X, Z;
        }

        readonly SortedDictionary<int, Cell> m_Cells = new SortedDictionary<int, Cell>();
        readonly SortedDictionary<ulong, Site> m_Sites = new SortedDictionary<ulong, Site>();
        readonly Dictionary<int, (long um, long seconds)> m_Soft = new Dictionary<int, (long, long)>();
        readonly List<WorksEvent> m_Events = new List<WorksEvent>();

        /// <summary>
        /// False until the first <see cref="Pump"/>: works already standing then
        /// (an old save, an imported city) are taken as finished, not dug anew.
        /// </summary>
        bool m_Started;

        /// <summary>The grid the settlement is kept on (the groundwater field's).</summary>
        public int Width { get; private set; }
        public int Height { get; private set; }
        public int CellSizeM { get; private set; }

        /// <summary>Changes after every step, so views know to refresh.</summary>
        public uint Revision { get; private set; }

        /// <summary>What happened in the last <see cref="Pump"/> and <see cref="Settle"/>, in order.</summary>
        public IReadOnlyList<WorksEvent> Events => m_Events;

        /// <summary>Cells where the ground has sunk at least a millimetre.</summary>
        public int SettledCells => m_Cells.Count;

        /// <summary>Works this one tracks (below the table now, or with water or pumps).</summary>
        public int TrackedSites => m_Sites.Count;

        /// <summary>Water pumped out of the ground by all works in the last <see cref="Pump"/>, mL/s.</summary>
        public long PumpedMlPerS { get; private set; }

        public GroundwaterWorks(GroundwaterField field)
        {
            Bind(field);
        }

        void Bind(GroundwaterField field)
        {
            Width = field?.Width ?? 0;
            Height = field?.Height ?? 0;
            CellSizeM = field?.CellSizeM ?? 0;
        }

        /// <summary>The geology changed (scenario editor): read the soft ground again; what already sank stays.</summary>
        public void GeologyChanged() => m_Soft.Clear();

        // ------------------------------------------------------------------ rules

        /// <summary>
        /// Water pouring into an open dig through its sides, mL/s: the ground's
        /// conductivity times the wet depth times the perimeter, at a gradient
        /// of one half. A 20 m square basement 2 m into sand takes about 9 L/s;
        /// in clay, almost nothing.
        /// </summary>
        public static long InflowMlPerS(long wetDepthMm, float perimeterM, int conductivityMmPerDay, bool cutOffWall)
        {
            if (wetDepthMm <= 0 || perimeterM <= 0f || conductivityMmPerDay <= 0)
            {
                return 0;
            }

            // K [mm/day] × H [mm] × P [m] / 2 in mL/s: 1e6 mL/m³ / (86 400 000 mm·s/day·m × 1000 mm/m × 2).
            long q = (long)conductivityMmPerDay * Math.Min(wetDepthMm, 1_000_000L) * Math.Max(1L, (long)Math.Round(perimeterM)) / 172_800;
            if (cutOffWall)
            {
                q = q * CutOffPermille / 1000;
            }

            return Math.Min(MaxInflowMlPerS, q);
        }

        /// <summary>
        /// True when a dig this far below the table in ground this permeable is
        /// built inside a diaphragm wall: more than 3 m into sand, gravel or
        /// fissured rock (1 m a day or more), where open pumping would draw the
        /// whole district down.
        /// </summary>
        public static bool NeedsCutOffWall(long wetDepthMm, int conductivityMmPerDay) =>
            wetDepthMm > 3_000 && conductivityMmPerDay >= 1_000;

        /// <summary>The damage class of so much settlement, micrometres.</summary>
        public static SettlementClass ClassOf(long settlementUm) =>
            settlementUm >= 100_000 ? SettlementClass.Severe
            : settlementUm >= 50_000 ? SettlementClass.Moderate
            : settlementUm >= 25_000 ? SettlementClass.Slight
            : settlementUm >= 10_000 ? SettlementClass.Settling
            : SettlementClass.None;

        // ------------------------------------------------------------------ queries

        /// <summary>How far the ground in a cell of the groundwater field has sunk, micrometres.</summary>
        public long SettlementUm(int cell) => m_Cells.TryGetValue(cell, out Cell c) ? c.SettlementUm : 0;

        /// <summary>What it will sink to in the end at the deepest drawdown so far, micrometres.</summary>
        public long FinalSettlementUm(int cell) => m_Cells.TryGetValue(cell, out Cell c) ? c.TargetUm : 0;

        public SettlementClass ClassAt(int cell) => ClassOf(SettlementUm(cell));

        /// <summary>The cells that have sunk, in order.</summary>
        public IEnumerable<int> SettledCellIndices => m_Cells.Keys;

        /// <summary>What is happening to a work's water, or <see cref="WorksWaterState.Dry"/> when it is not tracked.</summary>
        public WorksWaterState StateOf(ulong key) => m_Sites.TryGetValue(key, out Site s) ? s.State : WorksWaterState.Dry;

        /// <summary>Water standing in a work, millimetres.</summary>
        public long WaterMm(ulong key) => m_Sites.TryGetValue(key, out Site s) ? s.WaterMm : 0;

        /// <summary>A key for a work that has none of its own: its kind, place to the decimetre and bottom to the centimetre.</summary>
        public static ulong KeyOf(UndergroundKind kind, float x, float z, float bottomY)
        {
            unchecked
            {
                ulong h = 1469598103934665603UL;
                h = (h ^ (ulong)kind) * 1099511628211UL;
                h = (h ^ (ulong)(long)Math.Round(x * 10.0)) * 1099511628211UL;
                h = (h ^ (ulong)(long)Math.Round(z * 10.0)) * 1099511628211UL;
                h = (h ^ (ulong)(long)Math.Round(bottomY * 100.0)) * 1099511628211UL;
                return h | 1UL << 63;   // apart from plot keys, which a building uses
            }
        }

        // ------------------------------------------------------------------ stepping

        /// <summary>
        /// Moves the works on by <paramref name="seconds"/>: works dug below the
        /// table are pumped dry (their pumping is added to <paramref name="pumping"/>,
        /// for the groundwater step that follows), finished ones seep and are
        /// pumped or flood. Works no longer in <paramref name="sites"/> are forgotten.
        /// Clears <see cref="Events"/> and adds this step's.
        /// </summary>
        public void Pump(long seconds, GroundwaterField field, ISettlementGeology geology, IReadOnlyList<WorksSite> sites, List<GroundwaterFlux> pumping)
        {
            m_Events.Clear();
            PumpedMlPerS = 0;
            if (field == null || geology == null)
            {
                return;
            }

            if (field.Width != Width || field.Height != Height || field.CellSizeM != CellSizeM)
            {
                Reset(field);
            }

            seconds = Math.Max(0, seconds);
            bool first = !m_Started;
            m_Started = true;

            // In key order, so every machine pumps (and reports) alike; the same key twice counts once.
            var ordered = new SortedDictionary<ulong, WorksSite>();
            if (sites != null)
            {
                foreach (WorksSite s in sites)
                {
                    // Two works with one key (an old building and its replacement on one plot): the deeper, whatever the order given.
                    if (!ordered.TryGetValue(s.Key, out WorksSite had) || s.BottomY < had.BottomY
                        || (s.BottomY == had.BottomY && (s.BuildSecondsLeft > had.BuildSecondsLeft
                            || (s.BuildSecondsLeft == had.BuildSecondsLeft && s.Powered && !had.Powered))))
                    {
                        ordered[s.Key] = s;
                    }
                }
            }

            List<ulong> gone = null;
            foreach (ulong key in m_Sites.Keys)
            {
                if (!ordered.ContainsKey(key)) (gone ??= new List<ulong>()).Add(key);
            }

            if (gone != null)
            {
                foreach (ulong key in gone) m_Sites.Remove(key);
            }

            var tables = new Dictionary<int, long>();   // the table once per cell: a city has many buildings to a cell
            foreach (KeyValuePair<ulong, WorksSite> kv in ordered)
            {
                WorksSite w = kv.Value;
                int cell = field.CellOf(w.X, w.Z);
                if (!tables.TryGetValue(cell, out long table))
                {
                    table = field.TableMm(cell);
                    tables[cell] = table;
                }

                long bottom = (long)Math.Round(w.BottomY * 1000.0);
                long wet = table - bottom;
                m_Sites.TryGetValue(kv.Key, out Site site);

                // Buildings are many: tracked only while wet, holding water or pumps (their construction
                // site says when they are new). Other works are few and appear finished, so they are all
                // tracked, to tell a new one from an old one the table rose around.
                if (wet <= 0 && w.Kind == UndergroundKind.Foundation && (site == null || (site.WaterMm <= 0 && !site.HasPumps)))
                {
                    if (site != null) m_Sites.Remove(kv.Key);
                    continue;
                }

                if (site == null)
                {
                    site = new Site { X = w.X, Z = w.Z };
                    m_Sites[kv.Key] = site;
                    bool isNew = !first && (w.BuildSecondsLeft > 0 || w.Kind != UndergroundKind.Foundation);
                    if (wet > 0)
                    {
                        // A new dig is pumped dry and keeps its pumps; works already standing on the first step
                        // (an old save, an imported city) are taken as built that way. A finished building the
                        // table has just risen around was built dry: it has none.
                        site.HasPumps = first || isNew;
                        site.DigSecondsLeft = !isNew ? 0 : w.BuildSecondsLeft > 0 ? w.BuildSecondsLeft : DefaultDigSeconds;
                        if (site.DigSecondsLeft > 0)
                        {
                            m_Events.Add(new WorksEvent(WorksEventKind.DewateringStarted, w.X, w.Z, kv.Key));
                        }
                    }
                }

                site.X = w.X;
                site.Z = w.Z;
                if (w.BuildSecondsLeft > 0)
                {
                    site.DigSecondsLeft = Math.Max(site.DigSecondsLeft, w.BuildSecondsLeft);
                }

                long flow = 0;
                if (wet > 0)
                {
                    int k = geology.ConductivityMmPerDay(w.X, w.Z, table / 1000f, w.BottomY);
                    bool walled = w.Kind == UndergroundKind.Tunnel || NeedsCutOffWall(wet, k);
                    long open = InflowMlPerS(wet, w.PerimeterM, k, walled);
                    if (site.DigSecondsLeft > 0)
                    {
                        // Dug open: pumped dry whatever the power (the contractor's own pumps).
                        flow = open;
                        site.HasPumps = true;
                        site.WaterMm = 0;
                        site.State = WorksWaterState.Dewatering;
                        Pumped(pumping, w, flow);
                    }
                    else
                    {
                        long seep = open * SeepagePermille / 1000;
                        if (site.HasPumps && w.Powered)
                        {
                            // Sump pumps take what seeps in and empty what stands.
                            Pumped(pumping, w, seep);
                            site.WaterMm = Math.Max(0, site.WaterMm - PumpOutMmPerHour * seconds / 3600);
                            site.State = site.WaterMm > 0 ? WorksWaterState.Flooded : WorksWaterState.Drained;
                        }
                        else
                        {
                            // Litres per m² are millimetres; water rises no higher than the table outside.
                            long area = Math.Max(1L, (long)Math.Round(w.AreaM2));
                            long rise = seep * seconds / 1000 / area;
                            if (site.WaterMm < wet) site.WaterMm = Math.Min(wet, site.WaterMm + rise);
                            site.State = WorksWaterState.Seeping;
                        }
                    }
                }
                else
                {
                    // Above the table again: what stands drains away (or is pumped out).
                    long drop = site.HasPumps && w.Powered ? PumpOutMmPerHour * seconds / 3600 : DrainAwayMmPerDay * seconds / 86_400;
                    site.WaterMm = Math.Max(0, site.WaterMm - drop);
                    site.State = WorksWaterState.Dry;
                }

                site.DigSecondsLeft = Math.Max(0, site.DigSecondsLeft - seconds);

                if (!site.Flooded && site.WaterMm >= FloodedMm)
                {
                    site.Flooded = true;
                    m_Events.Add(new WorksEvent(WorksEventKind.Flooded, w.X, w.Z, kv.Key));
                }
                else if (site.Flooded && site.WaterMm < DriedMm)
                {
                    site.Flooded = false;
                    m_Events.Add(new WorksEvent(WorksEventKind.Dried, w.X, w.Z, kv.Key));
                }

                if (site.Flooded)
                {
                    site.State = WorksWaterState.Flooded;
                }
            }

            Revision++;

            void Pumped(List<GroundwaterFlux> into, in WorksSite w, long mlPerS)
            {
                if (mlPerS <= 0) return;
                PumpedMlPerS += mlPerS;
                into?.Add(new GroundwaterFlux(w.X, w.Z, mlPerS));
            }
        }

        /// <summary>
        /// Moves the settlement on by <paramref name="seconds"/>, after the
        /// groundwater has been stepped: every cell the table was lowered in
        /// remembers its deepest drawdown, and the ground there sinks towards
        /// what that drawdown gives on its soft layers. Adds an event for each
        /// cell that sinks into a worse damage class (slight or worse).
        /// </summary>
        public void Settle(long seconds, GroundwaterField field, ISettlementGeology geology)
        {
            if (field == null || geology == null || seconds <= 0)
            {
                return;
            }

            if (field.Width != Width || field.Height != Height || field.CellSizeM != CellSizeM)
            {
                Reset(field);
            }

            if (field.ActiveTiles > 0)
            {
                foreach (int cell in field.ChangedCells)
                {
                    long drawdown = -field.ChangeMm(cell);
                    if (drawdown <= 0) continue;
                    m_Cells.TryGetValue(cell, out Cell c);
                    if (c != null && drawdown <= c.MaxDrawdownMm) continue;

                    (long umPerM, long consolidation) = Soft(cell, field, geology);
                    if (umPerM <= 0) continue;
                    long target = umPerM * drawdown / 1000;
                    if (c == null)
                    {
                        if (target < StoreUm) continue;
                        c = new Cell();
                        m_Cells[cell] = c;
                    }

                    c.MaxDrawdownMm = drawdown;
                    c.TargetUm = Math.Max(c.TargetUm, target);
                    c.ConsolidationSeconds = Math.Max(1, consolidation);
                }
            }

            foreach (KeyValuePair<int, Cell> kv in m_Cells)
            {
                Cell c = kv.Value;
                long gap = c.TargetUm - c.SettlementUm;
                if (gap <= 0) continue;
                SettlementClass before = ClassOf(c.SettlementUm);
                long step = gap * Math.Min(seconds, c.ConsolidationSeconds) / c.ConsolidationSeconds;
                c.SettlementUm += Math.Max(1, step);
                c.SettlementUm = Math.Min(c.SettlementUm, c.TargetUm);
                SettlementClass after = ClassOf(c.SettlementUm);
                if (after > before && after >= SettlementClass.Slight)
                {
                    (float x, float z) = field.CentreOf(kv.Key);
                    m_Events.Add(new WorksEvent(WorksEventKind.SettlementDamage, x, z, (ulong)kv.Key));
                }
            }

            Revision++;
        }

        (long um, long seconds) Soft(int cell, GroundwaterField field, ISettlementGeology geology)
        {
            if (!m_Soft.TryGetValue(cell, out (long um, long seconds) soft))
            {
                (float x, float z) = field.CentreOf(cell);
                soft = (Math.Max(0, geology.SettlementUmPerM(x, z)), geology.ConsolidationSeconds(x, z));
                m_Soft[cell] = soft;
            }

            return soft;
        }

        /// <summary>Nothing sunk, nothing tracked; on the grid of <paramref name="field"/>.</summary>
        public void Reset(GroundwaterField field)
        {
            m_Cells.Clear();
            m_Sites.Clear();
            m_Soft.Clear();
            m_Events.Clear();
            m_Started = false;
            PumpedMlPerS = 0;
            Bind(field);
            Revision++;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>Writes the grid, the sunken cells and the tracked works, in order.</summary>
        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(Width);
            w.Write(Height);
            w.Write(CellSizeM);
            w.Write(m_Started);
            w.Write(m_Cells.Count);
            foreach (KeyValuePair<int, Cell> kv in m_Cells)
            {
                w.Write(kv.Key);
                w.Write(kv.Value.MaxDrawdownMm);
                w.Write(kv.Value.TargetUm);
                w.Write(kv.Value.SettlementUm);
                w.Write(kv.Value.ConsolidationSeconds);
            }

            w.Write(m_Sites.Count);
            foreach (KeyValuePair<ulong, Site> kv in m_Sites)
            {
                Site s = kv.Value;
                w.Write(kv.Key);
                w.Write((byte)((s.HasPumps ? 1 : 0) | (s.Flooded ? 2 : 0)));
                w.Write((byte)s.State);
                w.Write(s.WaterMm);
                w.Write(s.DigSecondsLeft);
                w.Write(s.X);
                w.Write(s.Z);
            }
        }

        /// <summary>
        /// Reads what <see cref="Write"/> wrote onto the grid of
        /// <paramref name="field"/>. False (the sunken cells are dropped; the
        /// works are kept) when it was saved for another grid; read to its end either way.
        /// </summary>
        public bool Read(System.IO.BinaryReader r, GroundwaterField field)
        {
            Reset(field);
            int width = r.ReadInt32();
            int height = r.ReadInt32();
            int cellSize = r.ReadInt32();
            m_Started = r.ReadBoolean();
            bool same = width == Width && height == Height && cellSize == CellSizeM;
            int cells = r.ReadInt32();
            for (int i = 0; i < cells; i++)
            {
                int cell = r.ReadInt32();
                var c = new Cell
                {
                    MaxDrawdownMm = r.ReadInt64(),
                    TargetUm = r.ReadInt64(),
                    SettlementUm = r.ReadInt64(),
                    ConsolidationSeconds = Math.Max(1, r.ReadInt64()),
                };
                if (same && cell >= 0 && cell < Width * Height)
                {
                    m_Cells[cell] = c;
                }
            }

            int sites = r.ReadInt32();
            for (int i = 0; i < sites; i++)
            {
                ulong key = r.ReadUInt64();
                byte flags = r.ReadByte();
                var s = new Site
                {
                    HasPumps = (flags & 1) != 0,
                    Flooded = (flags & 2) != 0,
                    State = (WorksWaterState)r.ReadByte(),
                    WaterMm = Math.Max(0, r.ReadInt64()),
                    DigSecondsLeft = Math.Max(0, r.ReadInt64()),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                };
                m_Sites[key] = s;
            }

            Revision++;
            return same;
        }
    }
}
