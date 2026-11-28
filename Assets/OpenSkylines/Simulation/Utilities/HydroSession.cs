using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using DisplayUnits = OpenSkylines.Core.Setup.DisplayUnits;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Hydropower at the game's dams (issue #396, <see cref="HydroPower"/>):
    /// each solve links the hydro plants to the dam whose wall stands within
    /// <see cref="HydroPower.PowerhouseReachM"/> (<see cref="Link"/>), points
    /// the plants' hooks at it (<see cref="PowerPlants.ReservoirWater"/> for
    /// large hydro, <see cref="PowerStorage.EnergyRatingWh"/>,
    /// <see cref="PowerStorage.StoredWhAt"/> and <see cref="PowerStorage.DischargeLimitW"/>
    /// for pumped storage), and after the power solve turns what each plant
    /// gave and took into the dam's turbine and pump draws for the next step
    /// (<see cref="HydroLedger"/>). Plants away from any dam keep their old
    /// stand-ins. Saved by <see cref="HydroSaveSection"/>. Main thread.
    /// </summary>
    public static class HydroSession
    {
        struct Plant
        {
            public Dam Dam;
            public HydroSite Site;
            public FacilityType Type;
        }

        static readonly HydroLedger s_Ledger = new HydroLedger();
        static readonly Dictionary<(float, float), Plant> s_Plants = new Dictionary<(float, float), Plant>();
        static bool s_Hooked;

        public static HydroLedger Ledger => s_Ledger;

        /// <summary>Points the plants' hooks at the dams (once; plants with no dam keep the hooks' old answers).</summary>
        static void Hook()
        {
            if (s_Hooked) return;
            s_Hooked = true;

            var water = PowerPlants.ReservoirWater;
            PowerPlants.ReservoirWater = (x, z, riverPermille) =>
                s_Plants.TryGetValue((x, z), out Plant p) && p.Type.Fuel == PlantFuel.Water && !PowerStorage.IsStorage(p.Type)
                    ? HydroPower.ReservoirPermille(p.Site, p.Type) : water(x, z, riverPermille);

            var rating = PowerStorage.EnergyRatingWh;
            PowerStorage.EnergyRatingWh = (x, z, type) =>
                PumpedAt(x, z, out Plant p) ? HydroPower.EnergyRatingWh(p.Site) : rating(x, z, type);

            var stored = PowerStorage.StoredWhAt;
            PowerStorage.StoredWhAt = (x, z, type, kept) =>
                PumpedAt(x, z, out Plant p) ? HydroPower.StoredWh(p.Site) : stored(x, z, type, kept);

            var limit = PowerStorage.DischargeLimitW;
            PowerStorage.DischargeLimitW = (x, z, type) =>
                PumpedAt(x, z, out Plant p) ? HydroPower.AvailableWatts(p.Site, p.Type) : limit(x, z, type);
        }

        static bool PumpedAt(float x, float z, out Plant p) => s_Plants.TryGetValue((x, z), out p) && PowerStorage.IsStorage(p.Type);

        /// <summary>Starts a solve: forgets last solve's links.</summary>
        public static void Begin()
        {
            Hook();
            s_Plants.Clear();
            s_Ledger.Begin();
        }

        /// <summary>
        /// Links a hydro plant at <paramref name="x"/>, <paramref name="z"/> (on
        /// ground at <paramref name="groundY"/>) to the dam that feeds it, for
        /// this solve; false when no dam's wall stands within reach.
        /// </summary>
        public static bool Link(float x, float z, float groundY, FacilityType type, out Dam dam, out HydroSite site)
        {
            site = default;
            dam = null;
            if (!HydroPower.IsHydro(type)) return false;
            DamWorks works = DamSession.Current;
            dam = works?.At(x, z, HydroPower.PowerhouseReachM + type.Size * 0.5f);
            if (dam == null) return false;
            WaterBody body = dam.BodyId != 0 ? MapSession.Current?.PlayWater.Get(dam.BodyId) : null;
            site = HydroPower.Site(dam, body?.Level ?? float.NaN, groundY, type);
            s_Plants[(x, z)] = new Plant { Dam = dam, Site = site, Type = type };
            return true;
        }

        /// <summary>The plant linked at this solve, if any.</summary>
        public static bool TryGet(float x, float z, out Dam dam, out HydroSite site)
        {
            bool found = s_Plants.TryGetValue((x, z), out Plant p);
            dam = p.Dam;
            site = p.Site;
            return found;
        }

        /// <summary>A large hydro plant's merit at a dam: the value of its reservoir's water (<see cref="HydroPower.WaterValueCentsPerMwh"/>).</summary>
        public static bool TryMerit(float x, float z, out long centsPerMwh)
        {
            centsPerMwh = 0;
            if (!s_Plants.TryGetValue((x, z), out Plant p) || !PowerPlants.IsDispatched(p.Type)) return false;
            centsPerMwh = HydroPower.WaterValueCentsPerMwh(p.Dam, PowerPlants.ImportMeritCentsPerMwh(RoadCostRules.Current));
            return true;
        }

        /// <summary>
        /// What a linked plant gave (<paramref name="outputW"/>) and took to pump
        /// (<paramref name="chargeW"/>) at this solve: its turbines draw the flow
        /// that gives that output across the head now (run-of-river plants
        /// draw nothing of their own), its pumps lift what the power lifts.
        /// </summary>
        public static void Dispatched(float x, float z, long outputW, long chargeW, long nowMs, long elapsedMs)
        {
            if (!s_Plants.TryGetValue((x, z), out Plant p)) return;
            string key = HydroLedger.KeyOf(x, z);
            double turbine = HydroPower.FlowFor(outputW, p.Site.HeadM, p.Site.EfficiencyPermille);
            double pump = 0;
            if (p.Type.Output != OutputProfile.RiverFlow)
            {
                s_Ledger.SetDraw(p.Dam, HydroLedger.TurbinePrefix + key, DamPurpose.Power, turbine);
            }

            if (PowerStorage.IsStorage(p.Type))
            {
                pump = HydroPower.PumpFlowM3s(p.Site, chargeW);
                s_Ledger.SetDraw(p.Dam, HydroLedger.PumpPrefix + key, DamPurpose.Pumping, pump);
            }

            s_Ledger.Record(p.Dam, p.Site, outputW, chargeW, turbine, pump, nowMs, elapsedMs);
        }

        /// <summary>Ends a solve: plants gone lose their draws.</summary>
        public static void End() => s_Ledger.End(DamSession.Current);

        /// <summary>The water the pumps lift, taken from the river at each dam (for the rivers' next step).</summary>
        public static void AddPumpExchanges(List<RiverExchange> exchanges, RiverFlow flow)
        {
            if (flow == null || exchanges == null) return;
            DamWorks works = DamSession.Current;
            if (works == null) return;
            foreach (DamPower p in s_Ledger.Dams)
            {
                if (p.PumpM3s <= 0) continue;
                Dam d = works.Get(p.DamId);
                int reach = d != null ? DamSession.ReachOf(d, flow) : -1;
                if (reach >= 0) exchanges.Add(new RiverExchange(reach, -p.PumpM3s));
            }
        }

        /// <summary>A dam's power in words for its readout, or empty without plants.</summary>
        public static string Describe(Dam d)
        {
            DamPower p = d != null ? s_Ledger.Of(d.Id) : null;
            if (p == null) return string.Empty;
            string text = Translations.T("Power: {0} MW now from {1} m of head and {2} m³/s through {3} turbines; {4} MWh this year ({5} MWh last year), {6} released for power.",
                DisplayUnits.Number(p.OutputW / 1e6, "0.##"), DisplayUnits.Number(p.HeadM, "0.#"), DisplayUnits.Number(p.TurbineM3s, "0.##"),
                Translations.T(HydroPower.TurbineName(p.Turbine)), DisplayUnits.Number(p.YearWh / 1e6, "#,0.#"),
                DisplayUnits.Number(p.LastYearWh / 1e6, "#,0.#"), DisplayUnits.Volume(p.YearTurbineM3));
            if (p.PumpW > 0 || p.YearPumpWh > 0)
            {
                text += "\n" + Translations.T("Pumping: {0} MW now lifting {1} m³/s; {2} MWh taken this year.",
                    DisplayUnits.Number(p.PumpW / 1e6, "0.##"), DisplayUnits.Number(p.PumpM3s, "0.##"), DisplayUnits.Number(p.YearPumpWh / 1e6, "#,0.#"));
            }

            return text;
        }

        public static void Write(System.IO.BinaryWriter w) => s_Ledger.Write(w);

        public static void Read(System.IO.BinaryReader r) => s_Ledger.Read(r);

        /// <summary>Forget the figures (a new game, tests). The hooks stay: with no plants linked they give the old answers.</summary>
        public static void Reset()
        {
            s_Ledger.Clear();
            s_Plants.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// The dams' power (issue #396, <see cref="HydroSession"/>): format
    /// version, then each dam with hydro plants by id: what they gave and
    /// pumped at the last solve, the head, the turbine and pump flows, the
    /// turbine kind, the year and its energy made, last year's, the energy
    /// taken to pump and the water released for power
    /// (<see cref="HydroLedger.Write"/>). The turbine and pump draws
    /// themselves are on the dams (<c>utilities.dams</c>). After the dams. A
    /// save without it starts the totals at nought.
    /// </summary>
    [SaveSection]
    public sealed class HydroSaveSection : SaveSection
    {
        public override string Id => "utilities.hydro";
        public override int Version => 1;

        /// <summary>After the dams (158).</summary>
        public override int Order => 159;

        public override void Write(SaveWriter w) => HydroSession.Write(w.Out);

        public override void Read(SaveReader r) => HydroSession.Read(r.In);

        public override void ReadMissing(SaveReader r) => HydroSession.Reset();
    }
}
