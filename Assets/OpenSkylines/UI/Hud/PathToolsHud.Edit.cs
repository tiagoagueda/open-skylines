using System;
using OpenSkylines.Commands;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation.Economy;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Utilities;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The rest of the click tools of issue #569: taking down, closing and
    /// removing what the build tools made, a wall's gates and repairs, a
    /// second deck on a bridge or tunnel, and the submenu rows that set the
    /// sizes (a wall's height, a quay's depth, a canal's width, depth and
    /// banks, which side of its runway an airport's terminal goes), within
    /// the limits the commands check (<see cref="WaterworksDesign"/>).
    /// </summary>
    public static partial class PathToolsHud
    {
        // ---------- Sizes, set in the submenus ----------

        static readonly float[] s_Heights = { 1f, 2f, 3f, 4f, 6f, 8f, WaterworksDesign.MaxLeveeHeightM };
        static readonly float[] s_QuayDepths = { 3f, 5f, 8f, 12f, 16f, WaterworksDesign.MaxBerthDepthM };
        static readonly float[] s_CanalWidths = { 2f, 4f, 8f, 12f, 20f, 40f };
        static readonly float[] s_CanalDepths = { 1f, 1.5f, 2.5f, 3.5f, 5f, 8f };

        static float s_WallHeightM = 2f;
        static float s_QuayDepthM = 5f;
        static bool s_RetainLeft = true;
        static float s_CanalWidthM = 12f;
        static float s_CanalDepthM = 3.5f;
        static bool s_CanalWalled = true;

        /// <summary>1: the terminal on the runway's right (seen along its heading); -1: on its left.</summary>
        static int s_AirportSide = 1;

        /// <summary>A flood wall's or levee's height over the ground, kept within its kind's limit.</summary>
        static float HeightFor(WallKind kind) => kind == WallKind.FloodWall
            ? Math.Min(s_WallHeightM, WaterworksDesign.MaxFloodWallHeightM)
            : Math.Min(s_WallHeightM, WaterworksDesign.MaxLeveeHeightM);

        static float NextOf(float[] steps, float now)
        {
            int i = Array.IndexOf(steps, now);
            return steps[(i + 1) % steps.Length];
        }

        static void WorksOption(string group, string row, int order, string id, [Localised] string name, IconKind icon, Func<string> value, Action select,
            Func<bool> selected = null) => HudRegistry.Register(new HudMenuOption
        {
            Id = id, Group = group, Row = row, Order = order, Name = name, Icon = icon, Value = value, Select = select, IsSelected = selected,
        });

        static void WaterworksOptions(string group)
        {
            WorksOption(group, "sizes", 300, "waterworks.option.height", "Height of flood walls and levees over the ground: click for the next",
                IconKind.Raise, () => DisplayUnits.Height(s_WallHeightM), () => s_WallHeightM = NextOf(s_Heights, s_WallHeightM));
            WorksOption(group, "sizes", 301, "waterworks.option.quay", "Depth of a quay's berth: click for the next",
                IconKind.Lower, () => DisplayUnits.Height(s_QuayDepthM), () => s_QuayDepthM = NextOf(s_QuayDepths, s_QuayDepthM));
            WorksOption(group, "sizes", 302, "waterworks.option.retain", "Retaining walls hold the high ground on the left of their line (lit) or the right",
                IconKind.Building, () => s_RetainLeft ? Translations.T("left") : Translations.T("right"), () => s_RetainLeft = !s_RetainLeft, () => s_RetainLeft);
            WorksOption(group, "sizes", 303, "waterworks.option.width", "Width of a canal: click for the next",
                IconKind.Ruler, () => DisplayUnits.Length(s_CanalWidthM), () => s_CanalWidthM = NextOf(s_CanalWidths, s_CanalWidthM));
            WorksOption(group, "sizes", 304, "waterworks.option.depth", "Depth of a canal: click for the next",
                IconKind.Water, () => DisplayUnits.Height(s_CanalDepthM), () => s_CanalDepthM = NextOf(s_CanalDepths, s_CanalDepthM));
            WorksOption(group, "sizes", 305, "waterworks.option.banks", "Canal banks walled (lit) or of earth",
                IconKind.Building, () => s_CanalWalled ? Translations.T("walled") : Translations.T("earth"), () => s_CanalWalled = !s_CanalWalled, () => s_CanalWalled);
        }

        static void AirportOptions(string group)
        {
            WorksOption(group, "airport", 400, "transport.airport.option.side", "An airport's terminal on the left of its runway (lit) or on its right",
                IconKind.Departures, () => s_AirportSide < 0 ? Translations.T("left") : Translations.T("right"), () => s_AirportSide = -s_AirportSide, () => s_AirportSide < 0);
        }

        // ---------- Picking what is built ----------

        static PathToolSpec PickSpec(string id, [Localised] string instructions, Func<EntityManager, float3, (string, ISimCommand)> pick, Func<ISimCommand, string> result) => new PathToolSpec
        {
            Id = id, Instructions = instructions, Pick = pick, Result = result, HalfWidth = 4f,
        };

        /// <summary>Metres from a point to a line through the points (xs, zs); infinity with no line.</summary>
        static float DistanceTo(float[] xs, float[] zs, float2 p)
        {
            float best = float.PositiveInfinity;
            if (xs == null || zs == null) return best;
            int n = Math.Min(xs.Length, zs.Length);
            for (int i = 1; i < n; i++)
            {
                float2 a = new float2(xs[i - 1], zs[i - 1]), b = new float2(xs[i], zs[i]);
                float2 ab = b - a;
                float t = math.lengthsq(ab) < 1e-6f ? 0f : math.saturate(math.dot(p - a, ab) / math.lengthsq(ab));
                best = math.min(best, math.distance(p, a + t * ab));
            }

            return best;
        }

        static WaterWall WallNear(float3 p) => WaterworksSession.Current?.WallAt(p.x, p.z, 15f);

        static PathToolSpec RemoveWall() => PickSpec("waterworks.remove.wall", Translations.Mark("Click a wall, levee or quay to remove it; the ground it held goes back to a slope."),
            (em, p) => WallNear(p) is WaterWall w
                ? (Translations.T("Remove {0} {1}.", Translations.T(WaterworksSession.KindName(w.Kind)), w.Id), new RemoveWallCommand(w.Id))
                : (null, null),
            c => c is RemoveWallCommand r && (r.Removed || r.Reason != null) ? r.Reason != null ? Translations.T(r.Reason) : Translations.T("Removed.") : null);

        static PathToolSpec RemoveCanal() => PickSpec("waterworks.remove.canal", Translations.Mark("Click a canal to fill it in."),
            (em, p) => WaterworksSession.Current?.CanalAt(p.x, p.z, 15f) is WaterCanal c
                ? (Translations.T("Fill in canal {0}, {1} long.", c.Id, DisplayUnits.Length(c.LengthM)), new RemoveCanalCommand(c.Id))
                : (null, null),
            c => c is RemoveCanalCommand r && (r.Removed || r.Reason != null) ? r.Reason != null ? Translations.T(r.Reason) : Translations.T("Removed.") : null);

        /// <summary>The canal tool's reshaping click (issue #571): the point of a dug canal's line nearest the click takes the sizes row's width and depth.</summary>
        static PathToolSpec ReshapeCanal() => PickSpec("waterworks.canal.reshape",
            Translations.Mark("Click a canal: the width and depth of the sizes row there, the rest of it as it is; dug wider or deeper, or filled in at the edge."),
            (em, p) =>
            {
                if (!(WaterworksSession.Current?.CanalAt(p.x, p.z, 15f) is WaterCanal c)) return (null, null);
                (float[] widths, float[] depths) = Waterworks.WithPointProfile(c, p.x, p.z, s_CanalWidthM, s_CanalDepthM);
                CanalPlan plan = WaterworksSession.PlanReprofile(c.Id, widths, depths, Editor);
                if (plan == null) return (Translations.T("No map is open."), null);
                if (plan.Reason != null) return (Translations.T(plan.Reason), null);
                return (Translations.T("Canal {0} {1} wide and {2} deep here, {3}.", c.Id, DisplayUnits.Length(s_CanalWidthM), DisplayUnits.Height(s_CanalDepthM),
                    Money(plan.CostCents)), new ReprofileCanalCommand(c.Id, widths, depths));
            },
            c => c is ReprofileCanalCommand r && (r.Plan != null || r.Reason != null)
                ? r.Reason != null ? Translations.T(r.Reason) : Translations.T("Canal {0} is reshaped.", r.CanalId) + Cost(r.CostCents)
                : null);

        static PathToolSpec AddGate()
        {
            PathToolSpec spec = PickSpec("waterworks.gate.add", Translations.Mark("Click a flood wall or levee where a gate {0} wide should go: a road or a river through it."),
                (em, p) => WallNear(p) is WaterWall w && w.Kind != WallKind.Retaining && w.Kind != WallKind.Quay
                    ? (Translations.T("A gate in {0} {1} here.", Translations.T(WaterworksSession.KindName(w.Kind)), w.Id), new FloodGateCommand(w.Id, p.xz, 10f))
                    : (null, null),
                c => c is FloodGateCommand g && (g.GateIndex >= 0 || g.Reason != null)
                    ? g.Reason != null ? Translations.T(g.Reason) : Translations.T("Gate {0} is built.", g.GateIndex + 1) + Cost(g.CostCents)
                    : null);
            spec.InstructionValues = () => new object[] { DisplayUnits.Height(10) };
            return spec;
        }

        static PathToolSpec SwitchGates() => PickSpec("waterworks.gate.switch", Translations.Mark("Click a wall with gates: closes them all when any is open, else opens them."),
            (em, p) =>
            {
                if (!(WallNear(p) is WaterWall w) || w.Gates.Count == 0) return (null, null);
                bool anyOpen = false;
                foreach (WallGate g in w.Gates) anyOpen |= !g.Closed;
                return anyOpen
                    ? (Translations.T("Close the gates of wall {0}.", w.Id), new FloodGateCommand(w.Id, -1, true))
                    : (Translations.T("Open the gates of wall {0}.", w.Id), new FloodGateCommand(w.Id, -1, false));
            },
            c => c is FloodGateCommand g && g.Reason != null ? Translations.T(g.Reason) : null);

        static PathToolSpec RepairWall() => PickSpec("waterworks.repair", Translations.Mark("Click a breached wall or levee to repair it."),
            (em, p) =>
            {
                if (!(WallNear(p) is WaterWall w)) return (null, null);
                if (!w.Breached) return (Translations.T("Wall {0} is whole.", w.Id), null);
                return (Translations.T("Repair wall {0} for {1}.", w.Id, Money(Waterworks.RepairCents(w))), new RepairWallCommand(w.Id));
            },
            c => c is RepairWallCommand r && (r.Reason != null || r.CostCents > 0) ? r.Reason != null ? Translations.T(r.Reason) : Translations.T("Repaired.") + Cost(r.CostCents) : null);

        static PathToolSpec RemovePipeline() => PickSpec("economy.oil.remove", Translations.Mark("Click an oil pipeline to take that stretch out."),
            (em, p) => OilPipelineSession.Current?.At(new MapPoint((int)p.x, (int)p.z)) is PipelineSegment s
                ? (Translations.T("Take out pipeline {0}: {1}, {2}.", s.Id, s.Type.Label, DisplayUnits.Length(s.LengthM)), new RemoveOilPipelineCommand(s.Id))
                : (null, null),
            c => c is RemoveOilPipelineCommand r && (r.Removed != 0 || r.Reason != null) ? r.Reason != null ? Translations.T(r.Reason) : Translations.T("Removed.") : null);

        static PathToolSpec RemoveIrrigation() => PickSpec("water.irrigation.remove", Translations.Mark("Click an irrigation canal to remove its scheme."),
            (em, p) =>
            {
                IrrigationWorks works = IrrigationSession.Current;
                IrrigationScheme best = null;
                float bestM = 15f;
                if (works != null)
                {
                    foreach (IrrigationScheme s in works.Schemes)
                    {
                        float d = DistanceTo(s.Xs, s.Zs, p.xz);
                        if (d <= bestM)
                        {
                            bestM = d;
                            best = s;
                        }
                    }
                }

                return best != null ? (Translations.T("Remove irrigation scheme {0}.", best.Id), new RemoveIrrigationCommand(best.Id)) : ((string, ISimCommand))(null, null);
            },
            c => c is RemoveIrrigationCommand r && (r.Removed || r.Reason != null) ? r.Reason != null ? Translations.T(r.Reason) : Translations.T("Removed.") : null);

        static PathToolSpec RemoveMonorail() => PickSpec("transport.monorail.remove", Translations.Mark("Click a monorail's beam or station to take the line down."),
            (em, p) => MonorailEditor.LineNear(em, p, 25f) is int n && n > 0
                ? (Translations.T("Take down monorail {0}.", n), new RemoveMonorailLineCommand(n))
                : (null, null),
            c => c is RemoveMonorailLineCommand r && r.Removed ? Translations.T("Removed.") : null);

        /// <summary>How near a funicular's track a click must be to take it up, metres.</summary>
        const float FunicularPickMetres = 20f;

        static PathToolSpec RemoveFunicular() => PickSpec("transport.funicular.remove", Translations.Mark("Click a funicular's track or station to take it up."),
            (em, p) => FunicularLines.Find(em, p, FunicularPickMetres) is Entity e && e != Entity.Null
                ? (Translations.T("Take up funicular {0}.", em.GetComponentData<Funicular>(e).Number), new RemoveFunicularCommand(p, FunicularPickMetres))
                : (null, null),
            c => c is RemoveFunicularCommand r && r.Removed != null ? Translations.T("Removed.") : null);

        static PathToolSpec RemoveLift() => PickSpec("transport.lift.remove", Translations.Mark("Click a street lift to take it down."),
            (em, p) => StreetLiftEditor.Find(em, p, 20f) != Entity.Null
                ? (Translations.T("Take down this street lift."), new RemoveStreetLiftCommand(p, 20f))
                : (null, null),
            c => c is RemoveStreetLiftCommand r && r.Removed != null ? Translations.T("Removed.") : null);

        static PathToolSpec CloseAirport() => PickSpec("transport.airport.remove", Translations.Mark("Click an airport to close it."),
            (em, p) => AirportEditor.Book(em).FindAt(p.x, p.z) != null
                ? (Translations.T("Close this airport."), new RemoveAirportCommand(p.xz))
                : (null, null),
            c => c is RemoveAirportCommand r && r.Removed != null ? Translations.T("Closed.") : null);

        // ---------- A second deck ----------

        static PathToolSpec Deck(StructureLevel level, bool left) => PickSpec("road.deck." + level.ToString().ToLowerInvariant() + (left ? ".left" : string.Empty),
            Translations.Mark("Click a bridge or tunnel to add a deck in the road tool's cross-section: its paving is priced here, and its share of the structure is added."),
            (em, p) =>
            {
                CrossSection section = RoadTool.Section;
                if (section == null) return (Translations.T("Choose a road or railway in the road tool first."), null);
                Entity segment = RoadNetworkEditor.FindSegment(em, p, RoadSpec.SnapRadius, out _);
                if (segment == Entity.Null) return (null, null);
                if (RoadNetworkEditor.IsCarriedDeck(em, segment, out _)) return (Translations.T("A deck carried by another structure does not carry one in turn."), null);
                if (!RoadNetworkEditor.StructureRange(em, segment, out float t0, out float t1, out bool tunnel)) return (Translations.T("There is no bridge or tunnel there to carry it."), null);
                if (tunnel && level != StructureLevel.Beside) return (Translations.T("This structure cannot carry a deck there."), null);
                float metres = (t1 - t0) * em.GetComponentData<RoadSegment>(segment).Length;
                long paving = RoadCosts.Build(section, metres).Total;

                // The deck drawn in the road tool's preview, as the command would add it (worked out again only when the structure or the section changes).
                RoadNetworkEditor.ShareOutcome plan = PlannedDeck(em, segment, section, level, left);
                if (plan.HasLine) RoadTool.ShowDeck(plan.Line, section.HalfWidth, plan.Problem == ShareProblem.None);
                if (plan.Problem != ShareProblem.None && AddStructureDeckCommand.Why(plan.Problem) is string why) return (Translations.T(why), null);
                string where = level switch
                {
                    StructureLevel.Below => Translations.T("below"),
                    StructureLevel.Above => Translations.T("above"),
                    _ => left ? Translations.T("beside, on the left") : Translations.T("beside, on the right"),
                };
                return (Translations.T("{0} {1}, {2}: paving {3}.", Translations.T(section.Name ?? string.Empty), where, DisplayUnits.Length(metres), Money(paving)),
                    new AddStructureDeckCommand(p, section, level, left));
            },
            c => c is AddStructureDeckCommand d && (d.Outcome.Built || d.Reason != null)
                ? d.Reason != null ? Translations.T(d.Reason) : Translations.T("The deck is built.")
                : null);

        // The last deck planned for the preview, kept while the cursor stays on the same structure with the same choice.
        static Entity s_DeckHost;
        static CrossSection s_DeckSection;
        static StructureLevel s_DeckLevel;
        static bool s_DeckLeft;
        static uint s_DeckVersion;
        static RoadNetworkEditor.ShareOutcome s_DeckPlan;

        static RoadNetworkEditor.ShareOutcome PlannedDeck(EntityManager em, Entity host, CrossSection section, StructureLevel level, bool left)
        {
            uint version = RoadNetworkEditor.GetVersion(em);
            if (host != s_DeckHost || !ReferenceEquals(section, s_DeckSection) || level != s_DeckLevel || left != s_DeckLeft || version != s_DeckVersion)
            {
                s_DeckHost = host;
                s_DeckSection = section;
                s_DeckLevel = level;
                s_DeckLeft = left;
                s_DeckVersion = version;
                s_DeckPlan = RoadNetworkEditor.PlanDeck(em, host, section, level, left);
            }

            return s_DeckPlan;
        }
    }
}
