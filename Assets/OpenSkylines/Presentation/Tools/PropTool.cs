using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Precise placement of props and trees from the loaded packages: one at
    /// a time, or a row at an exact spacing along a line; and removal. The
    /// heading turns in steps of 15° (or 1°), positions can snap to a metre
    /// grid, and the hint reads out the exact position, heading, spacing and
    /// count. A ghost of the model shows where it goes, at its real size.
    /// Acts only through commands.
    /// </summary>
    public sealed class PropTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Single,
            Line,
            Remove,
        }

        public const float CoarseTurn = 15f;
        public const float FineTurn = 1f;
        public const float MinSpacing = 0.5f;
        public const float MaxSpacing = 100f;
        public static readonly float[] GridSizes = { 0f, 0.5f, 1f, 2f, 5f };

        public Mode CurrentMode { get; private set; }

        /// <summary>Full id of the asset placed (<c>core.europe-starter/tree-plane</c>).</summary>
        public string AssetId { get; private set; }

        /// <summary>Heading of a single prop, or the turn from the line's direction in a row, degrees clockwise.</summary>
        public float Yaw { get; private set; }

        /// <summary>Grid the position snaps to, metres; 0 for none.</summary>
        public float Grid { get; private set; }

        /// <summary>Distance between props in a row, metres.</summary>
        public float Spacing { get; private set; } = 8f;

        public float RemoveRadius { get; private set; } = 2f;

        public bool HasHover { get; private set; }
        public float2 Hover { get; private set; }

        /// <summary>Start of the row being drawn, while one is.</summary>
        public float2? LineStart { get; private set; }

        readonly List<float2> m_Points = new List<float2>();
        readonly List<float> m_Yaws = new List<float>();
        readonly RoadMeshBuilder m_Ring = new RoadMeshBuilder();
        Mesh m_RingMesh;

        void Awake() => m_RingMesh = new Mesh { name = "Prop tool ring" };
        void OnDestroy() => Destroy(m_RingMesh);
        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;
        void OnDisable() => ToolCoordinator.Activated -= OnToolActivated;

        void OnToolActivated(object tool)
        {
            if (tool != (object)this && CurrentMode != Mode.None) SetMode(Mode.None);
        }

        /// <summary>The asset to place; the first prop of the packages the calendar offers until one is picked.</summary>
        public CatalogAsset Asset
        {
            get
            {
                CatalogAsset a = AssetCatalog.Current.Find(AssetId);
                if (a == null)
                {
                    a = AssetCatalog.Current.Props.FirstOrDefault(p => AssetCalendar.Offered(p));
                    AssetId = a?.FullId;
                }

                return a;
            }
        }

        public bool IsOn(Mode mode) => CurrentMode == mode;

        public void SetMode(Mode mode)
        {
            CurrentMode = mode;
            LineStart = null;
            if (mode != Mode.None) ToolCoordinator.Activate(this);
        }

        public void Toggle(Mode mode) => SetMode(CurrentMode == mode ? Mode.None : mode);

        /// <summary>Picks the asset to place and turns placing on (single, unless a row is being made).</summary>
        public void Pick(string fullId)
        {
            AssetId = fullId;
            if (CurrentMode == Mode.None || CurrentMode == Mode.Remove) SetMode(Mode.Single);
        }

        public void Turn(float degrees) => Yaw = Wrap360(Yaw + degrees);

        public void SetYaw(float degrees) => Yaw = Wrap360(degrees);

        static float Wrap360(float degrees)
        {
            float d = degrees % 360f;
            return d < 0f ? d + 360f : d;
        }

        /// <summary>Next grid size: none, 0.5, 1, 2, 5 m.</summary>
        public void CycleGrid()
        {
            int i = System.Array.IndexOf(GridSizes, Grid);
            Grid = GridSizes[(i + 1) % GridSizes.Length];
        }

        public void SetSpacing(float metres) => Spacing = math.clamp(math.round(metres * 2f) / 2f, MinSpacing, MaxSpacing);

        public float2 SnapPoint(float2 p) => Grid > 0f ? math.round(p / Grid) * Grid : math.round(p * 100f) / 100f;

        /// <summary>Points and headings of a row from <paramref name="a"/> to <paramref name="b"/>, one every <see cref="Spacing"/>, both ends included when they fall on the spacing.</summary>
        public void Row(float2 a, float2 b, List<float2> points, List<float> yaws)
        {
            points.Clear();
            yaws.Clear();
            float length = math.distance(a, b);
            float2 dir = length > 1e-3f ? (b - a) / length : new float2(0f, 1f);
            float heading = math.degrees(math.atan2(dir.x, dir.y)) + Yaw;
            int count = (int)math.floor(length / Spacing + 1e-3f) + 1;
            count = math.min(count, PlaceAssetsCommand.MaxCopies);
            for (int i = 0; i < count; i++)
            {
                points.Add(a + dir * (Spacing * i));
                yaws.Add(heading);
            }
        }

        public string Hint()
        {
            CatalogAsset asset = Asset;
            string name = asset != null ? Translations.T(asset.Definition.Name) : Translations.T("No props in the loaded packages");
            string grid = Grid > 0f ? Translations.T("grid {0}", DisplayUnits.Length(Grid)) : Translations.T("no grid");
            string at = HasHover ? $"x {Hover.x.ToString("0.00", CultureInfo.InvariantCulture)} m, z {Hover.y.ToString("0.00", CultureInfo.InvariantCulture)} m" : string.Empty;
            string heading = Yaw.ToString("0.#", CultureInfo.InvariantCulture) + "°";
            switch (CurrentMode)
            {
                case Mode.Single:
                    return Translations.T("{0}: click to place. R turns 15°, Shift+R 1°, G changes the grid.", name) +
                           $"\n{at}, {heading}, {grid}" + PortHint(asset);
                case Mode.Line:
                    string row = LineStart.HasValue && HasHover
                        ? Translations.T("{0} in a row of {1}", m_Points.Count, DisplayUnits.Length(math.distance(LineStart.Value, Hover)))
                        : Translations.T("click where the row starts");
                    return Translations.T("{0}: click the start and the end of a row. [ and ] change the spacing, R turns them, G changes the grid.", name) +
                           $"\n{row}, {Translations.T("every {0}", DisplayUnits.Length(Spacing))}, {heading}, {grid}";
                case Mode.Remove:
                    return Translations.T("Click to remove the props and trees within {0}. [ and ] change the reach.", DisplayUnits.Length(RemoveRadius));
                default:
                    return null;
            }
        }

        /// <summary>A port facility's berths where it would stand, or why it cannot (issue #213); empty for anything else.</summary>
        string PortHint(CatalogAsset asset)
        {
            if (asset?.Definition.Port == null || !HasHover) return string.Empty;
            Unity.Entities.World world = Unity.Entities.World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return string.Empty;
            string text = OpenSkylines.Simulation.Transport.PortSession.Preview(world.EntityManager, asset, Hover, Yaw);
            return string.IsNullOrEmpty(text) ? string.Empty : "\n" + text;
        }

        void Update()
        {
            HasHover = false;
            if (CurrentMode == Mode.None || !MapSession.HasMap) return;
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (mouse == null) return;
            if (keyboard != null)
            {
                bool shift = keyboard.shiftKey.isPressed;
                if (keyboard.escapeKey.wasPressedThisFrame)
                {
                    if (LineStart.HasValue) LineStart = null;
                    else SetMode(Mode.None);
                    return;
                }

                if (keyboard.rKey.wasPressedThisFrame) Turn(shift ? FineTurn : CoarseTurn);
                if (keyboard.gKey.wasPressedThisFrame) CycleGrid();
                if (keyboard.leftBracketKey.wasPressedThisFrame)
                {
                    if (CurrentMode == Mode.Remove) RemoveRadius = math.max(0.5f, RemoveRadius / 1.5f);
                    else SetSpacing(Spacing - (Spacing > 10f ? 1f : 0.5f));
                }

                if (keyboard.rightBracketKey.wasPressedThisFrame)
                {
                    if (CurrentMode == Mode.Remove) RemoveRadius = math.min(RemovePlacedAssetsCommand.MaxRadius, RemoveRadius * 1.5f);
                    else SetSpacing(Spacing + (Spacing >= 10f ? 1f : 0.5f));
                }
            }

            if (mouse.rightButton.wasPressedThisFrame)
            {
                if (LineStart.HasValue) LineStart = null;
                else SetMode(Mode.None);
                return;
            }

            Vector2 pointer = mouse.position.ReadValue();
            Camera camera = Camera.main;
            if (camera == null || ToolCoordinator.IsOverPanel(pointer)) return;
            Ray ray = camera.ScreenPointToRay(pointer);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return;
            HasHover = true;
            Hover = CurrentMode == Mode.Remove ? hit.xz : SnapPoint(hit.xz);

            m_Points.Clear();
            m_Yaws.Clear();
            if (CurrentMode == Mode.Single)
            {
                m_Points.Add(Hover);
                m_Yaws.Add(Yaw);
            }
            else if (CurrentMode == Mode.Line && LineStart.HasValue)
            {
                Row(LineStart.Value, Hover, m_Points, m_Yaws);
            }

            if (!mouse.leftButton.wasPressedThisFrame) return;
            CatalogAsset asset = Asset;
            switch (CurrentMode)
            {
                case Mode.Single:
                    if (asset != null) CommandQueue.Enqueue(new PlaceAssetsCommand(asset.FullId, Hover, Yaw));
                    break;
                case Mode.Line:
                    if (!LineStart.HasValue)
                    {
                        LineStart = Hover;
                    }
                    else if (asset != null)
                    {
                        CommandQueue.Enqueue(new PlaceAssetsCommand(asset.FullId, m_Points.ToArray(), m_Yaws.ToArray()));
                        // The next row carries on from where this one ended, at the spacing.
                        LineStart = m_Points.Count > 0 ? m_Points[m_Points.Count - 1] : Hover;
                    }

                    break;
                case Mode.Remove:
                    CommandQueue.Enqueue(new RemovePlacedAssetsCommand(Hover, RemoveRadius));
                    break;
            }
        }

        void LateUpdate()
        {
            if (!HasHover || CurrentMode == Mode.None) return;
            if (CurrentMode == Mode.Remove || CurrentMode == Mode.Line && !LineStart.HasValue)
            {
                float3 centre = new float3(Hover.x, MapSession.GroundHeight(Hover.x, Hover.y), Hover.y);
                float radius = CurrentMode == Mode.Remove ? RemoveRadius : 0.5f;
                m_Ring.Clear();
                m_Ring.AddRing(centre, radius, math.max(0.1f, radius * 0.08f), 0.3f);
                m_Ring.ToMesh(m_RingMesh);
                Graphics.RenderMesh(new RenderParams(CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f))), m_RingMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
                if (CurrentMode == Mode.Remove) return;
            }

            // The ghost: the models themselves, where they will stand.
            CatalogAsset asset = Asset;
            if (asset == null) return;
            for (int i = 0; i < m_Points.Count; i++)
            {
                float2 p = m_Points[i];
                AssetModels.Draw(asset.Key, new Vector3(p.x, MapSession.GroundHeight(p.x, p.y), p.y), m_Yaws[i]);
            }
        }
    }
}
