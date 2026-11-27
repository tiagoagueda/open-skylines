using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The junction panel: what the junction tool (J) picked. For a junction, who
    /// goes first (the game's choice, no signs, a priority road, an all-way stop,
    /// traffic lights, or rebuilt as a roundabout), the signal timings, and each road's sign and pedestrian
    /// crossing. For a point along a road, a toll barrier, an electronic toll, a
    /// zebra crossing or a light-controlled crossing. Pictograms, names in the
    /// tooltips; every change is a command.
    /// </summary>
    public sealed class JunctionHud : MonoBehaviour
    {
        const int GreenStepMs = 5_000;
        const int OffsetStepMs = 5_000;
        const int TollStepCents = 50;
        const int ServiceStepMs = 2_000;

        VisualElement m_Root;
        VisualElement m_Body;
        uint m_ShownVersion = uint.MaxValue;
        bool m_Dirty = true;
        VisualElement m_Header;
        string m_Needs;
        bool m_May = true;

        /// <summary>The roundabout asked for, until the simulation has built or refused it.</summary>
        SetJunctionRoundaboutCommand m_PendingRoundabout;

        /// <summary>Why the last roundabout was refused, in English; null when none was.</summary>
        string m_RoundaboutRefusal;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<JunctionHud>() != null)
            {
                return;
            }

            new GameObject("Junction UI").AddComponent<JunctionHud>();
        }

        void Start()
        {
            m_Root = Ui.Box("os-panel", "os-junction", "os-col", "os-hidden");
            m_Body = Ui.Box("os-col");
            m_Root.Add(m_Body);
            HudRegistry.Register(new HudPanel { Id = "junction", Root = m_Root });
            RoadTool.PickChanged += MarkDirty;
        }

        void OnDestroy() => RoadTool.PickChanged -= MarkDirty;

        void MarkDirty()
        {
            m_Dirty = true;
            m_RoundaboutRefusal = null;
        }

        /// <summary>A roundabout built replaces the junction, so the panel closes; one refused says why.</summary>
        void CollectRoundabout()
        {
            if (m_PendingRoundabout == null)
            {
                return;
            }

            if (m_PendingRoundabout.Built)
            {
                m_PendingRoundabout = null;
                RoadTool.ClearPick();
            }
            else if (m_PendingRoundabout.Reason != null)
            {
                m_RoundaboutRefusal = m_PendingRoundabout.Reason;
                m_PendingRoundabout = null;
                m_Dirty = true;
            }
        }

        static EntityManager? Em
        {
            get
            {
                World world = World.DefaultGameObjectInjectionWorld;
                return world != null && world.IsCreated ? world.EntityManager : (EntityManager?)null;
            }
        }

        void Update()
        {
            if (m_Root == null)
            {
                return;
            }

            CollectRoundabout();
            RoadTool.JunctionPick pick = RoadTool.Picked;
            m_Root.SetShown(pick.Has);
            if (!pick.Has || Em == null)
            {
                return;
            }

            uint version = RoadNetworkEditor.GetVersion(Em.Value);
            if (m_Dirty || version != m_ShownVersion || Core.Politics.GovernanceSession.LocalMay(m_Needs) != m_May)
            {
                m_Dirty = false;
                m_ShownVersion = version;
                Refresh(Em.Value, pick);
                // A junction on the state's roads is the state's to set: greyed unless the player holds the state's office (god mode).
                foreach (VisualElement child in m_Body.Children())
                {
                    if (child != m_Header) child.SetEnabled(m_May);
                }
            }
        }

        /// <summary>The node picked: the one clicked, or the one a command has since made where the player clicked along a road.</summary>
        static Entity NodeOf(EntityManager em, RoadTool.JunctionPick pick)
        {
            if (pick.Node != Entity.Null && em.Exists(pick.Node) && em.HasComponent<RoadNode>(pick.Node))
            {
                return pick.Node;
            }

            return RoadNetworkEditor.FindNode(em, pick.Point, pick.Node != Entity.Null ? SetJunctionCommand.Radius : 0.75f);
        }

        void Refresh(EntityManager em, RoadTool.JunctionPick pick)
        {
            m_Body.Clear();
            var header = Ui.Box("os-row");
            m_Header = header;
            header.Add(new Icon(IconKind.Junction).Classes("os-lead"));
            header.Add(Ui.Box("os-grow"));
            Entity node = NodeOf(em, pick);
            m_Needs = node != Entity.Null
                ? (JunctionArms.AnyStateRoad(em, node) ? Core.Politics.Permissions.StateRoads : Core.Politics.Permissions.RoadsTraffic)
                : JunctionArms.PermissionAt(em, pick.Point, RoadSpec.SnapRadius);
            m_May = Core.Politics.GovernanceSession.LocalMay(m_Needs);
            if (node != Entity.Null)
            {
                Button reset = Ui.IconButton(IconKind.Restore, "Back to the game's choice", () =>
                    CommandQueue.Enqueue(new ResetJunctionCommand(Position(em, node))));
                reset.SetEnabled(m_May);
                header.Add(reset);
            }

            header.Add(Ui.IconButton(IconKind.Close, "Close (Esc)", RoadTool.ClearPick));
            m_Body.Add(header);

            if (node == Entity.Null)
            {
                AlongRoad(pick.Point);
                return;
            }

            float3 at = Position(em, node);
            JunctionSettings settings = JunctionEditor.Get(em, node);
            int arms = JunctionArms.VehicleArms(em, node);
            Core.Roads.Lanes.IntersectionControl effective = EffectiveControl(em, node, settings);

            // Who goes first.
            var controls = Ui.Box("os-row", "os-junction-row");
            controls.Add(ControlButton("dices", Translations.Mark("Let the game choose"), !settings.Override, true,
                () => Send(at, Changed(settings, s => s.Override = false))));
            void Control(string icon, string name, Core.Roads.Lanes.IntersectionControl control)
            {
                bool allowed = JunctionSettings.Allowed(control, arms);
                Button b = ControlButton(icon, name, settings.Override && settings.Control == control, allowed,
                    () => Send(at, Changed(settings, s =>
                    {
                        s.Override = true;
                        s.Control = control;
                    })));
                b.EnableInClassList("os-junction-auto", !settings.Override && effective == control);
                controls.Add(b);
            }

            string noSigns = Core.Traffic.TrafficPriorityRules.Current.Junction switch
            {
                Core.Traffic.PriorityRule.YieldToLeft => Translations.Mark("No signs: priority to the left"),
                Core.Traffic.PriorityRule.FirstCome => Translations.Mark("No signs: first to arrive goes first"),
                _ => Translations.Mark("No signs: priority to the right"),
            };
            Control("circle-off", noSigns, Core.Roads.Lanes.IntersectionControl.Uncontrolled);
            Control("diamond", Translations.Mark("Priority road"), Core.Roads.Lanes.IntersectionControl.Priority);
            Control("octagon", Translations.Mark("Stop on every road"), Core.Roads.Lanes.IntersectionControl.AllWayStop);
            Control("ellipsis-vertical", Translations.Mark("Traffic lights"), Core.Roads.Lanes.IntersectionControl.Signal);
            Control("receipt", Translations.Mark("Toll barrier: every vehicle stops and pays"), Core.Roads.Lanes.IntersectionControl.TollBarrier);
            Control("nfc", Translations.Mark("Electronic toll: vehicles pay without stopping"), Core.Roads.Lanes.IntersectionControl.TollGantry);
            m_Body.Add(controls);
            RoundaboutRow(em, node, at);

            if (effective == Core.Roads.Lanes.IntersectionControl.Signal)
            {
                int green = settings.GreenMs > 0 ? settings.GreenMs : LaneNetworkBuilder.DefaultGreenMs;
                m_Body.Add(Stepper("timer", Translations.Mark("Green time of each stage"), $"{green / 1000} s",
                    () => Send(at, Changed(settings, s => s.GreenMs = math.max(JunctionSettings.MinGreenMs, green - GreenStepMs))),
                    () => Send(at, Changed(settings, s => s.GreenMs = math.min(JunctionSettings.MaxGreenMs, green + GreenStepMs)))));
                int offset = math.max(0, settings.OffsetMs);
                m_Body.Add(Stepper("clock", Translations.Mark("Offset of the cycle, for a green wave"),
                    settings.OffsetMs < 0 ? "auto" : $"{offset / 1000} s",
                    () => Send(at, Changed(settings, s => s.OffsetMs = offset - OffsetStepMs < 0 ? -1 : offset - OffsetStepMs)),
                    () => Send(at, Changed(settings, s => s.OffsetMs = settings.OffsetMs < 0 ? 0 : offset + OffsetStepMs))));
            }

            if (settings.IsToll)
            {
                int cents = settings.TollCents;
                m_Body.Add(Stepper("coins", Translations.Mark("Toll per vehicle"), Core.Economy.MunicipalBudget.Money(cents),
                    () => Send(at, Changed(settings, s => s.TollCents = math.max(0, cents - TollStepCents))),
                    () => Send(at, Changed(settings, s => s.TollCents = cents + TollStepCents))));
                if (settings.Control == Core.Roads.Lanes.IntersectionControl.TollBarrier)
                {
                    int service = settings.TollStopMs;
                    m_Body.Add(Stepper("clock", Translations.Mark("Time to pay at the booth"), $"{service / 1000} s",
                        () => Send(at, Changed(settings, s => s.TollServiceMs = math.max(ServiceStepMs, service - ServiceStepMs))),
                        () => Send(at, Changed(settings, s => s.TollServiceMs = service + ServiceStepMs))));
                }
            }

            // Each road: its sign (at priority junctions) and its pedestrian crossing.
            bool priority = effective == Core.Roads.Lanes.IntersectionControl.Priority;
            float yaw = CameraYaw();
            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true).AsNativeArray().ToArray())
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(s.Segment);
                float3 direction = RoadGeometry.ArmDirection(data.Curve, data.Start == node);
                float3 towards = at + math.normalizesafe(direction) * 20f;
                ArmSettings arm = JunctionEditor.GetArm(em, node, s.Segment);
                ApproachRule shown = EffectiveRule(em, node, s.Segment, arm);
                m_Body.Add(ArmRow(at, towards, direction, yaw, arm, shown, priority));
            }
        }

        /// <summary>
        /// Rebuild the junction as a roundabout, one button per size: the roundabout
        /// tool's ring, centred on the junction. A size that does not fit is greyed,
        /// with the reason underneath.
        /// </summary>
        void RoundaboutRow(EntityManager em, Entity node, float3 at)
        {
            var row = Ui.Box("os-row", "os-junction-row");
            string refusal = JunctionArms.RoundaboutRefusal(em, node);
            string problem = null;
            void Size(string icon, RoundaboutSize size)
            {
                string why = refusal ?? JunctionArms.RoundaboutProblem(RoadNetworkEditor.PlanRoundabout(em, at, size).Issue);
                problem ??= why;
                row.Add(ControlButton(icon, RoundaboutDesign.Name(size), false, why == null, () =>
                {
                    var command = new SetJunctionRoundaboutCommand(at, size);
                    CommandQueue.Enqueue(command);
                    m_PendingRoundabout = command;
                    m_RoundaboutRefusal = null;
                }));
            }

            Size("circle-dot", RoundaboutSize.Compact);
            Size("circle", RoundaboutSize.SingleLane);
            Size("target", RoundaboutSize.TwoLane);
            m_Body.Add(row);

            string shown = m_RoundaboutRefusal ?? problem;
            if (shown != null)
            {
                m_Body.Add(Ui.Raw(Translations.T(shown), "os-note"));
            }
        }

        /// <summary>A point along a road: put a toll or a crossing there.</summary>
        void AlongRoad(float3 point)
        {
            var row = Ui.Box("os-row", "os-junction-row");
            row.Add(ControlButton("receipt", Translations.Mark("Toll barrier: every vehicle stops and pays"), false, true, () =>
                CommandQueue.Enqueue(new SetJunctionCommand(point, Toll(Core.Roads.Lanes.IntersectionControl.TollBarrier), alongRoad: true))));
            row.Add(ControlButton("nfc", Translations.Mark("Electronic toll: vehicles pay without stopping"), false, true, () =>
                CommandQueue.Enqueue(new SetJunctionCommand(point, Toll(Core.Roads.Lanes.IntersectionControl.TollGantry), alongRoad: true))));
            row.Add(ControlButton("footprints", Translations.Mark("Zebra crossing"), false, true, () =>
            {
                CommandQueue.Enqueue(new SetJunctionCommand(point, JunctionSettings.Auto, alongRoad: true));
                CommandQueue.Enqueue(new SetJunctionArmCommand(point, point + new float3(1f, 0f, 0f), new ArmSettings { Crossing = CrossingRule.Marked }));
            }));
            row.Add(ControlButton("ellipsis-vertical", Translations.Mark("Crossing with traffic lights"), false, true, () =>
                CommandQueue.Enqueue(new SetJunctionCommand(point, JunctionSettings.Of(Core.Roads.Lanes.IntersectionControl.Signal), alongRoad: true))));
            m_Body.Add(row);
        }

        static JunctionSettings Toll(Core.Roads.Lanes.IntersectionControl control)
        {
            JunctionSettings s = JunctionSettings.Of(control);
            s.TollCents = 150;
            return s;
        }

        VisualElement ArmRow(float3 at, float3 towards, float3 direction, float yaw, ArmSettings arm, ApproachRule shown, bool priority)
        {
            var row = Ui.Box("os-row", "os-junction-row");
            // An arrow pointing the way the road leaves, as seen on screen.
            var arrow = new Icon("arrow-up-right").Classes("os-lead");
            float angle = math.degrees(math.atan2(direction.x, direction.z)) - yaw - 45f;
            arrow.style.rotate = new Rotate(new Angle(angle, AngleUnit.Degree));
            row.Add(arrow);

            if (priority)
            {
                void Rule(string icon, string name, ApproachRule rule)
                {
                    Button b = ControlButton(icon, name, arm.OverrideRule && arm.Rule == rule, true,
                        () => CommandQueue.Enqueue(new SetJunctionArmCommand(at, towards, new ArmSettings { OverrideRule = true, Rule = rule, Crossing = arm.Crossing })));
                    b.EnableInClassList("os-junction-auto", !arm.OverrideRule && shown == rule);
                    row.Add(b);
                }

                row.Add(ControlButton("dices", Translations.Mark("Let the game choose"), !arm.OverrideRule, true,
                    () => CommandQueue.Enqueue(new SetJunctionArmCommand(at, towards, new ArmSettings { Crossing = arm.Crossing }))));
                Rule("diamond", Translations.Mark("Priority road"), ApproachRule.Major);
                Rule("triangle", Translations.Mark("Give way"), ApproachRule.Yield);
                Rule("octagon", Translations.Mark("Stop"), ApproachRule.Stop);
                row.Add(Ui.Box("os-junction-gap"));
            }

            void Crossing(string icon, string name, CrossingRule crossing) =>
                row.Add(ControlButton(icon, name, arm.Crossing == crossing, true,
                    () => CommandQueue.Enqueue(new SetJunctionArmCommand(at, towards, new ArmSettings { OverrideRule = arm.OverrideRule, Rule = arm.Rule, Crossing = crossing }))));
            Crossing("footprints", Translations.Mark("Zebra crossing"), CrossingRule.Marked);
            Crossing("square-dashed", Translations.Mark("Crossing without markings"), CrossingRule.Unmarked);
            Crossing("ban", Translations.Mark("No crossing"), CrossingRule.None);
            return row;
        }

        static Button ControlButton(string lucide, [Localised] string name, bool selected, bool enabled, System.Action clicked)
        {
            var button = new Button(clicked);
            button.AddToClassList("os-icon-button");
            button.Add(new Icon(lucide));
            Ui.LocaliseTooltip(button, name);
            button.SetSelected(selected);
            button.SetEnabled(enabled);
            return button;
        }

        static VisualElement Stepper(string lucide, [Localised] string name, string value, System.Action less, System.Action more)
        {
            var row = Ui.Box("os-row", "os-junction-row");
            var icon = new Icon(lucide).Classes("os-lead");
            Ui.LocaliseTooltip(icon, name);
            row.Add(icon);
            row.Add(Ui.IconButton(IconKind.Minus, name, less));
            row.Add(Ui.Raw(value, "os-junction-value"));
            row.Add(Ui.IconButton(IconKind.Plus, name, more));
            return row;
        }

        static JunctionSettings Changed(JunctionSettings settings, System.Action<RefBox> change)
        {
            var box = new RefBox { Value = settings };
            change(box);
            return box.Value;
        }

        /// <summary>Lets the lambdas above change a copy of the settings with plain field syntax.</summary>
        sealed class RefBox
        {
            public JunctionSettings Value;

            public bool Override { set => Value.Override = value; }
            public Core.Roads.Lanes.IntersectionControl Control { set => Value.Control = value; }
            public int GreenMs { set => Value.GreenMs = value; }
            public int OffsetMs { set => Value.OffsetMs = value; }
            public int TollCents { set => Value.TollCents = value; }
            public int TollServiceMs { set => Value.TollServiceMs = value; }
        }

        static void Send(float3 at, JunctionSettings settings) => CommandQueue.Enqueue(new SetJunctionCommand(at, settings));

        static float3 Position(EntityManager em, Entity node) => em.GetComponentData<RoadNode>(node).Position;

        static float CameraYaw() => Camera.main != null ? Camera.main.transform.eulerAngles.y : 0f;

        /// <summary>The control in force: the player's, or the one the game chose (from the lane network).</summary>
        static Core.Roads.Lanes.IntersectionControl EffectiveControl(EntityManager em, Entity node, JunctionSettings settings)
        {
            LaneNetworkSingleton lanes = LaneNetworkSystem.Get(em);
            if (lanes?.Nodes != null)
            {
                int j = System.Array.IndexOf(lanes.Nodes, node);
                if (j >= 0 && j < lanes.Network.Junctions.Length)
                {
                    return lanes.Network.Junctions[j].Control;
                }
            }

            return settings.Override ? settings.Control : Core.Roads.Lanes.IntersectionControl.None;
        }

        /// <summary>The rule in force for one road at the node, from the lane network.</summary>
        static ApproachRule EffectiveRule(EntityManager em, Entity node, Entity segment, ArmSettings arm)
        {
            LaneNetworkSingleton lanes = LaneNetworkSystem.Get(em);
            if (lanes?.Nodes == null)
            {
                return arm.Rule;
            }

            int j = System.Array.IndexOf(lanes.Nodes, node);
            int s = System.Array.IndexOf(lanes.Segments, segment);
            if (j < 0 || s < 0 || j >= lanes.Network.Junctions.Length)
            {
                return arm.Rule;
            }

            NetJunction junction = lanes.Network.Junctions[j];
            for (int a = junction.ArmStart; a < junction.ArmStart + junction.ArmCount; a++)
            {
                if (lanes.Network.Arms[a].Segment == s)
                {
                    return lanes.Network.Arms[a].Rule;
                }
            }

            return arm.Rule;
        }
    }
}
