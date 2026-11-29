using System;
using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// What one <see cref="PathTool"/> builds (issue #569): how many points it
    /// takes, how it checks and prices them before the click, and the command
    /// that builds them. The same command the console sends.
    /// </summary>
    public sealed class PathToolSpec
    {
        /// <summary>The HUD tool's id.</summary>
        public string Id;

        /// <summary>Points needed before it can build; with <see cref="MaxPoints"/> reached it builds at once, else Enter builds.</summary>
        public int MinPoints = 2;
        public int MaxPoints = 64;

        /// <summary>Shift-click adds a bend instead of a stop (a monorail's beam through a curve).</summary>
        public bool Bends;

        /// <summary>Half the preview ribbon's width, metres.</summary>
        public float HalfWidth = 1.5f;

        /// <summary>What to do, in English (translated when shown): "Click the stations in order...".</summary>
        public string Instructions;

        /// <summary>Values <see cref="Instructions"/> holds, read when shown so they follow the units chosen (#776); null for none.</summary>
        public Func<object[]> InstructionValues;

        /// <summary>
        /// Checks the points as they would be built (stops marks which are
        /// stops, not bends): null when they can be, else why not
        /// (translatable). <paramref name="quote"/> says what it would be and
        /// cost, translated, when it can.
        /// </summary>
        public Func<EntityManager, IReadOnlyList<float3>, IReadOnlyList<bool>, (string reason, string quote)> Check;

        /// <summary>The command that builds the points.</summary>
        public Func<IReadOnlyList<float3>, IReadOnlyList<bool>, ISimCommand> Make;

        /// <summary>What the applied command says (translated), or null while it has not applied.</summary>
        public Func<ISimCommand, string> Result;

        /// <summary>
        /// A tool that acts on what is already built (take down, repair, a gate):
        /// for the point under the cursor, what a click would do (translated)
        /// and the command, or (null, null) when nothing is there. Set, the
        /// tool picks instead of drawing: no points, a click sends the command.
        /// </summary>
        public Func<EntityManager, float3, (string what, ISimCommand command)> Pick;

        /// <summary>
        /// What else to draw on the map while the tool is open, as segments (in the
        /// marks' colour): a helicopter line's corridor for the points so far and the
        /// cursor, a service area's edge. Asked again when the points or cursor move,
        /// and once a second. Null for nothing.
        /// </summary>
        public Func<EntityManager, IReadOnlyList<float3>, IReadOnlyList<(float2 a, float2 b)>> Overlay;

        /// <summary>Half the overlay's lines' width, metres.</summary>
        public float OverlayHalfWidth = 3f;

        /// <summary>A brush: the radius of the ring drawn round the cursor, metres; null for none.</summary>
        public Func<float> HoverRing;

        /// <summary>A brush's size: called with -1 for <c>[</c> (smaller) and +1 for <c>]</c> (larger).</summary>
        public Action<int> ResizeRing;
    }

    /// <summary>
    /// A click tool for what is built along points (issue #569): monorails,
    /// street lifts, airports' runways, oil pipelines, walls, levees, quays,
    /// canals and irrigation canals. Click the points; a tool of two points
    /// builds on the second click, others when Enter is pressed. Right click
    /// or Esc takes the last point back. The preview is checked and priced as
    /// it moves (<see cref="PathToolSpec.Check"/>), and every change goes
    /// through the spec's command, read back with <see cref="SentCommands"/>.
    /// One component serves every spec; the HUD picks which.
    /// </summary>
    public sealed class PathTool : MonoBehaviour
    {
        public PathToolSpec Spec { get; private set; }
        public string LastMessage { get; private set; }

        readonly List<float3> m_Points = new List<float3>();
        readonly List<bool> m_Stops = new List<bool>();
        bool m_HasHover;
        float3 m_Hover;
        Vector2 m_RightPress;
        ISimCommand m_Pending;
        PathToolSpec m_PendingSpec;

        // The preview's check, worked out again only when the points or the cursor move.
        readonly List<float3> m_Checked = new List<float3>();
        string m_Reason;
        string m_Quote;
        string m_Picked;

        // What the spec draws besides the points (a corridor, an area's edge), and when it was last asked.
        IReadOnlyList<(float2 a, float2 b)> m_Overlay;
        float m_OverlayAt = float.NegativeInfinity;
        bool m_OverlayStale = true;

        Mesh m_Mesh;
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(3);
        Material m_Ok, m_No, m_Mark;

        public bool IsActive => Spec != null;

        public bool Is(string id) => Spec != null && Spec.Id == id;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Path tool preview" };
            m_Mesh.MarkDynamic();
            m_Ok = CityMaterials.Unlit(new Color(0.35f, 0.65f, 1f));
            m_No = CityMaterials.Unlit(new Color(1f, 0.35f, 0.3f));
            m_Mark = CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f));
        }

        void OnDestroy() => Destroy(m_Mesh);
        void OnEnable() => ToolCoordinator.Activated += OnOtherTool;
        void OnDisable() => ToolCoordinator.Activated -= OnOtherTool;

        void OnOtherTool(object tool)
        {
            if (tool != (object)this)
            {
                Leave();
            }
        }

        public void Select(PathToolSpec spec)
        {
            if (spec == null)
            {
                return;
            }

            Spec = spec;
            Clear();
            LastMessage = null;
            ToolCoordinator.Activate(this);
        }

        public void Leave()
        {
            Spec = null;
            Clear();
        }

        void Clear()
        {
            m_Points.Clear();
            m_Stops.Clear();
            m_Checked.Clear();
            m_Reason = m_Quote = m_Picked = null;
            m_Overlay = null;
            m_OverlayStale = true;
        }

        void RefreshOverlay(EntityManager em, IReadOnlyList<float3> points)
        {
            if (Spec?.Overlay == null)
            {
                m_Overlay = null;
                return;
            }

            if (!m_OverlayStale && Time.unscaledTime - m_OverlayAt < 1f)
            {
                return;
            }

            m_OverlayStale = false;
            m_OverlayAt = Time.unscaledTime;
            m_Overlay = Spec.Overlay(em, points);
        }

        void Update()
        {
            CollectResult();
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null || Spec == null)
            {
                m_HasHover = false;
                return;
            }

            if (mouse.rightButton.wasPressedThisFrame) m_RightPress = mouse.position.ReadValue();
            bool rightClick = mouse.rightButton.wasReleasedThisFrame && (mouse.position.ReadValue() - m_RightPress).sqrMagnitude < 25f;
            if (keyboard.escapeKey.wasPressedThisFrame || rightClick)
            {
                if (m_Points.Count > 0)
                {
                    m_Points.RemoveAt(m_Points.Count - 1);
                    m_Stops.RemoveAt(m_Stops.Count - 1);
                    m_Checked.Clear();
                }
                else
                {
                    Leave();
                }

                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            bool enter = keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame;
            if (enter && m_Points.Count >= Spec.MinPoints)
            {
                (string reason, _) = Spec.Check(em, m_Points, m_Stops);
                if (reason == null) Build();
                else LastMessage = Translations.T(reason);
                return;
            }

            m_HasHover = false;
            Vector2 pointer = mouse.position.ReadValue();
            if (ToolCoordinator.IsOverPanel(pointer) || !TryGround(pointer, out float3 ground))
            {
                return;
            }

            m_HasHover = true;
            m_Hover = ground;
            if (Spec.ResizeRing != null)
            {
                if (keyboard.leftBracketKey.wasPressedThisFrame) Spec.ResizeRing(-1);
                if (keyboard.rightBracketKey.wasPressedThisFrame) Spec.ResizeRing(1);
            }

            if (Spec.Pick != null)
            {
                (string what, ISimCommand pick) = Spec.Pick(em, ground);
                m_Picked = what;
                m_Reason = pick == null ? string.Empty : null;
                if (mouse.leftButton.wasPressedThisFrame && pick != null)
                {
                    SentCommands.Send(pick);
                    m_Pending = pick;
                    m_PendingSpec = Spec;
                    LastMessage = what;
                }

                RefreshOverlay(em, m_Points);
                return;
            }

            bool bend = Spec.Bends && (keyboard.shiftKey.isPressed);

            // The path as it would be with a point at the cursor.
            var points = new List<float3>(m_Points) { ground };
            var stops = new List<bool>(m_Stops) { !bend };
            if (!SameAs(points))
            {
                m_Checked.Clear();
                m_Checked.AddRange(points);
                if (points.Count >= Spec.MinPoints)
                {
                    (m_Reason, m_Quote) = Spec.Check(em, points, stops);
                }
                else
                {
                    m_Reason = m_Quote = null;
                }

                m_OverlayStale = true;
            }

            RefreshOverlay(em, points);

            if (mouse.leftButton.wasPressedThisFrame && (points.Count < Spec.MinPoints || m_Reason == null || points.Count < Spec.MaxPoints))
            {
                m_Points.Add(ground);
                m_Stops.Add(!bend);
                m_Checked.Clear();
                if (m_Points.Count >= Spec.MaxPoints && m_Reason == null)
                {
                    Build();
                }
                else if (m_Points.Count >= Spec.MaxPoints)
                {
                    // Full but not buildable: keep the first points, try another last one.
                    m_Points.RemoveAt(m_Points.Count - 1);
                    m_Stops.RemoveAt(m_Stops.Count - 1);
                    LastMessage = m_Reason != null ? Translations.T(m_Reason) : null;
                }
            }
        }

        void Build()
        {
            ISimCommand command = Spec.Make(m_Points, m_Stops);
            if (command != null)
            {
                SentCommands.Send(command); // in a session the copy that applies carries the result (issue #544)
                m_Pending = command;
                m_PendingSpec = Spec;
            }

            Clear();
        }

        void CollectResult()
        {
            if (m_Pending == null || m_PendingSpec == null)
            {
                return;
            }

            string said = m_PendingSpec.Result(SentCommands.Result(m_Pending));
            if (said != null)
            {
                LastMessage = said;
                m_Pending = null;
                m_PendingSpec = null;
            }
        }

        // Whether the preview is already of these points (the cursor moved less than a couple of metres).
        bool SameAs(List<float3> points)
        {
            if (points.Count != m_Checked.Count)
            {
                return false;
            }

            for (int i = 0; i < points.Count; i++)
            {
                if (math.distancesq(points[i].xz, m_Checked[i].xz) > 4f)
                {
                    return false;
                }
            }

            return true;
        }

        static bool TryGround(Vector2 screen, out float3 point)
        {
            point = default;
            Camera camera = Camera.main;
            if (camera == null)
            {
                return false;
            }

            Ray ray = camera.ScreenPointToRay(screen);
            if (MapSession.HasMap)
            {
                if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
                {
                    return false;
                }

                point = new float3(hit.x, 0f, hit.z);
                return true;
            }

            if (math.abs(ray.direction.y) < 1e-4f)
            {
                return false;
            }

            float distance = -ray.origin.y / ray.direction.y;
            if (distance < 0f)
            {
                return false;
            }

            Vector3 p = ray.origin + ray.direction * distance;
            point = new float3(p.x, 0f, p.z);
            return true;
        }

        void LateUpdate()
        {
            if (Spec == null)
            {
                return;
            }

            m_Builder.Clear();
            int bucket = m_Reason == null ? 0 : 1;
            float w = Spec.HalfWidth;
            for (int i = 0; i < m_Points.Count; i++)
            {
                m_Builder.AddDisc(m_Stops[i] ? 2 : 0, m_Points[i], math.max(2f, w * 1.5f), 1f);
                if (i > 0) m_Builder.AddRibbon(bucket, m_Points[i - 1], m_Points[i], w, 0.5f);
            }

            if (m_HasHover)
            {
                m_Builder.AddDisc(bucket, m_Hover, math.max(2f, w * 1.5f), 1.2f);
                if (m_Points.Count > 0) m_Builder.AddRibbon(bucket, m_Points[m_Points.Count - 1], m_Hover, w, 0.5f);
            }

            if (m_HasHover && Spec.HoverRing != null)
            {
                // The brush's ring round the cursor.
                float r = Spec.HoverRing();
                const int sides = 48;
                for (int i = 0; i < sides && r > 0f; i++)
                {
                    math.sincos(2f * math.PI * i / sides, out float s0, out float c0);
                    math.sincos(2f * math.PI * (i + 1) / sides, out float s1, out float c1);
                    m_Builder.AddRibbon(2, m_Hover + new float3(c0 * r, 0f, s0 * r), m_Hover + new float3(c1 * r, 0f, s1 * r), math.max(1.5f, r * 0.01f), 1f);
                }
            }

            if (m_Overlay != null)
            {
                foreach ((float2 a, float2 b) in m_Overlay)
                {
                    m_Builder.AddRibbon(2, new float3(a.x, 0f, a.y), new float3(b.x, 0f, b.y), Spec.OverlayHalfWidth, 0.8f);
                }
            }

            m_Builder.ToMesh(m_Mesh);
            Material[] materials = { m_Ok, m_No, m_Mark };
            for (int i = 0; i < 3; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    var rp = new RenderParams(materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                    Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
                }
            }
        }

        /// <summary>One line for the HUD: what to do, what it would be and cost, and why it cannot be built.</summary>
        public string Hint()
        {
            if (Spec == null)
            {
                return null;
            }

            string what = Spec.InstructionValues == null ? Translations.T(Spec.Instructions) : Translations.T(Spec.Instructions, Spec.InstructionValues());
            if (Spec.Pick != null)
            {
                string here = m_HasHover ? m_Picked : null;
                return here != null ? what + "\n" + here : string.IsNullOrEmpty(LastMessage) ? what : what + "\n" + LastMessage;
            }

            if (m_HasHover && m_Reason == null && m_Quote != null) what += "\n" + m_Quote;
            string extra = m_HasHover && !string.IsNullOrEmpty(m_Reason) ? Translations.T(m_Reason) : LastMessage;
            return string.IsNullOrEmpty(extra) ? what : what + "\n" + extra;
        }
    }
}
