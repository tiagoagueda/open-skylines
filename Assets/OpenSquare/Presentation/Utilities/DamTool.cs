using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Presentation.Rendering;
using OpenSquare.Presentation.Tools;
using OpenSquare.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSquare.Presentation.Utilities
{
    /// <summary>
    /// The dam tool (issue #394). Click the wall's line from bank to bank
    /// (two points for a straight wall, more for a curved one), Enter to fix
    /// it; then Page Up and Page Down set the crest (Shift: 5 m at a time),
    /// T picks the type (or the cheapest that fits), P the spillway's design
    /// flood and Y its gates (issue #584), and the preview shows
    /// the reservoir at full level with the wall, what it would drown, the
    /// cost and the times to build and to fill. Enter again builds it
    /// (<see cref="BuildDamCommand"/>). Remove: click a dam's wall.
    /// Esc steps back; right click too.
    /// </summary>
    public sealed class DamTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Build,
            Remove,
        }

        public Mode CurrentMode { get; private set; }

        /// <summary>What the last command said, for the hint.</summary>
        public string LastMessage { get; private set; }

        readonly List<float3> m_Points = new List<float3>();
        bool m_Fixed;
        float m_Crest;
        DamType? m_Type;
        DamType? m_Picked;              // the type picked from a dam in the world (#694): what a new wall starts as
        int m_ReturnYears;              // the spillway's design flood (#584): 0 the type's default
        bool m_Gated;
        DamGateMode m_GateMode;
        DamPlan m_Plan;
        DamLosses m_Drowned = new DamLosses();
        bool m_Dirty;
        bool m_HasHover;
        float3 m_Hover;
        Vector2 m_RightPress;
        ISimCommand m_Pending;
        Dam m_HoverDam;
        Dam m_VillageFor;   // the dam whose village's site the next click chooses (#583)

        Mesh m_Mesh;
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(2);
        Material m_Line, m_Point;

        public bool IsActive => CurrentMode != Mode.None;

        public bool Is(Mode mode) => CurrentMode == mode;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Dam tool" };
            m_Mesh.MarkDynamic();
            m_Line = CityMaterials.Unlit(new Color(0.95f, 0.8f, 0.3f));
            m_Point = CityMaterials.Unlit(new Color(1f, 1f, 1f));
        }

        void OnDestroy() => Destroy(m_Mesh);
        void OnEnable() => ToolCoordinator.Activated += OnOtherTool;
        void OnDisable() => ToolCoordinator.Activated -= OnOtherTool;

        void OnOtherTool(object tool)
        {
            if (tool != (object)this) Leave();
        }

        public void SelectBuild() => Enter(Mode.Build);

        public void SelectRemove() => Enter(Mode.Remove);

        /// <summary>The build tool set to a dam's type, from the pick key (#828); the crest and the spillway's choices start as for a new wall.</summary>
        public void PickType(DamType type)
        {
            Enter(Mode.Build);
            m_Type = type;
        }

        void Enter(Mode mode)
        {
            CurrentMode = mode;
            LastMessage = null;
            Restart();
            ToolCoordinator.Activate(this);
        }

        public void Leave()
        {
            CurrentMode = Mode.None;
            m_Picked = null;
            Restart();
        }

        void Restart()
        {
            m_Points.Clear();
            m_Fixed = false;
            m_Plan = null;
            m_VillageFor = null;
            m_HoverDam = null;
            DamView.Preview = null;
            DamView.Hovered = null;
        }

        // ------------------------------------------------------------------ input

        void Update()
        {
            CollectResult();
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (CurrentMode == Mode.None || keyboard == null || mouse == null)
            {
                m_HasHover = false;
                return;
            }

            if (mouse.rightButton.wasPressedThisFrame) m_RightPress = mouse.position.ReadValue();
            bool rightClick = mouse.rightButton.wasReleasedThisFrame && (mouse.position.ReadValue() - m_RightPress).sqrMagnitude < 25f;
            if (keyboard.escapeKey.wasPressedThisFrame || rightClick)
            {
                if (m_VillageFor != null)
                {
                    m_VillageFor = null;
                    LastMessage = null;
                }
                else if (m_Fixed)
                {
                    m_Fixed = false;
                    m_Plan = null;
                    DamView.Preview = null;
                }
                else if (m_Points.Count > 0) m_Points.RemoveAt(m_Points.Count - 1);
                else Leave();
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager em = world.EntityManager;
            Vector2 pointer = mouse.position.ReadValue();
            m_HasHover = !ToolCoordinator.IsOverPanel(pointer) && TryGround(pointer, out m_Hover);

            // Over a dam's wall (before a new line is started): its water account, and M changes how it is operated (#395).
            m_HoverDam = m_HasHover && (CurrentMode == Mode.Remove || m_Points.Count == 0) ? DamSession.At(m_Hover.xz, 40f) : null;
            DamView.Hovered = m_HoverDam;   // what its break and a large release would flood, drawn (#584)
            if (m_HoverDam != null && m_HoverDam.Built && keyboard.mKey.wasPressedThisFrame)
            {
                Send(new SetDamRulesCommand(m_Hover.xz, 40f) { Mode = NextMode(m_HoverDam.Rules.Mode) });
                return;
            }

            // Y on a dam with a gated spillway: how its gates are worked (#584). Not F (the camera follows) nor G (the height key of the road tools).
            if (m_HoverDam != null && m_HoverDam.Built && m_HoverDam.Safety != null && m_HoverDam.Safety.Gated && keyboard.yKey.wasPressedThisFrame && ToolCoordinator.PlainKeys(keyboard))
            {
                DamGateMode next = m_HoverDam.Safety.GateMode == DamGateMode.AheadOfFlood ? DamGateMode.RuleCurve : DamGateMode.AheadOfFlood;
                Send(new SetDamRulesCommand(m_Hover.xz, 40f) { GateMode = next });
                return;
            }

            // B on a finished dam: a road along its crest (#582), carried bank to bank on an even grade (the road tools' elevated mode,
            // B being the road tool's bridge key), joined to the roads at its ends. Not R, which rotates in other tools (#485).
            if (m_HoverDam != null && m_HoverDam.Built && keyboard.bKey.wasPressedThisFrame && ToolCoordinator.PlainKeys(keyboard))
            {
                var (ax, az, mx, mz, bx, bz) = m_HoverDam.CrestRoad();
                var curve = OpenSquare.Core.Roads.Bezier3.FromQuadratic(new float3(ax, 0f, az), new float3(mx, 0f, mz), new float3(bx, 0f, bz));
                Send(new BuildRoadCommand(curve, (OpenSquare.Core.Roads.Lanes.CrossSection)null, OpenSquare.Core.Roads.RoadVerticalMode.ConstantSlopeElevated));
                return;
            }

            // N on a dam started in this game: then click the site of the new village for the people its reservoir puts out (#583).
            if (m_HoverDam != null && keyboard.nKey.wasPressedThisFrame && ToolCoordinator.PlainKeys(keyboard))
            {
                m_VillageFor = m_HoverDam;
                LastMessage = Translations.T("Click the new village's site: above the reservoir's full level, near the dam. Esc cancels.");
                return;
            }

            if (m_VillageFor != null)
            {
                if (m_HasHover && mouse.leftButton.wasPressedThisFrame)
                {
                    Send(new ChooseDamVillageCommand(new float2(m_VillageFor.BedX, m_VillageFor.BedZ), m_Hover.xz));
                    m_VillageFor = null;
                }

                return;
            }

            if (CurrentMode == Mode.Remove)
            {
                if (m_HasHover && mouse.leftButton.wasPressedThisFrame)
                {
                    Send(new RemoveDamCommand(m_Hover.xz, 40f));   // the dam highlighted and refused in the hint
                }

                return;
            }

            if (!m_Fixed)
            {
                if (m_HasHover && mouse.leftButton.wasPressedThisFrame)
                {
                    m_Points.Add(m_Hover);
                }

                if (keyboard.enterKey.wasPressedThisFrame && m_Points.Count >= 2)
                {
                    m_Fixed = true;
                    m_Type = m_Picked;
                    m_ReturnYears = 0;
                    m_Gated = false;
                    m_GateMode = DamGateMode.RuleCurve;
                    m_Crest = DefaultCrest();
                    m_Dirty = true;
                }

                return;
            }

            float step = keyboard.shiftKey.isPressed ? 5f : 1f;
            if (keyboard.pageUpKey.wasPressedThisFrame) { m_Crest += step; m_Dirty = true; }
            if (keyboard.pageDownKey.wasPressedThisFrame) { m_Crest -= step; m_Dirty = true; }
            if (keyboard.tKey.wasPressedThisFrame)
            {
                m_Type = NextType(m_Type);
                m_Dirty = true;
            }

            // The spillway (#584): P its design flood (peak), Y its gates and how they are worked.
            if (keyboard.pKey.wasPressedThisFrame && ToolCoordinator.PlainKeys(keyboard))
            {
                m_ReturnYears = NextYears(m_ReturnYears);
                m_Dirty = true;
            }

            if (keyboard.yKey.wasPressedThisFrame && ToolCoordinator.PlainKeys(keyboard))
            {
                (m_Gated, m_GateMode) = !m_Gated ? (true, DamGateMode.RuleCurve)
                    : m_GateMode == DamGateMode.RuleCurve ? (true, DamGateMode.AheadOfFlood) : (false, DamGateMode.RuleCurve);
                m_Dirty = true;
            }

            if (m_Dirty)
            {
                m_Dirty = false;
                bool editor = GameSession.IsScenarioEditor;
                m_Plan = DamSession.Plan(em, Wall(), m_Crest, m_Type, editor, m_ReturnYears, m_Gated, m_GateMode);
                m_Drowned = DamClearing.Losses(em, m_Plan);
                DamView.Preview = m_Plan;
            }

            if (keyboard.enterKey.wasPressedThisFrame && m_Plan != null && m_Plan.Reason == null)
            {
                Send(new BuildDamCommand(Wall(), m_Crest, m_Type, GameSession.IsScenarioEditor, false, m_ReturnYears, m_Gated, m_GateMode));
                Restart();
            }
        }

        static DamMode NextMode(DamMode mode) => mode switch
        {
            DamMode.Automatic => DamMode.Conserve,
            DamMode.Conserve => DamMode.FloodSpace,
            DamMode.FloodSpace => DamMode.Manual,
            _ => DamMode.Automatic,
        };

        /// <summary>The design floods offered in turn: the type's default, then 100, 1 000 and 10 000 years.</summary>
        static int NextYears(int years)
        {
            int[] periods = DamFloodDesign.ReturnPeriods;
            int at = System.Array.IndexOf(periods, years);
            return at + 1 < periods.Length ? periods[at + 1] : 0;
        }

        static DamType? NextType(DamType? type) => type switch
        {
            null => DamType.Embankment,
            DamType.Embankment => DamType.Gravity,
            DamType.Gravity => DamType.Arch,
            DamType.Arch => DamType.Weir,
            _ => null,
        };

        /// <summary>The first crest offered: as high as the lower drawn end allows, at least a few metres above the lowest ground along the line.</summary>
        float DefaultCrest()
        {
            float ends = math.min(Ground(m_Points[0].xz), Ground(m_Points[m_Points.Count - 1].xz));
            float lowest = float.MaxValue;
            for (int k = 1; k < m_Points.Count; k++)
            {
                for (int s = 0; s <= 20; s++)
                {
                    lowest = math.min(lowest, Ground(math.lerp(m_Points[k - 1].xz, m_Points[k].xz, s / 20f)));
                }
            }

            return math.round(math.max(lowest + 5f, ends - 0.5f));
        }

        static float Ground(float2 xz) => MapSession.GroundHeight(xz.x, xz.y);

        float2[] Wall()
        {
            var wall = new float2[m_Points.Count];
            for (int i = 0; i < wall.Length; i++) wall[i] = m_Points[i].xz;
            return wall;
        }

        void Send(ISimCommand command)
        {
            SentCommands.Send(command); // in a session the copy that applies carries the result (issue #544)
            m_Pending = command;
        }

        void CollectResult()
        {
            switch (SentCommands.Result(m_Pending))
            {
                case BuildDamCommand build when build.Done:
                    LastMessage = build.Reason != null ? Translations.T(build.Reason)
                        : Translations.T("Building has started: {0} days.", DisplayUnits.Count(build.Plan?.BuildDays ?? 0))
                          + (build.CostCents > 0 ? " " + DisplayUnits.Money(build.CostCents / 100.0) : string.Empty);
                    m_Pending = null;
                    break;
                case SetDamRulesCommand rules when rules.Done:
                    LastMessage = rules.Reason != null ? Translations.T(rules.Reason) : null;
                    m_Pending = null;
                    break;
                case BuildRoadCommand road when road.Reason != null || road.SegmentsCreated > 0:   // it says nothing until it has applied
                    LastMessage = road.Reason != null ? Translations.T(road.Reason) : Translations.T("A road now runs along the crest.");
                    m_Pending = null;
                    break;
                case ChooseDamVillageCommand village when village.Done:
                    LastMessage = village.Reason != null ? Translations.T(village.Reason)
                        : Translations.T("The village is planned: its street, its land and its homes follow, paid with the dam.");
                    m_Pending = null;
                    break;
                case RemoveDamCommand remove when remove.Done:
                    LastMessage = remove.Reason != null ? Translations.T(remove.Reason)
                        : remove.Emptying ? Translations.T("The reservoir empties through the bottom outlet; then the wall comes down.") : null;
                    m_Pending = null;
                    break;
            }
        }

        static bool TryGround(Vector2 screen, out float3 point)
        {
            point = default;
            Camera camera = Camera.main;
            if (camera == null || !MapSession.HasMap) return false;
            Ray ray = camera.ScreenPointToRay(screen);
            if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit)) return false;
            point = new float3(hit.x, 0f, hit.z);
            return true;
        }

        // ------------------------------------------------------------------ preview

        void LateUpdate()
        {
            if (CurrentMode != Mode.Build || (m_Points.Count == 0 && !m_HasHover))
            {
                return;
            }

            m_Builder.Clear();
            for (int i = 1; i < m_Points.Count; i++)
            {
                m_Builder.AddRibbon(0, m_Points[i - 1], m_Points[i], 1.5f, 1f);
            }

            if (!m_Fixed && m_HasHover && m_Points.Count > 0)
            {
                m_Builder.AddRibbon(0, m_Points[m_Points.Count - 1], m_Hover, 1f, 1f);
            }

            foreach (float3 p in m_Points) m_Builder.AddDisc(1, p, 4f, 1.2f);
            if (!m_Fixed && m_HasHover) m_Builder.AddDisc(1, m_Hover, 4f, 1.2f);
            m_Builder.ToMesh(m_Mesh);
            Material[] materials = { m_Line, m_Point };
            for (int i = 0; i < 2; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    var rp = new RenderParams(materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                    Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
                }
            }
        }

        /// <summary>What to do now, and the preview's figures, for the HUD.</summary>
        public string Hint()
        {
            string hint = ModeHint();
            if (m_HoverDam == null || hint == null) return hint;
            string dam = DamSession.Describe(m_HoverDam);
            if (m_HoverDam.Built) dam += "\n" + Translations.T("M changes how it is operated; B builds a road along its crest.");
            dam += " " + Translations.T("N chooses the site of a new village for the people its reservoir puts out.");
            if (m_HoverDam.Built && m_HoverDam.Safety != null && m_HoverDam.Safety.Gated) dam += " " + Translations.T("Y changes how its gates are worked.");
            if (CurrentMode == Mode.Remove && RemoveRefusal(m_HoverDam) is string refusal) dam = refusal + "\n" + dam;
            return hint + "\n" + dam;
        }

        /// <summary>Why this machine's player may not remove the dam, as the command would be refused (issue #827), or null: shown before the click.</summary>
        static string RemoveRefusal(Dam d)
        {
            bool state = DamSession.StateOwned(d);
            string permission = DamDesign.RemovePermission(state, GameSession.IsScenarioEditor);
            if (GovernanceSession.AllowsAt(GovernanceSession.LocalPlayer, permission, GovernedPlace.CityWide)) return null;
            string why = GovernanceText.Missing(permission);
            return permission == Permissions.StateGrid ? Translations.T("The state keeps this dam.") + " " + why : why;
        }

        string ModeHint()
        {
            switch (CurrentMode)
            {
                case Mode.Remove:
                    return Join(Translations.T("Click a dam's wall to remove it: a finished dam empties its reservoir first."), LastMessage);
                case Mode.Build when !m_Fixed:
                    return Join(m_Points.Count < 2
                        ? Translations.T("Click the wall's line across the valley, from one bank to the other.")
                        : Translations.T("Click to bend the wall, or press Enter to fix its line. Esc takes the last point back."), LastMessage);
                case Mode.Build:
                    return Join(Describe(), LastMessage);
                default:
                    return null;
            }
        }

        static string Join(string a, string b) => string.IsNullOrEmpty(b) ? a : a + "\n" + b;

        string Describe()
        {
            string keys = Translations.T("Page Up and Page Down set the crest (Shift: {0}), T the type, P the spillway's design flood, Y its gates; Enter builds, Esc redraws the line.", DisplayUnits.Height(5));
            DamPlan p = m_Plan;
            if (p == null) return keys;
            string crest = Translations.T("Crest {0}.", DisplayUnits.Height(m_Crest));
            if (p.Reason != null) return keys + "\n" + crest + " " + Translations.T(p.Reason);

            string type = Translations.T(DamDesign.Name(p.Type)) + (m_Type == null ? " " + Translations.T("(the cheapest that fits)") : string.Empty);
            string wall = Translations.T("{0}: {1} long, {2} above the river bed, {3} of material.", type,
                DisplayUnits.Length(p.LengthM), DisplayUnits.Height(p.HeightM), DisplayUnits.Volume(p.WallM3));
            string lake = Translations.T("Reservoir at full level ({0}): {1}, holding {2}, reaching {3} upstream.", DisplayUnits.Height(p.FullLevel),
                DisplayUnits.Area(p.AreaM2), DisplayUnits.Volume(p.StoredM3), DisplayUnits.Length(p.ReachUpstreamM));
            if (p.ReachesEdge) lake += " " + Translations.T("It may reach further than shown.");
            string cost = Translations.T("Cost {0}; {1} days to build; about {2} days to fill at the river's mean flow of {3}.",
                DisplayUnits.Money(p.CostCents / 100.0), DisplayUnits.Count(p.BuildDays),
                double.IsNaN(p.FillDays) ? "-" : DisplayUnits.Count((long)System.Math.Ceiling(p.FillDays)), DisplayUnits.Flow(p.MeanInflowM3s, "0.##"));
            cost += "\n" + DamFloodDesign.Describe(p);   // the spillway as chosen against its design flood (#584)
            DamLosses d = m_Drowned;
            string drowned = Translations.T("It would drown {0} buildings ({1} households, {2} people; {3} businesses, {4} jobs), {5} roads, {6} railways, {7} utility facilities.",
                DisplayUnits.Count(d.Buildings), DisplayUnits.Count(d.Households), DisplayUnits.Count(d.People), DisplayUnits.Count(d.Businesses),
                DisplayUnits.Count(d.Jobs), DisplayUnits.Count(d.Roads), DisplayUnits.Count(d.Railways), DisplayUnits.Count(d.Facilities));
            string land = Translations.T("Land lost: {0} of farmland, {1} of forest and open land, {2} of protected nature, {3} of heritage.",
                DisplayUnits.Area(d.FarmlandM2), DisplayUnits.Area(d.NaturalM2), DisplayUnits.Area(d.ProtectedNatureM2), DisplayUnits.Area(d.HeritageM2));
            string bought = Translations.T("Land and buildings bought {0}, roads and lines moved {1}, resettlement grants {2}.",
                DisplayUnits.Money(DamLossRules.ExpropriationCents(d) / 100.0), DisplayUnits.Money(DamLossRules.RelocationCents(d) / 100.0),
                DisplayUnits.Money(DamLossRules.CompensationCents(d) / 100.0));
            string text = keys + "\n" + crest + " " + wall + "\n" + lake + "\n" + cost + "\n" + drowned + "\n" + land + "\n" + bought;
            bool state = DamSession.StateBuilds(p);
            if (!GameSession.IsScenarioEditor && !state && !GameSetup.Current.Has(Cheats.GodModeGovernment))
            {
                if (DamApproval.ProtectionRefusal(d, false) is string refusal) text += "\n" + Translations.T(refusal);
                else if (DamApproval.NeedsVote(p.Large, d)) text += "\n" + Translations.T("A contested project: it goes to the assembly's vote before it is built.");
            }

            if (d.Households > 0) text += "\n" + Translations.T("The reservoir fills only once everyone below it has been rehoused.");
            if (state)
            {
                text += "\n" + Translations.T("A large dam: the state's to build here; the municipality may build weirs and small dams.");
            }

            return text;
        }
    }
}
