using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using OpenSkylines.Presentation.Terrain;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Shows the land-use plan over the terrain (L) and paints it; the HUD shows
    /// its legend, where a class is picked as the brush (UI/Hud/LandUseLegend.cs).
    /// Painting goes through <see cref="ChangeLandUsePlanCommand"/>, so it is
    /// permission-checked, kept with the map in saved games and replayed like
    /// any command. In the scenario editor (F9) the plan changes as the brush
    /// moves; in a game a whole stroke is one request, which goes through
    /// politics where the ruleset says (decision kind <c>land_use_plan_change</c>)
    /// and changes the plan once approved. Until then the change shows striped
    /// in its new class's colour over the plan (<see cref="PendingLandUsePlan"/>,
    /// <see cref="TerrainRenderer.OverlayMarks"/>). Ctrl+Z (or the legend's undo) puts
    /// back what the last stroke changed, through the same gate.
    /// </summary>
    public sealed class LandUseTool : MonoBehaviour
    {
        /// <summary>Strokes that can be undone, at most.</summary>
        public const int UndoDepth = 32;

        /// <summary>Points in one stroke, at most (a game's stroke is one proposal).</summary>
        const int MaxStrokePoints = 256;

        sealed class Stroke
        {
            public readonly List<ChangeLandUsePlanCommand> Commands = new List<ChangeLandUsePlanCommand>();
        }

        bool m_Shown;
        LandUse? m_Brush;
        float m_Radius = 60f;
        bool m_HasHover;
        float3 m_Hover;
        Mesh m_BrushMesh;
        readonly RoadMeshBuilder m_Builder = new RoadMeshBuilder();
        Material m_BrushMaterial;

        // The stroke being painted: the scenario editor's commands so far, or a game's points waiting for the release.
        Stroke m_Stroke;
        readonly List<float3> m_StrokePoints = new List<float3>();
        float2 m_LastDab = new float2(float.NaN);
        bool m_StrokeInEditor;

        readonly List<Stroke> m_Undo = new List<Stroke>();
        TerrainMap m_UndoMap;

        // The last request sent from a game or by undo, for the legend to say what came of it.
        ChangeLandUsePlanCommand m_LastChange;
        RestoreLandUsePlanCommand m_LastRestore;

        // The plan changes waiting for politics, as marks over the overlay (class + 1; 0 none): drawn only, never saved.
        CategoryLayer m_Pending;
        TerrainMap m_PendingMap;
        readonly List<int2> m_PendingCells = new List<int2>();
        long m_PendingKey = -1;
        int m_PendingCount;
        float m_NextPendingCheck;

        void Awake()
        {
            m_BrushMesh = new Mesh { name = "Land use brush" };
            m_BrushMaterial = CityMaterials.Unlit(new Color(1f, 1f, 1f));
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void Start()
        {
            if (Debugging.DevCommandLine.Has("-oslanduse"))
            {
                Show(true);
            }
        }

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            Show(false);
        }

        void OnDestroy()
        {
            Destroy(m_BrushMesh);
            DropPending();
        }

        void OnToolActivated(object tool)
        {
            if (tool != (object)this) Pick(null);
        }

        public bool Shown => m_Shown;

        /// <summary>The class being painted, or null.</summary>
        public LandUse? Brush => m_Brush;

        /// <summary>The brush radius in metres.</summary>
        public float Radius => m_Radius;

        /// <summary>Picks a class to paint, or none; picking makes this the active tool.</summary>
        public void Pick(LandUse? use)
        {
            if (use != m_Brush) EndStroke(send: false);
            m_Brush = use;
            if (use != null) ToolCoordinator.Activate(this);
        }

        public void Show(bool shown)
        {
            m_Shown = shown;
            TerrainRenderer.Overlay = shown && MapSession.HasMap ? MapSession.Current.LandUsePlan : null;
            TerrainRenderer.OverlayColours = v => LandUsePlan.Colour((LandUse)v);
            if (shown && MapSession.HasMap)
            {
                RefreshPending(force: true);
                TerrainRenderer.OverlayMarks = m_Pending;
                TerrainRenderer.OverlayMarkColours = v => LandUsePlan.Colour((LandUse)(v - 1));
            }
            else if (TerrainRenderer.OverlayMarks == m_Pending)
            {
                TerrainRenderer.OverlayMarks = null;
                TerrainRenderer.OverlayMarkColours = null;
            }

            if (!shown) Pick(null);
        }

        /// <summary>How many land-use plan changes are waiting for a decision (striped on the overlay).</summary>
        public int PendingCount => m_PendingCount;

        /// <summary>
        /// Marks the cells the open proposals would change (see
        /// <see cref="PendingLandUsePlan"/>) in the layer the overlay stripes.
        /// Rebuilt only when the proposals waiting or the plan change.
        /// </summary>
        void RefreshPending(bool force)
        {
            if (!MapSession.HasMap)
            {
                DropPending();
                return;
            }

            TerrainMap map = MapSession.Current;
            CategoryLayer plan = map.LandUsePlan;
            if (m_PendingMap != map || m_Pending == null)
            {
                DropPending();
                m_PendingMap = map;
                m_Pending = new CategoryLayer("landuse.pending", map.Definition, plan.CellFactor, new UniformCategorySource(0));
                force = true;
            }

            IReadOnlyList<Core.Politics.Proposal> proposals = Core.Politics.PoliticsSession.Current?.Proposals;
            long key = plan.Revision;
            int count = 0;
            if (proposals != null)
            {
                foreach (Core.Politics.Proposal p in proposals)
                {
                    if (!PendingLandUsePlan.IsPending(p)) continue;
                    count++;
                    key = unchecked(key * 1_000_003L + p.Id + 1);
                }
            }

            key = unchecked(key * 31 + count);
            if (!force && key == m_PendingKey) return;
            m_PendingKey = key;
            m_PendingCount = count;

            if (m_PendingCells.Count > 0)
            {
                m_Pending.SetCells(m_PendingCells, 0);
                m_PendingCells.Clear();
            }

            if (count == 0) return;
            var byUse = new Dictionary<LandUse, List<int2>>();
            foreach (PlanCell c in PendingLandUsePlan.Cells(proposals, map))
            {
                if (!byUse.TryGetValue(c.Use, out List<int2> list)) byUse[c.Use] = list = new List<int2>();
                list.Add(c.Cell);
                m_PendingCells.Add(c.Cell);
            }

            foreach (KeyValuePair<LandUse, List<int2>> entry in byUse)
            {
                m_Pending.SetCells(entry.Value, (byte)(entry.Key + 1));
            }
        }

        void DropPending()
        {
            if (TerrainRenderer.OverlayMarks != null && TerrainRenderer.OverlayMarks == m_Pending)
            {
                TerrainRenderer.OverlayMarks = null;
                TerrainRenderer.OverlayMarkColours = null;
            }

            m_Pending?.Dispose();
            m_Pending = null;
            m_PendingMap = null;
            m_PendingCells.Clear();
            m_PendingKey = -1;
            m_PendingCount = 0;
        }

        /// <summary>Makes the brush larger or smaller ([ and ]).</summary>
        public void ResizeBrush(bool larger) =>
            m_Radius = larger ? math.min(PaintZoneCommand.MaxRadius, m_Radius * 1.25f) : math.max(16f, m_Radius / 1.25f);

        /// <summary>Whether a stroke can be undone now (the last one has been applied).</summary>
        public bool CanUndo => LastUndoable() >= 0;

        /// <summary>
        /// Puts back what the last stroke changed (Ctrl+Z). Goes through the same
        /// gate as painting: free in the scenario editor, through politics in a
        /// game where the ruleset says. Zoning the stroke cleared does not come back.
        /// </summary>
        public void Undo()
        {
            int index = LastUndoable();
            if (index < 0)
            {
                return;
            }

            Stroke stroke = m_Undo[index];
            m_Undo.RemoveAt(index);
            List<PlanCell> cells = Restoring(stroke);
            if (cells.Count == 0)
            {
                return;
            }

            m_LastChange = null;
            m_LastRestore = new RestoreLandUsePlanCommand(cells, PlanAuthority.Player, GameSession.IsScenarioEditor);
            CommandQueue.Enqueue(m_LastRestore);
        }

        /// <summary>
        /// English for the legend about the last request sent from a game or by
        /// undo: proposed to politics, or refused; null when there is nothing to say.
        /// </summary>
        public string Status
        {
            get
            {
                if (m_LastChange != null && m_LastChange.Applied && m_LastChange.CellsChanged <= 0) return m_LastChange.Reason;
                if (m_LastRestore != null && m_LastRestore.Applied && m_LastRestore.CellsChanged <= 0) return m_LastRestore.Reason;
                return null;
            }
        }

        /// <summary>
        /// The cells to put back to undo a stroke: what each was before the first
        /// command of the stroke that changed it.
        /// </summary>
        static List<PlanCell> Restoring(Stroke stroke)
        {
            var seen = new HashSet<int2>();
            var cells = new List<PlanCell>();
            foreach (ChangeLandUsePlanCommand command in stroke.Commands)
            {
                foreach (PlanCell c in command.Before)
                {
                    if (seen.Add(c.Cell)) cells.Add(c);
                }
            }

            return cells;
        }

        /// <summary>The newest stroke that can be undone, dropping strokes that changed nothing; -1 when none is ready.</summary>
        int LastUndoable()
        {
            if (!MapSession.HasMap || MapSession.Current != m_UndoMap)
            {
                m_Undo.Clear();
                m_UndoMap = MapSession.HasMap ? MapSession.Current : null;
                return -1;
            }

            for (int i = m_Undo.Count - 1; i >= 0; i--)
            {
                bool ready = true, changed = false;
                foreach (ChangeLandUsePlanCommand command in m_Undo[i].Commands)
                {
                    // Not applied with nothing left in the queue: refused (the office does not allow it).
                    ready &= command.Applied || CommandQueue.PendingCount == 0;
                    changed |= command.Before.Count > 0;
                }

                if (!ready) return -1;
                if (changed) return i;
                m_Undo.RemoveAt(i);
            }

            return -1;
        }

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null) return;

            if (keyboard.lKey.wasPressedThisFrame && ToolCoordinator.PlainKeys(keyboard)) Show(!m_Shown);
            if (m_Shown && MapSession.HasMap && TerrainRenderer.Overlay != MapSession.Current.LandUsePlan) Show(true);
            if (m_Shown && MapSession.HasMap && Time.unscaledTime >= m_NextPendingCheck)
            {
                // Proposals open and close as the days pass: keep the stripes up to date.
                m_NextPendingCheck = Time.unscaledTime + 0.5f;
                RefreshPending(force: false);
                if (TerrainRenderer.OverlayMarks != m_Pending) Show(true);
            }

            m_HasHover = false;
            if (!m_Shown || !MapSession.HasMap) return;
            if (keyboard.zKey.wasPressedThisFrame && keyboard.ctrlKey.isPressed) Undo();
            if (m_Brush == null) return;
            if (keyboard.escapeKey.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame) { Pick(null); return; }
            if (keyboard.leftBracketKey.wasPressedThisFrame) ResizeBrush(false);
            if (keyboard.rightBracketKey.wasPressedThisFrame) ResizeBrush(true);

            if (!mouse.leftButton.isPressed)
            {
                EndStroke(send: true);
            }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out m_Hover)) return;
            m_HasHover = true;

            if (mouse.leftButton.wasPressedThisFrame)
            {
                EndStroke(send: true);
                m_Stroke = new Stroke();
                m_StrokeInEditor = GameSession.IsScenarioEditor;
                m_LastDab = new float2(float.NaN);
            }

            if (m_Stroke != null && mouse.leftButton.isPressed &&
                (float.IsNaN(m_LastDab.x) || math.distance(m_LastDab, m_Hover.xz) > m_Radius * 0.3f))
            {
                m_LastDab = m_Hover.xz;
                if (m_StrokeInEditor)
                {
                    // The scenario editor sees the plan change as the brush moves.
                    var command = new ChangeLandUsePlanCommand(new[] { m_Hover.xz }, m_Radius, m_Brush.Value, PlanAuthority.Player, inScenarioEditor: true);
                    m_Stroke.Commands.Add(command);
                    CommandQueue.Enqueue(command);
                }
                else if (m_StrokePoints.Count < MaxStrokePoints)
                {
                    m_StrokePoints.Add(m_Hover);
                }
            }
        }

        /// <summary>Finishes the stroke: a game's points become one request; the stroke goes on the undo stack.</summary>
        void EndStroke(bool send)
        {
            Stroke stroke = m_Stroke;
            m_Stroke = null;
            if (stroke == null)
            {
                m_StrokePoints.Clear();
                return;
            }

            if (!m_StrokeInEditor && send && m_StrokePoints.Count > 0 && m_Brush != null)
            {
                var centres = new List<float2>(m_StrokePoints.Count);
                foreach (float3 p in m_StrokePoints) centres.Add(p.xz);
                var command = new ChangeLandUsePlanCommand(centres, m_Radius, m_Brush.Value, PlanAuthority.Player, inScenarioEditor: false);
                stroke.Commands.Add(command);
                m_LastRestore = null;
                m_LastChange = command;
                CommandQueue.Enqueue(command);
            }

            m_StrokePoints.Clear();
            if (stroke.Commands.Count == 0)
            {
                return;
            }

            if (MapSession.HasMap && MapSession.Current != m_UndoMap)
            {
                m_Undo.Clear();
                m_UndoMap = MapSession.Current;
            }

            m_Undo.Add(stroke);
            if (m_Undo.Count > UndoDepth) m_Undo.RemoveAt(0);
        }

        void LateUpdate()
        {
            if (!m_HasHover && m_StrokePoints.Count == 0) return;
            m_Builder.Clear();
            float width = math.max(1.5f, m_Radius * 0.03f);
            if (m_HasHover) m_Builder.AddRing(m_Hover, m_Radius, width, 0.6f);

            // A game's stroke waiting for the release: where the request will be.
            foreach (float3 p in m_StrokePoints) m_Builder.AddRing(p, m_Radius, width * 0.5f, 0.6f);
            m_Builder.ToMesh(m_BrushMesh);
            Graphics.RenderMesh(new RenderParams(m_BrushMaterial), m_BrushMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }
    }
}
