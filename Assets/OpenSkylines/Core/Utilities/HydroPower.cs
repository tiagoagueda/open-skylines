using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>The kind of water turbine a powerhouse gets from its head (issue #396); kept in saves, so values never change.</summary>
    public enum TurbineKind : byte
    {
        None = 0,

        /// <summary>A propeller with turning blades: low head (under 30 m), large flow; weirs and river dams.</summary>
        Kaplan = 1,

        /// <summary>The middle range (30 to 300 m): most storage dams.</summary>
        Francis = 2,

        /// <summary>Jets on a bucket wheel: great head (over 300 m), small flow; mountain schemes fed by a penstock.</summary>
        Pelton = 3,
    }

    /// <summary>
    /// A hydro plant at a dam (issue #396): which dam, the head it works
    /// across and the largest flow its turbines take. Worked out each solve
    /// by <see cref="HydroPower.Site"/>.
    /// </summary>
    public readonly struct HydroSite
    {
        public readonly Dam Dam;

        /// <summary>The reservoir's level now and the river level below the powerhouse, metres above sea level.</summary>
        public readonly float Level, Tailwater;

        /// <summary>Head now (level less tailwater) and at full level, metres.</summary>
        public readonly double HeadM, DesignHeadM;

        public readonly TurbineKind Turbine;

        /// <summary>Turbine and generator together, thousandths (for pumped storage, one way of its round trip).</summary>
        public readonly int EfficiencyPermille;

        /// <summary>The most the units take at full output and full head, m³/s: the plant's rating over the design head.</summary>
        public readonly double MaxFlowM3s;

        public HydroSite(Dam dam, float level, float tailwater, double headM, double designHeadM, TurbineKind turbine, int efficiencyPermille, double maxFlowM3s)
        {
            Dam = dam;
            Level = level;
            Tailwater = tailwater;
            HeadM = headM;
            DesignHeadM = designHeadM;
            Turbine = turbine;
            EfficiencyPermille = efficiencyPermille;
            MaxFlowM3s = maxFlowM3s;
        }

        public bool Valid => Dam != null;
    }

    /// <summary>
    /// Hydropower at dams (issue #396). A powerhouse within
    /// <see cref="PowerhouseReachM"/> of a dam's wall (at its foot, or down
    /// the valley at the end of a penstock for more head) works across the
    /// reservoir's level less the river below it:
    /// power (W) = 9 810 × flow (m³/s) × head (m) × efficiency.
    /// <list type="bullet">
    /// <item><b>Storage</b> (<c>power.large_hydro</c>): dispatched by the grid
    /// within the water the dam's account lets the turbines have
    /// (<see cref="TurbineWaterM3s"/>), at a water value that rises as the
    /// reservoir falls below its target (<see cref="WaterValueCentsPerMwh"/>);
    /// what it gives sets the dam's turbine draw for the next step.</item>
    /// <item><b>Run-of-river</b> (<c>power.small_hydro</c>): what the dam lets
    /// down the river passes its turbines (<see cref="RunOfRiverPermille"/>);
    /// it draws nothing of its own. Away from any dam it reads the free river
    /// as before (<see cref="RiverIntakes"/>).</item>
    /// <item><b>Pumped storage</b> (<c>power.pumped_storage</c>): the energy it
    /// holds is the water above the dam's dead storage
    /// (<see cref="StoredWh"/>), what it can hold the reservoir's live volume
    /// (<see cref="EnergyRatingWh"/>); pumping lifts water into the reservoir
    /// (<see cref="PumpFlowM3s"/>, a <see cref="DamPurpose.Pumping"/> draw),
    /// generating draws it like large hydro. Each way loses the square root of
    /// its round trip.</item>
    /// </list>
    /// Turbines by head (<see cref="TurbineFor"/>); the plant's rating at the
    /// design head sets the largest flow. Deterministic: the same dams and
    /// levels give the same figures.
    /// </summary>
    public static class HydroPower
    {
        /// <summary>Water's density times gravity: watts for a cubic metre a second falling a metre.</summary>
        public const double WattsPerM3sMetre = 9_810;

        /// <summary>How far from a dam's wall a powerhouse may stand and still be fed by it (a penstock or tunnel), metres.</summary>
        public const float PowerhouseReachM = 800f;

        /// <summary>Below this head the turbines give nothing, metres.</summary>
        public const double MinHeadM = 1;

        /// <summary>The interval the turbines' share of the stored water is worked out over, seconds (an hour, the dams' step).</summary>
        public const double StepSeconds = 3_600;

        public const string LargeTypeId = "power.large_hydro";
        public const string SmallTypeId = "power.small_hydro";

        /// <summary>Whether a facility type is a hydro plant that works at a dam.</summary>
        public static bool IsHydro(FacilityType type) =>
            type != null && type.Kind == Networks.UtilityKind.Power && type.Role == FacilityRole.Producer &&
            (type.Fuel == PlantFuel.Water || type.Output == OutputProfile.RiverFlow);

        public static TurbineKind TurbineFor(double headM) => headM < 30 ? TurbineKind.Kaplan : headM < 300 ? TurbineKind.Francis : TurbineKind.Pelton;

        /// <summary>Turbine and generator together at their best, thousandths.</summary>
        public static int EfficiencyPermille(TurbineKind kind) => kind switch
        {
            TurbineKind.Kaplan => 900,
            TurbineKind.Francis => 920,
            TurbineKind.Pelton => 900,
            _ => 0,
        };

        public static string TurbineName(TurbineKind kind) => kind switch
        {
            TurbineKind.Kaplan => Localization.Translations.Mark("Kaplan"),
            TurbineKind.Francis => Localization.Translations.Mark("Francis"),
            TurbineKind.Pelton => Localization.Translations.Mark("Pelton"),
            _ => string.Empty,
        };

        /// <summary>One way of a pumped-storage plant's round trip, thousandths: its square root.</summary>
        public static int OneWayPermille(FacilityType storage) =>
            storage == null ? 0 : (int)Math.Round(Math.Sqrt(Math.Clamp(storage.RoundTripPermille, 0, 1000) / 1000d) * 1000);

        /// <summary>Electricity from a flow falling a head, watts.</summary>
        public static long Watts(double flowM3s, double headM, int efficiencyPermille)
        {
            if (flowM3s <= 0 || headM < MinHeadM || efficiencyPermille <= 0) return 0;
            return (long)Math.Floor(WattsPerM3sMetre * flowM3s * headM * efficiencyPermille / 1000d);
        }

        /// <summary>The flow that gives <paramref name="watts"/> across a head, m³/s (0 below <see cref="MinHeadM"/>).</summary>
        public static double FlowFor(long watts, double headM, int efficiencyPermille)
        {
            if (watts <= 0 || headM < MinHeadM || efficiencyPermille <= 0) return 0;
            return watts / (WattsPerM3sMetre * headM * efficiencyPermille / 1000d);
        }

        /// <summary>
        /// A plant of <paramref name="type"/> on ground at <paramref name="groundY"/>
        /// fed by <paramref name="dam"/>, whose reservoir stands at <paramref name="level"/>
        /// (NaN: no reservoir yet, the river bed). The tailwater is the dam's
        /// bed, or the powerhouse's ground where it stands lower down the valley.
        /// </summary>
        public static HydroSite Site(Dam dam, float level, float groundY, FacilityType type)
        {
            if (dam == null || type == null) return default;
            float tail = float.IsNaN(groundY) ? dam.BedLevel : Math.Min(dam.BedLevel, groundY);
            float now = float.IsNaN(level) ? dam.BedLevel : level;
            double design = Math.Max(MinHeadM, dam.FullLevel - tail);
            double head = Math.Max(0, now - tail);
            TurbineKind turbine = TurbineFor(design);
            int efficiency = PowerStorage.IsStorage(type) ? OneWayPermille(type) : EfficiencyPermille(turbine);
            double maxFlow = FlowFor(type.Capacity, design, efficiency);
            return new HydroSite(dam, now, tail, head, design, turbine, efficiency, maxFlow);
        }

        /// <summary>Whether the dam's rules hold the turbines back now: saving water, or below its target (not in manual).</summary>
        public static bool Saving(Dam d) =>
            d.Rules.Mode == DamMode.Conserve || (d.Rules.Mode != DamMode.Manual && d.FullPermille < d.TargetPermille);

        /// <summary>
        /// The flow the dam's account would give its turbines now, m³/s: none
        /// unless it is working (not while it first fills or is emptied), the
        /// water above the dead storage over an hour and what comes in, cut to
        /// <see cref="DamRules.PowerBelowTargetPermille"/> while saving.
        /// </summary>
        public static double TurbineWaterM3s(Dam d)
        {
            if (d == null || d.Stage != DamStage.Operating) return 0;
            double water = Math.Max(0, d.VolumeM3 - d.DeadVolumeM3) / StepSeconds + Math.Max(0, d.InflowM3s);
            if (Saving(d)) water *= Math.Clamp(d.Rules.PowerBelowTargetPermille, 0, 1000) / 1000d;
            return water;
        }

        /// <summary>The most the turbines can give now, watts: their largest flow or the water the account gives, across the head now.</summary>
        public static long AvailableWatts(in HydroSite s, FacilityType type)
        {
            if (!s.Valid || type == null) return 0;
            double flow = Math.Min(s.MaxFlowM3s, TurbineWaterM3s(s.Dam));
            return Math.Min(type.Capacity, Watts(flow, s.HeadM, s.EfficiencyPermille));
        }

        /// <summary>A storage (large hydro) plant's share of its rating it can give now, thousandths: <see cref="PowerPlants.ReservoirWater"/> at a dam.</summary>
        public static int ReservoirPermille(in HydroSite s, FacilityType type) =>
            type == null || type.Capacity <= 0 ? 0 : (int)Math.Clamp(AvailableWatts(s, type) * 1000 / type.Capacity, 0, 1000);

        /// <summary>
        /// A run-of-river plant's share of its rating, thousandths: what the dam
        /// lets down the river (less seepage, which goes round the turbines) up
        /// to their largest flow, across the head now. -1 while the dam is being
        /// built (the river runs free round the site).
        /// </summary>
        public static int RunOfRiverPermille(in HydroSite s, FacilityType type)
        {
            if (!s.Valid || type == null || type.Capacity <= 0) return 0;
            if (!s.Dam.Built) return -1;
            double flow = Math.Min(s.MaxFlowM3s, Math.Max(0, s.Dam.ReleaseM3s - s.Dam.SeepageM3s));
            return (int)Math.Clamp(Watts(flow, s.HeadM, s.EfficiencyPermille) * 1000 / type.Capacity, 0, 1000);
        }

        /// <summary>
        /// The merit of a reservoir's water, cents a MWh: nothing when it would
        /// spill or stands well above its target (use it or lose it),
        /// <see cref="PowerPlants.HydroWaterValueCentsPerMwh"/> at the target,
        /// rising past the grid's price (<paramref name="importMerit"/>) as it
        /// falls below, so a low reservoir runs only for the peaks the grid
        /// cannot bring in.
        /// </summary>
        public static long WaterValueCentsPerMwh(Dam d, long importMerit)
        {
            long value = PowerPlants.HydroWaterValueCentsPerMwh;
            if (d == null) return value;
            int gap = d.TargetPermille - d.FullPermille;
            if (d.SpillM3s > 1e-9 || gap <= -20) return 0;
            if (gap <= 0) return value;
            long dear = importMerit * 11 / 10;
            if (gap <= 100) return value + (dear - value) * gap / 100;
            return dear + importMerit * 4 / 10 * Math.Min(200, gap - 100) / 200;
        }

        // ---- pumped storage

        /// <summary>What a pumped-storage plant can hold at a dam, watt-hours: the reservoir's live volume (full less dead storage) across the design head, generated back.</summary>
        public static long EnergyRatingWh(in HydroSite s)
        {
            if (!s.Valid) return 0;
            double live = Math.Max(0, s.Dam.FullVolumeM3 - s.Dam.DeadVolumeM3);
            return (long)Math.Floor(live * WattsPerM3sMetre * s.DesignHeadM * s.EfficiencyPermille / 1000d / 3_600d);
        }

        /// <summary>What it holds now, watt-hours: the water above the dead storage across the head now; none until the dam works.</summary>
        public static long StoredWh(in HydroSite s)
        {
            if (!s.Valid || s.Dam.Stage != DamStage.Operating || s.HeadM < MinHeadM) return 0;
            double live = Math.Max(0, Math.Min(s.Dam.VolumeM3, s.Dam.FullVolumeM3) - s.Dam.DeadVolumeM3);
            return (long)Math.Floor(live * WattsPerM3sMetre * s.HeadM * s.EfficiencyPermille / 1000d / 3_600d);
        }

        /// <summary>Water <paramref name="chargeW"/> of pumping lifts into the reservoir, m³/s.</summary>
        public static double PumpFlowM3s(in HydroSite s, long chargeW)
        {
            if (!s.Valid || chargeW <= 0) return 0;
            double head = Math.Max(MinHeadM, s.HeadM);
            return chargeW * (s.EfficiencyPermille / 1000d) / (WattsPerM3sMetre * head);
        }
    }

    /// <summary>A dam's power figures (issue #396): what its plants gave and pumped at the last solve, and this year's totals.</summary>
    public sealed class DamPower
    {
        internal DamPower(int damId) => DamId = damId;

        public int DamId { get; }

        /// <summary>Electricity its plants gave and took to pump at the last solve, watts.</summary>
        public long OutputW { get; internal set; }
        public long PumpW { get; internal set; }

        /// <summary>The head the plants worked across at the last solve (the largest of them), metres.</summary>
        public double HeadM { get; internal set; }

        /// <summary>Water through the turbines and lifted by the pumps at the last solve, m³/s.</summary>
        public double TurbineM3s { get; internal set; }
        public double PumpM3s { get; internal set; }

        public TurbineKind Turbine { get; internal set; }

        /// <summary>The calendar year the totals are for.</summary>
        public int Year { get; internal set; }

        /// <summary>Energy made this year and the last, watt-hours; energy taken to pump this year.</summary>
        public long YearWh { get; internal set; }
        public long LastYearWh { get; internal set; }
        public long YearPumpWh { get; internal set; }

        /// <summary>Water released for power this year, m³.</summary>
        public double YearTurbineM3 { get; internal set; }
    }

    /// <summary>
    /// The dams' power over a solve (issue #396): each hydro plant's turbine
    /// and pump draws on its dam (<see cref="SetDraw"/>; a plant that went has
    /// its draws cleared at <see cref="End"/>), and each dam's figures
    /// (<see cref="DamPower"/>), saved.
    /// </summary>
    public sealed class HydroLedger
    {
        const byte FormatVersion = 1;

        /// <summary>The keys of the draws hydro plants own on a dam: turbines, pumps.</summary>
        public const string TurbinePrefix = "hydro:", PumpPrefix = "pump:";

        readonly SortedDictionary<int, DamPower> m_Dams = new SortedDictionary<int, DamPower>();
        readonly HashSet<int> m_Touched = new HashSet<int>();
        readonly HashSet<string> m_Keys = new HashSet<string>();

        public IEnumerable<DamPower> Dams => m_Dams.Values;

        public DamPower Of(int damId) => m_Dams.TryGetValue(damId, out DamPower p) ? p : null;

        /// <summary>A plant's draw key from where it stands (the same every solve and after loading).</summary>
        public static string KeyOf(float x, float z) =>
            Math.Round(x).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "," +
            Math.Round(z).ToString("0", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Starts a solve: the last solve's figures go to nought until the plants report again.</summary>
        public void Begin()
        {
            m_Touched.Clear();
            m_Keys.Clear();
            foreach (DamPower p in m_Dams.Values)
            {
                p.OutputW = p.PumpW = 0;
                p.TurbineM3s = p.PumpM3s = 0;
                p.HeadM = 0;
            }
        }

        /// <summary>Sets a plant's draw on its dam for the next step and keeps it past <see cref="End"/>; a zero pump draw is cleared.</summary>
        public void SetDraw(Dam dam, string key, DamPurpose purpose, double m3s)
        {
            if (dam == null) return;
            if (purpose == DamPurpose.Pumping && m3s <= 0)
            {
                dam.ClearDraw(key);
                return;
            }

            dam.SetDraw(key, purpose, m3s);
            m_Keys.Add(dam.Id + "|" + key);
        }

        /// <summary>A plant at <paramref name="dam"/> gave <paramref name="outputW"/> and took <paramref name="pumpW"/> over <paramref name="elapsedMs"/> to <paramref name="nowMs"/>.</summary>
        public void Record(Dam dam, in HydroSite site, long outputW, long pumpW, double turbineM3s, double pumpM3s, long nowMs, long elapsedMs)
        {
            if (dam == null) return;
            if (!m_Dams.TryGetValue(dam.Id, out DamPower p))
            {
                p = new DamPower(dam.Id);
                m_Dams[dam.Id] = p;
            }

            m_Touched.Add(dam.Id);
            int year = Calendar.GameCalendar.YearOf(nowMs);
            if (p.Year != year)
            {
                p.LastYearWh = p.Year == year - 1 ? p.YearWh : 0;
                p.YearWh = p.YearPumpWh = 0;
                p.YearTurbineM3 = 0;
                p.Year = year;
            }

            long ms = Math.Max(0, elapsedMs);
            p.OutputW += Math.Max(0, outputW);
            p.PumpW += Math.Max(0, pumpW);
            p.TurbineM3s += Math.Max(0, turbineM3s);
            p.PumpM3s += Math.Max(0, pumpM3s);
            if (site.HeadM >= p.HeadM)
            {
                p.HeadM = site.HeadM;
                p.Turbine = site.Turbine;
            }

            p.YearWh += Math.Max(0, outputW) * ms / 3_600_000;
            p.YearPumpWh += Math.Max(0, pumpW) * ms / 3_600_000;
            p.YearTurbineM3 += Math.Max(0, turbineM3s) * ms / 1000d;
        }

        /// <summary>Ends a solve: draws of plants that did not report are cleared, figures of dams with no plant or gone are dropped.</summary>
        public void End(DamWorks works)
        {
            if (works != null)
            {
                foreach (Dam d in works.Dams)
                {
                    var stale = new List<string>();
                    foreach (DamDraw draw in d.Draws)
                    {
                        bool ours = draw.Key.StartsWith(TurbinePrefix, StringComparison.Ordinal) || draw.Key.StartsWith(PumpPrefix, StringComparison.Ordinal);
                        if (ours && !m_Keys.Contains(d.Id + "|" + draw.Key)) stale.Add(draw.Key);
                    }

                    foreach (string key in stale) d.ClearDraw(key);
                }
            }

            var gone = new List<int>();
            foreach (int id in m_Dams.Keys)
            {
                if (!m_Touched.Contains(id) || works?.Get(id) == null) gone.Add(id);
            }

            foreach (int id in gone) m_Dams.Remove(id);
        }

        public void Clear()
        {
            m_Dams.Clear();
            m_Touched.Clear();
            m_Keys.Clear();
        }

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_Dams.Count);
            foreach (DamPower p in m_Dams.Values)
            {
                w.Write(p.DamId);
                w.Write(p.OutputW);
                w.Write(p.PumpW);
                w.Write(p.HeadM);
                w.Write(p.TurbineM3s);
                w.Write(p.PumpM3s);
                w.Write((byte)p.Turbine);
                w.Write(p.Year);
                w.Write(p.YearWh);
                w.Write(p.LastYearWh);
                w.Write(p.YearPumpWh);
                w.Write(p.YearTurbineM3);
            }
        }

        public void Read(BinaryReader r)
        {
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Hydropower format " + version + " is newer than this game reads");
            Clear();
            int count = r.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                var p = new DamPower(r.ReadInt32())
                {
                    OutputW = r.ReadInt64(), PumpW = r.ReadInt64(), HeadM = r.ReadDouble(), TurbineM3s = r.ReadDouble(), PumpM3s = r.ReadDouble(),
                    Turbine = (TurbineKind)r.ReadByte(), Year = r.ReadInt32(), YearWh = r.ReadInt64(), LastYearWh = r.ReadInt64(),
                    YearPumpWh = r.ReadInt64(), YearTurbineM3 = r.ReadDouble(),
                };
                m_Dams[p.DamId] = p;
            }
        }
    }
}
