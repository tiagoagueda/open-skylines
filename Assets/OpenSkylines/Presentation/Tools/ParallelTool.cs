using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Networks.Parallel;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Lays several networks side by side along one drawn path: the strands of
    /// a parallel template (a street with trees and a cycle track, two tracks
    /// of different presets, a road with a power line), each at its exact
    /// offset in true metres, curves offset properly. Draw the path straight
    /// or curved like a road, or pick existing roads to lay strands beside.
    ///
    /// Keys while on: Tab picks the next strand (Shift: previous); [ and ] move
    /// it 0.5 m left or right (Shift: 0.1 m); M mirrors it to the other side;
    /// R reverses its direction; N picks its next preset (Shift: previous);
    /// Insert copies it, Delete removes it; X turns the whole path round (left
    /// and right swap); G changes how roads meet the ground; Ctrl+S saves the
    /// template as the player's own. Acts only through commands.
    /// </summary>
    public sealed class ParallelTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Straight,
            Curved,
            AlongRoad,
        }

        public const double CoarseStep = 0.5;
        public const double FineStep = 0.1;
        const float PreviewY = 0.9f;
        const int MaxGhosts = 400;

        static ParallelTemplate s_Template;
        static int s_Selected;

        /// <summary>The template being laid, the player's working copy: edits change it, not the saved one until saved.</summary>
        public static ParallelTemplate Template
        {
            get => s_Template ??= ParallelTemplates.Get(ParallelTemplates.StreetCycleTrackTrees);
            set
            {
                s_Template = value?.Clone();
                s_Selected = 0;
                Changed();
            }
        }

        /// <summary>Index of the strand being edited.</summary>
        public static int Selected
        {
            get => Template.Strands.Count == 0 ? -1 : math.clamp(s_Selected, 0, Template.Strands.Count - 1);
            set => s_Selected = value;
        }

        public static ParallelStrand SelectedStrand => Selected >= 0 ? Template.Strands[Selected] : null;

        /// <summary>Bumped on every edit, so previews plan again.</summary>
        public static int Version { get; private set; }

        public static event Action TemplateChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Template = null;
            s_Selected = 0;
            Version = 0;
            TemplateChanged = null;
        }

        static void Changed()
        {
            Version++;
            TemplateChanged?.Invoke();
        }

        // ------------------------------------------------------------ editing

        /// <summary>Starts from a saved template. Returns false if there is none with that id.</summary>
        public static bool Use(string id)
        {
            ParallelTemplate t = ParallelTemplates.Get(id);
            if (t == null)
            {
                return false;
            }

            Template = t;
            return true;
        }

        public static void Select(int index)
        {
            if (Template.Strands.Count == 0) return;
            int n = Template.Strands.Count;
            s_Selected = ((index % n) + n) % n;
            Changed();
        }

        /// <summary>Moves the selected strand sideways, metres (right positive), to the nearest centimetre.</summary>
        public static void Nudge(double metres)
        {
            ParallelStrand s = SelectedStrand;
            if (s == null) return;
            SetOffset(Selected, s.Offset + metres);
        }

        public static void SetOffset(int index, double offset)
        {
            if (index < 0 || index >= Template.Strands.Count) return;
            double clamped = math.clamp(offset, -ParallelLayout.MaxOffset, ParallelLayout.MaxOffset);
            Template.Strands[index].Offset = Math.Round(clamped * 100.0) / 100.0;
            Changed();
        }

        /// <summary>Puts the selected strand on the other side of the path at the same distance.</summary>
        public static void Mirror()
        {
            ParallelStrand s = SelectedStrand;
            if (s == null) return;
            s.Offset = -s.Offset;
            Changed();
        }

        public static void Reverse()
        {
            ParallelStrand s = SelectedStrand;
            if (s == null) return;
            s.Reversed = !s.Reversed;
            Changed();
        }

        /// <summary>Sets the selected strand's preset (a road or rail preset, line type or prop id).</summary>
        public static void SetPreset(string preset)
        {
            ParallelStrand s = SelectedStrand;
            if (s == null || string.IsNullOrEmpty(preset)) return;
            s.Preset = preset;
            Changed();
        }

        /// <summary>Moves the selected strand to the next preset of its kind (step −1 for the previous).</summary>
        public static void CyclePreset(int step)
        {
            ParallelStrand s = SelectedStrand;
            if (s == null) return;
            List<string> options = PresetsOf(s.Kind);
            if (options.Count == 0) return;
            int i = options.IndexOf(s.Preset);
            i = i < 0 ? 0 : ((i + step) % options.Count + options.Count) % options.Count;
            SetPreset(options[i]);
        }

        /// <summary>The presets a strand of this kind can take, in menu order.</summary>
        public static List<string> PresetsOf(StrandKind kind) => kind switch
        {
            StrandKind.Road => RoadPresets.Ids.ToList(),
            StrandKind.Rail => RailPresets.Ids.ToList(),
            StrandKind.Utility => UtilityCatalog.Lines.Select(l => l.Id).ToList(),
            _ => AssetCalendar.Offered(AssetCatalog.Current.Props).Select(a => a.FullId).ToList(), // only what the calendar offers today
        };

        /// <summary>Adds a strand of a kind, just right of the rightmost one, and selects it.</summary>
        public static void Add(StrandKind kind, string preset = null)
        {
            if (Template.Strands.Count >= ParallelLayout.MaxStrands) return;
            preset ??= kind switch
            {
                StrandKind.Road => RoadPresets.CycleTrack,
                StrandKind.Rail => RailPresets.Default,
                StrandKind.Utility => "power.mv_overhead",
                _ => ParallelTemplates.DefaultTree,
            };
            double right = Template.Strands.Count == 0 ? 0.0 : Template.Strands.Max(s => s.Offset) + 4.0;
            var strand = new ParallelStrand { Kind = kind, Preset = preset, Offset = right };
            if (kind == StrandKind.PropRow)
            {
                strand.Spacing = 8.0;
                strand.Phase = 4.0;
            }

            Template.Strands.Add(strand);
            s_Selected = Template.Strands.Count - 1;
            Changed();
        }

        /// <summary>A copy of the selected strand 4 m to its right.</summary>
        public static void Duplicate()
        {
            ParallelStrand s = SelectedStrand;
            if (s == null || Template.Strands.Count >= ParallelLayout.MaxStrands) return;
            ParallelStrand copy = s.Clone();
            copy.Offset += 4.0;
            Template.Strands.Insert(Selected + 1, copy);
            s_Selected = Selected + 1;
            Changed();
        }

        public static void RemoveSelected()
        {
            if (SelectedStrand == null || Template.Strands.Count <= 1) return;
            Template.Strands.RemoveAt(Selected);
            Changed();
        }

        /// <summary>Saves the working template as the player's own, under its name or the one given. Returns the id, or null with a reason.</summary>
        public static string Save(string name, out string problem)
        {
            problem = null;
            ParallelTemplate t = Template.Clone();
            if (!string.IsNullOrWhiteSpace(name))
            {
                t.Name = name.Trim();
                t.Id = ParallelTemplate.UserIdFor(t.Name);
            }
            else if (t.IsBuiltIn)
            {
                t.Name = Translations.T("{0} (mine)", Translations.T(t.Name));
                t.Id = ParallelTemplate.UserIdFor(t.Name);
            }

            try
            {
                string id = ParallelTemplateFiles.Save(t);
                t.Id = id;
                s_Template = t;
                Changed();
                return id;
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                problem = e.Message;
                return null;
            }
        }

        // ------------------------------------------------------------ the tool

        public Mode CurrentMode { get; private set; }

        int m_PointCount;
        float3 m_Start;
        float3 m_Control;
        bool m_HasHover;
        float3 m_Hover;
        bool m_HoverSnapped;
        Entity m_HoverSegment;
        bool m_GuideReversed;
        Vector2 m_RightPressPosition;

        // Roads chosen in "along a road" mode, joined end to start.
        readonly List<Bezier3> m_Along = new List<Bezier3>();

        // The plan of the preview, worked out again only when something changed.
        List<PlanarCubic> m_Guide = new List<PlanarCubic>();
        List<StrandPlan> m_Plans = new List<StrandPlan>();
        string m_GuideKey;
        int m_PlannedVersion = -1;

        readonly RoadMeshBuilder m_OkBuilder = new RoadMeshBuilder();
        readonly RoadMeshBuilder m_SelectedBuilder = new RoadMeshBuilder();
        readonly RoadMeshBuilder m_BadBuilder = new RoadMeshBuilder();
        readonly RoadMeshBuilder m_LaterBuilder = new RoadMeshBuilder();
        readonly RoadMeshBuilder m_GuideBuilder = new RoadMeshBuilder();
        Mesh m_OkMesh, m_SelectedMesh, m_BadMesh, m_LaterMesh, m_GuideMesh;
        Material m_OkMaterial, m_SelectedMaterial, m_BadMaterial, m_LaterMaterial, m_GuideMaterial;

        /// <summary>The strands as last planned along the path being drawn; empty when none is.</summary>
        public IReadOnlyList<StrandPlan> Plans => m_Plans;

        public bool HasPath => m_Guide.Count > 0;

        void Awake()
        {
            m_OkMesh = NewMesh("Parallel preview");
            m_SelectedMesh = NewMesh("Parallel preview, selected strand");
            m_BadMesh = NewMesh("Parallel preview, problems");
            m_LaterMesh = NewMesh("Parallel preview, rail");
            m_GuideMesh = NewMesh("Parallel preview, path");
            m_OkMaterial = CityMaterials.Unlit(new Color(0.35f, 0.65f, 1f));
            m_SelectedMaterial = CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f));
            m_BadMaterial = CityMaterials.Unlit(new Color(1f, 0.35f, 0.3f));
            m_LaterMaterial = CityMaterials.Unlit(new Color(0.7f, 0.5f, 1f));
            m_GuideMaterial = CityMaterials.Unlit(new Color(1f, 1f, 1f));
            ParallelTemplateFiles.LoadAll();
        }

        static Mesh NewMesh(string name)
        {
            var mesh = new Mesh { name = name };
            mesh.MarkDynamic();
            return mesh;
        }

        void OnDestroy()
        {
            foreach (Mesh m in new[] { m_OkMesh, m_SelectedMesh, m_BadMesh, m_LaterMesh, m_GuideMesh })
            {
                Destroy(m);
            }
        }

        void OnEnable() => ToolCoordinator.Activated += OnOtherToolActivated;
        void OnDisable() => ToolCoordinator.Activated -= OnOtherToolActivated;

        void OnOtherToolActivated(object tool)
        {
            if (tool != (object)this && CurrentMode != Mode.None)
            {
                CurrentMode = Mode.None;
                ClearPath();
            }
        }

        public bool IsOn(Mode mode) => CurrentMode == mode;

        public void SetMode(Mode mode)
        {
            CurrentMode = mode;
            ClearPath();
            if (mode != Mode.None) ToolCoordinator.Activate(this);
        }

        public void Toggle(Mode mode) => SetMode(CurrentMode == mode ? Mode.None : mode);

        void ClearPath()
        {
            m_PointCount = 0;
            m_Along.Clear();
            m_Guide = new List<PlanarCubic>();
            m_Plans = new List<StrandPlan>();
            m_GuideKey = null;
        }

        /// <summary>Turns the path round: what was on the left is now on the right.</summary>
        public void TurnPathRound()
        {
            m_GuideReversed = !m_GuideReversed;
            m_GuideKey = null;
        }

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null)
            {
                return;
            }

            if (keyboard.yKey.wasPressedThisFrame && ToolCoordinator.PlainKeys(keyboard))
            {
                Toggle(CurrentMode == Mode.None ? Mode.Straight : CurrentMode);
            }

            m_HasHover = false;
            m_HoverSegment = Entity.Null;
            if (CurrentMode == Mode.None)
            {
                return;
            }

            HandleEditKeys(keyboard);

            if (mouse.rightButton.wasPressedThisFrame) m_RightPressPosition = mouse.position.ReadValue();
            bool rightClick = mouse.rightButton.wasReleasedThisFrame && (mouse.position.ReadValue() - m_RightPressPosition).sqrMagnitude < 25f;
            if (keyboard.escapeKey.wasPressedThisFrame || rightClick)
            {
                if (m_PointCount > 0 || m_Along.Count > 0) ClearPath();
                else SetMode(Mode.None);
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            EntityManager em = world.EntityManager;

            Vector2 pointer = mouse.position.ReadValue();
            if (!ToolCoordinator.IsOverPanel(pointer) && TryGroundPoint(pointer, out float3 ground))
            {
                m_HasHover = true;
                if (CurrentMode == Mode.AlongRoad)
                {
                    m_Hover = ground;
                    m_HoverSegment = RoadNetworkEditor.FindSegment(em, ground, RoadSpec.SnapRadius, out _);
                }
                else
                {
                    m_Hover = RoadNetworkEditor.SnapPoint(em, ground, out m_HoverSnapped);
                }
            }

            UpdateGuide();
            if (m_PlannedVersion != Version || m_GuideKey != m_PlannedKey)
            {
                Replan();
            }

            bool enter = keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame;
            if (CurrentMode == Mode.AlongRoad && enter)
            {
                Build(em);
                return;
            }

            if (m_HasHover && mouse.leftButton.wasPressedThisFrame)
            {
                Click(em, keyboard.shiftKey.isPressed);
            }
        }

        void HandleEditKeys(Keyboard keyboard)
        {
            bool shift = keyboard.shiftKey.isPressed;
            bool ctrl = keyboard.ctrlKey.isPressed;
            if (ctrl && keyboard.sKey.wasPressedThisFrame)
            {
                Save(null, out _);
                return;
            }

            if (ctrl || keyboard.altKey.isPressed) return;
            if (keyboard.tabKey.wasPressedThisFrame) Select(Selected + (shift ? -1 : 1));
            double step = shift ? FineStep : CoarseStep;
            if (keyboard.leftBracketKey.wasPressedThisFrame) Nudge(-step);
            if (keyboard.rightBracketKey.wasPressedThisFrame) Nudge(step);
            if (keyboard.mKey.wasPressedThisFrame) Mirror();
            if (keyboard.rKey.wasPressedThisFrame) Reverse();
            if (keyboard.nKey.wasPressedThisFrame) CyclePreset(shift ? -1 : 1);
            if (keyboard.insertKey.wasPressedThisFrame) Duplicate();
            if (keyboard.deleteKey.wasPressedThisFrame) RemoveSelected();
            if (keyboard.xKey.wasPressedThisFrame) TurnPathRound();
            if (keyboard.gKey.wasPressedThisFrame) RoadTool.SetVertical(RoadTool.NextVertical(RoadTool.Vertical));
        }

        string m_PlannedKey;

        /// <summary>Works out the path being drawn from the clicks and the cursor, as planar curves.</summary>
        void UpdateGuide()
        {
            var curves = new List<Bezier3>();
            if (CurrentMode == Mode.AlongRoad)
            {
                curves.AddRange(m_Along);
            }
            else if (m_PointCount > 0 && m_HasHover)
            {
                curves.Add(CurrentMode == Mode.Curved && m_PointCount == 2
                    ? Bezier3.FromQuadratic(m_Start, m_Control, m_Hover)
                    : Bezier3.Line(m_Start, m_Hover));
            }

            if (curves.Count == 0 || curves.Sum(c => c.Length()) < RoadSpec.MinSegmentLength)
            {
                m_Guide = new List<PlanarCubic>();
                m_GuideKey = string.Empty;
                return;
            }

            List<PlanarCubic> guide = curves.Select(c => BuildParallelCommand.ToPlanar(c)).ToList();
            if (m_GuideReversed) guide = PlanarPath.Reversed(guide);

            // Round to centimetres so the preview plans again only when the path really moved.
            string key = string.Join(";", guide.Select(c => c.ToString())) + (m_GuideReversed ? "r" : string.Empty);
            m_Guide = guide;
            m_GuideKey = key;
        }

        void Replan()
        {
            m_PlannedVersion = Version;
            m_PlannedKey = m_GuideKey;
            m_Plans = m_Guide.Count == 0
                ? new List<StrandPlan>()
                : ParallelLayout.Plan(m_Guide, Template, ParallelStrandCatalog.Instance, BuildParallelCommand.LeftTraffic);
        }

        void Click(EntityManager em, bool shift)
        {
            if (CurrentMode == Mode.AlongRoad)
            {
                if (m_HoverSegment == Entity.Null) return;
                Bezier3 curve = em.GetComponentData<RoadSegment>(m_HoverSegment).Curve;
                if (m_Along.Any(c => math.distancesq(c.A, curve.A) < 0.01f && math.distancesq(c.D, curve.D) < 0.01f ||
                                     math.distancesq(c.A, curve.D) < 0.01f && math.distancesq(c.D, curve.A) < 0.01f))
                {
                    // A road already chosen: build.
                    Build(em);
                    return;
                }

                if (shift && m_Along.Count > 0)
                {
                    float3 end = m_Along[m_Along.Count - 1].D;
                    float3 start = m_Along[0].A;
                    if (Bezier3.DistanceSqXZ(curve.A, end) < 0.25f) m_Along.Add(curve);
                    else if (Bezier3.DistanceSqXZ(curve.D, end) < 0.25f) m_Along.Add(curve.Reversed());
                    else if (Bezier3.DistanceSqXZ(curve.D, start) < 0.25f) m_Along.Insert(0, curve);
                    else if (Bezier3.DistanceSqXZ(curve.A, start) < 0.25f) m_Along.Insert(0, curve.Reversed());
                    return;
                }

                m_Along.Clear();
                m_Along.Add(curve);
                return;
            }

            switch (m_PointCount)
            {
                case 0:
                    m_Start = m_Hover;
                    m_PointCount = 1;
                    break;
                case 1 when CurrentMode == Mode.Curved:
                    if (Bezier3.DistanceSqXZ(m_Start, m_Hover) > 1f)
                    {
                        m_Control = m_Hover;
                        m_PointCount = 2;
                    }

                    break;
                default:
                    if (Build(em))
                    {
                        // Carry on from where this stretch ended, like the road tool.
                        m_Start = m_Hover;
                        m_PointCount = 1;
                    }

                    break;
            }
        }

        bool Build(EntityManager em)
        {
            if (m_Guide.Count == 0 || !ParallelLayout.AllOk(m_Plans)) return false;
            CommandQueue.Enqueue(new BuildParallelCommand(m_Guide, Template, RoadTool.Vertical, CurrentMode == Mode.AlongRoad, RoadTool.Dig, RoadTool.Layout, RoadTool.Shape));
            if (CurrentMode == Mode.AlongRoad) m_Along.Clear();
            return true;
        }

        // ------------------------------------------------------------ preview

        void LateUpdate()
        {
            if (CurrentMode == Mode.None) return;
            m_OkBuilder.Clear();
            m_SelectedBuilder.Clear();
            m_BadBuilder.Clear();
            m_LaterBuilder.Clear();
            m_GuideBuilder.Clear();

            foreach (PlanarCubic c in m_Guide)
            {
                Bezier3 b = BuildParallelCommand.ToBezier(c);
                m_GuideBuilder.AddFlatStrip(b, b.Length(), PreviewY + 0.05f, 0.15f);
            }

            if (CurrentMode == Mode.AlongRoad && m_HoverSegment != Entity.Null)
            {
                World world = World.DefaultGameObjectInjectionWorld;
                if (world != null && world.IsCreated && world.EntityManager.Exists(m_HoverSegment))
                {
                    RoadSegment s = world.EntityManager.GetComponentData<RoadSegment>(m_HoverSegment);
                    m_GuideBuilder.AddFlatStrip(s.Curve, s.Length, PreviewY - 0.05f, SegmentCrossSection.HalfWidth(world.EntityManager, m_HoverSegment));
                }
            }
            else if (m_HasHover && CurrentMode != Mode.AlongRoad)
            {
                m_GuideBuilder.AddDisc(m_Hover, m_HoverSnapped ? 3f : 2f, PreviewY + 0.02f);
            }

            int ghosts = 0;
            int selected = Selected;
            foreach (StrandPlan p in m_Plans)
            {
                RoadMeshBuilder builder = !p.Ok ? m_BadBuilder
                    : p.Index == selected ? m_SelectedBuilder
                    : p.Strand.Kind == StrandKind.Rail ? m_LaterBuilder
                    : m_OkBuilder;
                float half = (float)math.max(0.15, p.Footprint.Width * 0.5);
                switch (p.Strand.Kind)
                {
                    case StrandKind.Road:
                    case StrandKind.Rail:
                        foreach (PlanarCubic c in p.Path)
                        {
                            Bezier3 b = BuildParallelCommand.ToBezier(c);
                            builder.AddFlatStrip(b, b.Length(), PreviewY, half);
                        }

                        break;
                    case StrandKind.Utility:
                        for (int i = 1; i < p.Joints.Count; i++)
                        {
                            float3 a = Flat(p.Joints[i - 1]), d = Flat(p.Joints[i]);
                            builder.AddFlatStrip(Bezier3.Line(a, d), math.distance(a, d), PreviewY, 0.2f);
                        }

                        foreach (PlanarPoint j in p.Joints) builder.AddDisc(Flat(j), half, PreviewY + 0.01f);
                        break;
                    default:
                        string assetId = ParallelStrandCatalog.PropId(p.Strand.Preset);
                        foreach ((PlanarPoint point, double heading) in p.Props)
                        {
                            float3 at = Flat(point);
                            builder.AddDisc(at, math.max(0.4f, half), PreviewY + 0.01f);
                            if (ghosts++ < MaxGhosts && p.Ok)
                            {
                                AssetModels.Draw(assetId, new Vector3(at.x, MapSession.GroundHeight(at.x, at.z), at.z), (float)heading);
                            }
                        }

                        break;
                }
            }

            Render(m_OkBuilder, m_OkMesh, m_OkMaterial);
            Render(m_LaterBuilder, m_LaterMesh, m_LaterMaterial);
            Render(m_SelectedBuilder, m_SelectedMesh, m_SelectedMaterial);
            Render(m_BadBuilder, m_BadMesh, m_BadMaterial);
            Render(m_GuideBuilder, m_GuideMesh, m_GuideMaterial);
        }

        static float3 Flat(PlanarPoint p) => new float3((float)p.X, 0f, (float)p.Z);

        static void Render(RoadMeshBuilder builder, Mesh mesh, Material material)
        {
            builder.ToMesh(mesh);
            if (mesh.vertexCount == 0) return;
            var renderParams = new RenderParams(material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Graphics.RenderMesh(renderParams, mesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }

        static bool TryGroundPoint(Vector2 screen, out float3 point)
        {
            point = default;
            Camera camera = Camera.main;
            if (camera == null) return false;
            Ray ray = camera.ScreenPointToRay(screen);
            if (MapSession.HasMap)
            {
                if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return false;
                point = new float3(hit.x, 0f, hit.z);
                return true;
            }

            if (math.abs(ray.direction.y) < 1e-4f) return false;
            float distance = -ray.origin.y / ray.direction.y;
            if (distance <= 0f) return false;
            Vector3 flat = ray.origin + ray.direction * distance;
            point = new float3(flat.x, 0f, flat.z);
            return true;
        }

        // ------------------------------------------------------------ read-outs

        /// <summary>A strand's name for read-outs: its preset's name.</summary>
        public static string StrandName(ParallelStrand s)
        {
            ParallelStrandCatalog.Instance.TryFootprint(s, out StrandFootprint f, out _);
            return string.IsNullOrEmpty(f.Name) ? s.Preset : f.Name;
        }

        /// <summary>"4.50 m right", "2.25 m left" or "on the path".</summary>
        public static string Side(double offset)
        {
            if (Math.Abs(offset) < 0.005) return Translations.T("on the path");
            string m = DisplayUnits.Length((float)Math.Abs(offset));
            return offset > 0 ? Translations.T("{0} right", m) : Translations.T("{0} left", m);
        }

        /// <summary>One line per strand, left to right, with offsets and clear gaps; the selected strand marked.</summary>
        public string StrandLines()
        {
            var lines = new List<string>();
            ParallelTemplate t = Template;
            foreach (int i in t.LeftToRight())
            {
                ParallelStrand s = t.Strands[i];
                StrandPlan plan = m_Plans.FirstOrDefault(p => p.Index == i);
                string line = $"{(i == Selected ? "▶" : "  ")} {i + 1}. {StrandName(s)}, {Side(s.Offset)}";
                if (s.Kind == StrandKind.PropRow) line += ", " + Translations.T("every {0}", DisplayUnits.Length((float)s.Spacing));
                if (s.Reversed) line += ", " + Translations.T("reversed");
                if (plan?.GapRight is double gap && plan.Ok) line += ", " + Translations.T("gap {0}", DisplayUnits.Length((float)gap));
                if (plan != null && !plan.Ok) line += " ✗ " + plan.Problem;
                else if (plan != null && s.Kind == StrandKind.Rail) line += " · " + Translations.T("rail is drawn but waits for the rail network");
                lines.Add(line);
            }

            return string.Join("\n", lines);
        }

        public string Hint()
        {
            string what = CurrentMode switch
            {
                Mode.Straight => m_PointCount == 0 ? Translations.T("Click where the path starts.") : Translations.T("Click where it ends. Esc to stop."),
                Mode.Curved => m_PointCount == 0 ? Translations.T("Click where the path starts.")
                    : m_PointCount == 1 ? Translations.T("Click the bend point.") : Translations.T("Click where it ends. Esc to stop."),
                Mode.AlongRoad => m_Along.Count == 0 ? Translations.T("Click a road to lay the strands beside it; Shift+click adds the next road.")
                    : Translations.T("Click a chosen road or press Enter to build; Shift+click adds the next road."),
                _ => null,
            };
            if (what == null) return null;
            string keys = Translations.T("Tab strand, [ ] move {0} (Shift {1}), M mirror, R reverse, N preset, X turn the path round, Ctrl+S save.",
                DisplayUnits.StripWidth(0.5), DisplayUnits.StripWidth(0.1));
            string length = m_Guide.Count > 0 ? " " + Translations.T("Path {0}.", DisplayUnits.Length((float)PlanarPath.Length(m_Guide))) : string.Empty;
            return $"{Translations.T(Template.Name)}: {what}{length}\n{StrandLines()}\n{keys}";
        }
    }
}
