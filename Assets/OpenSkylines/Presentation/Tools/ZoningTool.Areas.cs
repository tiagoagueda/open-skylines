using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// The zoning tool's rectangle, strip and block fill (issue #687): the
    /// preview outlines the cells the click would change (the same selection
    /// the command makes, <see cref="ZoneAreas"/>).
    /// </summary>
    public sealed partial class ZoningTool
    {
        /// <summary>How the zoning and removing tools choose their land.</summary>
        public ZoneShape Shape { get; private set; } = ZoneShape.Brush;

        /// <summary>A strip's depth beyond the road's edge, metres.</summary>
        public float StripDepth { get; private set; } = ZoneSelection.DefaultDepth;

        /// <summary>Chooses the shape; a zoning or removing tool stays on.</summary>
        public void SetShape(ZoneShape shape)
        {
            Shape = shape;
            ResetArea();
        }

        public void StepStripDepth(bool deeper) =>
            StripDepth = math.clamp(StripDepth + (deeper ? ZoneSelection.DepthStep : -ZoneSelection.DepthStep), ZoneSelection.MinDepth, ZoneSelection.MaxDepth);

        bool m_Dragging;
        float2 m_Anchor;
        ulong m_LastStrip;
        int m_LastStripSide;

        ZoneAreas m_Areas;
        World m_AreasWorld;
        Mesh m_AreaMesh;
        readonly List<int2> m_AreaCells = new List<int2>();
        readonly HashSet<int2> m_AreaSet = new HashSet<int2>();
        readonly List<Vector3> m_AreaVertices = new List<Vector3>();
        readonly List<int> m_AreaLines = new List<int>();
        string m_AreaProblem;
        (ZoneShape shape, int2 cell, float depth, uint roads, string zone, Mode mode) m_AreaKey;
        bool m_AreaBuilt;

        void ResetArea()
        {
            m_Dragging = false;
            m_LastStrip = 0;
            m_AreaBuilt = false;
            m_AreaProblem = null;
        }

        /// <summary>Gives up a rectangle being dragged; false when none was.</summary>
        bool CancelDrag()
        {
            if (!m_Dragging) return false;
            m_Dragging = false;
            return true;
        }

        void DestroyAreaMesh()
        {
            if (m_AreaMesh != null) Destroy(m_AreaMesh);
        }

        ZoneAreas Areas()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return null;
            if (m_Areas == null || world != m_AreasWorld)
            {
                m_AreasWorld = world;
                m_Areas = new ZoneAreas(PlotService.RoadsOverride ?? new EcsRoadFrontage(world.EntityManager));
                m_AreaBuilt = false;
            }

            return m_Areas;
        }

        void UpdateArea(Mouse mouse, float2 at)
        {
            string zone = CurrentMode == Mode.Paint ? ZoneId : null;
            switch (Shape)
            {
                case ZoneShape.Rectangle:
                    if (mouse.leftButton.wasPressedThisFrame)
                    {
                        m_Dragging = true;
                        m_Anchor = at;
                    }
                    else if (m_Dragging && mouse.leftButton.wasReleasedThisFrame)
                    {
                        m_Dragging = false;
                        CommandQueue.Enqueue(ZoneAreaCommand.Rectangle(m_Anchor, at, zone));
                    }
                    else if (m_Dragging && !mouse.leftButton.isPressed)
                    {
                        m_Dragging = false; // let go over a panel
                    }

                    break;
                case ZoneShape.Strip:
                {
                    if (!mouse.leftButton.isPressed)
                    {
                        m_LastStrip = 0;
                        break;
                    }

                    ZoneAreas areas = Areas();
                    if (areas != null && areas.StripAt(at, StripDepth, out RoadEdge edge, out int side))
                    {
                        // Held down, each stretch the pointer passes along is zoned once.
                        if (mouse.leftButton.wasPressedThisFrame || edge.Key != m_LastStrip || side != m_LastStripSide)
                        {
                            CommandQueue.Enqueue(ZoneAreaCommand.Strip(at, StripDepth, zone));
                            m_LastStrip = edge.Key;
                            m_LastStripSide = side;
                        }
                    }
                    else if (mouse.leftButton.wasPressedThisFrame)
                    {
                        CommandQueue.Enqueue(ZoneAreaCommand.Strip(at, StripDepth, zone)); // says why not at the pointer
                    }

                    break;
                }

                case ZoneShape.Fill:
                    if (mouse.leftButton.wasPressedThisFrame) CommandQueue.Enqueue(ZoneAreaCommand.Fill(at, zone));
                    break;
            }
        }

        string AreaHint()
        {
            switch (Shape)
            {
                case ZoneShape.Rectangle:
                    return Translations.T("Drag a rectangle with the left button.");
                case ZoneShape.Strip:
                    return Translations.T("Click a road, or beside it, to zone along it, {0} deep. On the road: both sides. [ and ] change the depth.",
                        DisplayUnits.Length(StripDepth));
                default:
                    return Translations.T("Click inside a block closed in by roads or water to fill it.")
                        + (m_AreaProblem != null ? "\n" + Translations.T(m_AreaProblem) : string.Empty);
            }
        }

        /// <summary>Works out the cells a click here would take, again only when the pointer's cell, the roads or the choice change.</summary>
        void RefreshAreaCells(TerrainMap map)
        {
            ZoneAreas areas = Areas();
            if (areas == null) return;
            ZoneGrid grid = ZoneAreas.GridOf(map);
            (int x, int z) = grid.CellAt(Hover.x, Hover.z);
            World world = World.DefaultGameObjectInjectionWorld;
            uint roads = (PlotService.RoadsOverride ?? new EcsRoadFrontage(world.EntityManager)).Version;
            var key = (Shape, new int2(x, z), Shape == ZoneShape.Strip ? StripDepth : 0f, roads, ZoneId, CurrentMode);
            if (m_AreaBuilt && key.Equals(m_AreaKey)) return; // not ==: int2's gives a bool2
            m_AreaBuilt = true;
            m_AreaKey = key;

            float2 at = new float2(grid.X(x), grid.Z(z));
            m_AreaProblem = areas.Select(map, Shape, Shape == ZoneShape.Fill ? at : Hover.xz, at, StripDepth, m_AreaCells);
            ZoneRules zone = CurrentMode == Mode.Paint ? ZoneCatalog.Find(ZoneId) : null;
            bool editor = GameSession.IsScenarioEditor;
            m_AreaSet.Clear();
            foreach (int2 cell in m_AreaCells)
            {
                float2 p = map.Zoning.CellPosition(0, cell.x, cell.y);
                if (ZoningMap.Allowed(map, zone, p) && TerritoryLayer.MayPlan(map, p, editor)) m_AreaSet.Add(cell);
            }

            BuildAreaOutline(map);
        }

        /// <summary>The edges between cells taken and cells left, as lines on the ground.</summary>
        void BuildAreaOutline(TerrainMap map)
        {
            m_AreaVertices.Clear();
            m_AreaLines.Clear();
            float half = map.Zoning.CellSize * 0.5f;
            foreach (int2 cell in m_AreaSet)
            {
                float2 c = map.Zoning.CellPosition(0, cell.x, cell.y);
                if (!m_AreaSet.Contains(cell + new int2(-1, 0))) AddEdge(map, c + new float2(-half, -half), c + new float2(-half, half));
                if (!m_AreaSet.Contains(cell + new int2(1, 0))) AddEdge(map, c + new float2(half, -half), c + new float2(half, half));
                if (!m_AreaSet.Contains(cell + new int2(0, -1))) AddEdge(map, c + new float2(-half, -half), c + new float2(half, -half));
                if (!m_AreaSet.Contains(cell + new int2(0, 1))) AddEdge(map, c + new float2(-half, half), c + new float2(half, half));
            }

            UploadArea();
        }

        void AddEdge(TerrainMap map, float2 a, float2 b)
        {
            m_AreaLines.Add(m_AreaVertices.Count);
            m_AreaVertices.Add(new Vector3(a.x, map.HeightAt(a) + 0.7f, a.y));
            m_AreaLines.Add(m_AreaVertices.Count);
            m_AreaVertices.Add(new Vector3(b.x, map.HeightAt(b) + 0.7f, b.y));
        }

        void UploadArea()
        {
            if (m_AreaMesh == null) m_AreaMesh = new Mesh { name = "Zoning area" };
            m_AreaMesh.Clear();
            m_AreaMesh.indexFormat = m_AreaVertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            m_AreaMesh.SetVertices(m_AreaVertices);
            m_AreaMesh.SetIndices(m_AreaLines, MeshTopology.Lines, 0, false);
            m_AreaMesh.RecalculateBounds();
        }

        void DrawArea(TerrainMap map)
        {
            if (Shape == ZoneShape.Rectangle)
            {
                // The rectangle's own edges: from the anchor while dragging, a mark at the pointer otherwise.
                float2 from = m_Dragging ? m_Anchor : Hover.xz - 2f;
                float2 to = m_Dragging ? Hover.xz : Hover.xz + 2f;
                AreaSelection area = AreaSelection.Drag(from.x, from.y, to.x, to.y);
                m_AreaVertices.Clear();
                m_AreaLines.Clear();
                AddSide(map, new float2(area.MinX, area.MinZ), new float2(area.MaxX, area.MinZ));
                AddSide(map, new float2(area.MaxX, area.MinZ), new float2(area.MaxX, area.MaxZ));
                AddSide(map, new float2(area.MaxX, area.MaxZ), new float2(area.MinX, area.MaxZ));
                AddSide(map, new float2(area.MinX, area.MaxZ), new float2(area.MinX, area.MinZ));
                UploadArea();
                m_AreaBuilt = false;
            }
            else
            {
                RefreshAreaCells(map);
            }

            if (m_AreaMesh != null && m_AreaMesh.vertexCount > 0)
            {
                Graphics.RenderMesh(new RenderParams(m_HoverMaterial), m_AreaMesh, 0, Matrix4x4.identity);
            }
        }

        /// <summary>A long side in pieces, so it follows the ground.</summary>
        void AddSide(TerrainMap map, float2 a, float2 b)
        {
            int pieces = math.max(1, (int)math.ceil(math.distance(a, b) / 8f));
            for (int k = 0; k < pieces; k++)
            {
                AddEdge(map, math.lerp(a, b, k / (float)pieces), math.lerp(a, b, (k + 1) / (float)pieces));
            }
        }
    }
}
