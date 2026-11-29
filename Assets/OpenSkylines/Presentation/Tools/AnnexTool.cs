using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Annexing land from the map (issue #576): a round brush over a
    /// neighbour's land shows what it would take (hectares, and the residents
    /// and jobs of the neighbour's record that go with them) and, on a click,
    /// sends <see cref="AnnexTerritoryCommand"/>: the neighbour's assembly
    /// votes first, then the municipality's politics decides as the ruleset
    /// says. [ and ] resize the brush; right click or Escape stop. Acts only
    /// through the command.
    /// </summary>
    public sealed class AnnexTool : MonoBehaviour
    {
        public bool Armed { get; private set; }
        public float Radius { get; private set; } = 150f;

        /// <summary>The neighbour under the pointer, or 0.</summary>
        public byte Neighbour { get; private set; }

        public double Hectares { get; private set; }
        public int Residents { get; private set; }
        public int Jobs { get; private set; }

        /// <summary>The last annexation sent, to read its outcome.</summary>
        public AnnexTerritoryCommand Last { get; private set; }

        Mesh m_Mesh;
        Material m_Material;
        readonly RoadMeshBuilder m_Ring = new RoadMeshBuilder();
        bool m_HasHover;
        float3 m_Hover;

        // A neighbour's whole land, counted once per neighbour and layer change.
        byte m_CountedFor;
        long m_CellsOfNeighbour;
        uint m_CountedRevision;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Annex brush" };
            m_Material = CityMaterials.Unlit(new Color(0.95f, 0.75f, 0.2f));
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            Arm(false);
        }

        void OnDestroy() => Destroy(m_Mesh);

        void OnToolActivated(object tool)
        {
            if (tool != (object)this) Arm(false);
        }

        public void Arm(bool on)
        {
            Armed = on;
            Neighbour = 0;
            if (on) ToolCoordinator.Activate(this);
        }

        /// <summary>The hint for the toolbar (translated): the terms of what is under the brush.</summary>
        public string Hint()
        {
            if (!Armed) return Translations.T("Annex land of a neighbouring municipality: brush over its land bordering ours and click.");
            if (Neighbour == 0) return Translations.T("Point at a neighbour's land bordering the municipality. [ and ] resize; right click stops.");
            // The neighbour's own name first: generated on an invented map, and its mayor's to change (#626).
            string name = Core.Territory.NeighbourSession.Of(MapSession.Current)?.Find(Neighbour)?.Name;
            if (string.IsNullOrEmpty(name)) name = TerritoryLayer.NameOf(MapSession.Current, Neighbour);
            if (string.IsNullOrEmpty(name)) name = Translations.T("Neighbour {0}", Neighbour - 1);
            string outcome = Last?.Error != null ? Last.Error + " " : Last != null && Last.Proposed ? Translations.T("Proposed: it goes ahead once approved.") + " " : string.Empty;
            return outcome + Translations.T("Annex about {0} of {1}: about {2} residents and {3} jobs move in. Its assembly votes first, then the municipality's politics.",
                Core.Setup.DisplayUnits.Area(Hectares * 10_000), name, Residents, Jobs);
        }

        public void ResizeBrush(bool larger) =>
            Radius = larger ? math.min(AnnexTerritoryCommand.MaxRadius, Radius * 1.25f) : math.max(32f, Radius / 1.25f);

        void Update()
        {
            m_HasHover = false;
            Neighbour = 0;
            if (!Armed || !MapSession.HasMap) return;
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if ((keyboard != null && keyboard.escapeKey.wasPressedThisFrame) || (mouse != null && mouse.rightButton.wasPressedThisFrame))
            {
                Arm(false);
                return;
            }

            if (keyboard != null)
            {
                if (keyboard.leftBracketKey.wasPressedThisFrame) ResizeBrush(false);
                if (keyboard.rightBracketKey.wasPressedThisFrame) ResizeBrush(true);
            }

            if (mouse == null) return;
            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            TerrainMap map = MapSession.Current;
            if (!map.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            m_HasHover = true;
            m_Hover = hit;
            byte at = TerritoryLayer.At(map, hit.xz);
            NeighbourMunicipality record = TerritorySet.IsNeighbour(at) ? NeighbourSession.Of(map)?.Find(at) : null;
            if (record == null) return;
            Neighbour = at;
            Preview(map, record, hit.xz);
            if (mouse.leftButton.wasPressedThisFrame)
            {
                Last = new AnnexTerritoryCommand(at, hit.xz, Radius);
                CommandQueue.Enqueue(Last);
            }
        }

        // What the brush would take: its cells of the neighbour, and the record's share of residents and jobs.
        void Preview(TerrainMap map, NeighbourMunicipality record, float2 centre)
        {
            CategoryLayer layer = map.TerritoryCells;
            if (layer == null) return;
            if (m_CountedFor != record.Number || m_CountedRevision != layer.Revision)
            {
                m_CountedFor = record.Number;
                m_CountedRevision = layer.Revision;
                m_CellsOfNeighbour = BoundaryChanges.Count((i, j) => layer.Get(0, i, j), record.Number, layer.CellsX(0), layer.CellsZ(0));
            }

            int2 lo = math.max((int2)math.floor((centre - Radius - layer.Map.Min) / layer.CellSize), 0);
            int2 hi = math.min((int2)math.ceil((centre + Radius - layer.Map.Min) / layer.CellSize), new int2(layer.CellsX(0) - 1, layer.CellsZ(0) - 1));
            long cells = 0;
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    if (layer.Get(0, i, j) == record.Number && math.distance(layer.CellPosition(0, i, j), centre) <= Radius) cells++;
                }
            }

            Hectares = BoundaryChanges.Hectares(cells, layer.CellSize);
            Residents = NeighbourSet.ShareOf(record.Population, cells, m_CellsOfNeighbour);
            Jobs = NeighbourSet.ShareOf(record.Jobs, cells, m_CellsOfNeighbour);
        }

        void LateUpdate()
        {
            if (!Armed || !m_HasHover) return;
            m_Ring.Clear();
            m_Ring.AddRing(m_Hover, Radius, math.max(1.5f, Radius * 0.03f), 0.6f);
            m_Ring.ToMesh(m_Mesh);
            Graphics.RenderMesh(new RenderParams(m_Material), m_Mesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }
    }
}
