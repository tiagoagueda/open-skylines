using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>Shared by the waterworks commands (issue #38): the clock, the budget, who may build what.</summary>
    static class WaterworksCommandRules
    {
        public static long NowMs(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs : 0;
        }

        /// <summary>Retaining walls shape the ground; flood defences, quays and canals are the water's works, the state's where the ruleset says so.</summary>
        public static string BuildPermission(WallKind? kind, bool state) =>
            kind == WallKind.Retaining ? Permissions.TerrainShape : state ? Permissions.StateGrid : Permissions.UtilitiesBuild;

        public static string RemovePermission(WallKind? kind, bool state) =>
            kind == WallKind.Retaining ? Permissions.TerrainShape : state ? Permissions.StateGrid : Permissions.UtilitiesRemove;

        /// <summary>Null when the city can pay (or need not); else why not.</summary>
        public static string CannotAfford(long cents, bool free)
        {
            if (free || cents <= 0) return null;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            return budget == null || budget.CanAfford(cents) ? null : Translations.Mark("The city cannot afford it.");
        }

        public static long Pay(long cents, bool free)
        {
            if (free || cents <= 0) return 0;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null) return 0;
            budget.Pay(WaterworksSession.BuildLine, cents);
            return cents;
        }

        public static IEnumerable<float2> Points(float2[] line)
        {
            if (line == null) yield break;
            foreach (float2 p in line) yield return p;
        }
    }

    /// <summary>
    /// Builds a retaining wall, flood wall, levee or quay along a line
    /// (issue #38, <see cref="Waterworks.PlanWall"/>). <see cref="Top"/> is
    /// the crest (flood walls, levees; NaN for a quay: a metre over high
    /// water) or the top of the retained ground (NaN: the highest ground on
    /// the high side); <see cref="Foot"/> a retaining wall's low side (NaN:
    /// left as it is) or a quay's berth depth below low water. Paid at once
    /// from <see cref="WaterworksSession.BuildLine"/> (free in the scenario
    /// editor; the state's works cost the city nothing). Retaining walls need
    /// <c>terrain.shape</c>; the others <c>utilities.build</c>, or
    /// <c>state.grid</c> where the ruleset gives them to the state.
    /// </summary>
    public sealed class BuildWallCommand : ISimCommand, IWorldGovernedCommand, IPlacedCommand
    {
        public readonly WallKind Kind;
        public readonly RetainingType? Type;
        public readonly float2[] Line;
        [Net.AllowNonFinite] public readonly float Top, Foot, BandM;
        public readonly bool HighSideLeft;
        [Net.RulesOnly] public readonly bool Editor;

        public int Built { get; private set; }
        public long CostCents { get; private set; }
        public WallPlan Plan { get; private set; }
        public string Reason { get; private set; }

        public BuildWallCommand(WallKind kind, float2[] line, float top, float foot = float.NaN, RetainingType? type = null,
            bool highSideLeft = true, float bandM = float.NaN)
            : this(kind, line, top, foot, type, highSideLeft, bandM, GameSession.IsScenarioEditor)
        {
        }

        public BuildWallCommand(WallKind kind, float2[] line, float top, float foot, RetainingType? type, bool highSideLeft, float bandM, bool editor)
        {
            Kind = kind;
            Line = line != null ? (float2[])line.Clone() : null;
            Top = top;
            Foot = foot;
            Type = type;
            HighSideLeft = highSideLeft;
            BandM = bandM;
            Editor = editor;
        }

        public string PermissionIn(EntityManager em) => WaterworksCommandRules.BuildPermission(Kind, WaterworksSession.StateOwned(Kind));

        public IEnumerable<float2> PlacesIn(EntityManager em) => WaterworksCommandRules.Points(Line);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Waterworks works = WaterworksSession.Current;
            WallPlan plan = WaterworksSession.PlanWall(Kind, Type, Line, Top, Foot, HighSideLeft, BandM, Editor);
            Plan = plan;
            if (works == null || plan == null)
            {
                Reason = Translations.Mark("No map is open.");
                return;
            }

            if ((Reason = plan.Reason) != null) return;
            bool state = WaterworksSession.StateOwned(Kind);
            if (!state && (Reason = WaterworksCommandRules.CannotAfford(plan.CostCents, Editor)) != null) return;
            WaterWall wall = works.BuildWall(plan, WaterworksSession.Ground(MapSession.Current), WaterworksCommandRules.NowMs(entityManager), state);
            Built = wall.Id;
            CostCents = state ? 0 : WaterworksCommandRules.Pay(plan.CostCents, Editor);
        }
    }

    /// <summary>Takes a wall away (issue #38); the ground it levelled stays as it is, the water it held may spread.</summary>
    public sealed class RemoveWallCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly int WallId;
        public bool Removed { get; private set; }
        public string Reason { get; private set; }

        public RemoveWallCommand(int wallId) => WallId = wallId;

        public string PermissionIn(EntityManager em)
        {
            WaterWall w = WaterworksSession.Current?.Wall(WallId);
            return WaterworksCommandRules.RemovePermission(w?.Kind, w != null && w.StateOwned);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Waterworks works = WaterworksSession.Current;
            if (works == null || !works.RemoveWall(WallId, MapSession.Current.PlayWater, WaterworksSession.Ground(MapSession.Current)))
            {
                Reason = Translations.Mark("No such wall.");
                return;
            }

            Removed = true;
        }
    }

    /// <summary>
    /// Adds a gate to a flood wall or levee at the point of its line nearest
    /// <see cref="At"/> (issue #38), open; or, with <see cref="Close"/> set,
    /// opens or closes its gates (<see cref="Gate"/>, -1 for all). Gates cost
    /// nothing to work; a new one costs a share of the wall.
    /// </summary>
    public sealed class FloodGateCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly int WallId;
        public readonly float2 At;
        public readonly float WidthM;
        public readonly int Gate;
        public readonly bool? Close;
        [Net.RulesOnly] public readonly bool Editor;

        public int GateIndex { get; private set; } = -1;
        public long CostCents { get; private set; }
        public string Reason { get; private set; }

        /// <summary>A new gate <paramref name="widthM"/> wide.</summary>
        public FloodGateCommand(int wallId, float2 at, float widthM)
        {
            WallId = wallId;
            At = at;
            WidthM = widthM;
            Gate = -1;
            Editor = GameSession.IsScenarioEditor;
        }

        /// <summary>Opens (<paramref name="close"/> false) or closes a gate, -1 for all.</summary>
        public FloodGateCommand(int wallId, int gate, bool close)
        {
            WallId = wallId;
            Gate = gate;
            Close = close;
            Editor = GameSession.IsScenarioEditor;
        }

        public string PermissionIn(EntityManager em)
        {
            WaterWall w = WaterworksSession.Current?.Wall(WallId);
            return WaterworksCommandRules.BuildPermission(w?.Kind ?? WallKind.FloodWall, w != null && w.StateOwned);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Waterworks works = WaterworksSession.Current;
            WaterWall w = works?.Wall(WallId);
            if (w == null || (w.Kind != WallKind.FloodWall && w.Kind != WallKind.Levee))
            {
                Reason = Translations.Mark("Gates go in flood walls and levees.");
                return;
            }

            PlayWater water = MapSession.Current.PlayWater;
            if (Close.HasValue)
            {
                if (!works.SetGate(WallId, Gate, Close.Value, water)) Reason = Translations.Mark("That wall has no such gate.");
                else GateIndex = Gate;
                return;
            }

            // A gate costs what the length of wall it takes would, twice over (its leaves and sill).
            long cents = w.LengthM > 0 ? (long)math.round(w.CostCents * math.min(1.0, WidthM / w.LengthM) * 2.0) : 0;
            if (!w.StateOwned && (Reason = WaterworksCommandRules.CannotAfford(cents, Editor)) != null) return;
            GateIndex = works.AddGate(WallId, At.x, At.y, WidthM, water);
            CostCents = w.StateOwned ? 0 : WaterworksCommandRules.Pay(cents, Editor);
        }
    }

    /// <summary>Mends a breached flood wall or levee (issue #38), for half as much again as the length rebuilt.</summary>
    public sealed class RepairWallCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly int WallId;
        [Net.RulesOnly] public readonly bool Editor;
        public long CostCents { get; private set; }
        public string Reason { get; private set; }

        public RepairWallCommand(int wallId)
        {
            WallId = wallId;
            Editor = GameSession.IsScenarioEditor;
        }

        public string PermissionIn(EntityManager em)
        {
            WaterWall w = WaterworksSession.Current?.Wall(WallId);
            return WaterworksCommandRules.BuildPermission(w?.Kind ?? WallKind.FloodWall, w != null && w.StateOwned);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Waterworks works = WaterworksSession.Current;
            WaterWall w = works?.Wall(WallId);
            if (w == null || !w.Breached)
            {
                Reason = Translations.Mark("Nothing to repair.");
                return;
            }

            long cents = Waterworks.RepairCents(w);
            if (!w.StateOwned && (Reason = WaterworksCommandRules.CannotAfford(cents, Editor)) != null) return;
            works.RepairBreach(WallId, MapSession.Current.PlayWater);
            CostCents = w.StateOwned ? 0 : WaterworksCommandRules.Pay(cents, Editor);
        }
    }

    /// <summary>
    /// Digs a canal along a line (issue #38, <see cref="Waterworks.PlanCanal"/>)
    /// at the widths and depths given (one for all, or one per point), with
    /// earth or walled banks, navigable (with locks) or not (with weirs). It
    /// fills from the water at its first point. Paid at once (free in the
    /// scenario editor); <c>utilities.build</c>, or <c>state.grid</c> where the
    /// ruleset gives water sources to the state.
    /// </summary>
    public sealed class DigCanalCommand : ISimCommand, IWorldGovernedCommand, IPlacedCommand
    {
        public readonly float2[] Line;
        public readonly float[] Widths, Depths;
        public readonly CanalBank Bank;
        public readonly CanalUse Use;
        [Net.RulesOnly] public readonly bool Editor;

        public int Built { get; private set; }
        public long CostCents { get; private set; }
        public CanalPlan Plan { get; private set; }
        public string Reason { get; private set; }

        public DigCanalCommand(float2[] line, float[] widths, float[] depths, CanalBank bank, CanalUse use)
            : this(line, widths, depths, bank, use, GameSession.IsScenarioEditor)
        {
        }

        public DigCanalCommand(float2[] line, float[] widths, float[] depths, CanalBank bank, CanalUse use, bool editor)
        {
            Line = line != null ? (float2[])line.Clone() : null;
            Widths = widths != null ? (float[])widths.Clone() : null;
            Depths = depths != null ? (float[])depths.Clone() : null;
            Bank = bank;
            Use = use;
            Editor = editor;
        }

        public string PermissionIn(EntityManager em) => WaterworksCommandRules.BuildPermission(null, WaterworksSession.StateOwned(null));

        public IEnumerable<float2> PlacesIn(EntityManager em) => WaterworksCommandRules.Points(Line);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Waterworks works = WaterworksSession.Current;
            CanalPlan plan = WaterworksSession.PlanCanal(Line, Widths, Depths, Bank, Use, Editor);
            Plan = plan;
            if (works == null || plan == null)
            {
                Reason = Translations.Mark("No map is open.");
                return;
            }

            if ((Reason = plan.Reason) != null) return;
            bool state = WaterworksSession.StateOwned(null);
            if (!state && (Reason = WaterworksCommandRules.CannotAfford(plan.CostCents, Editor)) != null) return;
            WaterCanal canal = works.BuildCanal(plan, WaterworksSession.Ground(MapSession.Current), WaterworksCommandRules.NowMs(entityManager), state);
            Built = canal.Id;
            CostCents = state ? 0 : WaterworksCommandRules.Pay(plan.CostCents, Editor);

            // Boats (#214) sail a navigable canal: it joins the water network, which saves it.
            Waterworks.LinkToShipping(Simulation.Shipping.ShippingSession.Network, canal);
        }
    }

    /// <summary>
    /// Gives a dug canal a new width and depth at each point of its line
    /// (issue #571, <see cref="Waterworks.PlanReprofile"/>): its levels and
    /// locks stay, the channel is dug wider or deeper, or filled where it gets
    /// narrower. Paid at once (free in the scenario editor; the state's canals
    /// cost the city nothing); as digging it, <c>utilities.build</c> or
    /// <c>state.grid</c>.
    /// </summary>
    public sealed class ReprofileCanalCommand : ISimCommand, IWorldGovernedCommand, IValidatedCommand
    {
        /// <summary>The limits a peer's copy is checked against (issue #500): a width and depth per point at most, each within the canal's limits.</summary>
        public string Validate()
        {
            string problem = CommandLimits.First(CommandLimits.Count("Widths", Widths, WaterworksDesign.MaxPoints, false),
                CommandLimits.Count("Depths", Depths, WaterworksDesign.MaxPoints, false));
            if (problem != null) return problem;
            foreach (float w in Widths)
            {
                if ((problem = CommandLimits.Range("Width", w, WaterworksDesign.MinCanalWidthM, WaterworksDesign.MaxCanalWidthM)) != null) return problem;
            }

            foreach (float d in Depths)
            {
                if ((problem = CommandLimits.Range("Depth", d, WaterworksDesign.MinCanalDepthM, WaterworksDesign.MaxCanalDepthM)) != null) return problem;
            }

            return null;
        }

        public readonly int CanalId;
        public readonly float[] Widths, Depths;
        [Net.RulesOnly] public readonly bool Editor;

        public long CostCents { get; private set; }
        public CanalPlan Plan { get; private set; }
        public string Reason { get; private set; }

        public ReprofileCanalCommand(int canalId, float[] widths, float[] depths)
            : this(canalId, widths, depths, GameSession.IsScenarioEditor)
        {
        }

        public ReprofileCanalCommand(int canalId, float[] widths, float[] depths, bool editor)
        {
            CanalId = canalId;
            Widths = Clamped(widths, WaterworksDesign.MinCanalWidthM, WaterworksDesign.MaxCanalWidthM);
            Depths = Clamped(depths, WaterworksDesign.MinCanalDepthM, WaterworksDesign.MaxCanalDepthM);
            Editor = editor;
        }

        static float[] Clamped(float[] values, float min, float max)
        {
            if (values == null) return new float[0];
            var r = new float[math.min(values.Length, WaterworksDesign.MaxPoints)];
            for (int k = 0; k < r.Length; k++) r[k] = float.IsNaN(values[k]) ? min : math.clamp(values[k], min, max);
            return r;
        }

        public string PermissionIn(EntityManager em)
        {
            WaterCanal c = WaterworksSession.Current?.Canal(CanalId);
            return WaterworksCommandRules.BuildPermission(null, c != null && c.StateOwned);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Waterworks works = WaterworksSession.Current;
            WaterCanal canal = works?.Canal(CanalId);
            if (canal == null)
            {
                Reason = Translations.Mark("No such canal.");
                return;
            }

            CanalPlan plan = WaterworksSession.PlanReprofile(CanalId, Widths, Depths, Editor);
            Plan = plan;
            if (plan == null)
            {
                Reason = Translations.Mark("No map is open.");
                return;
            }

            if ((Reason = plan.Reason) != null) return;
            if (!canal.StateOwned && (Reason = WaterworksCommandRules.CannotAfford(plan.CostCents, Editor)) != null) return;
            works.Reprofile(CanalId, plan, WaterworksSession.Ground(MapSession.Current));
            CostCents = canal.StateOwned ? 0 : WaterworksCommandRules.Pay(plan.CostCents, Editor);

            // Boats sail its new narrowest width and shallowest depth.
            if (canal.Navigable) Waterworks.LinkToShipping(Simulation.Shipping.ShippingSession.Network, canal);
        }
    }

    /// <summary>Takes a canal away (issue #38): its water goes; the dug channel stays, dry.</summary>
    public sealed class RemoveCanalCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly int CanalId;
        public bool Removed { get; private set; }
        public string Reason { get; private set; }

        public RemoveCanalCommand(int canalId) => CanalId = canalId;

        public string PermissionIn(EntityManager em)
        {
            WaterCanal c = WaterworksSession.Current?.Canal(CanalId);
            return WaterworksCommandRules.RemovePermission(null, c != null && c.StateOwned);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Waterworks works = WaterworksSession.Current;
            if (works == null || !works.RemoveCanal(CanalId, MapSession.Current.PlayWater, WaterworksSession.Ground(MapSession.Current)))
            {
                Reason = Translations.Mark("No such canal.");
                return;
            }

            Waterworks.UnlinkFromShipping(Simulation.Shipping.ShippingSession.Network, CanalId);
            Removed = true;
        }
    }

    /// <summary>
    /// Brings a high water (issue #38): a storm surge on the sea at a point,
    /// or a river flood on the river line nearest it, rising by
    /// <see cref="RiseM"/> and gone after <see cref="Hours"/>. A scenario's
    /// or the console's event, not a player's action.
    /// </summary>
    public sealed class StartHighWaterCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(CommandLimits.Range("RiseM", RiseM, 0f, 20f), CommandLimits.Range("Hours", Hours, 1f, 24f * 14f), CommandLimits.Range("RadiusM", RadiusM, 50f, 8000f));

        public readonly HighWaterKind Kind;
        public readonly float2 At;
        public readonly float RiseM, Hours, RadiusM;

        public int Started { get; private set; }
        public string Reason { get; private set; }

        public StartHighWaterCommand(HighWaterKind kind, float2 at, float riseM, float hours = 24f, float radiusM = 1500f)
        {
            Kind = kind;
            At = at;
            RiseM = math.clamp(riseM, 0f, 20f);
            Hours = math.clamp(hours, 1f, 24f * 14f);
            RadiusM = math.clamp(radiusM, 50f, 8000f);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            HighWater hw = WaterworksSession.StartHighWater(Kind, At, RiseM, Hours, RadiusM, WaterworksCommandRules.NowMs(entityManager));
            if (hw == null)
            {
                Reason = Translations.Mark("No water there to rise.");
                return;
            }

            Started = hw.Id;
        }
    }
}
