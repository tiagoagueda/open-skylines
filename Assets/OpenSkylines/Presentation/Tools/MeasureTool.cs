using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Measures distance, height difference and area anywhere on the map
    /// (issue #705, maths in <see cref="MeasureMath"/>): click point after
    /// point and the hint reads the path out in the player's units, the point
    /// under the cursor included. With three points or more it also gives the
    /// area inside the outline. A click on the first point closes it; Enter
    /// finishes the path open. Heights are the ground's (the bed under water),
    /// not a bridge's deck. It changes nothing, so it sends no commands.
    /// </summary>
    public sealed class MeasureTool : MonoBehaviour
    {
        /// <summary>How near the first point, in pixels, a click closes the outline.</summary>
        const float ClosePixels = 14f;

        /// <summary>Points in one measurement at most.</summary>
        public const int MaxPoints = 200;

        const int Path = 0, Side = 1;

        public bool Armed { get; private set; }

        /// <summary>The measurement is done: the next click starts another.</summary>
        public bool Finished { get; private set; }

        /// <summary>The outline was closed on its first point.</summary>
        public bool Closed { get; private set; }

        /// <summary>What the points placed, and the one under the cursor, come to.</summary>
        public Measurement Result { get; private set; }

        readonly List<(double x, double z)> m_Points = new List<(double x, double z)>();
        readonly List<(double x, double z)> m_Measured = new List<(double x, double z)>();
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(2);
        Mesh m_Mesh;
        Material[] m_Materials;
        Vector2 m_RightPress;
        (double x, double z)? m_Hover;
        bool m_Changed;

        /// <summary>The points placed.</summary>
        public IReadOnlyList<(double x, double z)> Points => m_Points;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Measure tool" };
            m_Mesh.MarkDynamic();
            m_Materials = new[] { CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f)), CityMaterials.Unlit(new Color(0.75f, 0.7f, 0.5f)) };
        }

        void OnDestroy() => Destroy(m_Mesh);
        void OnEnable() => ToolCoordinator.Activated += OnToolActivated;

        void OnDisable()
        {
            ToolCoordinator.Activated -= OnToolActivated;
            Arm(false);
        }

        void OnToolActivated(object tool)
        {
            if (tool != (object)this) Arm(false);
        }

        public void Arm(bool on)
        {
            Armed = on;
            Clear();
            if (on) ToolCoordinator.Activate(this);
        }

        /// <summary>Starts over.</summary>
        public void Clear()
        {
            m_Points.Clear();
            m_Hover = null;
            Finished = Closed = false;
            m_Changed = true;
            Result = default;
        }

        /// <summary>Adds a point, starting over after a finished measurement.</summary>
        public void AddPoint(double x, double z)
        {
            if (Finished) Clear();
            if (m_Points.Count >= MaxPoints) return;
            if (m_Points.Count > 0 && MeasureMath.Distance(m_Points[m_Points.Count - 1], (x, z)) < 0.05) return;
            m_Points.Add((x, z));
            m_Changed = true;
        }

        /// <summary>Ends the measurement; <paramref name="close"/> joins the last point to the first.</summary>
        public void Finish(bool close)
        {
            if (m_Points.Count < 2) return;
            Closed = close && m_Points.Count >= 3;
            Finished = true;
            m_Hover = null;
            m_Changed = true;
        }

        void Update()
        {
            if (!Armed || !MapSession.HasMap) return;
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            {
                if (m_Points.Count > 0) Clear();
                else Arm(false);
                return;
            }

            if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)) Finish(false);
            Camera camera = Camera.main;
            if (mouse == null || camera == null) return;
            Vector2 pointer = mouse.position.ReadValue();

            // Right click takes a point back; a camera-rotate drag does not.
            if (mouse.rightButton.wasPressedThisFrame) m_RightPress = pointer;
            if (mouse.rightButton.wasReleasedThisFrame && (pointer - m_RightPress).sqrMagnitude < 25f)
            {
                if (m_Points.Count == 0) Arm(false);
                else if (Finished) Clear();
                else
                {
                    m_Points.RemoveAt(m_Points.Count - 1);
                    m_Changed = true;
                }
            }

            (double x, double z)? hover = null;
            if (!ToolCoordinator.IsOverPanel(pointer))
            {
                Ray ray = camera.ScreenPointToRay(pointer);
                if (MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
                {
                    if (mouse.leftButton.wasPressedThisFrame)
                    {
                        if (!Finished && m_Points.Count >= 3 && NearFirst(camera, pointer)) Finish(true);
                        else AddPoint(hit.x, hit.z);
                    }

                    if (!Finished) hover = (math.round(hit.x * 10f) / 10f, math.round(hit.z * 10f) / 10f);
                }
            }

            if (!hover.Equals(m_Hover))
            {
                m_Hover = hover;
                m_Changed = true;
            }

            if (m_Changed) Measure();
        }

        bool NearFirst(Camera camera, Vector2 pointer)
        {
            float x = (float)m_Points[0].x, z = (float)m_Points[0].z;
            Vector3 screen = camera.WorldToScreenPoint(new Vector3(x, MapSession.GroundHeight(x, z), z));
            return screen.z > 0f && Vector2.Distance(screen, pointer) <= ClosePixels;
        }

        void Measure()
        {
            m_Changed = false;
            m_Measured.Clear();
            m_Measured.AddRange(m_Points);
            // The point under the cursor counts too, until the measurement is finished.
            if (!Finished && m_Hover.HasValue && m_Points.Count > 0) m_Measured.Add(m_Hover.Value);
            Result = MeasureMath.Of(m_Measured, (px, pz) => MapSession.GroundHeight((float)px, (float)pz));
        }

        /// <summary>What to do and what has been measured, translated, in the player's units.</summary>
        public string Hint()
        {
            if (!Armed) return null;
            string text = Translations.T("Click to add points: on the first one to close the outline, Enter to finish. Right click takes one back; Esc clears, then leaves.");
            if (m_Measured.Count < 2) return text;
            Measurement m = Result;
            if (!Closed)
            {
                text += "\n" + Translations.T("Distance: {0} on the map, {1} along the ground.",
                    DisplayUnits.Length(m.PlanLength), DisplayUnits.Length(m.GroundLength));
                text += "\n" + Translations.T("Height difference, first to last point: {0} (slope {1}); {2} straight through the air.",
                    Signed(m.HeightDifference), DisplayUnits.Permille((int)System.Math.Round(m.Grade * 1000)), DisplayUnits.Length(m.Direct));
            }

            text += "\n" + Translations.T("On the way: {0} of climbing, {1} of falling; {2} between the lowest and highest ground.",
                DisplayUnits.Height(m.Climb), DisplayUnits.Height(m.Fall), DisplayUnits.Height(m.Highest - m.Lowest));
            if (m_Measured.Count >= 3)
            {
                text += "\n" + (m.Crosses
                    ? Translations.T("The outline crosses itself, so it has no area.")
                    : Translations.T("Area inside the outline: {0}; {1} round it.", DisplayUnits.SurveyArea(m.Area), DisplayUnits.Length(m.Perimeter)));
            }

            return text;
        }

        static string Signed(double metres) => (metres >= 0.05 ? "+" : string.Empty) + DisplayUnits.Height(System.Math.Abs(metres) < 0.05 ? 0 : metres);

        void LateUpdate()
        {
            if (!Armed || m_Measured.Count == 0 && m_Hover == null) return;
            Camera camera = Camera.main;
            if (camera == null || !MapSession.HasMap) return;
            m_Builder.Clear();
            for (int i = 1; i < m_Measured.Count; i++) Ribbon(camera, Path, m_Measured[i - 1], m_Measured[i]);
            if (m_Measured.Count >= 3) Ribbon(camera, Closed ? Path : Side, m_Measured[m_Measured.Count - 1], m_Measured[0]);
            foreach ((double x, double z) in m_Points) Dot(camera, new float3((float)x, 0f, (float)z));
            if (m_Hover.HasValue) Dot(camera, new float3((float)m_Hover.Value.x, 0f, (float)m_Hover.Value.z));

            m_Builder.ToMesh(m_Mesh);
            for (int i = 0; i < m_Materials.Length; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount == 0) continue;
                var rp = new RenderParams(m_Materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
            }
        }

        // Lines and dots keep a visible width however far the camera is.
        static float Thickness(Camera camera, float3 at) =>
            math.max(0.4f, math.distance((float3)camera.transform.position, new float3(at.x, MapSession.GroundHeight(at.x, at.z), at.z)) * 0.0015f);

        void Ribbon(Camera camera, int bucket, (double x, double z) a, (double x, double z) b)
        {
            var from = new float3((float)a.x, 0f, (float)a.z);
            var to = new float3((float)b.x, 0f, (float)b.z);
            float width = Thickness(camera, (from + to) * 0.5f);
            m_Builder.AddRibbon(bucket, from, to, bucket == Path ? width : width * 0.5f, 0.9f);
        }

        void Dot(Camera camera, float3 at) => m_Builder.AddDisc(Path, at, Thickness(camera, at) * 2.5f, 1f);
    }
}
