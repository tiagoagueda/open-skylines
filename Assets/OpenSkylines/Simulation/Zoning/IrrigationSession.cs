using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Economy;
using OpenSkylines.Simulation.Utilities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// The irrigation schemes of the map open now (issue #398;
    /// <see cref="IrrigationWorks"/>, docs/design/DAMS.md "Irrigation").
    /// <see cref="FarmingSystem"/> runs a day of them around the fields' day:
    /// <see cref="BeforeDay"/> takes what each source gave, waters the fields
    /// with that share and books the fees and pumping; <see cref="AfterDay"/>
    /// works out the next day's demand and asks it of each reservoir
    /// (<see cref="Dam.SetDraw"/>, purpose irrigation, taken in the dam's
    /// order of purposes). River intakes take their water through the rivers'
    /// exchanges (<see cref="AddRiverTakes"/>, from the utility solve). Saved
    /// by <see cref="IrrigationSaveSection"/>. Main thread.
    /// </summary>
    public static class IrrigationSession
    {
        public const string UpkeepId = "farming.irrigation";

        /// <summary>The water fees the farms pay, and what the pumps' power costs (budget lines).</summary>
        public const string FeeLine = "fees:irrigation", PumpLine = "utilities:irrigation_pumping";

        /// <summary>How near a river line an intake must be, metres.</summary>
        public const float IntakeReachM = 150f;

        /// <summary>The longest main canal, metres.</summary>
        public const float MaxCanalM = 30_000f;

        static IrrigationWorks s_Works;
        static TerrainMap s_Map;
        static long s_Upkeep = -1;
        static MunicipalBudget s_Budget;

        /// <summary>The schemes of the map open now (made empty for a new map).</summary>
        public static IrrigationWorks Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (s_Works == null || s_Map != map)
                {
                    s_Works = new IrrigationWorks();
                    s_Map = map;
                    s_Upkeep = -1;
                }

                return s_Works;
            }
        }

        public static void Set(IrrigationWorks works)
        {
            s_Works = works ?? new IrrigationWorks();
            s_Map = MapSession.Current;
            s_Upkeep = -1;
        }

        public static void Reset()
        {
            Set(null);
            s_Budget = null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Works = null;
            s_Map = null;
            s_Upkeep = -1;
            s_Budget = null;
        }

        // ---------------- Building ----------------

        /// <summary>
        /// Works out a scheme fed by <paramref name="source"/>: from dam
        /// <paramref name="damId"/>'s outlet at the foot of its wall, or from
        /// a river intake at the canal's first point; the main canal along
        /// <paramref name="canal"/>. Null with the reason when it cannot be built.
        /// </summary>
        public static IrrigationScheme Plan(IrrigationSource source, int damId, float2[] canal, float serveM, out string reason)
        {
            reason = null;
            TerrainMap map = MapSession.Current;
            if (map == null)
            {
                reason = Translations.Mark("No map is open.");
                return null;
            }

            var points = new List<float2>();
            float level;
            if (source == IrrigationSource.Reservoir)
            {
                Dam dam = DamSession.Current?.Get(damId);
                if (dam == null)
                {
                    reason = Translations.Mark("No dam there.");
                    return null;
                }

                points.Add(new float2(dam.BedX, dam.BedZ));
                // The outlet is taken from partway up the wall: fields below it are watered by gravity.
                level = dam.BedLevel + dam.HeightM * 0.5f;
            }
            else
            {
                if (canal == null || canal.Length == 0 || RiverFlowSession.ReachAt(canal[0].x, canal[0].y, IntakeReachM) < 0)
                {
                    reason = Translations.Mark("An intake must be on a river.");
                    return null;
                }

                level = map.HeightAt(canal[0]);
            }

            if (canal != null) points.AddRange(canal);
            if (points.Count < 2)
            {
                reason = Translations.Mark("Draw the canal from the outlet to the fields.");
                return null;
            }

            var scheme = new IrrigationScheme
            {
                Source = source,
                DamId = source == IrrigationSource.Reservoir ? damId : 0,
                Xs = new float[points.Count],
                Zs = new float[points.Count],
                OutletLevel = level,
                ServeM = serveM > 0f ? serveM : Irrigation.DefaultServeM,
            };
            for (int k = 0; k < points.Count; k++)
            {
                scheme.Xs[k] = points[k].x;
                scheme.Zs[k] = points[k].y;
            }

            if (scheme.LengthM > MaxCanalM)
            {
                reason = Translations.Mark("That canal is too long.");
                return null;
            }

            scheme.CostCents = Irrigation.CostCents(scheme.Xs, scheme.Zs);
            return scheme;
        }

        /// <summary>Adds a planned scheme, built on <paramref name="day"/>.</summary>
        public static IrrigationScheme Build(IrrigationScheme planned, long day)
        {
            planned.BuiltDay = day;
            s_Upkeep = -1;
            return Current.Add(planned);
        }

        /// <summary>Removes a scheme and its draw on the dam; false when there is none.</summary>
        public static bool Remove(int id)
        {
            IrrigationWorks works = Current;
            IrrigationScheme s = works.Get(id);
            if (s == null) return false;
            if (s.Source == IrrigationSource.Reservoir) DamSession.Current?.Get(s.DamId)?.ClearDraw(s.DrawKey);
            works.Remove(id);
            s_Upkeep = -1;
            return true;
        }

        // ---------------- The day ----------------

        /// <summary>Before the fields' day: what each source gave yesterday, the fields watered with that share, the fees and the pumping.</summary>
        public static void BeforeDay(FarmFields fields, Climate climate, TerrainMap map)
        {
            IrrigationWorks works = Current;
            BookUpkeep(works);
            if (works.Schemes.Count == 0)
            {
                fields.Irrigate(null, climate);
                return;
            }

            works.TakeSupply(Supplied);
            fields.Irrigate(works.Serve(fields, (x, z) => map != null ? map.HeightAt(new float2(x, z)) : 0f), climate);

            (long fee, long pump) = works.TakeMoney();
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null)
            {
                if (fee > 0) budget.Receive(FeeLine, fee);
                if (pump > 0) budget.Pay(PumpLine, pump);
            }
        }

        /// <summary>After the fields' day: the next day's demand from <paramref name="day"/>'s weather, asked of each reservoir.</summary>
        public static void AfterDay(FarmFields fields, in FarmDay day)
        {
            IrrigationWorks works = Current;
            if (works.Schemes.Count == 0) return;
            works.Plan(fields, day);
            DamWorks dams = DamSession.Current;
            foreach (IrrigationScheme s in works.Schemes)
            {
                if (s.Source != IrrigationSource.Reservoir) continue;
                dams?.Get(s.DamId)?.SetDraw(s.DrawKey, DamPurpose.Irrigation, s.DemandM3s);
            }
        }

        /// <summary>What a scheme's source gave over the last day, m³.</summary>
        static double Supplied(IrrigationScheme s)
        {
            if (s.Source == IrrigationSource.Reservoir)
            {
                DamDraw draw = DamSession.Current?.Get(s.DamId)?.Draw(s.DrawKey);
                return draw == null ? 0 : draw.SuppliedM3s * Irrigation.SecondsPerDay;
            }

            return System.Math.Min(s.DemandM3PerDay, RiverAvailableM3s(s, out _) * Irrigation.SecondsPerDay);
        }

        /// <summary>What a river intake may take now, m³/s: its share of what the river carries above its minimum flow.</summary>
        static double RiverAvailableM3s(IrrigationScheme s, out int reach)
        {
            RiverFlow flow = RiverFlowSession.Current;
            reach = flow?.ReachAt(s.Xs[0], s.Zs[0], IntakeReachM) ?? -1;
            if (reach < 0) return 0;
            RiverReach r = flow.Reach(reach);
            double minimum = UtilityRules.Current.Rivers.MinimumFlowPermille / 1000d * r.YearlyMeanM3s;
            // What arrives before the intakes take theirs (this one's own take included, so it does not chase itself down).
            return System.Math.Max(0, r.InflowM3s + r.TakenM3s - minimum) * Irrigation.RiverTakePermille / 1000d;
        }

        /// <summary>The river intakes' takes until the next solve (from <c>UtilitySystem.SetRiverExchanges</c>).</summary>
        public static void AddRiverTakes(List<RiverExchange> exchanges)
        {
            if (s_Works == null || s_Map != MapSession.Current) return;
            foreach (IrrigationScheme s in s_Works.Schemes)
            {
                if (s.Source != IrrigationSource.River || s.DemandM3PerDay <= 0) continue;
                double take = System.Math.Min(s.DemandM3s, RiverAvailableM3s(s, out int reach));
                if (reach >= 0 && take > 0) exchanges.Add(new RiverExchange(reach, -take));
            }
        }

        /// <summary>
        /// The schemes' seepage and return flow into the ground water until the next solve (issue #583,
        /// <see cref="Irrigation.Recharge"/>), as negative pumping (mL/s) in scheme order; from the utility solve.
        /// </summary>
        public static void AddSeepage(List<GroundwaterFlux> pumping)
        {
            if (pumping == null || s_Works == null || s_Map != MapSession.Current) return;
            foreach (IrrigationScheme s in s_Works.Schemes)
            {
                foreach ((float x, float z, double m3s) in Irrigation.Recharge(s))
                {
                    long ml = (long)System.Math.Round(m3s * 1_000_000d);
                    if (ml > 0) pumping.Add(new GroundwaterFlux(x, z, -ml));
                }
            }
        }

        static void BookUpkeep(IrrigationWorks works)
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null) return;
            long upkeep = works.UpkeepCentsPerMonth;
            if (upkeep == s_Upkeep && ReferenceEquals(budget, s_Budget)) return;
            s_Upkeep = upkeep;
            s_Budget = budget;
            budget.SetRecurring(UpkeepId, Translations.Mark("Irrigation: upkeep"), upkeep);
        }

        /// <summary>A scheme in words: its source, district, water asked and given, what it delivered all game.</summary>
        public static string Describe(IrrigationScheme s)
        {
            if (s == null) return string.Empty;
            string source = s.Source == IrrigationSource.Reservoir
                ? Translations.T("from dam {0}", s.DamId.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : Translations.T("from a river intake");
            return Translations.T("Irrigation {0} {1}: canal {2}, {3} fields on {4}; asks {5} m³ a day, got {6}; {7} m³ delivered in all.",
                s.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), source, Core.Setup.DisplayUnits.Length(s.LengthM),
                s.Fields.ToString(System.Globalization.CultureInfo.InvariantCulture), Core.Setup.DisplayUnits.Area(s.AreaM2),
                Core.Setup.DisplayUnits.Number(s.DemandM3PerDay, "0"), Core.Setup.DisplayUnits.Permille(s.SharePermille),
                Core.Setup.DisplayUnits.Number(s.TotalM3, "0"));
        }
    }

    /// <summary>
    /// The irrigation schemes (issue #398, <see cref="IrrigationWorks.Write"/>):
    /// each canal, its source, cost and the last day's water. After the farm
    /// fields (416) and the dams. A save without it has no irrigation.
    /// </summary>
    [SaveSection]
    public sealed class IrrigationSaveSection : SaveSection
    {
        public override string Id => "farming.irrigation";
        public override int Version => 1;

        public override int Order => 417;

        public override void Write(SaveWriter w) => IrrigationSession.Current.Write(w.Out);

        public override void Read(SaveReader r) => IrrigationSession.Set(IrrigationWorks.Read(r.In));

        public override void ReadMissing(SaveReader r) => IrrigationSession.Reset();
    }
}
