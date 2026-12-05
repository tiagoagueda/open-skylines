using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Tools;
using OpenSquare.Presentation.Transport;
using OpenSquare.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The lines and timetables panel (B, or the Buses menu): every public
    /// transport line with how full it runs and how much of its cost the fares
    /// cover; and for the line picked, its vehicle (with what each would need
    /// and cost on this line), buses, shape, operator, timetable period by
    /// period for weekdays, Saturdays and Sundays, its stops, and yesterday's
    /// riders, load, waits and money. Pictograms with numbers; names and
    /// explanations are tooltips. Mode-generic: a line's mode comes from its
    /// vehicle, and the vehicles offered are those of that mode. It reads the
    /// lines and the running service and acts only through commands.
    /// </summary>
    public sealed partial class LinesPanel : MonoBehaviour
    {
        VisualElement m_Root;
        VisualElement m_List;
        ScrollView m_Body;
        VisualElement m_Detail;
        VisualElement m_Stats;
        bool m_Open;
        int m_Selected;
        ServiceDay m_Day = ServiceDay.Weekday;
        uint m_ShownVersion = uint.MaxValue;
        int m_ShownSelected = -1;
        ServiceDay m_ShownDay;
        int m_ShownServiceLines = -1;
        float m_StatsAt;

        /// <summary>Edits waiting for the command to apply (so a second click builds on the first).</summary>
        Timetable m_Pending;
        int m_PendingLine;

        /// <summary>The colour a line with no colour of its own has, by its number, as on a network map.</summary>
        public static Color ColourOf(int number) => ToColor(LineColours.ByNumber(number));

        /// <summary>A line's colour: the one chosen for it, or its number's.</summary>
        public static Color ColourOf(BusLine line) => ToColor(line.ColourRgb);

        static Color ToColor(int rgb)
        {
            (float r, float g, float b) = LineColours.Rgb(rgb);
            return new Color(r, g, b);
        }

        /// <summary>Pictograms over the stops while the lines overlay is on.</summary>
        VisualElement m_MapLayer;
        readonly List<(VisualElement element, float3 at)> m_MapStops = new List<(VisualElement, float3)>();
        int m_MapStopsBuiltFor = -1;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<LinesPanel>() != null)
            {
                return;
            }

            new GameObject("Lines UI").AddComponent<LinesPanel>();
        }

        void Start()
        {
            m_Root = Ui.Box("os-panel", "os-lines", "os-col", "os-hidden");
            var header = Ui.Box("os-row", "os-lines-header");
            header.Add(new Icon(IconKind.BusLine).Classes("os-lead-lg"));
            m_List = Ui.Box("os-row", "os-lines-list", "os-grow");
            header.Add(m_List);
            header.Add(Ui.IconButton(IconKind.Plus, "New line: click a depot, then the stops in order, then Enter", NewLine));
            header.Add(Ui.IconButton(IconKind.Transport, "Fleet: vehicles by type, to buy and sell (again for the lines)", ToggleFleet));
            header.Add(Ui.IconButton(IconKind.Ticket, "Fares and fare zones (again for the lines)", ToggleFares));
            header.Add(Ui.IconButton(IconKind.DrawArea, "Robotaxi service areas (again for the lines)", ToggleRobotaxi));
            header.Add(Ui.IconButton(IconKind.Close, "Close (B)", () => SetOpen(false)));
            m_Root.Add(header);
            m_Body = new ScrollView(ScrollViewMode.Vertical);
            m_Body.AddToClassList("os-grow");
            m_Root.Add(m_Body);
            m_Detail = Ui.Box("os-col");
            m_Body.Add(m_Detail);

            // The lines overlay: the lines drawn over the city, a pictogram on each stop.
            if (GetComponent<LineMapView>() == null) gameObject.AddComponent<LineMapView>();
            m_MapLayer = Ui.Box("os-lines-map");
            m_MapLayer.pickingMode = PickingMode.Ignore;
            m_MapLayer.style.position = Position.Absolute;
            m_MapLayer.style.left = m_MapLayer.style.top = m_MapLayer.style.right = m_MapLayer.style.bottom = 0;
            // Under the toolbar and the panels.
            m_MapLayer.RegisterCallback<AttachToPanelEvent>(_ => m_MapLayer.schedule.Execute(() => m_MapLayer.SendToBack()));
            Register();
        }

        void Register()
        {
            HudRegistry.Register(new HudPanel { Id = "transit.lines.map", Root = m_MapLayer });
            HudRegistry.Register(new HudOverlay
            {
                Id = "transit.lines", Name = Translations.Mark("Transit lines"), Icon = IconKind.BusLine,
                IsShown = () => LineMapView.Shown,
                Show = shown => LineMapView.Shown = shown,
            });
            HudRegistry.Register(new HudPanel { Id = "transit.lines", Root = m_Root });

            // The lines overlay's key: its title and the line on how to improve it (issue #685).
            var key = new MapLegend(IconKind.BusLine, "Transit lines", () => LineMapView.Shown = false, lens: "transit-lines");
            key.Root.SetShown(false);
            HudRegistry.Register(new HudPanel { Id = "transit.lines.key", Root = key.Root });
            key.Root.schedule.Execute(() => key.Root.SetShown(LineMapView.Shown)).Every(250);
            HudRegistry.Register(new HudTool
            {
                Id = "transport.lines.panel", Group = "Buses", Order = 41, Name = Translations.Mark("Lines and timetables"), Icon = IconKind.Calendar, Key = "B",
                Feature = Core.Rules.Features.Bus,
                IsActive = () => m_Open,
                Toggle = () => SetOpen(!m_Open),
                Hint = () => null,
            });
        }

        void SetOpen(bool open)
        {
            m_Open = open;
            m_Root.SetShown(open);
            m_ShownVersion = uint.MaxValue;
        }

        void NewLine()
        {
            TransportTool tool = FindAnyObjectByType<TransportTool>();
            if (tool != null && !tool.Is(TransportTool.Mode.Line))
            {
                tool.SelectLine();
            }
        }

        void Update()
        {
            if (m_Root == null)
            {
                return;
            }

            if (!HudRegistry.Panels.Any(p => p.Id == "transit.lines"))
            {
                Register();
            }

            Keyboard k = Keyboard.current;
            if (k != null && !ToolCoordinator.TextInputActive && !GameConsole.OwnsKeyboard && !RoadTool.DrawingRoad && k.bKey.wasPressedThisFrame)
            {
                SetOpen(!m_Open);
            }

            UpdateMap();

            if (!m_Open || !TryWorld(out EntityManager em, out BusService service))
            {
                return;
            }

            uint version = TransportEditor.Version(em);
            int serviceLines = service?.Lines.Count ?? 0;
            bool faresChanged = FaresChanged(em);
            bool monorailsChanged = MonorailsChanged(em); // monorails in the panel (issue #569)
            bool renewalsChanged = RenewalsChanged(); // auto-replace of worn vehicles (issue #719)
            bool othersChanged = OthersChanged(em); // ferries, cable cars, funiculars and helicopters (#613)
            bool fleetChanged = FleetChanged();
            bool robotaxiChanged = RobotaxiChanged(); // robotaxi service areas (#592)
            if (version != m_ShownVersion || m_Selected != m_ShownSelected || m_Day != m_ShownDay || serviceLines != m_ShownServiceLines || faresChanged || monorailsChanged || renewalsChanged
                || othersChanged || fleetChanged || robotaxiChanged)
            {
                if (version != m_ShownVersion)
                {
                    m_Pending = null;
                }

                m_ShownVersion = version;
                m_ShownSelected = m_Selected;
                m_ShownDay = m_Day;
                m_ShownServiceLines = serviceLines;
                Build(em, service);
                m_StatsAt = 0f;
            }

            if (Time.unscaledTime >= m_StatsAt)
            {
                m_StatsAt = Time.unscaledTime + 1f;
                RefreshStats(em, service);
            }
        }

        static bool TryWorld(out EntityManager em, out BusService service)
        {
            em = default;
            service = null;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            em = world.EntityManager;
            service = TransportSystem.Of(world)?.Buses;
            return true;
        }

        /// <summary>A line as the panel needs it.</summary>
        sealed class LineInfo
        {
            public Entity Entity;
            public BusLine Line;

            /// <summary>The name the player gave it (issue #721), empty for none.</summary>
            public string Name;
            public TransitVehicleType Type;
            public TransitMode Mode;
            public Timetable Timetable;
            public BusService.Line Running;
            public LineGeometry Geometry;
            public List<float3> Stops = new List<float3>();

            /// <summary>Its mixed fleet (#190): the other types it runs and how many.</summary>
            public List<(string type, int count)> Mix;
        }

        static LineInfo Read(EntityManager em, BusService service, Entity e, BusLine line)
        {
            TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
            var info = new LineInfo
            {
                Entity = e,
                Line = line,
                Name = TransitLineNames.Get(em, e),
                Type = TransitVehicleCatalog.Type(line.VehicleTypeId) ?? TransitVehicleCatalog.DefaultFor(TransitMode.Bus),
                Timetable = TransportEditor.TimetableOf(em, e, line),
                Running = service?.LineByNumber(line.Number),
                Mix = TransportEditor.MixOf(em, e),
            };
            info.Mode = info.Type.Mode;
            foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true))
            {
                if (em.Exists(s.Stop) && em.HasComponent<TransportFacility>(s.Stop))
                {
                    info.Stops.Add(em.GetComponentData<TransportFacility>(s.Stop).Position);
                }
            }

            if (info.Running != null && info.Running.LegMetres.Count > 0)
            {
                info.Geometry = LineGeometry.FromLegs(info.Mode, info.Running.LegMetres, info.Running.LegSeconds, DwellModel.PlannedSeconds(info.Running.Type), info.Running.Termini.Count);
            }
            else
            {
                // Not running yet: from the stops, as the service would plan it.
                double metres = 0;
                int n = info.Stops.Count;
                bool loop = line.Shape == (byte)LineShape.Loop;
                for (int i = 0; i + 1 < n; i++) metres += math.distance(info.Stops[i].xz, info.Stops[i + 1].xz);
                metres = loop && n > 1 ? metres + math.distance(info.Stops[n - 1].xz, info.Stops[0].xz) : metres * 2;
                int calls = loop ? n : Math.Max(1, 2 * n - 2);
                info.Geometry = LineGeometry.FromStraightLine(info.Mode, metres, calls, loop ? 1 : 2, BusService.RunningSpeed, BusService.StreetDetour);
            }

            return info;
        }

        // ---------- Building ----------

        void Build(EntityManager em, BusService service)
        {
            m_List.Clear();
            m_Detail.Clear();
            m_Stats = null;
            if (m_ShowFares)
            {
                BuildFares(em, service);
                return;
            }

            if (m_ShowFleet)
            {
                BuildFleet();
                return;
            }

            if (m_ShowRobotaxi)
            {
                BuildRobotaxi();
                return;
            }

            List<(Entity e, BusLine line)> lines = TransportEditor.Lines(em);
            lines.Sort((a, b) => a.line.Number.CompareTo(b.line.Number));
            int monorails = AddMonorailChips(em);
            List<OtherLine> others = AddOtherChips(em);
            if (lines.Count == 0)
            {
                if (monorails == 0 && m_Other == null && others.Count > 0) m_Other = (others[0].Kind, others[0].Number);
                if (BuildOtherDetail(em)) return;
                if (monorails > 0 && m_SelectedMonorail == 0) m_SelectedMonorail = MonorailEditor.Lines(em).Min(l => l.line.Number);
                if (monorails == 0 || !BuildMonorailDetail(em))
                {
                    m_Detail.Add(Ui.Text("No lines yet. Build a depot and stops, then draw a line with the plus button.", "os-note"));
                }

                return;
            }

            if (!lines.Exists(l => l.line.Number == m_Selected))
            {
                m_Selected = lines[0].line.Number;
                m_ShownSelected = m_Selected;
            }

            LineInfo selected = null;
            foreach ((Entity e, BusLine line) in lines)
            {
                LineInfo info = Read(em, service, e, line);
                m_List.Add(LineChip(info));
                if (line.Number == m_Selected)
                {
                    selected = info;
                }
            }

            if (BuildOtherDetail(em) || (m_SelectedMonorail != 0 && BuildMonorailDetail(em)))
            {
                return;
            }

            if (selected != null)
            {
                BuildDetail(selected, service);
            }
        }

        VisualElement LineChip(LineInfo info)
        {
            int number = info.Line.Number;
            var chip = new Button(() =>
            {
                m_Selected = number;
                m_SelectedMonorail = 0;
                m_Other = null;
            });
            chip.AddToClassList("os-line-chip");
            chip.SetSelected(number == m_Selected && m_SelectedMonorail == 0 && m_Other == null);
            chip.style.backgroundColor = ColourOf(info.Line);
            chip.Add(new Icon(ModeIcon(info.Type)).Classes("os-icon-sm", "os-lead-sm"));
            chip.Add(Ui.Raw(number.ToString(Translations.Culture), "os-line-chip-number"));
            chip.tooltip = Translations.T("Line {0}: {1}", LineLabels.Of(number.ToString(Translations.Culture), info.Name), Translations.T(info.Type.Name));
            return chip;
        }

        static IconKind ModeIcon(TransitVehicleType type) => type.Mode switch
        {
            TransitMode.Tram or TransitMode.LightRail => IconKind.Tram,
            TransitMode.Metro or TransitMode.CommuterRail or TransitMode.HeavyRail or TransitMode.HighSpeedRail => IconKind.Train,
            TransitMode.Coach => IconKind.Coach,
            _ => type.Mode == TransitMode.Trolleybus || type.IsElectric ? IconKind.BusShelter : IconKind.Transport,
        };

        /// <summary>A stop's pictogram on the map, by the mode of the line calling there.</summary>
        static IconKind ModeIcon(TransitMode mode) => mode switch
        {
            TransitMode.Tram or TransitMode.LightRail => IconKind.Tram,
            TransitMode.Metro or TransitMode.CommuterRail or TransitMode.HeavyRail or TransitMode.HighSpeedRail => IconKind.Train,
            TransitMode.Coach => IconKind.Coach,
            TransitMode.Trolleybus => IconKind.BusShelter,
            _ => IconKind.BusStop,
        };

        void BuildDetail(LineInfo info, BusService service)
        {
            int number = info.Line.Number;

            // Identity, shape, operator, close.
            var head = Ui.Box("os-row", "os-lines-section");
            var badge = Ui.Box("os-row", "os-line-badge");
            badge.style.backgroundColor = ColourOf(info.Line);
            badge.Add(new Icon(ModeIcon(info.Type)).Classes("os-lead-sm"));
            badge.Add(Ui.Raw(number.ToString(Translations.Culture), "os-line-badge-number"));
            badge.tooltip = Translations.T("Line {0}", number);
            head.Add(badge);

            // The line's colour on the map: each click the next of the palette.
            int nextColour = LineColours.Next(info.Line.Colour, number);
            var swatch = new Button(() => CommandQueue.Enqueue(new SetBusLineServiceCommand(number, colour: nextColour)));
            swatch.AddToClassList("os-icon-button");
            swatch.style.backgroundColor = ColourOf(info.Line);
            swatch.Add(new Icon("paintbrush"));
            swatch.tooltip = Translations.T("Line colour on the map: click for the next one");
            head.Add(swatch);
            head.Add(Toggle(IconKind.LineLoop, "Loop: round and round its stops", info.Line.Shape == (byte)LineShape.Loop,
                () => CommandQueue.Enqueue(new SetBusLineServiceCommand(number, shape: LineShape.Loop))));
            head.Add(Toggle(IconKind.LineTwoWay, "There and back: out through the stops, back the same way", info.Line.Shape == (byte)LineShape.TwoWay,
                () => CommandQueue.Enqueue(new SetBusLineServiceCommand(number, shape: LineShape.TwoWay))));
            head.Add(Ui.Box("os-lines-gap"));
            foreach (TransitOperator op in TransitRules.Current.Operators)
            {
                if (op.Kind == OperatorKind.Authority)
                {
                    continue;
                }

                IconKind icon = op.Kind == OperatorKind.Municipal ? IconKind.Politics : op.Contract == ConcessionContract.GrossCost ? IconKind.Handshake : IconKind.Loan;
                string id = op.Id;
                Button b = Toggle(icon, null, info.Line.OperatorId == id, () => CommandQueue.Enqueue(new SetBusLineServiceCommand(number, operatorId: id)));
                b.tooltip = Translations.T("Run by: {0}", Translations.T(op.Name));
                head.Add(b);
            }

            head.Add(Ui.Box("os-grow"));
            head.Add(Ui.IconButton(IconKind.Remove, "Close this line", () => CommandQueue.Enqueue(new RemoveBusLineCommand(number))));
            m_Detail.Add(head);
            BuildNameAndColour(NamedLineKind.Transit, number, info.Name, info.Line.ColourRgb,
                colour => CommandQueue.Enqueue(new SetBusLineServiceCommand(number, colour: colour)));

            // A line its depot cannot reach every stop of runs nothing: say which leg is cut.
            if (info.Running?.CutReason != null)
            {
                var cut = Ui.Box("os-row", "os-lines-section");
                cut.Add(new Icon(IconKind.Warning).Classes("os-lead-sm"));
                cut.Add(Ui.Raw(info.Running.CutReason, "os-error"));
                m_Detail.Add(cut);
            }

            // Vehicles: what each would need and cost on this line.
            m_Detail.Add(SectionTitle(IconKind.Transport, "Vehicle: what each needs and costs a year on this line's timetable"));
            var cards = Ui.Box("os-row", "os-lines-cards");
            FleetEstimate current = null;
            Guideway guideway = TransitModes.GuidewayOf(info.Mode);
            // Only vehicles on the market today can be chosen; the one the line runs stays listed.
            long? today = AssetCalendar.Now();
            foreach (FleetEstimate e in FleetEstimate.Compare(info.Geometry, info.Timetable, TransitVehicleCatalog.Types.Where(t => TransitModes.GuidewayOf(t.Mode) == guideway &&
                         (t.Id == info.Type.Id || !today.HasValue || TransitVehicleCatalog.Offered(t, today.Value)))))
            {
                if (e.Type.Id == info.Type.Id)
                {
                    current = e;
                }

                cards.Add(VehicleCard(number, e, e.Type.Id == info.Type.Id));
            }

            // Those an achievement still locks follow, greyed, saying which one unlocks them.
            if (today.HasValue)
            {
                foreach (TransitVehicleType t in TransitVehicleCatalog.Types)
                {
                    string locked = TransitModes.GuidewayOf(t.Mode) == guideway && t.Id != info.Type.Id
                        ? TransitVehicleCatalog.LockedAsset(t, today.Value) : null;
                    if (locked != null) cards.Add(LockedVehicleCard(t, locked));
                }
            }

            m_Detail.Add(cards);

            // Buses running, against what the timetable needs.
            var fleet = Ui.Box("os-row", "os-lines-section");
            fleet.Add(Ui.IconButton(IconKind.Minus, "One vehicle fewer", () => CommandQueue.Enqueue(new SetBusLineBusesCommand(number, Math.Max(1, info.Line.Buses - 1)))));
            var count = Ui.Box("os-row", "os-lines-stat");
            count.Add(new Icon(ModeIcon(info.Type)).Classes("os-lead-sm"));
            count.Add(Ui.Raw(info.Line.Buses.ToString(Translations.Culture), "os-stat-value"));
            count.tooltip = Translations.T("Vehicles on the line: {0}", info.Line.Buses);
            fleet.Add(count);
            fleet.Add(Ui.IconButton(IconKind.Plus, "One vehicle more (from the depot's free bays)", () => CommandQueue.Enqueue(new SetBusLineBusesCommand(number, info.Line.Buses + 1))));
            if (current != null)
            {
                var need = Ui.Box("os-row", "os-lines-stat");
                bool short_ = info.Line.Buses < current.Vehicles;
                need.Add(new Icon(short_ ? IconKind.Warning : IconKind.Check).Classes("os-lead-sm"));
                need.Add(Ui.Raw(current.Vehicles.ToString(Translations.Culture), "os-stat-value"));
                need.EnableInClassList("os-lines-warn", short_);
                need.tooltip = current.RangeVehicles > current.PeakVehicles
                    ? Translations.T("The timetable needs {0} in service at peak, and {1} so none runs out of charge in a day", current.PeakVehicles, current.RangeVehicles)
                    : Translations.T("The timetable needs {0} in service at peak; with fewer, vehicles come less often", current.PeakVehicles);
                fleet.Add(need);
                var round = Ui.Box("os-row", "os-lines-stat");
                round.Add(new Icon(IconKind.Clock).Classes("os-lead-sm"));
                round.Add(Ui.Raw(Translations.T("{0} min", DisplayUnits.Number(current.CycleSeconds / 60.0, "0")), "os-stat-value"));
                round.tooltip = Translations.T("One round with stops and rests: {0}", DisplayUnits.Kilometres(info.Geometry.RoundKm * 1000.0, "0.0"));
                fleet.Add(round);
            }

            m_Detail.Add(fleet);
            BuildMix(number, info, today);

            // Timetable.
            m_Detail.Add(SectionTitle(IconKind.Calendar, "Timetable: how often vehicles leave, by time of day"));
            BuildTimetable(number, m_Pending != null && m_PendingLine == number ? m_Pending : info.Timetable);

            // Stops.
            m_Detail.Add(SectionTitle(IconKind.BusStop, "Stops, in order"));
            BuildStops(number, ColourOf(info.Line), info.Stops);
            if (OutsideLinks.CanLeaveMap(info.Mode))
            {
                BuildOutside(number, info.Line, info.Mode);
            }

            // Yesterday (or today so far).
            m_Stats = Ui.Box("os-col");
            m_Detail.Add(m_Stats);
        }

        // The name and colour fields keep what the player is typing across the panel's redraws.
        TextField m_LineName, m_LineHex;
        (NamedLineKind kind, int number, string name, int colour)? m_FieldsShow;

        /// <summary>
        /// A line's name and colour, freely chosen (issue #721): a field for
        /// the name, the palette's colours as buttons, and any colour as
        /// #RRGGBB.
        /// </summary>
        void BuildNameAndColour(NamedLineKind kind, int number, string name, int colour, Action<int> setColour)
        {
            m_LineName ??= new TextField { maxLength = Core.Roads.StreetNames.MaxChars };
            m_LineHex ??= new TextField { maxLength = 7 };
            var shows = (kind, number, name, colour);
            if (m_FieldsShow != shows)
            {
                (NamedLineKind kind, int number, string name, int colour)? before = m_FieldsShow;
                bool other = !before.HasValue || before.Value.kind != kind || before.Value.number != number;
                if (other || before.Value.name != name) m_LineName.SetValueWithoutNotify(name);
                if (other || before.Value.colour != colour) m_LineHex.SetValueWithoutNotify(LineColours.Hex(colour));
                m_FieldsShow = shows;
            }

            var names = Ui.Box("os-row", "os-lines-section");
            names.Add(new Icon(IconKind.Tag).Classes("os-lead-sm"));
            m_LineName.AddToClassList("os-grow");
            Ui.LocaliseTooltip(m_LineName, "The line's name, shown on its stops and on the map; leave it empty for the number alone");
            names.Add(m_LineName);
            names.Add(Ui.Button("Rename", () => CommandQueue.Enqueue(new SetTransitLineNameCommand(kind, number, m_LineName.value))));
            m_Detail.Add(names);

            var colours = Ui.Box("os-row", "os-lines-section");
            foreach (int preset in LineColours.Palette)
            {
                int chosen = preset;
                var swatch = new Button(() => setColour(chosen));
                swatch.AddToClassList("os-line-chip");
                swatch.style.backgroundColor = ToColor(chosen);
                swatch.style.width = swatch.style.height = swatch.style.minWidth = 18;
                swatch.style.paddingLeft = swatch.style.paddingRight = 0;
                swatch.SetSelected(chosen == colour);
                swatch.tooltip = LineColours.Hex(chosen);
                colours.Add(swatch);
            }

            m_LineHex.style.width = 90;
            Ui.LocaliseTooltip(m_LineHex, "Any colour, as #RRGGBB");
            colours.Add(m_LineHex);
            colours.Add(Ui.Button("Set colour", () =>
            {
                if (LineColours.TryParse(m_LineHex.value, out int typed)) setColour(typed);
                else m_LineHex.SetValueWithoutNotify(LineColours.Hex(colour));
            }));
            m_Detail.Add(colours);
        }

        static VisualElement SectionTitle(IconKind icon, [Localised] string tooltip)
        {
            var row = Ui.Box("os-row", "os-lines-title");
            row.Add(new Icon(icon).Classes("os-icon-md"));
            row.Add(Ui.Box("os-lines-rule", "os-grow"));
            Ui.LocaliseTooltip(row, tooltip);
            return row;
        }

        static Button Toggle(IconKind icon, [Localised] string tooltip, bool on, Action clicked)
        {
            Button b = Ui.IconButton(icon, tooltip, clicked);
            b.EnableInClassList("os-on", on);
            return b;
        }

        /// <summary>A vehicle an achievement locks: greyed, not to be chosen, its tooltip saying what unlocks it.</summary>
        VisualElement LockedVehicleCard(TransitVehicleType t, string lockedAsset)
        {
            var card = new Button();
            card.AddToClassList("os-vehicle-card");
            card.AddToClassList("os-locked");
            var top = Ui.Box("os-row");
            top.Add(new Icon(ModeIcon(t)));
            if (t.IsElectric) top.Add(new Icon(IconKind.Electric).Classes("os-icon-sm"));
            top.Add(Ui.Raw(DisplayUnits.Height(t.LengthMetres), "os-vehicle-card-small"));
            card.Add(top);
            card.Add(Figure(IconKind.Residents, DisplayUnits.Count(t.Capacity)));
            card.tooltip = Hud.LockedBecause(Translations.T(t.Name), Scripting.GameAchievements.WhyAssetLocked(lockedAsset));
            return card;
        }

        VisualElement VehicleCard(int number, FleetEstimate e, bool chosen)
        {
            TransitVehicleType t = e.Type;
            string id = t.Id;
            var card = new Button(() => CommandQueue.Enqueue(new SetBusLineServiceCommand(number, vehicleType: id)));
            card.AddToClassList("os-vehicle-card");
            card.SetSelected(chosen);
            var top = Ui.Box("os-row");
            top.Add(new Icon(ModeIcon(t)));
            if (t.IsElectric) top.Add(new Icon(IconKind.Electric).Classes("os-icon-sm"));
            top.Add(Ui.Raw(DisplayUnits.Height(t.LengthMetres), "os-vehicle-card-small"));
            card.Add(top);
            card.Add(Figure(IconKind.Residents, DisplayUnits.Count(t.Capacity)));
            card.Add(Figure(ModeIcon(t), DisplayUnits.Count(e.Fleet)));
            card.Add(Figure(IconKind.Money, Short(e.YearlyCents)));
            card.Add(Figure(IconKind.Environment, DisplayUnits.Number(e.YearlyCo2Tonnes, "0")));
            card.tooltip = Translations.T(
                "{0}\n{1} seats, {2} places in all ({3} in comfort)\nFleet {4} ({5} in service and spares) · {6} places an hour at peak\nA year: {7} ({8} running, {9} fleet costs) · {10} of CO₂\nBuying the fleet: {11} · {12}",
                Translations.T(t.Name) + ", " + DisplayUnits.Height(t.LengthMetres), t.Seats, t.Capacity, t.ComfortCapacity, e.Fleet, e.Vehicles, DisplayUnits.Count(e.PeakPlacesPerHour),
                MunicipalBudget.Money(e.YearlyCents), MunicipalBudget.Money(e.YearlyRunningCents), MunicipalBudget.Money(e.YearlyFixedCents),
                DisplayUnits.Mass(e.YearlyCo2Tonnes), MunicipalBudget.Money(e.FleetPurchaseCents), DisplayUnits.CentsPerPlaceDistance(e.CentsPerPlaceKm));
            if (e.RangeVehicles > e.PeakVehicles)
            {
                card.tooltip += "\n" + Translations.T("A charge lasts {0}: the line needs {1} vehicles so each charges overnight", DisplayUnits.Kilometres(t.RangeKm * 1000.0, "#,0"), e.RangeVehicles);
                card.Add(Figure(IconKind.Battery, DisplayUnits.Count(e.RangeVehicles)));
            }

            return card;
        }

        /// <summary>
        /// A mixed fleet (#190): the other vehicles the line runs besides its
        /// own (which runs the rest), each with one fewer or one more, and those
        /// on sale that could join it.
        /// </summary>
        void BuildMix(int number, LineInfo info, long? today)
        {
            var row = Ui.Box("os-row", "os-lines-section");
            Ui.LocaliseTooltip(row, "Mixed fleet: other vehicles the line runs besides its own, which runs the rest");
            int own = info.Line.Buses;
            foreach ((string _, int n) in info.Mix) own -= n;
            var ownStat = Ui.Box("os-row", "os-lines-stat");
            ownStat.Add(new Icon(ModeIcon(info.Type)).Classes("os-lead-sm"));
            ownStat.Add(Ui.Raw(DisplayUnits.Height(info.Type.LengthMetres), "os-vehicle-card-small"));
            ownStat.Add(Ui.Raw(Math.Max(0, own).ToString(Translations.Culture), "os-stat-value"));
            ownStat.tooltip = Translations.T("{0}: {1} on the line", Translations.T(info.Type.Name), Math.Max(0, own));
            row.Add(ownStat);

            for (int i = 0; i < info.Mix.Count; i++)
            {
                int at = i;
                TransitVehicleType t = TransitVehicleCatalog.Type(info.Mix[i].type);
                if (t == null) continue;
                row.Add(Ui.IconButton(IconKind.Minus, "One vehicle of this kind fewer", () => SetMix(number, info.Mix, at, info.Mix[at].count - 1)));
                var stat = Ui.Box("os-row", "os-lines-stat");
                stat.Add(new Icon(ModeIcon(t)).Classes("os-lead-sm"));
                stat.Add(Ui.Raw(DisplayUnits.Height(t.LengthMetres), "os-vehicle-card-small"));
                stat.Add(Ui.Raw(info.Mix[i].count.ToString(Translations.Culture), "os-stat-value"));
                stat.tooltip = Translations.T("{0}: {1} on the line", Translations.T(t.Name), info.Mix[i].count);
                row.Add(stat);
                row.Add(Ui.IconButton(IconKind.Plus, "One vehicle of this kind more, in place of one of the line's own", () => SetMix(number, info.Mix, at, info.Mix[at].count + 1)));
            }

            if (info.Mix.Count < FleetMix.MaxTypes - 1 && info.Line.Buses > 1)
            {
                foreach (TransitVehicleType t in TransitVehicleCatalog.Types)
                {
                    if (t.Id == info.Type.Id || info.Mix.Exists(m => m.type == t.Id) || !TransportEditor.MixFits(info.Type, t))
                    {
                        continue;
                    }

                    if (today.HasValue && !TransitVehicleCatalog.Offered(t, today.Value))
                    {
                        // One an achievement alone keeps back is shown greyed, saying what unlocks it (#828).
                        string locked = TransitVehicleCatalog.LockedAsset(t, today.Value);
                        if (locked != null) row.Add(LockedMixButton(t, locked));
                        continue;
                    }

                    string id = t.Id;
                    var add = new Button(() => SetMix(number, info.Mix, -1, 1, id));
                    add.AddToClassList("os-row");
                    add.Add(new Icon(IconKind.Plus).Classes("os-icon-sm"));
                    add.Add(new Icon(ModeIcon(t)).Classes("os-icon-sm"));
                    add.Add(Ui.Raw(DisplayUnits.Height(t.LengthMetres), "os-vehicle-card-small"));
                    add.tooltip = Translations.T("Run some {0} on this line too, {1} places each", Translations.T(t.Name), t.Capacity);
                    row.Add(add);
                }
            }

            m_Detail.Add(row);
        }

        /// <summary>A vehicle for the mixed fleet an achievement locks: greyed, its tooltip saying what unlocks it.</summary>
        static VisualElement LockedMixButton(TransitVehicleType t, string lockedAsset)
        {
            var add = new Button();
            add.AddToClassList("os-row");
            add.AddToClassList("os-locked");
            add.Add(new Icon(IconKind.Plus).Classes("os-icon-sm"));
            add.Add(new Icon(ModeIcon(t)).Classes("os-icon-sm"));
            add.Add(Ui.Raw(DisplayUnits.Height(t.LengthMetres), "os-vehicle-card-small"));
            add.tooltip = Hud.LockedBecause(Translations.T(t.Name), Scripting.GameAchievements.WhyAssetLocked(lockedAsset));
            return add;
        }

        /// <summary>The line's mix with one type's count changed (0 drops it; <paramref name="index"/> -1 adds <paramref name="addType"/>).</summary>
        static void SetMix(int number, List<(string type, int count)> mix, int index, int count, string addType = null)
        {
            var changed = new List<(string type, int count)>();
            for (int i = 0; i < mix.Count; i++)
            {
                int n = i == index ? count : mix[i].count;
                if (n > 0) changed.Add((mix[i].type, n));
            }

            if (index < 0 && addType != null) changed.Add((addType, count));
            CommandQueue.Enqueue(new SetBusLineMixCommand(number, changed));
        }

        static VisualElement Figure(IconKind icon, string value)
        {
            var row = Ui.Box("os-row", "os-vehicle-card-figure");
            row.Add(new Icon(icon).Classes("os-icon-sm", "os-lead-sm"));
            row.Add(Ui.Raw(value));
            return row;
        }

        /// <summary>Money in thousands or millions, for small cards: 840k, 1.2M.</summary>
        static string Short(long cents) => DisplayUnits.ShortMoney(cents / 100.0, Shortened); // the ruleset's currency (#772)

        static string Shortened(double amount) =>
            amount >= 1_000_000 ? Translations.T("{0}M", DisplayUnits.Number(amount / 1_000_000, "0.0"))
            : amount >= 1_000 ? Translations.T("{0}k", DisplayUnits.Number(amount / 1_000, "0"))
            : DisplayUnits.Number(amount, "0");

        // ---------- Timetable ----------

        static string Clock(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

        void BuildTimetable(int number, Timetable shown)
        {
            var presets = Ui.Box("os-row", "os-lines-section");
            presets.Add(PresetButton(number, TimetablePreset.Frequent, IconKind.TimetableFrequent, "Frequent: every 5 minutes at peak, 8 between, 15 in the evening"));
            presets.Add(PresetButton(number, TimetablePreset.Urban, IconKind.TimetableUrban, "Urban (standard): every 8 minutes at peak, 12 between, 20 in the evening"));
            presets.Add(PresetButton(number, TimetablePreset.Suburban, IconKind.TimetableSuburban, "Suburban: every 15 minutes at peak, 30 otherwise, hourly on Sundays"));
            presets.Add(PresetButton(number, TimetablePreset.Rural, IconKind.TimetableRural, "Rural: hourly on weekdays, every two hours on Saturdays, none on Sundays"));
            presets.Add(PresetButton(number, TimetablePreset.DayNight, IconKind.Moon, "Every 10 minutes by day (7 to 20) and every 30 at night, round the clock")); // issue #726
            presets.Add(Ui.Box("os-grow"));
            presets.Add(DayTab(ServiceDay.Weekday, IconKind.Weekday, "Monday to Friday"));
            presets.Add(DayTab(ServiceDay.Saturday, IconKind.Saturday, "Saturdays"));
            presets.Add(DayTab(ServiceDay.Sunday, IconKind.Sunday, "Sundays and public holidays"));
            m_Detail.Add(presets);

            // The day at a glance: 24 hours, darker where vehicles come more often.
            var bar = Ui.Box("os-row", "os-timetable-day");
            for (int h = 0; h < 24; h++)
            {
                int headway = shown.HeadwayAt(m_Day, h * 60 + 30);
                var cell = Ui.Box("os-timetable-hour");
                cell.style.backgroundColor = headway <= 0 ? new Color(0.14f, 0.21f, 0.27f) : Color.Lerp(new Color(0.18f, 0.45f, 0.38f), new Color(0.31f, 0.86f, 0.66f), Mathf.Clamp01(1f - (headway - 120f) / 1680f));
                cell.tooltip = headway <= 0 ? Translations.T("{0}: no service", Clock(h * 60)) : Translations.T("{0}: every {1} min", Clock(h * 60), DisplayUnits.Number(headway / 60.0, "0.#"));
                bar.Add(cell);
            }

            m_Detail.Add(bar);

            IReadOnlyList<ServicePeriod> periods = shown.Periods(m_Day);
            if (periods.Count == 0)
            {
                var none = Ui.Box("os-row", "os-lines-section");
                none.Add(new Icon(IconKind.Ban).Classes("os-lead"));
                none.Add(Ui.IconButton(IconKind.Plus, "Run from 7 to 20, hourly", () => Edit(number, shown, t => t.SetPeriods(m_Day, new[] { new ServicePeriod(7 * 60, 20 * 60, 60 * 60) }))));
                Ui.LocaliseTooltip(none, "No service on this day");
                m_Detail.Add(none);
            }

            for (int i = 0; i < periods.Count; i++)
            {
                int index = i;
                ServicePeriod p = periods[i];
                var row = Ui.Box("os-row", "os-timetable-row");
                row.Add(Small(IconKind.Earlier, i == 0 ? "Start earlier" : "Move this change earlier", () => Edit(number, shown, t =>
                {
                    if (index == 0) t.MoveBoundary(m_Day, index, -30, TimetableEdge.Before);
                    else t.MoveBoundary(m_Day, index - 1, -30);
                })));
                row.Add(Ui.Raw(Clock(p.StartMinute) + "–" + Clock(p.EndMinute), "os-timetable-range"));
                row.Add(Small(IconKind.Later, "Run this period later (the next starts later)", () => Edit(number, shown, t => t.MoveBoundary(m_Day, index, 30))));
                row.Add(Ui.Box("os-lines-gap"));
                row.Add(Small(IconKind.Plus, "More often", () => Edit(number, shown, t => t.SetHeadway(m_Day, index, Timetable.StepHeadway(p.HeadwaySeconds, true)))));
                var every = Ui.Box("os-row", "os-timetable-every");
                every.Add(new Icon(IconKind.Wait).Classes("os-icon-sm", "os-lead-sm"));
                every.Add(Ui.Raw(p.HeadwaySeconds > 0 ? Translations.T("{0} min", DisplayUnits.Number(p.HeadwaySeconds / 60.0, "0.#")) : "–", "os-stat-value"));
                every.tooltip = p.HeadwaySeconds > 0 ? Translations.T("A vehicle every {0} minutes", DisplayUnits.Number(p.HeadwaySeconds / 60.0, "0.#")) : Translations.T("No service in this period");
                row.Add(every);
                row.Add(Small(IconKind.Minus, "Less often (past two hours: none)", () => Edit(number, shown, t => t.SetHeadway(m_Day, index, Timetable.StepHeadway(p.HeadwaySeconds, false)))));
                row.Add(Ui.Box("os-grow"));
                row.Add(Small(IconKind.Split, "Split in two", () => Edit(number, shown, t => t.Split(m_Day, index))));
                if (i + 1 < periods.Count)
                {
                    row.Add(Small(IconKind.Join, "Join with the next period", () => Edit(number, shown, t => t.MergeWithNext(m_Day, index))));
                }

                m_Detail.Add(row);
            }

            var copy = Ui.Box("os-row", "os-lines-section");
            if (m_Day != ServiceDay.Weekday)
            {
                copy.Add(Ui.IconButton(IconKind.CopyDay, "Same as Monday to Friday", () => Edit(number, shown, t => t.CopyDay(ServiceDay.Weekday, m_Day))));
            }
            else
            {
                copy.Add(Ui.IconButton(IconKind.CopyDay, "Run the weekday timetable at weekends too", () => Edit(number, shown, t =>
                {
                    t.CopyDay(ServiceDay.Weekday, ServiceDay.Saturday);
                    t.CopyDay(ServiceDay.Weekday, ServiceDay.Sunday);
                })));
            }

            if (periods.Count > 0)
            {
                copy.Add(Ui.IconButton(IconKind.Ban, "No service on this day", () => Edit(number, shown, t => t.SetPeriods(m_Day, Array.Empty<ServicePeriod>()))));
            }

            m_Detail.Add(copy);
        }

        Button PresetButton(int number, TimetablePreset preset, IconKind icon, [Localised] string tooltip) =>
            Ui.IconButton(icon, tooltip, () =>
            {
                Timetable ready = Timetable.Preset(preset);
                if (!TimetableFits(ready)) return;
                m_Pending = ready;
                m_PendingLine = TimetableKey(number);
                SendTimetable(number, m_Pending);
                m_ShownVersion = uint.MaxValue;
            });

        Button DayTab(ServiceDay day, IconKind icon, [Localised] string tooltip)
        {
            Button b = Ui.IconButton(icon, tooltip, () => m_Day = day);
            b.EnableInClassList("os-on", m_Day == day);
            return b;
        }

        static Button Small(IconKind icon, [Localised] string tooltip, Action clicked) => Ui.IconButton(icon, tooltip, clicked, "os-lines-small");

        /// <summary>Changes a copy of the timetable shown and sends it as a command; refused edits (too short a period) do nothing.</summary>
        void Edit(int number, Timetable shown, Action<Timetable> change)
        {
            Timetable t = shown.Clone();
            try
            {
                change(t);
            }
            catch (ArgumentException)
            {
                return;
            }

            if (t.SameAs(shown) || !TimetableFits(t))
            {
                return;
            }

            m_Pending = t;
            m_PendingLine = TimetableKey(number);
            SendTimetable(number, t);
            m_ShownVersion = uint.MaxValue;
        }

        // ---------- Stops ----------

        void BuildStops(int number, Color colour, List<float3> stops)
        {
            for (int i = 0; i < stops.Count; i++)
            {
                int index = i;
                var row = Ui.Box("os-row", "os-stop-row");
                var dot = Ui.Box("os-stop-dot");
                dot.style.borderTopColor = dot.style.borderBottomColor = dot.style.borderLeftColor = dot.style.borderRightColor = colour;
                row.Add(dot);
                row.Add(Ui.Raw((i + 1).ToString(Translations.Culture), "os-stop-number"));
                if (i + 1 < stops.Count)
                {
                    float metres = math.distance(stops[i].xz, stops[i + 1].xz);
                    row.Add(Ui.Raw(DisplayUnits.Length(metres), "os-note"));
                }

                row.Add(Ui.Box("os-grow"));
                row.Add(Small(IconKind.Follow, "Show this stop", () => FlyTo(stops[index])));
                row.Add(Small(IconKind.MoveUp, "Call here earlier", () => SetStops(number, Moved(stops, index, -1))));
                row.Add(Small(IconKind.MoveDown, "Call here later", () => SetStops(number, Moved(stops, index, 1))));
                row.Add(Small(IconKind.Plus, "Call next at the bus stop nearest the middle of the screen", () => InsertNearestAfter(number, stops, index)));
                if (stops.Count > 2)
                {
                    row.Add(Small(IconKind.Remove, "Stop calling here", () =>
                    {
                        var list = new List<float3>(stops);
                        list.RemoveAt(index);
                        SetStops(number, list);
                    }));
                }

                m_Detail.Add(row);
            }
        }

        /// <summary>A coach (#185) or train (#211) line out of the map: the road or railway it leaves by and how far the town beyond is, or a way to send it out.</summary>
        void BuildOutside(int number, BusLine line, TransitMode mode)
        {
            var row = Ui.Box("os-row", "os-stop-row");
            row.Add(new Icon(IconKind.Globe).Classes("os-lead-sm"));
            if (!line.LeavesMap)
            {
                row.Add(Ui.Box("os-grow"));
                if (OutsideLinks.ByRail(mode))
                {
                    row.Add(Small(IconKind.Plus, "Leave the map by the railway nearest the middle of the screen, to a town beyond", () =>
                        CommandQueue.Enqueue(new SetBusLineOutsideCommand(number, ViewCentre()))));
                }
                else
                {
                    row.Add(Small(IconKind.Plus, "Leave the map by the road nearest the middle of the screen, to a town beyond", () =>
                        CommandQueue.Enqueue(new SetBusLineOutsideCommand(number, ViewCentre()))));
                }

                m_Detail.Add(row);
                return;
            }

            var km = Ui.Raw(Translations.T("{0} beyond the map", DisplayUnits.Kilometres(line.OutsideKm * 1000.0)), "os-note");
            row.Add(km);
            row.Add(Ui.Box("os-grow"));
            float3 edge = new float3(line.OutsideAt.x, 0f, line.OutsideAt.y);
            row.Add(Small(IconKind.Follow, "Show where the line leaves the map", () => FlyTo(edge)));
            row.Add(Small(IconKind.Minus, "A nearer town", () =>
                CommandQueue.Enqueue(new SetBusLineOutsideCommand(number, edge, OutsideLinks.ClampKm(mode, line.OutsideKm * 2 / 3)))));
            row.Add(Small(IconKind.Plus, "A town further away", () =>
                CommandQueue.Enqueue(new SetBusLineOutsideCommand(number, edge, OutsideLinks.ClampKm(mode, line.OutsideKm * 3 / 2)))));
            row.Add(Small(IconKind.Remove, "Stay in town", () => CommandQueue.Enqueue(new SetBusLineOutsideCommand(number, null))));
            m_Detail.Add(row);
        }

        static List<float3> Moved(List<float3> stops, int index, int by)
        {
            var list = new List<float3>(stops);
            int to = index + by;
            if (to < 0 || to >= list.Count)
            {
                return list;
            }

            (list[index], list[to]) = (list[to], list[index]);
            return list;
        }

        static void SetStops(int number, List<float3> stops) => CommandQueue.Enqueue(new SetBusLineStopsCommand(number, stops, 1f));

        static void InsertNearestAfter(int number, List<float3> stops, int index)
        {
            if (!TryWorld(out EntityManager em, out _))
            {
                return;
            }

            float3 centre = ViewCentre();
            float best = 300f;
            float3? found = null;
            foreach ((Entity _, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                float d = math.distance(f.Position.xz, centre.xz);
                if (type != null && type.IsStop && d < best)
                {
                    best = d;
                    found = f.Position;
                }
            }

            if (found == null)
            {
                return;
            }

            var list = new List<float3>(stops);
            list.Insert(index + 1, found.Value);
            SetStops(number, list);
        }

        static void FlyTo(float3 position)
        {
            RtsCameraController camera = FindAnyObjectByType<RtsCameraController>();
            if (camera != null) camera.JumpTo(position);
        }

        // ---------- The lines overlay ----------

        /// <summary>
        /// While the lines overlay is on: keeps a pictogram over each stop, and
        /// a click near a line (with no tool in hand and not on a panel) opens
        /// that line in the panel.
        /// </summary>
        void UpdateMap()
        {
            if (m_MapLayer == null)
            {
                return;
            }

            bool shown = LineMapView.Shown;
            m_MapLayer.SetShown(shown);
            if (!shown)
            {
                return;
            }

            PlaceMapStops();

            Mouse mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame)
            {
                return;
            }

            Vector2 screen = mouse.position.ReadValue();
            if (ToolCoordinator.IsOverPanel(screen) || HudRegistry.Tools.Any(t => t.Id != "transport.lines.panel" && t.Group != "Planning" && t.IsActive()))
            {
                return;
            }

            if (!GroundAt(screen, out float3 ground))
            {
                return;
            }

            if (LineMapView.Pick(ground, out NamedLineKind pickedKind, out int picked))
            {
                // A bus, tram or rail line, a monorail, or a ferry, cable car, funicular or helicopter shuttle (issue #829).
                m_Other = null;
                m_SelectedMonorail = 0;
                if (pickedKind == NamedLineKind.Transit) m_Selected = picked;
                else if (pickedKind == NamedLineKind.Monorail) m_SelectedMonorail = picked;
                else m_Other = (pickedKind, picked);
                if (!m_Open) SetOpen(true);
            }
        }

        /// <summary>The most lines written under one stop on the map; the rest are counted.</summary>
        const int StopTagsShown = 4;

        /// <summary>Under a stop's pictogram, the lines calling there, each in its colour with its number and name.</summary>
        static VisualElement StopTags(List<LineMapView.DrawnLine> lines)
        {
            var column = new VisualElement { pickingMode = PickingMode.Ignore };
            column.style.position = Position.Absolute;
            column.style.top = 18;
            column.style.left = 0;
            column.style.alignItems = Align.FlexStart;
            for (int i = 0; i < lines.Count && i < StopTagsShown; i++)
            {
                column.Add(MapTag(LineLabels.Of(MapBadge(lines[i]), lines[i].Name), lines[i].Colour));
            }

            if (lines.Count > StopTagsShown)
            {
                column.Add(MapTag("+" + (lines.Count - StopTagsShown).ToString(Translations.Culture), 0x333340));
            }

            return column;
        }

        /// <summary>A line's badge on the map: its number, with M before a monorail's as on its chip.</summary>
        static string MapBadge(LineMapView.DrawnLine line) =>
            (line.Kind == NamedLineKind.Monorail ? "M" : string.Empty) + line.Number.ToString(Translations.Culture);

        /// <summary>A stop's pictogram on the map for a line of any kind (issue #829): the pictogram of its chip for a ferry, cable car, funicular, helicopter or monorail.</summary>
        static Icon MapIcon(LineMapView.DrawnLine line) =>
            line.Kind == NamedLineKind.Transit ? new Icon(ModeIcon(line.Mode))
            : line.Kind == NamedLineKind.Monorail ? new Icon(IconKind.Train)
            : OtherIcon(line.Kind);

        static Label MapTag(string text, int colour)
        {
            Label tag = Ui.Raw(text);
            tag.pickingMode = PickingMode.Ignore;
            tag.enableRichText = false; // a player's text, shown as typed
            tag.style.backgroundColor = ToColor(colour);
            tag.style.color = LineColours.Dark(colour) ? Color.black : Color.white;
            tag.style.fontSize = 11;
            tag.style.unityFontStyleAndWeight = FontStyle.Bold;
            tag.style.whiteSpace = WhiteSpace.NoWrap;
            tag.style.paddingLeft = tag.style.paddingRight = 3;
            tag.style.borderTopLeftRadius = tag.style.borderTopRightRadius =
                tag.style.borderBottomLeftRadius = tag.style.borderBottomRightRadius = 3;
            return tag;
        }

        /// <summary>One pictogram per stop of the lines drawn (in the colour of the first line calling there), kept over it on the screen.</summary>
        void PlaceMapStops()
        {
            int key = 17;
            foreach (LineMapView.DrawnLine line in LineMapView.Lines)
            {
                key = key * 31 + line.Number;
                key = key * 31 + (int)line.Kind;
                key = key * 31 + line.Colour;
                key = key * 31 + line.Name.GetHashCode();
                foreach (float3 s in line.Stops) key = key * 31 + (int)math.round(s.x) * 7 + (int)math.round(s.z);
            }

            foreach ((float3 at, int zone) in LineMapView.ZoneLabels) key = key * 31 + zone * 7 + (int)math.round(at.x) * 3 + (int)math.round(at.z);

            if (key != m_MapStopsBuiltFor)
            {
                m_MapStopsBuiltFor = key;
                m_MapLayer.Clear();
                m_MapStops.Clear();
                // The lines calling at each stop, written under it (issue #721).
                var calling = new Dictionary<(int, int), List<LineMapView.DrawnLine>>();
                foreach (LineMapView.DrawnLine line in LineMapView.Lines)
                {
                    foreach (float3 s in line.Stops)
                    {
                        var at = ((int)math.round(s.x), (int)math.round(s.z));
                        if (!calling.TryGetValue(at, out List<LineMapView.DrawnLine> there)) calling[at] = there = new List<LineMapView.DrawnLine>();
                        if (!there.Contains(line)) there.Add(line);
                    }
                }

                var seen = new HashSet<(int, int)>();
                foreach (LineMapView.DrawnLine line in LineMapView.Lines)
                {
                    foreach (float3 s in line.Stops)
                    {
                        if (!seen.Add(((int)math.round(s.x), (int)math.round(s.z))))
                        {
                            continue;
                        }

                        var pictogram = Ui.Box("os-lines-map-stop");
                        pictogram.pickingMode = PickingMode.Ignore;
                        pictogram.style.position = Position.Absolute;
                        pictogram.style.width = pictogram.style.height = 20;
                        pictogram.style.borderTopLeftRadius = pictogram.style.borderTopRightRadius =
                            pictogram.style.borderBottomLeftRadius = pictogram.style.borderBottomRightRadius = 10;
                        pictogram.style.borderTopWidth = pictogram.style.borderBottomWidth = pictogram.style.borderLeftWidth = pictogram.style.borderRightWidth = 2;
                        pictogram.style.borderTopColor = pictogram.style.borderBottomColor = pictogram.style.borderLeftColor = pictogram.style.borderRightColor = Color.white;
                        pictogram.style.backgroundColor = ToColor(line.Colour);
                        pictogram.style.alignItems = Align.Center;
                        pictogram.style.justifyContent = Justify.Center;
                        Icon icon = MapIcon(line);
                        icon.style.width = icon.style.height = 12;
                        pictogram.Add(icon);
                        pictogram.Add(StopTags(calling[((int)math.round(s.x), (int)math.round(s.z))]));
                        m_MapLayer.Add(pictogram);
                        m_MapStops.Add((pictogram, s));
                    }
                }

                // A named line's name along it, half way (issue #721).
                foreach (LineMapView.DrawnLine line in LineMapView.Lines)
                {
                    if (line.Name.Length == 0 || line.Path.Count < 2) continue;
                    var holder = Ui.Box("os-lines-map-name");
                    holder.pickingMode = PickingMode.Ignore;
                    holder.style.position = Position.Absolute;
                    holder.Add(MapTag(LineLabels.Of(MapBadge(line), line.Name), line.Colour));
                    m_MapLayer.Add(holder);
                    float3 a = line.Path[(line.Path.Count - 1) / 2], b = line.Path[(line.Path.Count - 1) / 2 + 1];
                    m_MapStops.Add((holder, (a + b) * 0.5f));
                }

                // The fare zones' numbers (#567), in the zone they name.
                foreach ((float3 at, int zone) in LineMapView.ZoneLabels)
                {
                    var number = Ui.Box("os-lines-map-zone");
                    number.pickingMode = PickingMode.Ignore;
                    number.style.position = Position.Absolute;
                    number.style.width = number.style.height = 20;
                    number.style.alignItems = Align.Center;
                    number.style.justifyContent = Justify.Center;
                    number.style.backgroundColor = new Color(0.2f, 0.2f, 0.25f, 0.85f);
                    number.style.borderTopLeftRadius = number.style.borderTopRightRadius =
                        number.style.borderBottomLeftRadius = number.style.borderBottomRightRadius = 4;
                    Label text = Ui.Raw(zone.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    text.pickingMode = PickingMode.Ignore;
                    text.style.color = Color.white;
                    text.style.unityFontStyleAndWeight = FontStyle.Bold;
                    number.Add(text);
                    m_MapLayer.Add(number);
                    m_MapStops.Add((number, at));
                }
            }

            Camera camera = Camera.main;
            if (camera == null || m_MapLayer.panel == null)
            {
                return;
            }

            foreach ((VisualElement element, float3 at) in m_MapStops)
            {
                var world = new Vector3(at.x, Core.Terrain.MapSession.GroundHeight(at.x, at.z) + 3f, at.z);
                Vector3 viewport = camera.WorldToViewportPoint(world);
                bool visible = viewport.z > 0f && viewport.x > -0.05f && viewport.x < 1.05f && viewport.y > -0.05f && viewport.y < 1.05f;
                element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (!visible)
                {
                    continue;
                }

                Vector2 local = m_MapLayer.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(m_MapLayer.panel, world, camera));
                element.style.left = local.x - 10f;
                element.style.top = local.y - 10f;
            }
        }

        /// <summary>Where a screen position (origin bottom left) meets the ground.</summary>
        static bool GroundAt(Vector2 screen, out float3 point)
        {
            point = default;
            Camera camera = Camera.main;
            if (camera == null)
            {
                return false;
            }

            Ray ray = camera.ScreenPointToRay(screen);
            if (Core.Terrain.MapSession.HasMap && Core.Terrain.MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                point = hit;
                return true;
            }

            var ground = new Plane(Vector3.up, Vector3.zero);
            if (!ground.Raycast(ray, out float distance))
            {
                return false;
            }

            point = ray.GetPoint(distance);
            return true;
        }

        static float3 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null)
            {
                return float3.zero;
            }

            var ray = new Ray(camera.transform.position, camera.transform.forward);
            if (Core.Terrain.MapSession.HasMap && Core.Terrain.MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
            {
                return hit;
            }

            var ground = new Plane(Vector3.up, Vector3.zero);
            return ground.Raycast(ray, out float distance) ? (float3)ray.GetPoint(distance) : (float3)camera.transform.position;
        }

        // ---------- Statistics ----------

        void RefreshStats(EntityManager em, BusService service)
        {
            if (m_Stats == null)
            {
                return;
            }

            if (m_Other != null)
            {
                RefreshOtherStats(em);
                return;
            }

            m_Stats.Clear();
            Entity e = TransportEditor.FindLine(em, m_Selected);
            if (e == Entity.Null)
            {
                return;
            }

            BusLine line = em.GetComponentData<BusLine>(e);
            TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleTypeId);
            bool yesterday = service != null && service.Book.Yesterday.ContainsKey(m_Selected);
            LineDayStats day = service == null ? null
                : yesterday ? service.Book.Yesterday[m_Selected]
                : service.Book.Today.TryGetValue(m_Selected, out LineDayStats today) ? today : null;
            LineDayReport r = LineDayReport.Of(day, type, line.Buses + ServicePlan.Spares(line.Buses));
            int scale = service?.Book.TripsPerRider ?? 1;

            m_Stats.Add(SectionTitle(IconKind.Statistics, yesterday ? "Yesterday" : "Today so far"));
            var tiles = Ui.Box("os-lines-tiles");
            Tile(tiles, IconKind.Residents, DisplayUnits.Count((long)r.Boardings * scale), "Riders");
            Tile(tiles, IconKind.Pace, DisplayUnits.Permille(r.LoadFactorBp / 10), "Load: the share of the places offered that passengers filled, over the distance run");
            Tile(tiles, IconKind.Wait, Translations.T("{0} min", DisplayUnits.Number(r.AverageWaitSeconds / 60.0, "0.#")), "Average wait at the stop");
            Tile(tiles, IconKind.Ban, DisplayUnits.Count((long)r.LeftBehind * scale), "Left behind by a full vehicle");
            Tile(tiles, IconKind.Ticket, MunicipalBudget.Money(r.FaresCents), "Fares");
            Tile(tiles, IconKind.Expense, MunicipalBudget.Money(r.CostCents), "Costs: running, and a day's share of the fleet");
            VisualElement recovery = Tile(tiles, IconKind.Tax, DisplayUnits.Permille(r.CostRecoveryBp / 10), "Fares cover this share of the costs");
            recovery.EnableInClassList("os-lines-warn", r.CostCents > 0 && r.CostRecoveryBp < 2_500);
            Tile(tiles, IconKind.Clock, r.PeakHour < 0 ? "–" : Clock(r.PeakHour * 60), "Busiest hour");
            m_Stats.Add(tiles);

            // Load through the day.
            var spark = Ui.Box("os-spark");
            for (int h = 0; h < LineDayStats.Hours; h++)
            {
                int bp = day?.LoadFactorBpAt(h) ?? 0;
                var bar = Ui.Box("os-spark-bar");
                bar.style.height = Length.Percent(Math.Max(2f, Math.Min(100f, bp / 100f)));
                bar.EnableInClassList("os-lines-crowded", day != null && day.CrowdedCalls[h] > 0);
                bar.tooltip = Translations.T("{0}: load {1}, {2} riders, highest load {3}", Clock(h * 60), DisplayUnits.Permille(bp / 10),
                    DisplayUnits.Count((long)(day?.Boardings[h] ?? 0) * scale), day?.MaxLoad[h] ?? 0);
                spark.Add(bar);
            }

            Ui.LocaliseTooltip(spark, "Load hour by hour");
            m_Stats.Add(spark);
        }

        static VisualElement Tile(VisualElement parent, IconKind icon, string text, [Localised] string tooltip)
        {
            var tile = Ui.Box("os-row", "os-people-tile");
            tile.Add(new Icon(icon).Classes("os-lead-sm"));
            tile.Add(Ui.Raw(text, "os-stat-value"));
            tile.tooltip = Translations.T(tooltip);
            parent.Add(tile);
            return tile;
        }
    }
}
