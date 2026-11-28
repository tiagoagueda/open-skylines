using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Drinking water from the dams' reservoirs in the game in progress
    /// (issue #397, <see cref="ReservoirIntakes"/>): at each utility solve an
    /// intake tower at a reservoir may give what stands above its lowest
    /// offtake, at the reservoir's level for its head (<see cref="Supply"/>);
    /// after the solve what each gave becomes its draw on the dam for the
    /// next step of the water account (<see cref="SetDraws"/>), and the
    /// city's rationing stage follows its reservoirs, and a declared drought
    /// (issue #351, <c>Drought.CallsFor</c>), under its policy (the
    /// stage cuts what buildings ask, <see cref="DemandPermille"/>). The
    /// draws, with each intake's chosen level, are saved with the dams; the
    /// policy and stage by <see cref="ReservoirWaterSaveSection"/>. Main thread.
    /// </summary>
    public static class ReservoirWaterSession
    {
        static RationingPolicy s_Policy = RationingPolicy.Automatic;
        static RationingStage s_Stage = RationingStage.None;

        /// <summary>The city's drought policy for drinking water.</summary>
        public static RationingPolicy Policy
        {
            get => s_Policy;
            set => s_Policy = value == 0 ? RationingPolicy.Automatic : value;
        }

        /// <summary>The restrictions in force now.</summary>
        public static RationingStage Stage => s_Stage;

        /// <summary>What buildings use under the restrictions in force, thousandths of their usual demand.</summary>
        public static int DemandPermille => ReservoirIntakes.DemandPermille(s_Stage);

        /// <summary>The dam an intake at a point (within <paramref name="within"/> metres) would draw on, or null.</summary>
        public static Dam DamAt(float2 xz, float within) =>
            ReservoirIntakes.Find(DamSession.Current, MapSession.Current?.PlayWater, xz.x, xz.y, within);

        static float Reach(FacilityType type) => type.Size * 0.5f + ReservoirIntakes.SiteReachM;

        /// <summary>
        /// What an intake of <paramref name="type"/> at <paramref name="position"/>
        /// may give this solve (<paramref name="available"/>, mL/s, out of
        /// <paramref name="capacity"/>) and the head its water stands at
        /// (<paramref name="headMm"/>: the reservoir's level, millimetres; long.MinValue
        /// when none). False when it does not draw on a dam: a lake intake by
        /// a natural lake keeps its lake's season. A reservoir tower with no
        /// dam gives nothing.
        /// </summary>
        public static bool Supply(FacilityType type, float3 position, long capacity, double solveSeconds, out long available, out long headMm)
        {
            available = 0;
            headMm = long.MinValue;
            if (!ReservoirIntakes.DrawsOnReservoir(type)) return false;
            Dam d = DamAt(position.xz, Reach(type));
            if (d == null) return type.Site == SiteRequirement.Reservoir;

            WaterBody body = d.BodyId != 0 ? MapSession.Current?.PlayWater.Get(d.BodyId) : null;
            DamDraw draw = d.Draw(ReservoirIntakes.DrawKey(position.x, position.z));
            available = ReservoirIntakes.AvailableMlPerS(d, body, draw?.IntakeLevel ?? float.NaN, capacity, solveSeconds);
            if (body != null) headMm = (long)math.round(body.Level * 1000d);
            return true;
        }

        /// <summary>An intake on a reservoir and what it gave at this solve, mL/s.</summary>
        public struct Intake
        {
            public FacilityType Type;
            public float3 Position;
            public long OutputMlPerS;
        }

        /// <summary>
        /// After the solve: each intake asks its dam, from the next step, for
        /// what it gave (keeping its chosen level); the draws of intakes no
        /// longer there go; then the rationing stage follows the reservoirs.
        /// </summary>
        public static void SetDraws(List<Intake> intakes)
        {
            DamWorks works = DamSession.Current;
            RationingStage worst = RationingStage.None;
            if (works != null)
            {
                var seen = new HashSet<(int, string)>();
                foreach (Intake intake in intakes)
                {
                    Dam d = DamAt(intake.Position.xz, Reach(intake.Type));
                    if (d == null) continue;
                    string key = ReservoirIntakes.DrawKey(intake.Position.x, intake.Position.z);
                    float level = d.Draw(key)?.IntakeLevel ?? float.NaN;
                    d.SetDraw(key, DamPurpose.Drinking, math.max(0, intake.OutputMlPerS) / 1e6d, level);
                    seen.Add((d.Id, key));
                }

                var gone = new List<string>();
                foreach (Dam d in works.Dams)
                {
                    gone.Clear();
                    foreach (DamDraw draw in d.Draws)
                    {
                        if (draw.Purpose == DamPurpose.Drinking && draw.Key.StartsWith(ReservoirIntakes.KeyPrefix) && !seen.Contains((d.Id, draw.Key)))
                        {
                            gone.Add(draw.Key);
                        }
                    }

                    foreach (string key in gone) d.ClearDraw(key);

                    RationingStage s = ReservoirIntakes.StageFor(d, s_Stage);
                    if (s > worst) worst = s;
                }
            }

            // A declared drought (issue #351) calls for restrictions wherever the water comes from.
            RationingStage drought = OpenSkylines.Core.Disasters.DroughtSession.Current.CallsFor;
            if (drought > worst) worst = drought;
            s_Stage = ReservoirIntakes.Decide(s_Policy, worst);
        }

        /// <summary>
        /// Sets the lowest offtake of the drinking water intakes on a dam
        /// (metres above sea level; NaN: down to the dead storage); false when
        /// the dam has none yet (they appear at the first solve after building).
        /// </summary>
        public static bool SetIntakeLevel(Dam d, float level)
        {
            if (d == null) return false;
            var keys = new List<DamDraw>();
            foreach (DamDraw draw in d.Draws)
            {
                if (draw.Purpose == DamPurpose.Drinking && draw.Key.StartsWith(ReservoirIntakes.KeyPrefix)) keys.Add(draw);
            }

            foreach (DamDraw draw in keys) d.SetDraw(draw.Key, DamPurpose.Drinking, draw.DemandM3s, level);
            return keys.Count > 0;
        }

        /// <summary>The drinking water a dam's reservoir can keep up through a dry year, m³/s (<see cref="ReservoirIntakes.FirmYieldM3s(Dam,WaterBody,double,double,double)"/>).</summary>
        public static double FirmYieldM3s(Dam d)
        {
            WaterBody body = d != null && d.BodyId != 0 ? MapSession.Current?.PlayWater.Get(d.BodyId) : null;
            if (body == null) return 0;
            double lowest, mean;
            RiverFlow flow = RiverFlowSession.Current;
            int r = DamSession.ReachOf(d, flow);
            if (r >= 0)
            {
                RiverReach reach = flow.Reach(r);
                lowest = reach.LowestM3s;
                mean = reach.YearlyMeanM3s;
            }
            else
            {
                // Without river lines: the stand-in mean at the driest month's share.
                int driest = 1000;
                for (int m = 1; m <= 12; m++) driest = math.min(driest, StandInClimate.RiverFlowPermille(GameCalendar.ToMilliseconds(2000, m, 15)));
                mean = d.StandInMeanM3s;
                lowest = mean * driest / 1000d;
            }

            return ReservoirIntakes.FirmYieldM3s(d, body, lowest, mean, UtilityRules.Current.Rivers.MinimumFlowPermille / 1000d);
        }

        /// <summary>The drinking water lines of a dam's readout (empty when it serves none): its intakes, their lowest and active offtake, the firm yield, the restrictions.</summary>
        public static string Describe(Dam d)
        {
            if (d == null) return string.Empty;
            int count = 0;
            double asked = 0, got = 0;
            float lowest = float.NaN;
            foreach (DamDraw draw in d.Draws)
            {
                if (draw.Purpose != DamPurpose.Drinking) continue;
                count++;
                asked += draw.DemandM3s;
                got += draw.SuppliedM3s;
                if (!float.IsNaN(draw.IntakeLevel)) lowest = float.IsNaN(lowest) ? draw.IntakeLevel : math.min(lowest, draw.IntakeLevel);
            }

            if (count == 0) return string.Empty;
            WaterBody body = d.BodyId != 0 ? MapSession.Current?.PlayWater.Get(d.BodyId) : null;
            float bottom = ReservoirIntakes.LowestOfftake(d, body?.Table, lowest);
            float active = ReservoirIntakes.ActiveOfftake(bottom, body?.Level ?? float.NaN);
            string text = Translations.T("Drinking water: {0} intakes ask {1} m³/s, got {2} m³/s; lowest offtake {3} m, drawing at {4}.",
                count.ToString(System.Globalization.CultureInfo.InvariantCulture), DisplayUnits.Number(asked, "0.###"), DisplayUnits.Number(got, "0.###"),
                DisplayUnits.Number(bottom, "0.#"), float.IsNaN(active) ? Translations.T("none (below the intake)") : DisplayUnits.Number(active, "0.#") + " m");
            text += "\n" + Translations.T("It can keep up {0} m³/s through a dry year. Restrictions: {1} ({2}).",
                DisplayUnits.Number(FirmYieldM3s(d), "0.##"), Translations.T(ReservoirIntakes.StageName(s_Stage)), Translations.T(ReservoirIntakes.PolicyName(s_Policy)));
            return text;
        }

        // ------------------------------------------------------------------ saving

        public static void Write(System.IO.BinaryWriter w)
        {
            w.Write((byte)s_Policy);
            w.Write((byte)s_Stage);
        }

        public static void Read(System.IO.BinaryReader r)
        {
            Policy = (RationingPolicy)r.ReadByte();
            byte stage = r.ReadByte();
            s_Stage = stage <= (byte)RationingStage.Severe ? (RationingStage)stage : RationingStage.None;
        }

        /// <summary>Back to no restrictions and the automatic policy (a new game, tests).</summary>
        public static void Reset()
        {
            s_Policy = RationingPolicy.Automatic;
            s_Stage = RationingStage.None;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// The city's drought policy for drinking water and the restrictions in
    /// force (issue #397, <see cref="ReservoirWaterSession"/>). The intakes'
    /// draws and chosen levels are saved with the dams (<c>utilities.dams</c>).
    /// A save without it has the automatic policy and no restrictions.
    /// </summary>
    [SaveSection]
    public sealed class ReservoirWaterSaveSection : SaveSection
    {
        public override string Id => "utilities.reservoir-water";
        public override int Version => 1;

        /// <summary>After the dams (158).</summary>
        public override int Order => 159;

        public override void Write(SaveWriter w) => ReservoirWaterSession.Write(w.Out);

        public override void Read(SaveReader r) => ReservoirWaterSession.Read(r.In);

        public override void ReadMissing(SaveReader r) => ReservoirWaterSession.Reset();
    }
}
