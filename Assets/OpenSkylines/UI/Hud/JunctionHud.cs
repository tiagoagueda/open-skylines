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
    /// crossing and modal filter (issue #168) and lorry ban (issue #167), and turn bans (issue #161). For a point along a road, a toll barrier, an electronic toll, a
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
            m_BanRefusal = null;
            m_FilterRefusal = null;
            m_Stage = 0;
        }

        /// <summary>A roundabout built replaces the junction, so the panel closes; one refused says why.</summary>
        void CollectRoundabout()
        {
            if (m_PendingRoundabout == null)
            {
                return;
            }

            SetJunctionRoundaboutCommand done = SentCommands.Result(m_PendingRoundabout); // in a session, the copy that applied (issue #544)
            if (done.Built)
            {
                m_PendingRoundabout = null;
                RoadTool.ClearPick();
            }
            else if (done.Reason != null)
            {
                m_RoundaboutRefusal = done.Reason;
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
            CollectTurnBan();
            CollectFilter();
            CollectLorryBan();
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
                ? JunctionArms.NodePermission(em, node)
                : JunctionArms.PermissionAt(em, pick.Point, RoadSpec.SnapRadius);
            m_May = Core.Politics.GovernanceSession.LocalMay(m_Needs);
            if (node != Entity.Null)
            {
                Button reset = Ui.IconButton(IconKind.Restore, "Back to the game's choice", () =>
                    CommandQueue.Enqueue(new ResetJunctionCommand(Position(em, node))));
                reset.SetEnabled(m_May);
                header.Add(reset);
                header.Add(LaneConnectorHud.ToggleButton()); // the lane connector (issue #160)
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
                SignalModeRow(at, settings);
                StageEditor(em, node, at);
            }

            if (!settings.IsToll && arms >= 2)
            {
                TransitPriorityRow(em, node, at, settings); // #430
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
                VisualElement armRow = ArmRow(at, towards, direction, yaw, arm, shown, priority,
                    effective == Core.Roads.Lanes.IntersectionControl.Signal); // turn-on-red signs (#563)
                armRow.Add(Ui.Box("os-junction-gap"));
                armRow.Add(FilterButton(at, towards, ModalFilterEditor.KindAt(em, node, s.Segment))); // issue #168
                if (SetRoadLorryBanCommand.CarriesLorries(SegmentCrossSection.Read(em, s.Segment)))
                {
                    armRow.Add(LorryBanButton(em, s.Segment)); // issue #167
                }
                m_Body.Add(armRow);
            }

            if (m_FilterRefusal != null)
            {
                m_Body.Add(Ui.Raw(Translations.T(m_FilterRefusal), "os-note"));
            }

            if (m_LorryBanRefusal != null)
            {
                m_Body.Add(Ui.Raw(Translations.T(m_LorryBanRefusal), "os-note"));
            }

            if (arms >= 3)
            {
                TurnBanRows(em, node, at, yaw); // where two roads just join there is nothing to ban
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
                RoundaboutPlan plan = RoadNetworkEditor.PlanRoundabout(em, at, size);
                bool asState = Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid);
                string why = refusal ?? JunctionArms.RoundaboutProblem(plan.Issue)
                    ?? (asState || Core.GameSession.IsScenarioEditor ? null : plan.StateLineRefusal);   // issue #818
                problem ??= why;
                row.Add(ControlButton(icon, RoundaboutDesign.Name(size), false, why == null, () =>
                {
                    var command = new SetJunctionRoundaboutCommand(at, size) { AsState = asState };
                    SentCommands.Send(command);
                    m_PendingRoundabout = command;
                    m_RoundaboutRefusal = null;
                }));
            }

            Size("circle-dot", RoundaboutSize.Compact);
            Size("circle", RoundaboutSize.SingleLane);
            Size("target", RoundaboutSize.TwoLane);
            Size("refresh-ccw", RoundaboutSize.Turbo);
            Size("ellipsis-vertical", RoundaboutSize.Signalised);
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

            // A modal filter part-way along the road in one click (#564): a node there, the filter on one side of it.
            void Filter(string icon, string name, ModalFilterKind kind) =>
                row.Add(ControlButton(icon, name, false, true, () =>
                {
                    CommandQueue.Enqueue(new SetJunctionCommand(point, JunctionSettings.Auto, alongRoad: true));
                    CommandQueue.Enqueue(new SetModalFilterCommand(point, point + new float3(1f, 0f, 0f), kind));
                }));
            Filter("octagon", Translations.Mark("Modal filter here: bollards, only people on foot and bicycles pass"), ModalFilterKind.Bollards);
            Filter("bus-front", Translations.Mark("Modal filter here: a bus gate, buses, people on foot and bicycles pass"), ModalFilterKind.BusGate);
            m_Body.Add(row);
        }

        static JunctionSettings Toll(Core.Roads.Lanes.IntersectionControl control)
        {
            JunctionSettings s = JunctionSettings.Of(control);
            s.TollCents = 150;
            return s;
        }

        VisualElement ArmRow(float3 at, float3 towards, float3 direction, float yaw, ArmSettings arm, ApproachRule shown, bool priority, bool signalled = false)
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
                        () => CommandQueue.Enqueue(new SetJunctionArmCommand(at, towards,
                            new ArmSettings { OverrideRule = true, Rule = rule, Crossing = arm.Crossing, TurnOnRed = arm.TurnOnRed })));
                    b.EnableInClassList("os-junction-auto", !arm.OverrideRule && shown == rule);
                    row.Add(b);
                }

                row.Add(ControlButton("dices", Translations.Mark("Let the game choose"), !arm.OverrideRule, true,
                    () => CommandQueue.Enqueue(new SetJunctionArmCommand(at, towards, new ArmSettings { Crossing = arm.Crossing, TurnOnRed = arm.TurnOnRed }))));
                Rule("diamond", Translations.Mark("Priority road"), ApproachRule.Major);
                Rule("triangle", Translations.Mark("Give way"), ApproachRule.Yield);
                Rule("octagon", Translations.Mark("Stop"), ApproachRule.Stop);
                row.Add(Ui.Box("os-junction-gap"));
            }

            void Crossing(string icon, string name, CrossingRule crossing) =>
                row.Add(ControlButton(icon, name, arm.Crossing == crossing, true,
                    () => CommandQueue.Enqueue(new SetJunctionArmCommand(at, towards,
                        new ArmSettings { OverrideRule = arm.OverrideRule, Rule = arm.Rule, Crossing = crossing, TurnOnRed = arm.TurnOnRed }))));
            Crossing("footprints", Translations.Mark("Zebra crossing"), CrossingRule.Marked);
            Crossing("square-dashed", Translations.Mark("Crossing without markings"), CrossingRule.Unmarked);
            Crossing("ban", Translations.Mark("No crossing"), CrossingRule.None);

            if (signalled)
            {
                // A turn-on-red sign at this approach's signals (#563): none (the rules), allowed, forbidden.
                row.Add(Ui.Box("os-junction-gap"));
                void Sign(string icon, string name, Core.Traffic.TurnOnRedSign sign) =>
                    row.Add(ControlButton(icon, name, arm.TurnOnRed == sign, true,
                        () => CommandQueue.Enqueue(new SetJunctionArmCommand(at, towards,
                            new ArmSettings { OverrideRule = arm.OverrideRule, Rule = arm.Rule, Crossing = arm.Crossing, TurnOnRed = sign }))));
                Sign("dices", Translations.Mark("Turning on red as the rules say"), Core.Traffic.TurnOnRedSign.None);
                Sign("circle-check", Translations.Mark("Sign: turning on red allowed here, after stopping"), Core.Traffic.TurnOnRedSign.Allowed);
                Sign("octagon-alert", Translations.Mark("Sign: no turn on red"), Core.Traffic.TurnOnRedSign.Forbidden);
            }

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
            public Core.Traffic.SignalMode Mode { set => Value.Mode = value; }
            public Core.Traffic.TransitPrioritySetting TransitPriority { set => Value.TransitPriority = value; }
        }

        // ---------------------------------------------------------------- transit priority (#430)

        /// <summary>
        /// Transit priority here: as the ruleset says, none, trams, or trams and buses (with queue
        /// jumps for buses in mixed traffic); and how long trams, buses and the rest have waited
        /// here since the traffic was last rebuilt.
        /// </summary>
        void TransitPriorityRow(EntityManager em, Entity node, float3 at, JunctionSettings settings)
        {
            var row = Ui.Box("os-row", "os-junction-row");
            void Choice(string icon, string name, Core.Traffic.TransitPrioritySetting value) =>
                row.Add(ControlButton(icon, name, settings.TransitPriority == value, true,
                    () => Send(at, Changed(settings, s => s.TransitPriority = value))));
            Choice("dices", Translations.Mark("Transit priority as the rules say"), Core.Traffic.TransitPrioritySetting.Auto);
            Choice("ban", Translations.Mark("No transit priority here"), Core.Traffic.TransitPrioritySetting.Off);
            Choice("tram-front", Translations.Mark("Priority for trams: signals hold or bring forward their green, and others give way to them"),
                Core.Traffic.TransitPrioritySetting.Trams);
            Choice("bus-front", Translations.Mark("Priority for trams, then buses on bus lanes; buses in other lanes jump the queue at red"),
                Core.Traffic.TransitPrioritySetting.TramsAndBuses);
            m_Body.Add(row);

            Simulation.Traffic.TrafficSystem traffic = em.World?.GetExistingSystemManaged<Simulation.Traffic.TrafficSystem>();
            LaneNetworkSingleton lanes = LaneNetworkSystem.Get(em);
            int j = lanes?.Nodes == null ? -1 : System.Array.IndexOf(lanes.Nodes, node);
            if (traffic == null || !traffic.FollowsRoads || j < 0 || j >= traffic.Sim.Network.Intersections.Count)
            {
                return;
            }

            Core.Traffic.JunctionDelays delays = traffic.Sim.Delays;
            (int trams, float tramWait) = delays.At(j, Core.Traffic.DelayGroup.Tram);
            (int buses, float busWait) = delays.At(j, Core.Traffic.DelayGroup.Bus);
            (int others, float otherWait) = delays.At(j, Core.Traffic.DelayGroup.General);
            if (trams + buses + others == 0)
            {
                return;
            }

            m_Body.Add(Ui.Raw(Translations.T("Mean wait here: trams {0} s ({1}), buses {2} s ({3}), other traffic {4} s ({5}).",
                tramWait.ToString("0"), trams, busWait.ToString("0"), buses, otherWait.ToString("0"), others), "os-note"));
        }

        // ---------------------------------------------------------------- modal filters (issue #168)

        /// <summary>The filter sent last, until the simulation has applied or refused it.</summary>
        SetModalFilterCommand m_PendingFilter;

        /// <summary>Why the last filter was refused, in English; null when none was.</summary>
        string m_FilterRefusal;

        void CollectFilter()
        {
            if (m_PendingFilter == null)
            {
                return;
            }

            SetModalFilterCommand done = SentCommands.Result(m_PendingFilter); // in a session, the copy that applied (issue #544)
            if (done.Applied)
            {
                m_PendingFilter = null;
            }
            else if (done.Refusal != null)
            {
                m_FilterRefusal = done.Refusal;
                m_PendingFilter = null;
                m_Dirty = true;
            }
        }

        /// <summary>
        /// A road's modal filter where it meets the junction: clicked in turn, bollards (people
        /// and bicycles pass), a bus gate (buses too), closed to every vehicle, no filter again.
        /// </summary>
        VisualElement FilterButton(float3 at, float3 towards, ModalFilterKind kind)
        {
            ModalFilterKind next = ModalFilters.Next(kind);
            (string icon, string name) = kind switch
            {
                ModalFilterKind.Bollards => ("fence", Translations.Mark("Bollards: only people and bicycles pass. Click for a bus gate.")),
                ModalFilterKind.BusGate => ("bus", Translations.Mark("Bus gate: only buses, people and bicycles pass. Click to close the road to every vehicle.")),
                ModalFilterKind.Closed => ("construction", Translations.Mark("Closed to every vehicle: only people pass. Click to take the filter away.")),
                ModalFilterKind.Custom => ("ban", Translations.Mark("A filter stops some vehicles here. Click to take it away.")),
                _ => ("fence", Translations.Mark("No filter: through traffic passes. Click to put bollards here.")),
            };

            return ControlButton(icon, name, kind != ModalFilterKind.None, true, () =>
            {
                m_PendingFilter = new SetModalFilterCommand(at, towards, next);
                m_FilterRefusal = null;
                SentCommands.Send(m_PendingFilter);
            });
        }

        // ---------------------------------------------------------------- lorry bans (issue #167)

        /// <summary>The road lorry ban sent last, until the simulation has applied or refused it.</summary>
        SetRoadLorryBanCommand m_PendingLorryBan;

        /// <summary>Why the last road lorry ban was refused, in English; null when none was.</summary>
        string m_LorryBanRefusal;

        void CollectLorryBan()
        {
            if (m_PendingLorryBan == null)
            {
                return;
            }

            SetRoadLorryBanCommand done = SentCommands.Result(m_PendingLorryBan); // in a session, the copy that applied (issue #544)
            if (done.Applied)
            {
                m_PendingLorryBan = null;
                m_Dirty = true; // a ban does not change the roads' version
            }
            else if (done.Refusal != null)
            {
                m_LorryBanRefusal = done.Refusal;
                m_PendingLorryBan = null;
                m_Dirty = true;
            }
        }

        /// <summary>
        /// A road's own heavy-traffic ban: clicked in turn, no through lorries, no lorries at all,
        /// none again. A district's ban is a policy; the button shows it when it is stricter.
        /// </summary>
        VisualElement LorryBanButton(EntityManager em, Entity segment)
        {
            Core.Traffic.LorryBan own = Core.Terrain.MapSession.HasMap
                ? Core.Terrain.MapSession.Current.LorryBans.OfRoad(LaneNetworkSystem.SegmentKey(em, segment))
                : Core.Traffic.LorryBan.None;
            Core.Traffic.LorryBan effective = LaneNetworkSystem.LorryBanOf(em, segment);
            Core.Traffic.LorryBan next = own switch
            {
                Core.Traffic.LorryBan.None => Core.Traffic.LorryBan.ExceptAccess,
                Core.Traffic.LorryBan.ExceptAccess => Core.Traffic.LorryBan.All,
                _ => Core.Traffic.LorryBan.None,
            };
            string name = own switch
            {
                Core.Traffic.LorryBan.ExceptAccess => Translations.Mark("No through lorries on this road: only to load and unload here. Click to ban lorries altogether."),
                Core.Traffic.LorryBan.All => Translations.Mark("No lorries on this road: vans serve it. Click to lift the ban."),
                _ when effective != Core.Traffic.LorryBan.None => Translations.Mark("The district's heavy-traffic policy keeps lorries off this road. Click to ban through lorries on it too."),
                _ => Translations.Mark("Lorries may drive here. Click to ban through lorries (access only)."),
            };

            float3 middle = em.GetComponentData<RoadSegment>(segment).Curve.Position(0.5f);
            return ControlButton("truck", name, effective != Core.Traffic.LorryBan.None, true, () =>
            {
                m_PendingLorryBan = new SetRoadLorryBanCommand(middle, next);
                m_LorryBanRefusal = null;
                SentCommands.Send(m_PendingLorryBan);
            });
        }

        // ---------------------------------------------------------------- turn bans (issue #161)

        /// <summary>The turn ban sent last, until the simulation has applied or refused it.</summary>
        SetTurnBanCommand m_PendingBan;

        /// <summary>Why the last turn ban was refused, in English; null when none was.</summary>
        string m_BanRefusal;

        void CollectTurnBan()
        {
            if (m_PendingBan == null)
            {
                return;
            }

            SetTurnBanCommand done = SentCommands.Result(m_PendingBan); // in a session, the copy that applied (issue #544)
            if (done.Applied)
            {
                m_PendingBan = null;
            }
            else if (done.Refusal != null)
            {
                m_BanRefusal = done.Refusal;
                m_PendingBan = null;
                m_Dirty = true;
            }
        }

        /// <summary>
        /// Turn bans: per road coming in (its arrow first), a button for each way on, pointing
        /// the way it leaves (a U-turn's own icon). Clicked in turn: banned for every vehicle,
        /// for lorries only, for all but buses, allowed again. A ban set some other way (a
        /// policy, a command) is lifted by the next click.
        /// </summary>
        void TurnBanRows(EntityManager em, Entity node, float3 at, float yaw)
        {
            List<(Entity From, Entity To, VehicleMask BannedFor)> movements = LaneConnectionEditor.TurnMovements(em, node);
            float Heading(Entity road) => math.degrees(math.atan2(Direction(road).x, Direction(road).z)) - yaw - 45f;
            float3 Direction(Entity road)
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(road);
                return RoadGeometry.ArmDirection(data.Curve, data.Start == node);
            }

            VisualElement row = null;
            Entity rowFrom = Entity.Null;
            foreach ((Entity from, Entity to, VehicleMask bannedFor) in movements)
            {
                if (!em.Exists(from) || !em.Exists(to) || !em.HasComponent<RoadSegment>(from) || !em.HasComponent<RoadSegment>(to))
                {
                    continue;
                }

                if (row == null || from != rowFrom)
                {
                    row = Ui.Box("os-row", "os-junction-row");
                    var lead = new Icon("ban").Classes("os-lead");
                    Ui.LocaliseTooltip(lead, Translations.Mark("Turn bans for the road coming in from here"));
                    row.Add(lead);
                    var approach = new Icon("arrow-up-right");
                    approach.style.rotate = new Rotate(new Angle(Heading(from) + 180f, AngleUnit.Degree));
                    row.Add(approach);
                    row.Add(Ui.Box("os-junction-gap"));
                    m_Body.Add(row);
                    rowFrom = from;
                }

                // Allowed -> banned for everyone -> for lorries -> for all but buses -> allowed.
                string name, badge;
                VehicleMask next;
                bool ban;
                if (bannedFor == VehicleMask.None)
                {
                    (name, badge, next, ban) = (Translations.Mark("Turn allowed. Click to ban it."), null, VehicleMask.None, true);
                }
                else if (bannedFor == TurnBans.Everyone)
                {
                    (name, badge, next, ban) = (Translations.Mark("Turn banned. Click to ban it for lorries only."), "ban", VehicleMask.Lorry, true);
                }
                else if (bannedFor == VehicleMask.Lorry)
                {
                    (name, badge, next, ban) = (Translations.Mark("Turn banned for lorries. Click to ban it for all but buses."), "truck", TurnBans.ExceptBuses, true);
                }
                else if (bannedFor == TurnBans.ExceptBuses)
                {
                    (name, badge, next, ban) = (Translations.Mark("Turn banned except for buses. Click to allow it."), "bus", VehicleMask.None, false);
                }
                else
                {
                    (name, badge, next, ban) = (Translations.Mark("Turn banned for some vehicles. Click to allow it."), "ban", VehicleMask.None, false);
                }

                float3 fromTowards = Towards(em, node, at, from), toTowards = Towards(em, node, at, to);
                var button = new Button(() =>
                {
                    m_PendingBan = new SetTurnBanCommand(at, fromTowards, toTowards, next, ban);
                    m_BanRefusal = null;
                    SentCommands.Send(m_PendingBan);
                });
                button.AddToClassList("os-icon-button");
                var arrow = new Icon(from == to ? "undo-2" : "arrow-up-right");
                if (from != to)
                {
                    arrow.style.rotate = new Rotate(new Angle(Heading(to), AngleUnit.Degree));
                }

                button.Add(arrow);
                if (badge != null)
                {
                    button.Add(new Icon(badge));
                }

                Ui.LocaliseTooltip(button, name);
                button.SetSelected(bannedFor != VehicleMask.None);
                row.Add(button);
            }

            if (m_BanRefusal != null)
            {
                m_Body.Add(Ui.Raw(Translations.T(m_BanRefusal), "os-note"));
            }
        }

        // ---------------------------------------------------------------- signal stages (issue #162)

        /// <summary>The stage being edited in the panel.</summary>
        int m_Stage;

        /// <summary>Fixed time, actuated (detectors) or adaptive (measured flows).</summary>
        void SignalModeRow(float3 at, JunctionSettings settings)
        {
            var row = Ui.Box("os-row", "os-junction-row");
            void Mode(string icon, string name, Core.Traffic.SignalMode mode) =>
                row.Add(ControlButton(icon, name, settings.Mode == mode, true, () => Send(at, Changed(settings, s => s.Mode = mode))));
            Mode("clock", Translations.Mark("Fixed time: every stage in turn, the same each cycle"), Core.Traffic.SignalMode.FixedTime);
            Mode("scan", Translations.Mark("Actuated: detectors extend a green while traffic comes and skip stages nobody waits for"), Core.Traffic.SignalMode.Actuated);
            Mode("refresh-ccw-dot", Translations.Mark("Adaptive: cycle and green times worked out each cycle from the traffic measured"), Core.Traffic.SignalMode.Adaptive);
            m_Body.Add(row);
        }

        /// <summary>
        /// The stages in force (the player's or the game's): pick one, change its green,
        /// move it earlier, remove it, add one; and per approach, each movement off,
        /// protected (green arrow) or giving way (plain green), clicked in turn. Every
        /// change sends the whole plan as a <see cref="SetSignalStagesCommand"/>.
        /// </summary>
        void StageEditor(EntityManager em, Entity node, float3 at)
        {
            LaneNetworkSingleton lanes = LaneNetworkSystem.Get(em);
            int j = lanes?.Nodes == null ? -1 : System.Array.IndexOf(lanes.Nodes, node);
            if (j < 0 || j >= lanes.Network.Junctions.Length)
            {
                return;
            }

            LaneNetwork network = lanes.Network;
            NetJunction junction = network.Junctions[j];
            List<SignalStageEdit> plan = CurrentStages(em, node, at, lanes, junction);
            if (plan.Count == 0)
            {
                return;
            }

            m_Stage = math.clamp(m_Stage, 0, plan.Count - 1);
            int count = math.min(junction.MovementCount, 64);

            // Stages: pick one, or add one.
            var stages = Ui.Box("os-row", "os-junction-row");
            stages.Add(new Icon("rows-3").Classes("os-lead"));
            for (int s = 0; s < plan.Count; s++)
            {
                int stage = s;
                var pick = new Button(() =>
                {
                    m_Stage = stage;
                    m_Dirty = true;
                }) { text = (s + 1).ToString() };
                pick.AddToClassList("os-icon-button");
                Ui.LocaliseTooltip(pick, Translations.Mark("Signal stage"));
                pick.SetSelected(s == m_Stage);
                stages.Add(pick);
            }

            Button add = Ui.IconButton(IconKind.Plus, "Add a stage", () =>
            {
                plan.Add(new SignalStageEdit());
                m_Stage = plan.Count - 1;
                SendStages(at, plan);
            });
            add.SetEnabled(plan.Count < JunctionEditor.MaxStages);
            stages.Add(add);
            if (JunctionEditor.HasStages(em, node))
            {
                stages.Add(Ui.IconButton(IconKind.Restore, "Back to the game's stages", () => SendStages(at, null)));
            }

            m_Body.Add(stages);

            // The stage picked: its green, its place, removing it.
            SignalStageEdit current = plan[m_Stage];
            JunctionSettings junctionSettings = JunctionEditor.Get(em, node);
            int shownGreen = current.GreenMs > 0 ? current.GreenMs
                : junctionSettings.GreenMs > 0 ? junctionSettings.GreenMs : LaneNetworkBuilder.DefaultGreenMs;
            var timing = Stepper("timer", Translations.Mark("Green time of this stage"), $"{shownGreen / 1000} s",
                () =>
                {
                    current.GreenMs = math.max(JunctionSettings.MinGreenMs, shownGreen - GreenStepMs);
                    SendStages(at, plan);
                },
                () =>
                {
                    current.GreenMs = math.min(JunctionSettings.MaxGreenMs, shownGreen + GreenStepMs);
                    SendStages(at, plan);
                });
            Button earlier = Ui.IconButton(IconKind.MoveUp, "Move this stage earlier", () =>
            {
                plan.RemoveAt(m_Stage);
                plan.Insert(m_Stage - 1, current);
                m_Stage--;
                SendStages(at, plan);
            });
            earlier.SetEnabled(m_Stage > 0);
            timing.Add(earlier);
            Button remove = Ui.IconButton(IconKind.Remove, "Remove this stage", () =>
            {
                plan.RemoveAt(m_Stage);
                m_Stage = math.max(0, m_Stage - 1);
                SendStages(at, plan);
            });
            remove.SetEnabled(plan.Count > 1);
            timing.Add(remove);
            m_Body.Add(timing);

            // Per approach, each movement from it: off, protected, giving way.
            float yaw = CameraYaw();
            for (int a = 0; a < junction.ArmCount; a++)
            {
                NetArm arm = network.Arms[junction.ArmStart + a];
                var row = Ui.Box("os-row", "os-junction-row");
                var arrow = new Icon("arrow-up-right").Classes("os-lead");
                float angle = math.degrees(math.atan2(arm.Direction.x, arm.Direction.y)) - yaw - 45f;
                arrow.style.rotate = new Rotate(new Angle(angle, AngleUnit.Degree));
                row.Add(arrow);
                bool any = false;
                for (int m = 0; m < count; m++)
                {
                    NetMovement movement = network.Movements[junction.MovementStart + m];
                    if (movement.FromArm != a)
                    {
                        continue;
                    }

                    any = true;
                    SignalMovementEdit edit = MovementEdit(em, node, lanes, junction, movement, at);
                    int found = current.Movements.FindIndex(e => SameMovement(e, edit));
                    bool isProtected = found >= 0 && !current.Movements[found].Yield;
                    bool yields = found >= 0 && current.Movements[found].Yield;
                    (string icon, string name, float turn) = MovementLook(movement.Type);
                    Button chip = ControlButton(icon, name, isProtected, true, () =>
                    {
                        // Off, then protected, then giving way, then off again.
                        if (found < 0)
                        {
                            current.Movements.Add(edit);
                        }
                        else if (!current.Movements[found].Yield && !edit.Crossing)
                        {
                            SignalMovementEdit y = current.Movements[found];
                            y.Yield = true;
                            current.Movements[found] = y;
                        }
                        else
                        {
                            current.Movements.RemoveAt(found);
                        }

                        SendStages(at, plan);
                    });
                    chip.EnableInClassList("os-junction-auto", yields);
                    if (turn != 0f)
                    {
                        chip.Q<Icon>().style.rotate = new Rotate(new Angle(turn, AngleUnit.Degree));
                    }

                    row.Add(chip);
                }

                if (any)
                {
                    m_Body.Add(row);
                }
            }
        }

        /// <summary>The icon and name of a movement in the stage editor, and how far the icon turns.</summary>
        static (string icon, string name, float turn) MovementLook(TurnType type) => type switch
        {
            TurnType.Straight => ("arrow-big-up", Translations.Mark("Straight on: off, green arrow, or green giving way"), 0f),
            TurnType.Left => ("arrow-up-right", Translations.Mark("Left turn: off, green arrow, or green giving way"), -90f),
            TurnType.Right => ("arrow-up-right", Translations.Mark("Right turn: off, green arrow, or green giving way"), 0f),
            TurnType.UTurn => ("undo-2", Translations.Mark("U-turn: off, green arrow, or green giving way"), 0f),
            _ => ("footprints", Translations.Mark("Pedestrian crossing over this road: off or green"), 0f),
        };

        /// <summary>
        /// The stages at the node as edits: the player's as set (empty ones included, so a
        /// stage just added can be filled), or else the game's in force, to start from.
        /// </summary>
        static List<SignalStageEdit> CurrentStages(EntityManager em, Entity node, float3 at, LaneNetworkSingleton lanes, NetJunction junction)
        {
            var plan = new List<SignalStageEdit>();
            if (JunctionEditor.HasStages(em, node))
            {
                var stored = new List<Core.Roads.JunctionSignalStage>();
                var moves = new List<Core.Roads.JunctionStageMovement>();
                JunctionEditor.GetStages(em, node, stored, moves);
                foreach (Core.Roads.JunctionSignalStage stage in stored)
                {
                    plan.Add(new SignalStageEdit { GreenMs = stage.GreenMs });
                }

                foreach (Core.Roads.JunctionStageMovement m in moves)
                {
                    plan[m.Stage].Movements.Add(new SignalMovementEdit
                    {
                        FromTowards = Towards(em, node, at, m.From),
                        ToTowards = Towards(em, node, at, m.To),
                        Crossing = m.Crossing,
                        Yield = m.Yield,
                    });
                }

                return plan;
            }

            int count = math.min(junction.MovementCount, 64);
            for (int s = 0; s < junction.StageCount; s++)
            {
                SignalStage stage = lanes.Network.Stages[junction.StageStart + s];
                var edit = new SignalStageEdit();
                for (int m = 0; m < count; m++)
                {
                    ulong bit = 1ul << m;
                    if (((stage.ProtectedMask | stage.YieldMask) & bit) == 0)
                    {
                        continue;
                    }

                    SignalMovementEdit movement = MovementEdit(em, node, lanes, junction, lanes.Network.Movements[junction.MovementStart + m], at);
                    movement.Yield = (stage.ProtectedMask & bit) == 0;
                    edit.Movements.Add(movement);
                }

                plan.Add(edit);
            }

            return plan;
        }

        /// <summary>A movement as the command names it: points along the roads it comes from and goes to.</summary>
        static SignalMovementEdit MovementEdit(EntityManager em, Entity node, LaneNetworkSingleton lanes, NetJunction junction, NetMovement movement, float3 at)
        {
            Entity Road(int arm) => lanes.Segments[lanes.Network.Arms[junction.ArmStart + arm].Segment];
            return new SignalMovementEdit
            {
                FromTowards = Towards(em, node, at, Road(movement.FromArm)),
                ToTowards = Towards(em, node, at, Road(movement.ToArm)),
                Crossing = movement.Type.IsCrossing(),
            };
        }

        /// <summary>A point 20 m along a road from the junction (the command finds the road again from it).</summary>
        static float3 Towards(EntityManager em, Entity node, float3 at, Entity segment)
        {
            if (!em.Exists(segment) || !em.HasComponent<RoadSegment>(segment))
            {
                return at;
            }

            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            return at + math.normalizesafe(RoadGeometry.ArmDirection(data.Curve, data.Start == node)) * 20f;
        }

        static bool SameMovement(SignalMovementEdit a, SignalMovementEdit b) =>
            a.Crossing == b.Crossing && math.all(a.FromTowards == b.FromTowards) && math.all(a.ToTowards == b.ToTowards);

        static void SendStages(float3 at, List<SignalStageEdit> plan) => CommandQueue.Enqueue(new SetSignalStagesCommand(at, plan));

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
