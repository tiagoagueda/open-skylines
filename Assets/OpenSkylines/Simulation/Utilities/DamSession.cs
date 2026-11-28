using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>What a reservoir would drown at full level (issue #394's preview; #399 makes it a list and an approval).</summary>
    public struct DamDrowned
    {
        public int Buildings;
        public int Households;
        public int People;
        public int Roads;
        public int Railways;
        public int Facilities;

        /// <summary>Protected land under the water, square metres.</summary>
        public double ProtectedM2;
    }

    /// <summary>
    /// The dams of the game in progress (issue #394): planning one from a
    /// wall drawn across a valley (<see cref="Plan"/>, shared by the tool's
    /// preview and the command), building it, and moving the dams on with
    /// the rivers each utility solve (<see cref="Step"/>): a finished wall
    /// makes its reservoir (a <see cref="WaterBodyKind.Reservoir"/> body in
    /// <see cref="TerrainMap.PlayWater"/>), which fills from the river at the
    /// wall (<see cref="RiverFlowSession"/>, #393), keeping a minimum flow
    /// below and spilling once full; the stretch below carries what the dam
    /// lets out (<see cref="RiverFlow.SetRelease"/>). Without river lines a
    /// stand-in flow from the reservoir's size and the season fills it. The
    /// dams' upkeep is a monthly cost. Saved by <see cref="DamSaveSection"/>. Main thread.
    /// </summary>
    public static class DamSession
    {
        public const string UpkeepId = "utilities.dams";

        static DamWorks s_Works;
        static TerrainMap s_Map;
        static RiverFlow s_ReachFlow;
        static readonly Dictionary<int, int> s_Reach = new Dictionary<int, int>();
        static readonly Dictionary<int, double> s_Along = new Dictionary<int, double>();
        static long s_Upkeep = -1;
        static MunicipalBudget s_Budget;

        /// <summary>The dams whose drought notice stands (issue #581): saved, as the hysteresis needs what was said.</summary>
        static readonly SortedSet<int> s_DroughtNoticed = new SortedSet<int>();

        /// <summary>The dams on the open map; null without a map.</summary>
        public static DamWorks Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return null;
                if (s_Works == null || s_Map != map)
                {
                    s_Works = new DamWorks();
                    s_Map = map;
                    s_Reach.Clear();
                    s_Along.Clear();
                    s_DroughtNoticed.Clear();
                }

                return s_Works;
            }
        }

        // ------------------------------------------------------------------ planning

        /// <summary>
        /// Works out a dam for a wall drawn through <paramref name="wall"/>
        /// (metres east and north) with its crest at <paramref name="crest"/>
        /// (metres above sea level), of <paramref name="type"/> or the cheapest
        /// that fits, and checks it against the world: the scenario, protected
        /// areas and buildings under the wall, other reservoirs. The plan's
        /// reason says why it cannot be built.
        /// </summary>
        public static DamPlan Plan(EntityManager em, float2[] wall, float crest, DamType? type, bool editor) =>
            Plan(em, wall, crest, type, editor, 0, false, DamGateMode.RuleCurve);

        /// <summary>
        /// The plan with the spillway as chosen (issue #584): its design flood, once in <paramref name="returnYears"/>
        /// (0: the type's default), and gates on it worked by <paramref name="gateMode"/>; priced into its cost, with
        /// the design flood's peak (<see cref="DamPlan.DesignPeakM3s"/>) for the tool's preview.
        /// </summary>
        public static DamPlan Plan(EntityManager em, float2[] wall, float crest, DamType? type, bool editor, int returnYears, bool gated, DamGateMode gateMode)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || wall == null || wall.Length < 2)
            {
                return new DamPlan { Reason = Translations.Mark("Draw the wall from one bank to the other.") };
            }

            var request = new DamRequest { Xs = new float[wall.Length], Zs = new float[wall.Length], CrestLevel = crest, Type = type };
            float length = 0f;
            for (int k = 0; k < wall.Length; k++)
            {
                request.Xs[k] = wall[k].x;
                request.Zs[k] = wall[k].y;
                if (k > 0) length += math.distance(wall[k], wall[k - 1]);
            }

            if (!editor && UtilityEditor.GameYear(em) is int year) request.Year = year;

            // The river the wall crosses (#393): its mean flow, and which way it runs.
            RiverFlow flow = RiverFlowSession.Current;
            float2 middle = (wall[0] + wall[wall.Length - 1]) * 0.5f;
            int reach = flow?.ReachAt(middle.x, middle.y, math.max(60f, length * 0.5f)) ?? -1;
            if (reach >= 0)
            {
                RiverReach r = flow.Reach(reach);
                request.MeanInflowM3s = r.YearlyMeanM3s;
                request.FlowX = r.EndX - r.StartX;
                request.FlowZ = r.EndZ - r.StartZ;
            }

            MapDefinition d = map.Definition;
            DamPlan plan = DamPlanner.Plan(request, d.SamplesX, d.SamplesZ, d.Min.x, d.Min.y, d.CellSize, (i, j) => map.Sample(0, i, j), GroundModel.Current);
            if (plan.Reason == null)
            {
                plan.Reason = Refusal(em, map, plan, editor);
            }

            plan.DesignReturnYears = returnYears;
            plan.Gated = gated;
            plan.GateMode = gateMode;
            DamSafetySession.PriceSpillway(plan, reach >= 0 ? flow.Reach(reach).UpstreamM2 : 0);   // the design flood's spillway (#401, chosen #584)
            return plan;
        }

        static string Refusal(EntityManager em, TerrainMap map, DamPlan plan, bool editor)
        {
            if (!editor && !UtilityEditor.Unlocked(em, UtilityKind.Water))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            float cell = map.Definition.CellSize;
            float2 origin = map.Definition.Min;
            foreach ((int i, int j) in plan.Wall)
            {
                var xz = new float2(origin.x + i * cell, origin.y + j * cell);
                if (ProtectedAreas.BuildingRefusal(map, xz, ProtectedBuilding.Utility, editor) is string refusal)
                {
                    return refusal;
                }
            }

            PlayWater water = map.PlayWater;
            water.FillLevelAt(water.CellX(plan.BedX), water.CellZ(plan.BedZ), out int owner);
            if (owner != 0)
            {
                return Translations.Mark("Another reservoir already reaches here.");
            }

            if (Current.At(plan.BedX, plan.BedZ, 40f) != null)
            {
                return Translations.Mark("Too close to another dam.");
            }

            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>()))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                foreach (Building b in buildings)
                {
                    foreach ((int i, int j) in plan.Wall)
                    {
                        if (b.Plot.Contains(new float2(origin.x + i * cell, origin.y + j * cell), cell * 0.5f))
                        {
                            return Translations.Mark("Buildings stand where the wall would go.");
                        }
                    }
                }
            }

            return null;
        }

        /// <summary>Whether the ruleset leaves this dam to the state (a large dam where the state owns generation and water sources): only the state's office (god mode) builds it.</summary>
        public static bool StateBuilds(DamPlan plan)
        {
            if (plan == null || !plan.Large) return false;
            UtilityRules rules = UtilityRules.Current;
            return rules.Layer(UtilityLayer.WaterSources).Owner == UtilityOwner.State && rules.Layer(UtilityLayer.PowerGeneration).Owner == UtilityOwner.State;
        }

        /// <summary>What the reservoir of a plan would drown at full level: buildings and who lives in them, roads, railways, utility facilities, protected land (the counts of <see cref="DamClearing.Losses(EntityManager, DamPlan)"/>, the full list of #399).</summary>
        public static DamDrowned Drowned(EntityManager em, DamPlan plan)
        {
            DamLosses l = DamClearing.Losses(em, plan);
            return new DamDrowned
            {
                Buildings = l.Buildings, Households = l.Households, People = l.People, Roads = l.Roads, Railways = l.Railways,
                Facilities = l.Facilities, ProtectedM2 = l.ProtectedM2,
            };
        }

        // ------------------------------------------------------------------ building

        /// <summary>
        /// Starts building a checked plan now. The scenario editor sets the
        /// scene: its dams stand finished with their reservoirs full from the next solve. Returns the dam.
        /// </summary>
        public static Dam Build(EntityManager em, DamPlan plan, bool editor)
        {
            long now = NowMs(em);
            Dam dam = editor ? Current.Add(plan, now - plan.BuildDays * OpenSkylines.Core.Calendar.GameCalendar.MsPerDay, startFull: true) : Current.Add(plan, now);
            s_Upkeep = -1;
            DamSafetySession.Configure(Current, dam, plan);   // its spillway as chosen (#584), linked now so a save keeps it
            return dam;
        }

        /// <summary>Removes the dam whose wall passes within <paramref name="within"/> of a point: a finished one empties its reservoir first. False when there is none.</summary>
        public static bool Remove(float2 xz, float within, out Dam dam)
        {
            DamWorks works = Current;
            dam = works?.At(xz.x, xz.y, within);
            if (dam == null) return false;
            int id = dam.Id;
            works.Remove(id, MapSession.Current.PlayWater, Released);
            s_Upkeep = -1;
            return true;
        }

        static long NowMs(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs : 0;
        }

        // ------------------------------------------------------------------ the water

        /// <summary>
        /// Moves the dams on by <paramref name="elapsedMs"/> to <paramref name="nowMs"/>
        /// (from the utility solve, after the rivers): building stages, the
        /// reservoirs' water account (#395) under <paramref name="weather"/>,
        /// dams on one stretch of river in a chain, what each chain lets into
        /// the river below, the dams' upkeep on the budget, and at each new
        /// month the fines for the minimum flow not kept.
        /// </summary>
        public static void Step(long nowMs, long elapsedMs, DamWeather weather) => Step(nowMs, elapsedMs, weather, default, false);

        /// <summary>As <see cref="Step(long, long, DamWeather)"/>, with the world a real map's dams place their working parts in (#582).</summary>
        public static void Step(long nowMs, long elapsedMs, DamWeather weather, EntityManager em, bool hasWorld = true)
        {
            DamWorks works = Current;
            if (works == null) return;

            MapDamSession.PlaceOnce(works, nowMs, em, hasWorld);   // a real map's dams, once per game (#400), with their parts (#582)
            BookUpkeep(works);
            if (works.Dams.Count == 0)
            {
                DamSafetySession.AfterStep(works, nowMs, elapsedMs);   // a broken dam's wave goes on (#401)
                DamSafetySession.Alerts(em, hasWorld, nowMs);           // and its evacuation is lifted once it has passed (#584)
                return;
            }

            TerrainMap map = MapSession.Current;
            RiverFlow flow = RiverFlowSession.Current;
            if (!ReferenceEquals(flow, s_ReachFlow))
            {
                s_ReachFlow = flow;
                s_Reach.Clear();
                s_Along.Clear();
            }

            int season = RiverFlowSession.EdgePermille(nowMs);   // the season, less in a drought (issue #351)
            (double, double) River(Dam d)
            {
                int r = ReachOf(d, flow);
                if (r < 0) return (d.StandInMeanM3s * season / 1000d, d.StandInMeanM3s);
                RiverReach reach = flow.Reach(r);
                return (reach.InflowM3s, reach.YearlyMeanM3s);
            }

            void SetRelease(Dam d, double m3s)
            {
                int r = ReachOf(d, flow);
                if (r < 0) return;
                if (double.IsNaN(m3s)) flow.ClearRelease(r);
                else flow.SetRelease(r, m3s);
            }

            (int, double) Chain(Dam d)
            {
                int r = ReachOf(d, flow);
                if (r < 0) return (-1, 0d);
                if (!s_Along.TryGetValue(d.Id, out double along))
                {
                    along = DamWorks.AlongReach(flow.Reach(r), d.BedX, d.BedZ);
                    s_Along[d.Id] = along;
                }

                return (r, along);
            }

            RiverRules rivers = UtilityRules.Current.Rivers;
            works.MinimumFlowShare = rivers.MinimumFlowPermille / 1000d;
            uint before = works.Revision;
            DamSafetySession.BeforeStep(works);   // spillways and floods (#401)
            works.Step(nowMs, elapsedMs / 1000d, map.PlayWater, River, SetRelease, Released, weather, Chain);
            DamSafetySession.AfterStep(works, nowMs, elapsedMs);
            DamSafetySession.Alerts(em, hasWorld, nowMs);   // release warnings and a failing dam's evacuation (#584)
            NotifyDrought(works, nowMs);
            if (works.Revision != before) s_Upkeep = -1;

            // The river below kept short of its minimum flow: fined monthly, on the municipality's dams.
            double shortM3 = works.TakeShortfall(nowMs, d => !StateOwned(d));
            long fine = (long)System.Math.Round(shortM3 * rivers.FineCentsPerM3);
            if (fine > 0) EconomySession.Current?.Budget?.Pay(FineLine, fine);
        }

        /// <summary>
        /// A notice when a reservoir falls into its drought warning (<see cref="Dam.Drought"/>, issue #581) and
        /// when it has recovered, in dam order, with hysteresis (<see cref="Dam.DroughtNoticeAfter"/>): the dams
        /// whose notice stands are kept (<see cref="s_DroughtNoticed"/>, saved with the dams).
        /// </summary>
        static void NotifyDrought(DamWorks works, long nowMs)
        {
            var alive = new HashSet<int>();
            foreach (Dam d in works.Dams)
            {
                alive.Add(d.Id);
                bool was = s_DroughtNoticed.Contains(d.Id);
                bool dry = d.DroughtNoticeAfter(was);
                if (dry == was) continue;
                if (dry) s_DroughtNoticed.Add(d.Id);
                else s_DroughtNoticed.Remove(d.Id);
                if (!dry && d.Stage != DamStage.Operating) continue;   // emptied or gone out of use: nothing to say
                var where = new float3(d.BedX, 0f, d.BedZ);
                string name = Translations.T("{0} {1}", Translations.T(DamDesign.Name(d.Type)), d.Id);
                if (dry)
                {
                    double days = d.DaysOfSupply;
                    string body = double.IsInfinity(days) || double.IsNaN(days)
                        ? Translations.T("{0}: the reservoir is far below its target ({1} full). Save water before it runs low.", name,
                            Core.Setup.DisplayUnits.Permille(d.FullPermille))
                        : Translations.T("{0}: the reservoir is far below its target ({1} full), with water for about {2} days at this use. Save water before it runs low.", name,
                            Core.Setup.DisplayUnits.Permille(d.FullPermille), Core.Setup.DisplayUnits.Count((long)System.Math.Floor(days)));
                    Core.Notifications.NotificationFeed.Post(nowMs, Core.Notifications.NotificationArea.Utilities, Core.Notifications.Importance.Warning,
                        Translations.T("Reservoir drought warning"), body, where);
                }
                else
                {
                    Core.Notifications.NotificationFeed.Post(nowMs, Core.Notifications.NotificationArea.Utilities, Core.Notifications.Importance.Info,
                        Translations.T("Reservoir recovering"), Translations.T("{0}: the reservoir is back near its target.", name), where);
                }
            }

            s_DroughtNoticed.RemoveWhere(id => !alive.Contains(id));
        }

        /// <summary>Whether a dam's drought notice stands (issue #581), for its info panel.</summary>
        public static bool DroughtNoticed(Dam d) => d != null && s_DroughtNoticed.Contains(d.Id);

        /// <summary>The budget line of the fines for the minimum flow not kept below the municipality's dams.</summary>
        public const string FineLine = "fines:river_flow";

        /// <summary>The dam whose wall passes nearest a point (within <paramref name="within"/>), or null.</summary>
        public static Dam At(float2 xz, float within) => Current?.At(xz.x, xz.y, within);

        /// <summary>A dam's water account in words (<see cref="DamReadout"/>), with its reservoir's level now.</summary>
        public static string Describe(Dam d)
        {
            if (d == null) return string.Empty;
            WaterBody body = d.BodyId != 0 ? MapSession.Current?.PlayWater.Get(d.BodyId) : null;
            string text = DamReadout.Describe(d, body?.Level ?? d.BedLevel);
            if (d.Built) text += "\n" + DamReadout.Order(d.Rules);   // what goes first when water is short (#582)
            if (DroughtNoticed(d) && !d.Drought) text += "\n" + Translations.T("Still under the drought warning until it is back near its target.");   // #581's hysteresis
            MapDamInfo info = MapDamSession.Info(d);   // a real map's dam: what OpenStreetMap says it is for (#582)
            string mapped = info == null ? null : OpenSkylines.Core.Terrain.Import.MapDamReadout.Describe(info.Name, info.Purposes);
            if (!string.IsNullOrEmpty(mapped)) text += "\n" + mapped;
            string power = HydroSession.Describe(d);   // hydropower (#396)
            if (!string.IsNullOrEmpty(power)) text += "\n" + power;
            string drinking = ReservoirWaterSession.Describe(d);   // #397
            if (!string.IsNullOrEmpty(drinking)) text += "\n" + drinking;
            string year = DamReadout.Year(d);
            if (!string.IsNullOrEmpty(year)) text += "\n" + year;
            string safety = DamSafetySession.Describe(d);   // spillway, condition, what a break would flood (#401)
            if (!string.IsNullOrEmpty(safety)) text += "\n" + safety;
            string clearing = DamClearing.Describe(d);
            return string.IsNullOrEmpty(clearing) ? text : text + "\n" + clearing;
        }

        /// <summary>Hears of a dam that is gone (a break, #401): its stretch of river runs free again.</summary>
        internal static void ReleasedDam(Dam d) => Released(d);

        static void Released(Dam d)
        {
            RiverFlow flow = RiverFlowSession.Current;
            int r = ReachOf(d, flow);
            if (r >= 0) flow.ClearRelease(r);
            s_Reach.Remove(d.Id);
            s_Along.Remove(d.Id);
        }

        /// <summary>The stretch of river a dam stands on, or -1 (no river lines, or none near).</summary>
        public static int ReachOf(Dam d, RiverFlow flow)
        {
            if (flow == null) return -1;
            if (!ReferenceEquals(flow, s_ReachFlow))
            {
                s_ReachFlow = flow;
                s_Reach.Clear();
                s_Along.Clear();
            }

            if (!s_Reach.TryGetValue(d.Id, out int r))
            {
                r = flow.ReachAt(d.BedX, d.BedZ, math.max(60f, d.LengthM * 0.5f));
                s_Reach[d.Id] = r;
            }

            return r;
        }

        static void BookUpkeep(DamWorks works)
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null) return;
            long upkeep = 0;
            foreach (Dam d in works.Dams)
            {
                if (d.Built && !StateOwned(d)) upkeep += d.UpkeepCentsPerMonth;
            }

            if (upkeep == s_Upkeep && ReferenceEquals(budget, s_Budget)) return;
            s_Upkeep = upkeep;
            s_Budget = budget;
            budget.SetRecurring(UpkeepId, Translations.Mark("Dams: upkeep"), upkeep);
        }

        /// <summary>A large dam where the state owns generation and water sources is the state's to keep (built in god mode).</summary>
        public static bool StateOwned(Dam d)
        {
            if (!d.Large) return false;
            UtilityRules rules = UtilityRules.Current;
            return rules.Layer(UtilityLayer.WaterSources).Owner == UtilityOwner.State && rules.Layer(UtilityLayer.PowerGeneration).Owner == UtilityOwner.State;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>The dams, then (section version 3, issue #581) the ids of those whose drought notice stands, in id order.</summary>
        public static void Write(System.IO.BinaryWriter w)
        {
            DamWorks works = Current ?? new DamWorks();
            works.Write(w);
            w.Write(s_DroughtNoticed.Count);
            foreach (int id in s_DroughtNoticed) w.Write(id);
        }

        public static void Read(System.IO.BinaryReader r, int version = 3)
        {
            Reset();
            DamWorks works = Current ?? new DamWorks();
            works.Read(r);
            if (version >= 3)
            {
                int n = r.ReadInt32();
                if (n < 0 || n > 1_000_000) throw new System.IO.InvalidDataException("The dams' drought notices are damaged.");
                for (int k = 0; k < n; k++) s_DroughtNoticed.Add(r.ReadInt32());
                return;
            }

            // Older saves: a notice stands where the reservoir is in its drought warning now (nothing posted again on load).
            foreach (Dam d in works.Dams)
            {
                if (d.Drought) s_DroughtNoticed.Add(d.Id);
            }
        }

        /// <summary>Forget the dams (a new game, tests).</summary>
        public static void Reset()
        {
            s_Works = null;
            s_Map = null;
            s_ReachFlow = null;
            s_Reach.Clear();
            s_Along.Clear();
            s_Upkeep = -1;
            s_Budget = null;
            s_DroughtNoticed.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// The dams (issue #394, <see cref="DamSession"/>): each wall as planned,
    /// its stage, cost and building dates, the reservoir body it holds and
    /// the water in it (<see cref="DamWorks.Write"/>). After the play-time
    /// water (<c>core.play-water</c>), which holds the bodies, and the rivers.
    /// A save without it has no dams.
    /// </summary>
    [SaveSection]
    public sealed class DamSaveSection : SaveSection
    {
        public override string Id => "utilities.dams";
        /// <summary>2: the water account, operating rules, draws and the past year (#395); version 1 saves read with the default rules. 3: the drought notices standing (#581); older saves take them from the reservoirs' state.</summary>
        public override int Version => 3;

        /// <summary>After the rivers (157).</summary>
        public override int Order => 158;

        public override void Write(SaveWriter w) => DamSession.Write(w.Out);

        public override void Read(SaveReader r) => DamSession.Read(r.In, r.Version);

        public override void ReadMissing(SaveReader r) => DamSession.Reset();
    }
}
