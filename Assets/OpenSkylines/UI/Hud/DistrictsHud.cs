using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Tools;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Districts: the toolbar tool (Planning), the district map mode, the
    /// district names over the map, and the district panel: the list of
    /// districts, adding, renaming, recolouring and deleting one, painting it
    /// on the map, and its statistics (residents, households, homes, jobs,
    /// buildings, area) beside the whole municipality's. Every change is a
    /// command needing <c>planning.districts</c>; looking is open to all.
    /// </summary>
    public static class DistrictsHud
    {
        const float StatsEverySeconds = 2f;

        static DistrictTool s_Tool;
        static VisualElement s_Panel;
        static VisualElement s_Body;
        static VisualElement s_Stats;
        static VisualElement s_Labels;
        static TextField s_NewName;
        static TextField s_Rename;
        static Label s_Message;
        static readonly List<(VisualElement label, byte id)> s_LabelElements = new List<(VisualElement, byte)>();
        static readonly Dictionary<byte, float3> s_LabelAt = new Dictionary<byte, float3>();

        static TerrainMap s_BuiltFor;
        static uint s_BuiltNames = uint.MaxValue;
        static uint s_BuiltCells = uint.MaxValue;
        static byte s_BuiltSelected = byte.MaxValue;
        static bool s_BuiltMay;
        static uint s_BuiltParking = uint.MaxValue;
        static float s_StatsAt = float.MinValue;
        static CreateDistrictCommand s_PendingCreate;

        static bool Shown => s_Tool != null && s_Tool.Shown && s_Tool.MapShown;

        public static void Register(DistrictTool tool)
        {
            if (tool == null) return;
            s_Tool = tool;

            HudRegistry.Register(new HudTool
            {
                Id = "planning.districts", Group = "Planning", Order = 21, Name = "Districts", Icon = IconKind.District,
                IsActive = () => tool != null && tool.Shown,
                Toggle = () => tool.Show(!tool.Shown),
                Hint = () => tool.CurrentMode switch
                {
                    DistrictTool.Mode.Paint => Translations.T("Hold the left button to paint the district. [ and ] change the brush. Right click to stop."),
                    DistrictTool.Mode.Erase => Translations.T("Hold the left button to take land out of its district. [ and ] change the brush."),
                    _ => Translations.T("Add a district in the panel, then paint it on the map. Click a district on the map to see its figures."),
                },
            });
            HudRegistry.Register(new HudOverlay
            {
                Id = "districts", Name = "Districts", Icon = IconKind.District,
                IsShown = () => tool != null && tool.Shown,
                Show = shown => tool.Show(shown),
            });

            if (s_Panel == null) BuildPanel();
            DistrictCompareHud.Register(id => s_Tool?.Select(id));
            HudRegistry.Register(new HudPanel { Id = "districts", Root = s_Panel });
            HudRegistry.Register(new HudPanel { Id = "districts.labels", Root = s_Labels });
        }

        /// <summary>The panel and the names layer, made once (the HUD may register its tools again).</summary>
        static void BuildPanel()
        {
            s_Panel = Ui.Box("os-panel", "os-districts", "os-col", "os-hidden");
            var header = Ui.Box("os-row", "os-legend-header");
            header.Add(new Icon(IconKind.District));
            header.Add(Ui.Text("Districts", "os-legend-title", "os-grow"));
            header.Add(Ui.IconButton(IconKind.Statistics, "Compare districts", DistrictCompareHud.Toggle, "os-quiet"));
            header.Add(Ui.IconButton(IconKind.Close, "Hide", () => { if (s_Tool != null) s_Tool.Show(false); }, "os-quiet"));
            s_Panel.Add(header);
            s_Body = Ui.Box("os-col");
            s_Panel.Add(s_Body);
            s_Stats = Ui.Box("os-col");
            s_Panel.Add(s_Stats);
            s_Message = Ui.Raw(string.Empty, "os-note");
            s_Message.SetShown(false);
            s_Panel.Add(s_Message);
            s_Panel.Add(MapLegend.HelpLine("districts"));
            s_Panel.schedule.Execute(Refresh).Every(250);

            s_Labels = Ui.Box("os-district-labels");
            s_Labels.pickingMode = PickingMode.Ignore;
            s_Labels.style.position = Position.Absolute;
            s_Labels.style.left = s_Labels.style.top = s_Labels.style.right = s_Labels.style.bottom = 0;
            // Under the toolbar and the panels.
            s_Labels.RegisterCallback<AttachToPanelEvent>(_ => s_Labels.schedule.Execute(() => s_Labels.SendToBack()));
            s_Labels.schedule.Execute(PlaceLabels).Every(0);
        }

        static bool May => GovernanceSession.LocalMay(Permissions.PlanningDistricts);

        static void Refresh()
        {
            bool shown = Shown;
            s_Panel.SetShown(shown);
            s_Labels.SetShown(shown);
            if (!shown) return;

            TerrainMap map = MapSession.Current;
            DistrictSet districts = map.Districts;

            // A district just added is picked, so it can be painted straight away.
            // In a session the copy that applied carries the result (issue #544).
            CreateDistrictCommand created = SentCommands.Result(s_PendingCreate);
            if (created != null && created.Result != DistrictEdit.Unknown)
            {
                if (created.Result == DistrictEdit.Ok) s_Tool.Select(created.Created);
                else Say(Refusal(created.Result));
                s_PendingCreate = null;
            }

            bool may = May;
            uint parking = Zones?.Revision ?? 0;
            if (s_BuiltFor != map || s_BuiltNames != districts.Revision || s_BuiltSelected != s_Tool.Selected || s_BuiltMay != may || s_BuiltParking != parking)
            {
                s_BuiltParking = parking;
                s_BuiltFor = map;
                s_BuiltNames = districts.Revision;
                s_BuiltSelected = s_Tool.Selected;
                s_BuiltMay = may;
                Build(districts, may);
                s_BuiltCells = uint.MaxValue;
                s_StatsAt = float.MinValue;
            }

            foreach (VisualElement mode in s_Body.Query(className: "os-district-mode").ToList())
            {
                mode.SetSelected(mode.userData is DistrictTool.Mode m && s_Tool.CurrentMode == m);
            }

            if (s_BuiltCells != map.DistrictCells.Revision)
            {
                s_BuiltCells = map.DistrictCells.Revision;
                BuildLabels(map);
            }

            if (Time.realtimeSinceStartup - s_StatsAt > StatsEverySeconds)
            {
                s_StatsAt = Time.realtimeSinceStartup;
                FillStats(map);
            }
        }

        static void Build(DistrictSet districts, bool may)
        {
            s_Body.Clear();

            // The list: a row per district, its colour and name; a click picks it.
            var list = Ui.Box("os-col");
            foreach (District d in districts.All)
            {
                byte id = d.Id;
                var row = new Button(() => s_Tool.Select(s_Tool.Selected == id ? DistrictSet.None : id));
                row.AddToClassList("os-legend-row");
                row.AddToClassList("os-legend-pickable");
                var swatch = Ui.Box("os-legend-swatch");
                swatch.style.backgroundColor = ToColor(d.Colour);
                row.Add(swatch);
                row.Add(Ui.Raw(d.Name, "os-legend-name"));
                row.SetSelected(s_Tool.Selected == id);
                list.Add(row);
            }

            if (districts.Count == 0)
            {
                list.Add(Ui.Text("No districts yet.", "os-note"));
            }

            s_Body.Add(list);

            // A new district.
            var add = Ui.Box("os-row", "os-district-row");
            s_NewName = new TextField { value = string.Empty, maxLength = DistrictSet.MaxNameLength };
            s_NewName.AddToClassList("os-grow");
            Ui.LocaliseTooltip(s_NewName, "Name of the new district");
            add.Add(s_NewName);
            add.Add(Ui.IconButton(IconKind.Plus, "Add a district", Create));
            add.SetEnabled(may);
            s_Body.Add(add);

            District picked = districts.Find(s_Tool.Selected);
            if (picked == null)
            {
                s_Rename = null;
                return;
            }

            // The district picked: rename, colour, delivery window, paint, erase, delete.
            byte selected = picked.Id;
            var rename = Ui.Box("os-row", "os-district-row");
            s_Rename = new TextField { value = picked.Name, maxLength = DistrictSet.MaxNameLength };
            s_Rename.AddToClassList("os-grow");
            Ui.LocaliseTooltip(s_Rename, "Name of the district");
            rename.Add(s_Rename);
            rename.Add(Ui.IconButton(IconKind.Tag, "Rename", () =>
            {
                var command = new RenameDistrictCommand(selected, s_Rename.value);
                DistrictEdit check = districts.CheckName(s_Rename.value, selected);
                if (check != DistrictEdit.Ok) { Say(Refusal(check)); return; }
                Say(null);
                CommandQueue.Enqueue(command);
            }));
            rename.SetEnabled(may);
            s_Body.Add(rename);

            var colours = Ui.Box("os-row", "os-district-row", "os-wrap-items");
            foreach (uint colour in DistrictSet.Palette)
            {
                uint c = colour;
                var swatch = new Button(() => CommandQueue.Enqueue(new SetDistrictColourCommand(selected, c)));
                swatch.AddToClassList("os-district-colour");
                swatch.style.backgroundColor = ToColor(c);
                swatch.SetSelected(picked.Colour == c);
                Ui.LocaliseTooltip(swatch, "Colour on the map");
                colours.Add(swatch);
            }

            colours.SetEnabled(may);
            s_Body.Add(colours);

            // Its delivery window (issue #182): lorries load and unload in it only at the ruleset's hours, or at any time.
            var window = Ui.Box("os-row", "os-district-row");
            bool limited = picked.LorryWindow.Limited;
            window.Add(Ui.Raw(limited
                ? Translations.T("Lorries load and unload here {0} only", picked.LorryWindow.ToString())
                : Translations.T("Lorries load and unload here at any time"), "os-note", "os-grow"));
            window.Add(limited
                ? Ui.IconButton(IconKind.Clock, "Let lorries load and unload at any time", () => CommandQueue.Enqueue(new SetDistrictDeliveryWindowCommand(selected, false)))
                : Ui.IconButton(IconKind.Clock, "Keep lorries to a delivery window (vans may come at any time)", () => CommandQueue.Enqueue(new SetDistrictDeliveryWindowCommand(selected, true))));
            window.SetEnabled(may);
            s_Body.Add(window);

            AddParkingRules(selected);

            var tools = Ui.Box("os-row", "os-district-row");
            Button paint = Ui.IconButton(IconKind.Paint, "Paint the district on the map", () => s_Tool.Toggle(DistrictTool.Mode.Paint), "os-district-mode");
            paint.userData = DistrictTool.Mode.Paint;
            tools.Add(paint);
            Button erase = Ui.IconButton(IconKind.Remove, "Take land out of its district", () => s_Tool.Toggle(DistrictTool.Mode.Erase), "os-district-mode");
            erase.userData = DistrictTool.Mode.Erase;
            tools.Add(erase);
            tools.Add(Ui.IconButton(IconKind.Minus, "Smaller brush ([)", () => s_Tool.ResizeBrush(false)));
            tools.Add(Ui.IconButton(IconKind.Plus, "Larger brush (])", () => s_Tool.ResizeBrush(true)));
            tools.Add(Ui.Box("os-grow"));
            tools.Add(Ui.IconButton(IconKind.Demolish, "Delete the district (its land is then in none)", () =>
            {
                s_Tool.SetMode(DistrictTool.Mode.None);
                CommandQueue.Enqueue(new DeleteDistrictCommand(selected));
            }));
            tools.SetEnabled(may);
            s_Body.Add(tools);

            if (!may)
            {
                s_Body.Add(Ui.Text("Changing districts needs the planning office's permission.", "os-note"));
            }
        }

        /// <summary>Parking rules on the kerbs (issue #183), by the transport system's zones; null without one.</summary>
        static Core.Transport.ParkingZoneSet Zones =>
            Simulation.Transport.TransportSystem.Of(World.DefaultGameObjectInjectionWorld)?.Parking?.Zones;

        /// <summary>Charges a district's kerbs may be given in turn, cents an hour: the city's, free, then €1 to €3.</summary>
        static readonly long[] s_Charges = { Core.Transport.ParkingZoneRules.CityFee, 0, 100, 200, 300 };

        /// <summary>Time limits in turn, minutes: none, 1, 2 and 4 hours.</summary>
        static readonly int[] s_Limits = { 0, 60, 120, 240 };

        /// <summary>A permit's yearly price when a scheme is first turned on, cents (Lisbon's EMEL asks about €12 to €30 for a first car).</summary>
        const long DefaultPermitCents = 3_000;

        static int Next(long[] values, long now) { int i = System.Array.IndexOf(values, now); return (i + 1) % values.Length; }

        /// <summary>
        /// The district's on-street parking rules (issue #183): what its kerbs charge, how long a car may stay and
        /// whether residents have permits; each button steps to the next choice. Needs <c>roads.traffic</c>.
        /// </summary>
        static void AddParkingRules(byte selected)
        {
            Core.Transport.ParkingZoneSet zones = Zones;
            if (zones == null)
            {
                return;
            }

            Core.Transport.ParkingZoneRules r = zones.Of(selected);
            string fee = r.FeePerHourCents == Core.Transport.ParkingZoneRules.CityFee ? Translations.T("the city's charge")
                : r.FeePerHourCents == 0 ? Translations.T("free")
                : Translations.T("{0} an hour", DisplayUnits.Money(r.FeePerHourCents / 100.0));
            string limit = r.MaxStayMinutes > 0 ? Translations.T("{0} min at most", r.MaxStayMinutes) : Translations.T("no time limit");
            string permits = r.Permits switch
            {
                Core.Transport.ParkingPermits.ResidentsExempt => Translations.T("residents park free with a permit ({0} a year)", DisplayUnits.Money(r.PermitCentsPerYear / 100.0)),
                Core.Transport.ParkingPermits.ResidentsOnly => Translations.T("residents only, with a permit ({0} a year)", DisplayUnits.Money(r.PermitCentsPerYear / 100.0)),
                _ => Translations.T("no residents' permits"),
            };

            var row = Ui.Box("os-row", "os-district-row");
            row.Add(Ui.Raw(Translations.T("Kerb parking: {0} · {1} · {2}", fee, limit, permits), "os-note", "os-grow"));
            long permitPrice = r.PermitCentsPerYear > 0 ? r.PermitCentsPerYear : DefaultPermitCents;
            row.Add(Ui.IconButton(IconKind.Money, Translations.T("Change what the kerbs charge (the city's, free, {0}, {1}, {2} an hour)",
                DisplayUnits.Money(1), DisplayUnits.Money(2), DisplayUnits.Money(3)), () =>
                Enqueue(selected, new Core.Transport.ParkingZoneRules(s_Charges[Next(s_Charges, r.FeePerHourCents)], r.MaxStayMinutes, r.Permits, r.PermitCentsPerYear))));
            row.Add(Ui.IconButton(IconKind.Clock, "Change the time limit on the kerbs (none, 1, 2 or 4 hours)", () =>
            {
                int i = System.Array.IndexOf(s_Limits, r.MaxStayMinutes);
                Enqueue(selected, new Core.Transport.ParkingZoneRules(r.FeePerHourCents, s_Limits[(i + 1) % s_Limits.Length], r.Permits, r.PermitCentsPerYear));
            }));
            row.Add(Ui.IconButton(IconKind.Person, "Change the residents' permits (none, residents park free, residents only)", () =>
            {
                var next = (Core.Transport.ParkingPermits)(((int)r.Permits + 1) % 3);
                Enqueue(selected, new Core.Transport.ParkingZoneRules(r.FeePerHourCents, r.MaxStayMinutes, next, permitPrice));
            }));
            row.SetEnabled(GovernanceSession.LocalMay(Permissions.RoadsTraffic));
            s_Body.Add(row);
        }

        static void Enqueue(byte district, Core.Transport.ParkingZoneRules rules)
        {
            string check = rules.Check();
            if (check != null) { Say(Translations.T(check)); return; }
            Say(null);
            CommandQueue.Enqueue(new SetDistrictParkingCommand(district, rules));
        }

        static void Create()
        {
            DistrictSet districts = MapSession.Current.Districts;
            string name = s_NewName.value;
            if (string.IsNullOrWhiteSpace(name))
            {
                // No name given: "District N", the first N no district has.
                int n = districts.Count + 1;
                do
                {
                    name = Translations.T("District {0}", n++);
                }
                while (districts.CheckName(name) == DistrictEdit.NameTaken && n <= DistrictSet.MaxDistricts + 1);
            }

            DistrictEdit check = districts.CheckName(name);
            if (check == DistrictEdit.Ok && districts.NextId() == DistrictSet.None) check = DistrictEdit.Full;
            if (check != DistrictEdit.Ok) { Say(Refusal(check)); return; }
            Say(null);
            s_PendingCreate = new CreateDistrictCommand(name);
            SentCommands.Send(s_PendingCreate);
        }

        static string Refusal(DistrictEdit edit) => edit switch
        {
            DistrictEdit.EmptyName => Translations.T("A district needs a name."),
            DistrictEdit.NameTaken => Translations.T("Another district already has this name."),
            DistrictEdit.Full => Translations.T("The map has as many districts as it can hold."),
            DistrictEdit.Unknown => Translations.T("That district no longer exists."),
            _ => null,
        };

        static void Say(string message)
        {
            s_Message.text = message ?? string.Empty;
            s_Message.SetShown(!string.IsNullOrEmpty(message));
        }

        // ---------- Statistics ----------

        static void FillStats(TerrainMap map)
        {
            s_Stats.Clear();
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;

            DistrictTally tally = DistrictLayer.Count(world.EntityManager, map);
            float cellArea = map.DistrictCells.CellSize * map.DistrictCells.CellSize;
            District picked = map.Districts.Find(s_Tool.Selected);
            if (picked != null)
            {
                s_Stats.Add(Ui.Raw(picked.Name, "os-district-heading"));
                AddFigures(tally[picked.Id], cellArea, true);
                double share = tally.ResidentShare(picked.Id);
                if (tally.Total.Residents > 0)
                {
                    s_Stats.Add(Ui.Raw(Translations.T("{0} of the municipality's residents.", DisplayUnits.Permille((int)math.round(share * 1000))), "os-note"));
                }
            }

            s_Stats.Add(Ui.Text("The whole municipality", "os-district-heading"));
            AddFigures(tally.Total, cellArea, false);
            DistrictFigures outside = tally[DistrictSet.None];
            if (map.Districts.Count > 0 && outside.Residents + outside.Buildings > 0)
            {
                s_Stats.Add(Ui.Raw(Translations.T("Outside any district: {0} residents, {1} buildings.",
                    DisplayUnits.Count(outside.Residents), DisplayUnits.Count(outside.Buildings)), "os-note"));
            }
        }

        static void AddFigures(DistrictFigures f, float cellArea, bool withArea)
        {
            var row = Ui.Box("os-row", "os-wrap-items");
            DistrictStatTile(row, IconKind.Person, DisplayUnits.Count(f.Residents), "Residents");
            DistrictStatTile(row, IconKind.Home, DisplayUnits.Count(f.Households), "Households");
            DistrictStatTile(row, IconKind.Flats, DisplayUnits.Count(f.Homes), "Homes");
            DistrictStatTile(row, IconKind.Jobs, DisplayUnits.Count(f.Jobs), "Jobs");
            DistrictStatTile(row, IconKind.Building, DisplayUnits.Count(f.Buildings), "Buildings");
            if (f.BuildingSites > 0) DistrictStatTile(row, IconKind.Construction, DisplayUnits.Count(f.BuildingSites), "Being built");
            if (withArea) DistrictStatTile(row, IconKind.Ruler, DisplayUnits.Area(f.Cells * (double)cellArea), "Area");
            s_Stats.Add(row);
        }

        static void DistrictStatTile(VisualElement row, IconKind icon, string value, [Localised] string tooltip)
        {
            var stat = Ui.Box("os-stat", "os-econ-stat");
            stat.Add(new Icon(icon));
            stat.Add(Ui.Raw(value, "os-stat-value"));
            Ui.LocaliseTooltip(stat, tooltip);
            row.Add(stat);
        }

        // ---------- Names on the map ----------

        static void BuildLabels(TerrainMap map)
        {
            s_Labels.Clear();
            s_LabelElements.Clear();
            s_LabelAt.Clear();
            foreach (KeyValuePair<byte, DistrictLayer.Shape> e in DistrictLayer.Shapes(map.DistrictCells))
            {
                District d = map.Districts.Find(e.Key);
                if (d == null) continue;
                var label = Ui.Raw(d.Name, "os-district-label");
                label.pickingMode = PickingMode.Ignore;
                label.style.position = Position.Absolute;
                label.style.borderBottomColor = ToColor(d.Colour);
                s_Labels.Add(label);
                s_LabelElements.Add((label, d.Id));
                float2 at = e.Value.LabelAt;
                s_LabelAt[d.Id] = new float3(at.x, MapSession.GroundHeight(at.x, at.y) + 4f, at.y);
            }
        }

        static void PlaceLabels()
        {
            if (!Shown || s_LabelElements.Count == 0) return;
            Camera camera = Camera.main;
            if (camera == null || s_Labels.panel == null) return;

            foreach ((VisualElement label, byte id) in s_LabelElements)
            {
                Vector3 world = s_LabelAt[id];
                Vector3 viewport = camera.WorldToViewportPoint(world);
                bool visible = viewport.z > 0f && viewport.x > -0.05f && viewport.x < 1.05f && viewport.y > -0.05f && viewport.y < 1.05f;
                label.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (!visible) continue;
                Vector2 local = s_Labels.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(s_Labels.panel, world, camera));
                float width = label.resolvedStyle.width;
                float height = label.resolvedStyle.height;
                label.style.left = local.x - (float.IsNaN(width) ? 0f : width * 0.5f);
                label.style.top = local.y - (float.IsNaN(height) ? 0f : height * 0.5f);
            }
        }

        static Color ToColor(uint rgb) => new Color((rgb >> 16 & 0xFF) / 255f, (rgb >> 8 & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Tool = null;
            s_Panel = s_Body = s_Stats = s_Labels = null;
            s_NewName = s_Rename = null;
            s_Message = null;
            s_LabelElements.Clear();
            s_LabelAt.Clear();
            s_BuiltFor = null;
            s_BuiltNames = uint.MaxValue;
            s_BuiltCells = uint.MaxValue;
            s_BuiltSelected = byte.MaxValue;
            s_BuiltMay = false;
            s_StatsAt = float.MinValue;
            s_PendingCreate = null;
        }
#endif
    }
}
