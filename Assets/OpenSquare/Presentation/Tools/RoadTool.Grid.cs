using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Presentation.Roads;
using OpenSquare.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSquare.Presentation.Tools
{
    /// <summary>
    /// The street grid (issue #686; docs/ROADS.md, "Street grid"): a click at
    /// a corner, one along the first side and one for the other side draw a
    /// rectangle of whole blocks of <see cref="GridBlockSize"/>, built of the
    /// road chosen in the roads menu (<see cref="Section"/>), with the four
    /// streets round it of another if <see cref="GridEdge"/> is set. Before
    /// the last click the preview shows every street, red where it cannot be
    /// built, and the price. The grid is one <see cref="BuildRoadGridCommand"/>.
    /// [ and ] change the block's length along the first side, Shift with them
    /// its depth across it (issue #828: oblong blocks).
    /// </summary>
    public sealed partial class RoadTool
    {
        const float DefaultGridBlockSize = 100f;

        /// <summary>The length of the grid's blocks along the first side, metres (one of <see cref="StreetGrid.BlockSizes"/>).</summary>
        public static float GridBlockSize { get; set; } = DefaultGridBlockSize;

        /// <summary>The depth of the grid's blocks across the first side, metres: the same as <see cref="GridBlockSize"/> for square blocks.</summary>
        public static float GridBlockDepth { get; set; } = DefaultGridBlockSize;

        /// <summary>The road of the four streets round the grid, or null for the same as the rest.</summary>
        public static CrossSection GridEdge { get; set; }

        public static void StepGridBlockSize(bool larger) => GridBlockSize = StreetGrid.StepBlockSize(GridBlockSize, larger);

        public static void StepGridBlockDepth(bool deeper) => GridBlockDepth = StreetGrid.StepBlockSize(GridBlockDepth, deeper);

        float3 m_GridSide; // the second click: the end of the first side

        StreetGrid m_Grid;
        bool m_HasGrid;
        StreetGrid m_PlannedGrid;
        uint m_GridPlannedVersion;
        CrossSection m_GridPlannedSection, m_GridPlannedEdge;
        bool m_GridPlanned;
        int m_GridStreets, m_GridBadStreets;
        double m_GridCost;
        long m_GridUpkeepCents;

        Mesh m_GridBadMesh;
        readonly RoadMeshBuilder m_GridBadBuilder = new RoadMeshBuilder();
        readonly List<(Bezier3 curve, float halfWidth, bool valid)> m_GridPreview = new List<(Bezier3, float, bool)>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetGridStatics()
        {
            GridBlockSize = DefaultGridBlockSize;
            GridBlockDepth = DefaultGridBlockSize;
            GridEdge = null;
        }

        void UpdateGrid(EntityManager em, float3 ground, Mouse mouse, Keyboard keyboard)
        {
            // [ and ] for the length of a block, with Shift for its depth.
            bool depth = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
            if (keyboard.leftBracketKey.wasPressedThisFrame) { if (depth) StepGridBlockDepth(false); else StepGridBlockSize(false); }
            if (keyboard.rightBracketKey.wasPressedThisFrame) { if (depth) StepGridBlockDepth(true); else StepGridBlockSize(true); }

            // The corner and the first side snap to roads, so a grid starts on the road it adjoins.
            m_HasGrid = false;
            m_HoverSnapped = false;
            m_Hover = m_PointCount < 2 ? RoadNetworkEditor.SnapPoint(em, ground, out m_HoverSnapped) : ground;
            if (m_PointCount == 2)
            {
                m_HasGrid = StreetGrid.FromCorners(m_Start.x, m_Start.z, m_GridSide.x, m_GridSide.z, m_Hover.x, m_Hover.z, GridBlockSize, GridBlockDepth, out m_Grid);
                if (m_HasGrid) PlanGrid(em);
            }

            if (!mouse.leftButton.wasPressedThisFrame) return;
            switch (m_PointCount)
            {
                case 0:
                    m_Start = m_Hover;
                    m_PointCount = 1;
                    break;
                case 1:
                    if (math.distance(m_Start.xz, m_Hover.xz) >= StreetGrid.MinBlockSize * 0.5f)
                    {
                        m_GridSide = m_Hover;
                        m_PointCount = 2;
                    }

                    break;
                default:
                    if (m_HasGrid && !GridAsksTheState() && m_GridBadStreets < m_GridStreets)
                    {
                        CommandQueue.Enqueue(new BuildRoadGridCommand(m_Grid, Section, GridEdge));
                        m_PointCount = 0;
                    }

                    break;
            }
        }

        // The state's roads are asked for one at a time (issue #325): a grid of them is the state's to build.
        bool GridAsksTheState() => AsksTheState(Section) || (GridEdge != null && AsksTheState(GridEdge));

        // Planning grades each street, so only when the grid, the roads or the network changed.
        void PlanGrid(EntityManager em)
        {
            uint version = RoadNetworkEditor.GetVersion(em);
            if (m_GridPlanned && m_GridPlannedVersion == version && ReferenceEquals(m_GridPlannedSection, Section) &&
                ReferenceEquals(m_GridPlannedEdge, GridEdge) && Same(m_PlannedGrid, m_Grid))
            {
                return;
            }

            m_GridPlanned = true;
            m_PlannedGrid = m_Grid;
            m_GridPlannedVersion = version;
            m_GridPlannedSection = Section;
            m_GridPlannedEdge = GridEdge;
            m_GridPreview.Clear();
            m_GridStreets = 0;
            m_GridBadStreets = 0;
            m_GridCost = 0.0;
            m_GridUpkeepCents = 0;
            foreach (StreetGrid.Street street in m_Grid.Streets())
            {
                CrossSection section = street.Edge && GridEdge != null ? GridEdge : Section;
                Bezier3 curve = BuildRoadGridCommand.CurveOf(street);
                RoadPlan plan = RoadNetworkEditor.Plan(em, curve, section, RoadVerticalMode.FollowTerrain, GameSession.TerraformContext);
                m_GridStreets++;
                if (plan.Valid)
                {
                    m_GridCost += plan.TotalCost;
                    m_GridUpkeepCents += plan.UpkeepPerYearCents;
                }
                else
                {
                    m_GridBadStreets++;
                }

                m_GridPreview.Add((curve, section.HalfWidth, plan.Valid));
            }
        }

        static bool Same(in StreetGrid a, in StreetGrid b) =>
            a.Columns == b.Columns && a.Rows == b.Rows && a.BlockSize == b.BlockSize && a.BlockDepth == b.BlockDepth &&
            math.abs(a.Angle - b.Angle) < 1e-4f && math.abs(a.CentreX - b.CentreX) < 0.01f && math.abs(a.CentreZ - b.CentreZ) < 0.01f;

        void DrawGrid()
        {
            m_Builder.Clear();
            m_GridBadBuilder.Clear();
            if (m_PointCount > 0) m_Builder.AddDisc(m_Start, 2f, PreviewY + 0.02f);
            m_Builder.AddDisc(m_Hover, m_HoverSnapped ? 3f : 2f, PreviewY + 0.02f);
            if (m_PointCount == 1 && math.distance(m_Start.xz, m_Hover.xz) > 1f)
            {
                Bezier3 side = Bezier3.Line(m_Start, m_Hover);
                m_Builder.AddFlatStrip(side, side.Length(), PreviewY, Section.HalfWidth);
            }

            if (m_PointCount == 2 && m_HasGrid)
            {
                foreach ((Bezier3 curve, float halfWidth, bool valid) in m_GridPreview)
                {
                    (valid ? m_Builder : m_GridBadBuilder).AddFlatStrip(curve, curve.Length(), PreviewY, halfWidth);
                }
            }

            DrawGridMesh(m_Builder, m_PreviewMesh, GridAsksTheState() ? m_InvalidMaterial : m_ValidMaterial);
            if (m_GridBadMesh == null)
            {
                m_GridBadMesh = new Mesh { name = "Road Tool Grid Preview" };
                m_GridBadMesh.MarkDynamic();
            }

            DrawGridMesh(m_GridBadBuilder, m_GridBadMesh, m_InvalidMaterial);
        }

        static void DrawGridMesh(RoadMeshBuilder builder, Mesh mesh, Material material)
        {
            builder.ToMesh(mesh);
            var renderParams = new RenderParams(material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Graphics.RenderMesh(renderParams, mesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }

        string GridHint()
        {
            string size = GridBlockDepth == GridBlockSize
                ? Translations.T("Blocks of {0}. [ and ] change the size.", DisplayUnits.Length(GridBlockSize))
                : Translations.T("Blocks of {0} by {1}. [ and ] change the length, Shift with them the depth.", DisplayUnits.Length(GridBlockSize), DisplayUnits.Length(GridBlockDepth));
            if (m_PointCount == 0) return Translations.T("Click a corner of the street grid.") + "\n" + size;
            if (m_PointCount == 1) return Translations.T("Click along the grid's first side. Esc to stop.") + "\n" + size;
            if (!m_HasGrid) return size;

            string line = Translations.T("{0} by {1} blocks, {2} by {3}.", m_Grid.Columns, m_Grid.Rows,
                DisplayUnits.Length(m_Grid.Width), DisplayUnits.Length(m_Grid.Depth));
            if (GridAsksTheState())
            {
                line += " " + Translations.T("The state's roads are asked for one at a time: choose another road.");
            }
            else if (GameSession.TerraformContext != TerraformContext.ScenarioEditor)
            {
                line += " " + Translations.T("Costs {0}.", DisplayUnits.Money(m_GridCost));
                line += " " + Translations.T("Upkeep {0} a year.", DisplayUnits.Money(m_GridUpkeepCents / 100.0));
            }

            if (m_GridBadStreets > 0)
            {
                line += " " + Translations.T("{0} of {1} streets cannot be built (red).", m_GridBadStreets, m_GridStreets);
            }

            return Translations.T("Click to build the grid. Esc to stop.") + "\n" + line;
        }
    }
}
