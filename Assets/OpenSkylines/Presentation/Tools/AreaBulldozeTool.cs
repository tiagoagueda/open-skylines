using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Clearing an area (issue #689): drag a rectangle, see what in it the
    /// filter takes lit up, and confirm (the panel's button or Enter). What
    /// goes is found by <see cref="AreaBulldoze"/> and removed by the ordinary
    /// commands, one each, at most <see cref="AreaSelection.MaxItems"/> a go.
    /// </summary>
    public sealed class AreaBulldozeTool : MonoBehaviour
    {
        const float PreviewY = 1f;
        const DemolitionFilter DefaultFilter = DemolitionFilter.All & ~DemolitionFilter.Underground;

        public bool Active { get; private set; }

        /// <summary>What the next confirmation takes. Underground is off until asked for: it is out of sight.</summary>
        public DemolitionFilter Filter { get; private set; } = DefaultFilter;

        /// <summary>True while the rectangle is being dragged.</summary>
        public bool Dragging { get; private set; }

        /// <summary>True while a rectangle waits to be confirmed.</summary>
        public bool Waiting => m_Found != null && !Dragging;

        /// <summary>What the rectangle holds, or null while there is none.</summary>
        public AreaBulldoze.Found Found => m_Found;

        /// <summary>What confirming would remove now: the filter's items the player's offices allow, bounded.</summary>
        public IReadOnlyList<AreaBulldoze.Item> Chosen => m_Chosen;

        /// <summary>Chosen things over the most one confirmation removes.</summary>
        public int LeftOut { get; private set; }

        /// <summary>Chosen things none of the player's offices may remove.</summary>
        public int NotAllowed { get; private set; }

        /// <summary>Raised when what the panel shows changes.</summary>
        public event System.Action Changed;

        float2 m_From;
        AreaSelection m_Area;
        AreaBulldoze.Found m_Found;
        readonly List<AreaBulldoze.Item> m_Chosen = new List<AreaBulldoze.Item>();

        Mesh m_AreaMesh, m_ItemMesh;
        readonly RoadMeshBuilder m_AreaBuilder = new RoadMeshBuilder();
        readonly RoadMeshBuilder m_ItemBuilder = new RoadMeshBuilder();
        Material m_AreaMaterial, m_ItemMaterial;
        bool m_ItemsStale;

        void Awake()
        {
            m_AreaMesh = new Mesh { name = "Area bulldoze rectangle" };
            m_ItemMesh = new Mesh { name = "Area bulldoze items" };
            m_AreaMaterial = CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f));
            m_ItemMaterial = CityMaterials.Unlit(new Color(0.95f, 0.2f, 0.15f));
        }

        void OnDestroy()
        {
            Destroy(m_AreaMesh);
            Destroy(m_ItemMesh);
        }

        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;
        void OnDisable() => ToolCoordinator.Activated -= OnToolActivated;

        void OnToolActivated(object tool)
        {
            if (tool != (object)this && Active) SetActive(false);
        }

        public void SetActive(bool active)
        {
            if (Active == active) return;
            Active = active;
            Clear();
            if (active) ToolCoordinator.Activate(this);
        }

        public bool Takes(DemolitionFilter kind) => (Filter & kind) != 0;

        public void Toggle(DemolitionFilter kind)
        {
            Filter ^= kind;
            Choose();
        }

        /// <summary>Forgets the rectangle.</summary>
        public void Clear()
        {
            Dragging = false;
            m_Found = null;
            Choose();
        }

        /// <summary>Removes what is chosen: looked up again first, as the city went on while the panel was up.</summary>
        public void Confirm()
        {
            if (!Waiting || !Look()) return;
            foreach (AreaBulldoze.Item item in m_Chosen) CommandQueue.Enqueue(item.Command);
            Clear();
        }

        bool Look()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return false;
            m_Found = AreaBulldoze.Find(world.EntityManager, m_Area);
            Choose();
            return true;
        }

        void Choose()
        {
            m_Chosen.Clear();
            LeftOut = 0;
            NotAllowed = 0;
            World world = World.DefaultGameObjectInjectionWorld;
            if (m_Found != null && world != null && world.IsCreated)
            {
                foreach (AreaBulldoze.Item item in m_Found.Items)
                {
                    if (!Takes(item.Kind)) continue;
                    // What no office of the player's allows is left out here, so one go does not fill the timeline with refusals.
                    // A territorial office's limits are checked as each command applies.
                    bool allowed = AreaBulldoze.StateRefusal(world.EntityManager, item.Command) == null;   // the state's lines (#818)
                    foreach (string needed in CommandPermissions.AllFor(item.Command, world.EntityManager))
                    {
                        allowed &= GovernanceSession.LocalMay(needed);
                    }

                    if (allowed) m_Chosen.Add(item);
                    else NotAllowed++;
                }

                LeftOut = AreaSelection.Bound(m_Chosen);
            }

            m_ItemsStale = true;
            Changed?.Invoke();
        }

        public string Hint()
        {
            if (Dragging)
            {
                return Translations.T("{0} by {1}. Let go to see what is inside.",
                    DisplayUnits.Length(m_Area.Width), DisplayUnits.Length(m_Area.Depth));
            }

            return Waiting
                ? Translations.T("Press Enter or use the panel to remove what is lit. Esc to drag again.")
                : Translations.T("Drag a rectangle over what to clear, up to {0} a side. Nothing goes until you confirm.",
                    DisplayUnits.Length(AreaSelection.MaxSide));
        }

        void Update()
        {
            if (!Active || !MapSession.HasMap) return;
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (mouse == null) return;

            bool cancel = mouse.rightButton.wasPressedThisFrame || (keyboard != null && keyboard.escapeKey.wasPressedThisFrame);
            if (cancel)
            {
                if (Dragging || m_Found != null) Clear();
                else SetActive(false);
                return;
            }

            if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame))
            {
                Confirm();
                return;
            }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            bool onMap = MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit);
            if (!Dragging)
            {
                if (!mouse.leftButton.wasPressedThisFrame || !onMap || ToolCoordinator.IsOverPanel(pointer)) return;
                m_Found = null;
                Dragging = true;
                m_From = hit.xz;
                m_Area = AreaSelection.Drag(m_From.x, m_From.y, m_From.x, m_From.y);
                Choose();
                return;
            }

            if (onMap) m_Area = AreaSelection.Drag(m_From.x, m_From.y, hit.x, hit.z);
            if (mouse.leftButton.isPressed) return;
            Dragging = false;
            // A click is not a rectangle.
            if (m_Area.Width < 1f || m_Area.Depth < 1f || !Look()) Clear();
        }

        void LateUpdate()
        {
            if (!Active || (!Dragging && m_Found == null)) return;
            var a = new float3(m_Area.MinX, 0f, m_Area.MinZ);
            var b = new float3(m_Area.MaxX, 0f, m_Area.MinZ);
            var c = new float3(m_Area.MaxX, 0f, m_Area.MaxZ);
            var d = new float3(m_Area.MinX, 0f, m_Area.MaxZ);
            m_AreaBuilder.Clear();
            Side(a, b);
            Side(b, c);
            Side(c, d);
            Side(d, a);
            Draw(m_AreaBuilder, m_AreaMesh, m_AreaMaterial, upload: true);

            if (m_ItemsStale)
            {
                m_ItemBuilder.Clear();
                foreach (AreaBulldoze.Item item in m_Chosen)
                {
                    if (item.IsPoint) m_ItemBuilder.AddDisc(item.Shape.A, item.HalfWidth, PreviewY + 0.02f);
                    else m_ItemBuilder.AddFlatStrip(item.Shape, item.Shape.Length(), PreviewY, item.HalfWidth);
                }
            }

            Draw(m_ItemBuilder, m_ItemMesh, m_ItemMaterial, m_ItemsStale);
            m_ItemsStale = false;
        }

        void Side(float3 from, float3 to)
        {
            Bezier3 line = Bezier3.Line(from, to);
            float length = line.Length();
            if (length > 0.5f) m_AreaBuilder.AddFlatStrip(line, length, PreviewY, 0.8f);
        }

        static void Draw(RoadMeshBuilder builder, Mesh mesh, Material material, bool upload)
        {
            if (upload) builder.ToMesh(mesh);
            var renderParams = new RenderParams(material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Graphics.RenderMesh(renderParams, mesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }
    }
}
