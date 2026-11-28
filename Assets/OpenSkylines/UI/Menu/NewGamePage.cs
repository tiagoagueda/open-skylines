using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The new-game screen: where (a real place drawn on a map, a generated
    /// map, or a map already on disk) on the left, how (mode, pace, cheats,
    /// traffic sides, disasters, rules) on the right, and Start.
    /// </summary>
    public sealed class NewGamePage
    {
        public enum Source
        {
            RealPlace,
            Generated,
            Existing,
        }

        readonly UserSettings m_Settings = UserSettings.Current;
        readonly GameSetup m_Setup;
        readonly Func<VisualElement> m_ModalHost;
        readonly bool m_Editor;

        Source m_Source = Source.RealPlace;
        TabView m_SourceTabs;
        Label m_Error;
        Button m_Start;

        // Real place.
        PlacePicker m_Picker;
        TextField m_PlaceName;
        Label m_PlaceSummary;
        bool m_IncludeWater = true, m_IncludeLandUse = true;
        float m_RealCellSize = Core.Terrain.Import.GridSpacing.Default;

        // Generated.
        float m_GenWidth = 24_000f, m_GenLength = 16_000f;
        string m_GenClimate = Core.Sky.ClimateCatalog.StationNames[0];
        Image m_Preview;
        IVisualElementScheduledItem m_PreviewUpdate;

        // Existing.
        MapListing m_SelectedMap;

        float m_CellSize;

        public VisualElement Root { get; }

        /// <param name="modalHost">Where to put the progress dialog (the whole screen).</param>
        /// <param name="scenarioId">A scenario to start with selected ("package/id"), or null for sandbox.</param>
        /// <param name="editor">
        /// The start menu's Scenario editor: the same choices, but the city opens
        /// in the scenario editor (a new scenario on the map, or an installed
        /// scenario's rules, date and money without its locks and objectives).
        /// </param>
        /// <param name="tutorialId">A tutorial to start with chosen ("package/id"), or null for none.</param>
        public NewGamePage(Func<VisualElement> modalHost, Source startSource = Source.RealPlace, string scenarioId = null, bool editor = false, string tutorialId = null)
        {
            m_TutorialId = editor ? null : tutorialId;
            m_ModalHost = modalHost;
            m_Editor = editor;
            m_Setup = (m_Settings.LastSetup ?? new GameSetup()).Clone();
            m_Setup.Mode = string.IsNullOrEmpty(scenarioId) ? GameMode.Sandbox : GameMode.Scenario;
            m_Setup.ScenarioId = scenarioId ?? string.Empty;
            m_CellSize = MapCreation.CellSizes.Contains(m_Settings.LastCellSize) ? m_Settings.LastCellSize : 8f;
            if (Core.Terrain.Import.GridSpacing.IsRealPlaceChoice(m_Settings.LastCellSize)) m_RealCellSize = m_Settings.LastCellSize;
            m_Source = startSource;

            Root = Ui.Box("os-col", "os-grow");
            Root.Add(Ui.Text(editor ? "Scenario editor" : "New game", "os-h2"));
            if (editor)
            {
                Root.Add(Ui.Text("Pick a map to make a new scenario on, or choose Scenario to start from an installed one's rules, date and money. The city opens in the editor, where terraforming and building are free. Saving writes a save game; the pause menu's Export scenario writes a package with the map and the city.", "os-note"));
            }

            var columns = Ui.Box("os-columns");
            Root.Add(columns);

            // Left: the map.
            // The map's source, as a TabView; ShowSource below builds the open tab's page.
            var left = Ui.Box("os-column-main", "os-col");
            columns.Add(left);

            // Right: the rules of the game.
            var right = new ScrollView(ScrollViewMode.Vertical);
            right.AddToClassList("os-column-side");
            BuildRules(right);
            columns.Add(right);

            m_Error = Ui.Raw(string.Empty, "os-error", "os-grow");
            m_Start = Ui.Button(editor ? "Open in the editor" : "Start", StartGame, "os-primary", "os-big");
            Root.Add(Ui.Box("os-footer").With(m_Error, m_Start));

            m_SourceTabs = Ui.TabView(new List<(Source, string)>
                {
                    (Source.RealPlace, "A real place"),
                    (Source.Generated, "A generated map"),
                    (Source.Existing, "An existing map"),
                },
                m_Source,
                (source, body) =>
                {
                    m_Source = source;
                    m_Error.text = string.Empty;
                    switch (source)
                    {
                        case Source.RealPlace:
                            BuildRealPlace(body);
                            break;
                        case Source.Generated:
                            BuildGenerated(body);
                            break;
                        default:
                            BuildExisting(body);
                            break;
                    }
                });
            left.Add(m_SourceTabs);
        }

        /// <summary>Opens the tab of a map source (a real place, a generated map, an existing map).</summary>
        public void ShowSource(Source source) => Ui.OpenTab(m_SourceTabs, source);

        // ---------- A real place ----------

        void BuildRealPlace(VisualElement body)
        {
            var searchField = new TextField();
            searchField.AddToClassList("os-grow");
            searchField.textEdition.placeholder = Translations.T("Search for a town, a region, an address…");
            var results = Ui.Box("os-search-results", "os-col");
            var searchRow = Ui.Box("os-row");
            void Search()
            {
                results.Clear();
                results.Add(Ui.Text("Searching…", "os-note"));
                PlaceSearch.Search(searchField.value, (found, error) =>
                {
                    results.Clear();
                    if (error != null)
                    {
                        results.Add(Ui.Raw(Translations.T(error), "os-error"));
                        return;
                    }

                    if (found.Count == 0)
                    {
                        results.Add(Ui.Text("Nothing found.", "os-note"));
                    }

                    foreach (PlaceSearch.Result r in found)
                    {
                        PlaceSearch.Result place = r;
                        Button b = Ui.Button(string.Empty, () =>
                        {
                            results.Clear();
                            float width = m_Picker.AreaWidth, length = m_Picker.AreaLength;
                            if (place.Bounds != null)
                            {
                                // Fit the area to the place, within the sizes the game supports.
                                FitToBounds(place.Bounds, out width, out length);
                            }

                            m_Picker.SetArea(place.Latitude, place.Longitude, width, length, true);
                            m_PlaceName.value = place.Name.Split(',')[0].Trim();
                        }, "os-search-result");
                        b.text = place.Name;
                        results.Add(b);
                    }
                });
            }

            searchField.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    Search();
                }
            }, TrickleDown.TrickleDown);
            searchRow.Add(searchField);
            searchRow.Add(Ui.IconButton(IconKind.Search, "Search", Search));
            body.Add(searchRow);
            body.Add(results);

            m_Picker = new PlacePicker();
            m_Picker.AddToClassList("os-mt-s");
            body.Add(m_Picker);

            var options = Ui.Box("os-row");
            options.AddToClassList("os-mt-m");
            options.AddToClassList("os-wrap-items");
            m_PlaceName = new TextField { value = string.IsNullOrEmpty(m_PlaceName?.value) ? "Lisboa" : m_PlaceName.value };
            body.Add(Ui.Field("Name", m_PlaceName));
            var width = new FloatField { value = m_Settings.LastWidth / 1000f };
            var length = new FloatField { value = m_Settings.LastLength / 1000f };
            width.AddToClassList("os-input-narrow");
            length.AddToClassList("os-input-narrow");
            options.Add(Ui.Text("Width km", "os-dim"));
            options.Add(width);
            options.Add(Ui.Box("os-gap"));
            options.Add(Ui.Text("Length km", "os-dim"));
            options.Add(length);
            body.Add(options);

            var dataRow = Ui.Box("os-row");
            dataRow.AddToClassList("os-wrap-items");
            var water = new Toggle { value = m_IncludeWater, text = Translations.T("Rivers, lakes and the sea from OpenStreetMap") };
            water.RegisterValueChangedCallback(e => m_IncludeWater = e.newValue);
            var landUse = new Toggle { value = m_IncludeLandUse, text = Translations.T("Land-use plan seeded from OpenStreetMap") };
            landUse.RegisterValueChangedCallback(e => m_IncludeLandUse = e.newValue);
            // Import the existing city (issue #151): off by default, remembered with the rest of the setup.
            var city = new Toggle { value = m_Setup.ImportExistingCity, text = Translations.T("Import the existing city: streets, buildings and people") };
            city.RegisterValueChangedCallback(e => m_Setup.ImportExistingCity = e.newValue);
            city.tooltip = Translations.T("Starts with the place's streets and buildings from OpenStreetMap and its census population in their homes, mainly for scenarios. Off, a real place brings land and water only. A big city takes a while to import once the game opens; a panel shows how far it has got.");
            dataRow.Add(water);
            dataRow.Add(landUse);
            dataRow.Add(city);
            body.Add(dataRow);

            m_PlaceSummary = Ui.Raw(string.Empty, "os-note");
            body.Add(RealGridChooser(() => Summarise()));
            body.Add(Ui.Text("Grid spacing: a finer grid gives finer terraforming, road grading, zoning and shores, but the map takes four times the disk space and build time for each halving. Elevation data has a sample about every 30 m, so 4 m adds smoothness, not real detail.", "os-note"));
            body.Add(m_PlaceSummary);

            void Summarise()
            {
                m_Settings.LastLatitude = m_Picker.AreaLatitude;
                m_Settings.LastLongitude = m_Picker.AreaLongitude;
                m_Settings.LastWidth = m_Picker.AreaWidth;
                m_Settings.LastLength = m_Picker.AreaLength;
                width.SetValueWithoutNotify((float)Math.Round(m_Picker.AreaWidth / 100f) / 10f);
                length.SetValueWithoutNotify((float)Math.Round(m_Picker.AreaLength / 100f) / 10f);
                m_PlaceSummary.text = Translations.T("{0}, centred on {1}, {2}. Elevation from Copernicus GLO-30.",
                    m_Picker.Describe(),
                    m_Picker.AreaLatitude.ToString("0.0000", CultureInfo.InvariantCulture),
                    m_Picker.AreaLongitude.ToString("0.0000", CultureInfo.InvariantCulture));
                float cell = Core.Terrain.Import.GridSpacing.ForRealPlace(m_RealCellSize, m_Picker.AreaWidth, m_Picker.AreaLength);
                if (cell != m_RealCellSize)
                {
                    m_PlaceSummary.text += " " + Translations.T("Too large for a {0} m grid; it will be built at {1} m.", m_RealCellSize, cell);
                }

                m_PlaceSummary.text += " " + Translations.T("{0} m grid: {1} million height samples, about {2} MB on disk.", cell,
                    (Core.Terrain.Import.GridSpacing.Samples(m_Picker.AreaWidth, m_Picker.AreaLength, cell) / 1e6).ToString("0.#", CultureInfo.InvariantCulture),
                    Core.Terrain.Import.GridSpacing.EstimatedMegabytes(m_Picker.AreaWidth, m_Picker.AreaLength, cell).ToString("0", CultureInfo.InvariantCulture));
            }

            m_Picker.AreaChanged += Summarise;
            width.RegisterValueChangedCallback(e => m_Picker.SetArea(m_Picker.AreaLatitude, m_Picker.AreaLongitude, e.newValue * 1000f, m_Picker.AreaLength, false));
            length.RegisterValueChangedCallback(e => m_Picker.SetArea(m_Picker.AreaLatitude, m_Picker.AreaLongitude, m_Picker.AreaWidth, e.newValue * 1000f, false));

            // Lay out first, then centre on the last place used.
            m_Picker.RegisterCallbackOnce<GeometryChangedEvent>(_ =>
                m_Picker.SetArea(m_Settings.LastLatitude, m_Settings.LastLongitude, m_Settings.LastWidth, m_Settings.LastLength, true));
            Summarise();
        }

        static void FitToBounds(double[] bounds, out float width, out float length)
        {
            // Nominatim gives south, north, west, east.
            double centreLat = (bounds[0] + bounds[1]) * 0.5;
            Unity.Mathematics.double2 perDegree = WebMercator.MetresPerDegree(centreLat);
            width = (float)Math.Abs(bounds[3] - bounds[2]) * (float)perDegree.y;
            length = (float)Math.Abs(bounds[1] - bounds[0]) * (float)perDegree.x;
            width = Mathf.Clamp(width * 1.1f, 2_000f, 40_000f);
            length = Mathf.Clamp(length * 1.1f, 2_000f, 40_000f);
        }

        /// <summary>The grid spacing for a real place: only what the elevation data supports (see GridSpacing).</summary>
        VisualElement RealGridChooser(Action changed)
        {
            var options = Core.Terrain.Import.GridSpacing.RealPlaceChoices.Select(s => (s, s.ToString(CultureInfo.InvariantCulture) + " m")).ToList();
            VisualElement chooser = Ui.Segmented(options, () => m_RealCellSize, v =>
            {
                m_RealCellSize = v;
                m_Settings.LastCellSize = v;
                changed?.Invoke();
            });
            var row = Ui.Box("os-row").With(Ui.Text("Grid spacing", "os-dim"), Ui.Box("os-gap"), chooser);
            row.tooltip = Translations.T("Distance between height samples. 8 m suits most maps; 4 m is finer but limited to smaller maps; 16 m is lighter for very large ones.");
            return row;
        }

        VisualElement CellSizeChooser()
        {
            var options = MapCreation.CellSizes.Select(s => (s, s.ToString(CultureInfo.InvariantCulture) + " m")).ToList();
            VisualElement chooser = Ui.Segmented(options, () => m_CellSize, v =>
            {
                m_CellSize = v;
                m_Settings.LastCellSize = v;
            });
            var row = Ui.Box("os-row").With(Ui.Text("Terrain grid", "os-dim"), Ui.Box("os-gap"), chooser);
            row.tooltip = Translations.T("Distance between height samples. 8 m suits most maps; smaller is more detailed and uses more memory.");
            return row;
        }

        // ---------- A generated map ----------

        void BuildGenerated(VisualElement body)
        {
            body.Add(Ui.Text("An invented landscape of hills, valleys, rivers and coast, made from a seed. The same seed always makes the same map.", "os-note"));
            var width = new FloatField { value = m_GenWidth / 1000f };
            var length = new FloatField { value = m_GenLength / 1000f };
            var seed = new IntegerField { value = (int)m_Setup.Seed };
            m_Preview = new Image { scaleMode = ScaleMode.ScaleToFit };
            m_Preview.AddToClassList("os-preview");

            void QueuePreview()
            {
                m_PreviewUpdate?.Pause();
                m_PreviewUpdate = body.schedule.Execute(UpdatePreview).StartingIn(250);
            }

            width.RegisterValueChangedCallback(e => { m_GenWidth = Mathf.Clamp(e.newValue * 1000f, 1_000f, MapDefinition.MaxSide); QueuePreview(); });
            length.RegisterValueChangedCallback(e => { m_GenLength = Mathf.Clamp(e.newValue * 1000f, 1_000f, MapDefinition.MaxSide); QueuePreview(); });
            seed.RegisterValueChangedCallback(e => { m_Setup.Seed = (uint)e.newValue; QueuePreview(); });

            body.Add(Ui.Field("Width (km)", width));
            body.Add(Ui.Field("Length (km)", length));
            body.Add(Ui.Field("Seed", Ui.Box("os-row").With(seed, Ui.IconButton(IconKind.Dice, "Another seed", () =>
            {
                seed.value = UnityEngine.Random.Range(1, int.MaxValue);
            }))));
            seed.AddToClassList("os-grow");
            // The weather of one of the shipped stations; the map keeps it (map.json, and climate.json when saved to a folder).
            List<string> stations = Core.Sky.ClimateCatalog.StationNames.ToList();
            var climate = new DropdownField(stations, Math.Max(0, stations.IndexOf(m_GenClimate)));
            climate.RegisterValueChangedCallback(e => m_GenClimate = e.newValue);
            body.Add(Ui.Field("Climate", climate));
            body.Add(CellSizeChooser());
            body.Add(m_Preview);
            UpdatePreview();
        }

        void UpdatePreview()
        {
            if (m_Preview == null)
            {
                return;
            }

            if (m_Preview.image != null)
            {
                UnityEngine.Object.Destroy(m_Preview.image);
            }

            m_Preview.image = MapCreation.Preview(m_GenWidth, m_GenLength, m_Setup.Seed, 320);
        }

        // ---------- An existing map ----------

        void BuildExisting(VisualElement body)
        {
            List<MapListing> maps = MapCreation.ListExisting();
            maps.AddRange(MapCreation.ListPackaged()); // maps that came as packages (issue #574), after the player's own
            // The note has the column to itself (it used to share a row with the folder button and
            // push it out over the game options); the folder button sits under the list.
            body.Add(Ui.Text("Maps you made or downloaded before. The ground is kept as it was made; the grid is the map's own.", "os-note"));
            var list = new ScrollView(ScrollViewMode.Vertical);
            list.AddToClassList("os-map-list");
            body.Add(list);
            body.Add(Ui.Box("os-row", "os-map-list-actions").With(Ui.Button("Open the maps folder", () =>
            {
                Directory.CreateDirectory(MapStorage.DefaultMapsFolder);
                Application.OpenURL("file:///" + MapStorage.DefaultMapsFolder.Replace('\\', '/'));
            })));
            if (maps.Count == 0)
            {
                list.Add(Ui.Box("os-empty").With(Ui.Text("No maps yet. Build a real place or generate one; real places are kept here after their first download.")));
                return;
            }

            var items = new List<(VisualElement, MapListing)>();
            foreach (MapListing map in maps)
            {
                MapListing m = map;
                var item = Ui.Box("os-list-item");
                item.Add(new Icon(m.Definition.IsGeographic ? IconKind.Globe : IconKind.Mountain).Classes("os-lead-lg"));
                var text = Ui.Box("os-col", "os-grow");
                text.Add(Ui.Raw(m.Package == null ? m.Name : Translations.T("{0} (from {1})", m.Name, m.Package), "os-list-item-title"));
                string where = m.Definition.IsGeographic
                    ? $"{m.Definition.CentreLatitude.ToString("0.000", CultureInfo.InvariantCulture)}, {m.Definition.CentreLongitude.ToString("0.000", CultureInfo.InvariantCulture)}"
                    : Translations.T("generated");
                text.Add(Ui.Raw($"{DisplayUnits.Length(m.Definition.Width)} × {DisplayUnits.Length(m.Definition.Length)} · {Translations.T("grid {0} m", m.Definition.CellSize)} · {where} · {m.Modified:yyyy-MM-dd}", "os-note"));
                item.Add(text);
                item.RegisterCallback<ClickEvent>(_ =>
                {
                    m_SelectedMap = m;
                    foreach ((VisualElement e, MapListing l) in items) e.SetSelected(l == m);
                });
                items.Add((item, m));
                list.Add(item);
            }

            m_SelectedMap = maps[0];
            items[0].Item1.SetSelected(true);
        }

        // ---------- The rules ----------

        void BuildRules(VisualElement side)
        {
            if (!m_Editor)
            {
                BuildTutorialChoice(side);
            }

            side.Add(Ui.Text("GAME", "os-h3"));
            m_Scenarios = ScenarioCatalog.List();
            var scenarioPanel = Ui.Box("os-col");
            side.Add(Ui.Segmented(new List<(GameMode, string)> { (GameMode.Sandbox, "Sandbox"), (GameMode.Scenario, "Scenario") },
                () => m_Setup.Mode, v =>
                {
                    m_Setup.Mode = v;
                    if (v == GameMode.Scenario && SelectedScenario == null && m_Scenarios.Count > 0)
                    {
                        m_Setup.ScenarioId = m_Scenarios[0].FullId;
                    }

                    m_ModeChanged?.Invoke();
                }));
            side.Add(scenarioPanel);
            BuildScenarioList(scenarioPanel);

            side.Add(Ui.Text("TIME", "os-h3"));
            side.Add(Ui.Segmented(new List<(CalendarPace, string)>
                {
                    (CalendarPace.DayPerHour, "1 day per hour"),
                    (CalendarPace.WeekPerHour, "1 week per hour"),
                    (CalendarPace.MonthPerHour, "1 month per hour"),
                },
                () => m_Setup.Pace, v => m_Setup.Pace = v));
            side.Add(Ui.Text("How much calendar time passes in an hour of play. Cars and people always move at their real speed. You can change it during the game.", "os-note"));

            // Hidden until switched on from the console ("cheats on").
            var cheats = Ui.Box("os-col");
            side.Add(cheats);
            cheats.Add(Ui.Text("CHEATS", "os-h3"));
            foreach (Cheats cheat in new[] { Cheats.UnlimitedMoney, Cheats.UnlimitedResources, Cheats.TakeMunicipalityWithoutElection, Cheats.InstantConstruction, Cheats.GodModeDisasters, Cheats.GodModeGovernment, Cheats.AnyEraAssets })
            {
                Cheats c = cheat;
                var toggle = new Toggle { value = m_Setup.Has(c), text = GameFlow.CheatName(c) };
                toggle.RegisterValueChangedCallback(e => m_Setup.Cheats = e.newValue ? m_Setup.Cheats | c : m_Setup.Cheats & ~c);
                cheats.Add(toggle);
            }

            cheats.Add(Ui.Text("Chosen now, fixed for the game. Cheats turn off some achievements.", "os-note"));
            void ShowCheats() => cheats.SetShown(UserSettings.Current.ShowCheats);
            ShowCheats();
            UserSettings.CheatsVisibilityChanged += ShowCheats;
            cheats.RegisterCallback<DetachFromPanelEvent>(_ => UserSettings.CheatsVisibilityChanged -= ShowCheats);

            side.Add(Ui.Text("TRAFFIC SIDE", "os-h3"));
            AddSide(side, "Roads", () => m_Setup.TrafficSides.Road, v => m_Setup.TrafficSides.Road = v);
            AddSide(side, "Heavy rail", () => m_Setup.TrafficSides.HeavyRail, v => m_Setup.TrafficSides.HeavyRail = v);
            AddSide(side, "Light rail", () => m_Setup.TrafficSides.LightRail, v => m_Setup.TrafficSides.LightRail = v);
            AddSide(side, "Tram", () => m_Setup.TrafficSides.Tram, v => m_Setup.TrafficSides.Tram = v);
            AddSide(side, "Metro", () => m_Setup.TrafficSides.Metro, v => m_Setup.TrafficSides.Metro = v);

            side.Add(Ui.Text("DISASTERS", "os-h3"));
            var frequency = new Slider(0.1f, 5f) { value = m_Setup.DisasterFrequency };
            var frequencyLabel = Ui.Raw(string.Empty, "os-dim");
            frequencyLabel.AddToClassList("os-slider-value");
            void ShowFrequency() => frequencyLabel.text = $"×{m_Setup.DisasterFrequency:0.0}";
            frequency.RegisterValueChangedCallback(e => { m_Setup.DisasterFrequency = (float)Math.Round(e.newValue, 1); ShowFrequency(); });
            var frequencyRow = Ui.Field("How often", Ui.Box("os-row").With(frequency, frequencyLabel));
            frequency.AddToClassList("os-grow");
            ShowFrequency();
            side.Add(Ui.Segmented(new List<(DisasterSetting, string)> { (DisasterSetting.Off, "Off"), (DisasterSetting.On, "On") },
                () => m_Setup.Disasters, v => { m_Setup.Disasters = v; frequencyRow.SetShown(v == DisasterSetting.On); }));
            frequencyRow.SetShown(m_Setup.Disasters == DisasterSetting.On);
            side.Add(frequencyRow);
            side.Add(Ui.Text("1 is a realistic rate for the place; disasters that cannot happen there (a tsunami far from the sea) never do. God mode disasters can set any off by hand.", "os-note"));

            side.Add(Ui.Text("CLIMATE CHANGE", "os-h3"));
            side.Add(Ui.Segmented(new List<(bool, string)> { (false, "Off"), (true, "On") },
                () => m_Setup.ClimateChange, v => m_Setup.ClimateChange = v));
            side.Add(Ui.Text("When on, the climate warms over the decades: hotter, drier summers and heavier storms.", "os-note"));

            side.Add(Ui.Text("RULES", "os-h3"));
            List<(string id, string name)> rulesets = FindRulesets();
            if (!rulesets.Any(r => r.id == m_Setup.RulesetId))
            {
                m_Setup.RulesetId = string.Empty;
            }

            var rules = new List<(string, string)> { (string.Empty, Translations.T("Default ({0})", Rules.DefaultRulesetId)) };
            rules.AddRange(rulesets.Where(r => r.id != Rules.DefaultRulesetId).Select(r => (r.id, r.name)));
            var dropdown = new DropdownField(rules.Select(r => r.Item2).ToList(), Math.Max(0, rules.FindIndex(r => r.Item1 == m_Setup.RulesetId)))
            {
                name = "ruleset",
            };
            dropdown.RegisterValueChangedCallback(_ => m_Setup.RulesetId = rules[dropdown.index].Item1);
            side.Add(dropdown);
            var imposed = Ui.Raw(string.Empty, "os-note");
            side.Add(imposed);
            side.Add(Ui.Text("Country and local rules (election terms, taxes, land-use classes) are Lua rulesets from packages.", "os-note"));

            int community = (m_Setup.EnabledMods ?? new string[0]).Length;
            side.Add(Ui.Text("CONTENT", "os-h3"));
            side.Add(Ui.Raw(community == 0
                ? Translations.T("Only the game's own packages. Switch community packages on in Content.")
                : Translations.T("{0} community packages switched on (see Content).", community), "os-note"));
            // What will load, grouped by category as on the Content page's tabs.
            var contentRow = Ui.Box("os-row", "os-wrap-items");
            foreach ((ModCategory category, int count) in ContentByCategory(m_Setup.EnabledMods))
            {
                contentRow.Add(Ui.Raw($"{Translations.T(ModCategories.EnglishName(category))} {count}", "os-badge"));
            }

            side.Add(contentRow);

            side.Add(Ui.Text("START DATE", "os-h3"));
            long sandboxStart = m_Setup.StartCalendarMs;
            var year = new IntegerField { value = GameCalendar.ToDate(m_Setup.StartCalendarMs).Year };
            year.RegisterValueChangedCallback(e =>
            {
                if (m_Setup.Mode == GameMode.Sandbox)
                {
                    m_Setup.StartCalendarMs = sandboxStart = GameCalendar.ToMilliseconds(Mathf.Clamp(e.newValue, 1900, 2200), 1, 1, 6);
                }
            });
            side.Add(Ui.Field("Year", year));

            // A scenario sets its own ruleset, start date and money.
            m_ModeChanged = () =>
            {
                bool scenario = m_Setup.Mode == GameMode.Scenario;
                ScenarioInfo chosen = SelectedScenario;
                scenarioPanel.SetShown(scenario);
                dropdown.SetEnabled(!scenario);
                year.SetEnabled(!scenario);
                imposed.SetShown(scenario && chosen != null);
                if (scenario && chosen != null)
                {
                    imposed.text = Translations.T("Set by the scenario: {0}", chosen.RulesetId);
                    m_Setup.StartCalendarMs = chosen.StartCalendarMs ?? GameCalendar.DefaultStartMs;
                    m_Setup.StartMoneyCents = chosen.StartMoneyCents ?? -1;
                }
                else
                {
                    m_Setup.StartCalendarMs = sandboxStart;
                    m_Setup.StartMoneyCents = -1;
                }

                year.SetValueWithoutNotify(GameCalendar.ToDate(m_Setup.StartCalendarMs).Year);
                m_RefreshScenarioList?.Invoke();
            };
            m_ModeChanged();
        }

        List<ScenarioInfo> m_Scenarios = new List<ScenarioInfo>();
        Core.Tutorials.TutorialCatalog m_Tutorials = Core.Tutorials.TutorialCatalog.Empty;
        string m_TutorialId;

        /// <summary>The tutorial to play in the new city: none, or one of the installed packages' (docs/TUTORIALS.md).</summary>
        void BuildTutorialChoice(VisualElement side)
        {
            m_Tutorials = TutorialsPage.Installed(null);
            if (m_Tutorials.Count == 0)
            {
                m_TutorialId = null;
                return;
            }

            side.Add(Ui.Text("TUTORIAL", "os-h3"));
            var choices = new List<(string id, string name)> { (null, Translations.T("None")) };
            choices.AddRange(m_Tutorials.All.Select(t => (t.FullId, Translations.T(t.Name))));
            int chosen = Math.Max(0, choices.FindIndex(c => c.id == m_TutorialId));
            m_TutorialId = choices[chosen].id;
            var dropdown = new DropdownField(choices.Select(c => c.name).ToList(), chosen) { name = "tutorial" };
            dropdown.RegisterValueChangedCallback(_ => m_TutorialId = choices[dropdown.index].id);
            side.Add(dropdown);
            side.Add(Ui.Text("A guide that walks you through your first steps in the new city. The Tutorials page in the main menu shows how far you got.", "os-note"));
        }
        Action m_ModeChanged;
        Action m_RefreshScenarioList;

        ScenarioInfo SelectedScenario => m_Scenarios.FirstOrDefault(s => s.FullId == m_Setup.ScenarioId);

        /// <summary>Cards for the installed scenarios; the selected one shows its objectives.</summary>
        void BuildScenarioList(VisualElement panel)
        {
            if (m_Scenarios.Count == 0)
            {
                panel.Add(Ui.Text("No scenarios are installed yet. Scenarios come from packages, with a starting point and objectives.", "os-note"));
                return;
            }

            var cards = new List<(ScenarioInfo, VisualElement, VisualElement)>();
            foreach (ScenarioInfo info in m_Scenarios)
            {
                ScenarioInfo s = info;
                var card = Ui.Box("os-list-item", "os-col");
                card.AddToClassList("os-stretch");
                card.Add(Ui.Raw(s.Name, "os-list-item-title"));
                if (!string.IsNullOrEmpty(s.Description))
                {
                    card.Add(Ui.Raw(s.Description, "os-note"));
                }

                var facts = Ui.Box("os-row");
                facts.AddToClassList("os-wrap-items");
                if (s.StartCalendarMs.HasValue)
                {
                    facts.Add(Fact(IconKind.Calendar, GameDates.Day(s.StartCalendarMs.Value)));
                }

                if (s.StartMoneyCents.HasValue)
                {
                    facts.Add(Fact(IconKind.Money, DisplayUnits.Money(s.StartMoneyCents.Value / 100.0)));
                }

                facts.Add(Fact(IconKind.Politics, s.RulesetId));
                if (s.HasMap)
                {
                    facts.Add(Fact(s.HasCity ? IconKind.Building : IconKind.Mountain,
                        s.HasCity ? Translations.T("Own map and city") : Translations.T("Own map")));
                }
                card.Add(facts);

                var objectives = Ui.Box("os-col");
                foreach ((string text, bool optional) in s.Objectives)
                {
                    var row = Ui.Box("os-row");
                    row.Add(new Icon(optional ? IconKind.Info : IconKind.Notable).Classes("os-icon-sm", "os-lead"));
                    Label label = Ui.Raw(text, "os-note");
                    label.AddToClassList("os-shrink");
                    row.Add(label);
                    objectives.Add(row);
                }

                card.Add(objectives);
                card.RegisterCallback<ClickEvent>(_ =>
                {
                    m_Setup.ScenarioId = s.FullId;
                    m_ModeChanged?.Invoke();
                });
                cards.Add((s, card, objectives));
                panel.Add(card);
            }

            m_RefreshScenarioList = () =>
            {
                foreach ((ScenarioInfo s, VisualElement card, VisualElement objectives) in cards)
                {
                    bool selected = s.FullId == m_Setup.ScenarioId;
                    card.SetSelected(selected);
                    objectives.SetShown(selected);
                }
            };
        }

        static VisualElement Fact(IconKind icon, string text)
        {
            var fact = Ui.Box("os-row");
            fact.AddToClassList("os-fact");
            fact.Add(new Icon(icon).Classes("os-icon-sm", "os-lead-sm"));
            fact.Add(Ui.Raw(text, "os-small", "os-dim"));
            return fact;
        }

        static void AddSide(VisualElement parent, [Localised] string english, Func<TrafficSide> get, Action<TrafficSide> set)
        {
            parent.Add(Ui.Field(english, Ui.ToggleGroup(new List<(TrafficSide, string)> { (TrafficSide.Left, "Left"), (TrafficSide.Right, "Right") }, get, set)));
        }

        /// <summary>
        /// Packages a game started now would load (the game's own and the
        /// switched-on community ones, newest version each), counted per
        /// category in tab order.
        /// </summary>
        static List<(ModCategory Category, int Count)> ContentByCategory(string[] enabledMods)
        {
            var enabled = new HashSet<string>(enabledMods ?? new string[0]);
            List<ModPackage> installed = GameContent.FindInstalled(new List<string>());
            try
            {
                return ModCategories.Count(
                    installed.Where(p => p.Manifest.IsCore || enabled.Contains(p.Id)).GroupBy(p => p.Id)
                        .Select(g => g.OrderByDescending(p => p.Version).First()),
                    ModCategories.Of);
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
        }

        static List<(string id, string name)> FindRulesets()
        {
            var found = new List<(string, string)>();
            var errors = new List<string>();
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            try
            {
                SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
                foreach (Ruleset r in Ruleset.LoadAll(installed, clock, errors))
                {
                    found.Add((r.FullId, $"{r.Name} ({r.FullId})"));
                    r.Dispose();
                }
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }

            return found;
        }

        // ---------- Start ----------

        /// <summary>Presses Start, for scripted checks (the -osuistart switch).</summary>
        public void PressStart() => StartGame();

        void StartGame()
        {
            m_Error.text = string.Empty;
            m_Settings.LastSetup = m_Setup.Clone();
            m_Settings.Save();
            GameSetup setup = m_Setup.Clone();
            if (setup.Mode == GameMode.Scenario && SelectedScenario == null)
            {
                m_Error.text = Translations.T("Pick a scenario first.");
                return;
            }

            if (setup.Mode == GameMode.Sandbox)
            {
                setup.ScenarioId = string.Empty;
            }
            else if (m_Editor)
            {
                // The editor opens a scenario without starting it, so its ruleset comes from here.
                setup.RulesetId = SelectedScenario.RulesetId;
            }

            if (!m_Settings.ShowCheats)
            {
                // Hidden cheats are off, whatever was chosen while they were shown.
                setup.Cheats = Cheats.None;
            }

            setup.EnabledMods = m_Settings.LastSetup.EnabledMods ?? new string[0];
            // The import option is shown on the real-place tab only.
            if (m_Source != Source.RealPlace) setup.ImportExistingCity = false;

            if (setup.Mode == GameMode.Scenario && SelectedScenario.HasMap)
            {
                // The scenario brings its map (and maybe its city): GameFlow opens it, the tabs' choice is not used.
                setup.ImportExistingCity = false;
                Launch(setup, null, null);
                return;
            }

            try
            {
                switch (m_Source)
                {
                    case Source.RealPlace:
                        StartRealPlace(setup);
                        break;
                    case Source.Generated:
                    {
                        TerrainMap map = MapCreation.Generate(m_GenWidth, m_GenLength, m_CellSize, setup.Seed, m_GenClimate);
                        Launch(setup, map, Translations.T("Generated map {0}", setup.Seed));
                        break;
                    }

                    default:
                    {
                        if (m_SelectedMap == null)
                        {
                            m_Error.text = Translations.T("Pick a map first.");
                            return;
                        }

                        TerrainMap map = MapStorage.Load(m_SelectedMap.Folder, out string name);
                        Launch(setup, map, name, m_SelectedMap.Folder);
                        break;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                m_Error.text = Translations.T("Could not start: {0}", e.Message);
            }
        }

        void Launch(GameSetup setup, TerrainMap map, string name, string folder = null)
        {
            var errors = new List<string>();
            // The city's tutorial panel takes it when the city opens (never in the editor).
            Core.Tutorials.Tutorial tutorial = m_Editor ? null : m_Tutorials.Find(m_TutorialId);
            TutorialSession.Next = tutorial;
            if (!GameFlow.StartGame(setup, map, name, errors, folder, m_Editor))
            {
                TutorialSession.Next = null;
                m_Error.text = Translations.T("Could not start: {0}", string.Join(" ", errors));
            }
        }

        void StartRealPlace(GameSetup setup)
        {
            var job = new MapCreation.RealPlaceJob(m_PlaceName.value, m_Picker.AreaLatitude, m_Picker.AreaLongitude,
                m_Picker.AreaWidth, m_Picker.AreaLength,
                Core.Terrain.Import.GridSpacing.ForRealPlace(m_RealCellSize, m_Picker.AreaWidth, m_Picker.AreaLength),
                m_IncludeWater, m_IncludeLandUse);
            if (job.Done && job.Error == null)
            {
                Launch(setup, job.Open(out string name), name, job.OutputFolder);
                return;
            }

            VisualElement host = m_ModalHost();
            var backdrop = Ui.Box("os-modal-backdrop");
            var modal = Ui.Box("os-panel", "os-modal");
            modal.Add(Ui.Raw(Translations.T("Building {0}", job.Name), "os-h2"));
            modal.Add(Ui.Text("The first time a place is used, its elevation and water are downloaded and imported. This can take a few minutes for a large area; after that the map opens at once.", "os-note"));
            var progress = new ProgressBar { lowValue = 0f, highValue = 1f };
            progress.AddToClassList("os-build-progress");
            var message = Ui.Raw(Translations.T("Starting…"), "os-dim", "os-small");
            message.AddToClassList("os-wrap");
            var cancel = Ui.Button("Cancel", () => job.Cancel());
            modal.Add(progress);
            modal.Add(message);
            modal.Add(Ui.Box("os-footer").With(cancel));
            backdrop.Add(modal);
            host.Add(backdrop);

            IVisualElementScheduledItem poll = null;
            poll = backdrop.schedule.Execute(() =>
            {
                job.Pump(m => message.text = Translations.T(m));
                progress.value = job.Progress;
                progress.title = $"{job.Progress * 100f:0}%";
                if (!job.Done)
                {
                    return;
                }

                poll.Pause();
                backdrop.RemoveFromHierarchy();
                if (job.Cancelled)
                {
                    m_Error.text = Translations.T("Cancelled. What was already downloaded is kept for next time.");
                }
                else if (job.Error != null)
                {
                    Debug.LogException(job.Error);
                    m_Error.text = Translations.T("Could not build the map: {0}", job.Error.Message);
                }
                else
                {
                    Launch(setup, job.Open(out string name), name, job.OutputFolder);
                }
            }).Every(100);
        }
    }
}
