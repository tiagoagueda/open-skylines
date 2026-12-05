using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Scripting;
using OpenSquare.Simulation;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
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

        /// <summary>The tab the screen opens on (issue #641): a generated map starts at once, a real place downloads for minutes the first time.</summary>
        public const Source DefaultSource = Source.Generated;

        /// <summary>Each side of the generated map offered at first, in metres: small, so it opens quickly.</summary>
        public const float DefaultGeneratedSide = 8_000f;

        Source m_Source = DefaultSource;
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
        float m_GenWidth = DefaultGeneratedSide, m_GenLength = DefaultGeneratedSide;
        string m_GenClimate = Core.Sky.ClimateCatalog.StationNames[0];
        Image m_Preview;
        IVisualElementScheduledItem m_PreviewUpdate;
        readonly LatestJob<MapCreation.PreviewImage> m_PreviewJob = new LatestJob<MapCreation.PreviewImage>();
        Texture2D m_PreviewTexture;

        // What the screen reads from the installed packages, kept between visits until the package folders change (issue #813).
        static readonly PackageListingCache s_Listings = new PackageListingCache();
        string m_PackagesStamp;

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
        public NewGamePage(Func<VisualElement> modalHost, Source startSource = DefaultSource, string scenarioId = null, bool editor = false, string tutorialId = null)
        {
            m_TutorialId = editor ? null : tutorialId;
            m_ModalHost = modalHost;
            m_Editor = editor;
            m_Setup = (m_Settings.LastSetup ?? GameSetup.ForNewGame()).Clone();
            m_SandboxPace = m_Setup.Pace;
            m_SandboxSpeed = m_Setup.ConstructionSpeed;
            m_Setup.Mode = string.IsNullOrEmpty(scenarioId) ? GameMode.Sandbox : GameMode.Scenario;
            m_Setup.ScenarioId = scenarioId ?? string.Empty;
            m_Setup.Cheats = Cheats.None; // off by default on every visit, whatever the last game had (issue #616)
            m_Setup.CityName = string.Empty; // each game has its own (#626): see ShownCityName
            m_PackagesStamp = PackagesStamp();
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
            var left = new ScrollView(ScrollViewMode.Vertical);
            left.AddToClassList("os-column-main");
            left.AddToClassList("os-col");
            left.RegisterCallback<GeometryChangedEvent>(e => left.EnableInClassList("os-narrow-fields", e.newRect.width < 420f));
            columns.Add(left);

            // Right: the rules of the game.
            var right = new ScrollView(ScrollViewMode.Vertical);
            right.AddToClassList("os-column-side");
            right.AddToClassList("os-narrow-fields");
            BuildRules(right);
            columns.Add(right);

            m_Error = Ui.Raw(string.Empty, "os-error", "os-grow");
            m_Start = Ui.Button(editor ? "Open in the editor" : "Start", StartGame, "os-primary", "os-big");
            m_Start.name = "newgame.start"; // for scripted runs (-osuiscript)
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
            float unit = DisplayUnits.DistanceEntryMetres(); // km or miles, as chosen (#776)
            var width = new FloatField { value = (float)Math.Round(m_Settings.LastWidth / unit, 2) };
            var length = new FloatField { value = (float)Math.Round(m_Settings.LastLength / unit, 2) };
            width.AddToClassList("os-input-narrow");
            length.AddToClassList("os-input-narrow");
            options.Add(Ui.Raw(Translations.T("Width ({0})", DisplayUnits.DistanceSymbol()), "os-dim"));
            options.Add(width);
            options.Add(Ui.Box("os-gap"));
            options.Add(Ui.Raw(Translations.T("Length ({0})", DisplayUnits.DistanceSymbol()), "os-dim"));
            options.Add(length);
            body.Add(options);

            var dataRow = Ui.Box("os-row");
            dataRow.AddToClassList("os-wrap-items");
            var water = Ui.Checkbox("Rivers, lakes and the sea from OpenStreetMap", value: m_IncludeWater);
            water.RegisterValueChangedCallback(e => m_IncludeWater = e.newValue);
            var landUse = Ui.Checkbox("Land-use plan seeded from OpenStreetMap", value: m_IncludeLandUse);
            landUse.RegisterValueChangedCallback(e => m_IncludeLandUse = e.newValue);
            // Import the existing city (issue #151): off by default, remembered with the rest of the setup.
            var city = Ui.Checkbox("Import the existing city: streets, buildings and people", value: m_Setup.ImportExistingCity);
            city.RegisterValueChangedCallback(e => m_Setup.ImportExistingCity = e.newValue);
            city.tooltip = Translations.T("Starts with the place's streets and buildings from OpenStreetMap and its census population in their homes, mainly for scenarios. Off, a real place brings land and water only. A big city takes a while to import once the game opens; a panel shows how far it has got.");
            dataRow.Add(water);
            dataRow.Add(landUse);
            dataRow.Add(city);
            body.Add(dataRow);

            m_PlaceSummary = Ui.Raw(string.Empty, "os-note");
            body.Add(RealGridChooser(() => Summarise()));
            body.Add(Ui.Raw(Translations.T("Grid spacing: a finer grid gives finer terraforming, road grading, zoning and shores, but the map takes four times the disk space and build time for each halving. Elevation data has a sample about every {0}, so {1} adds smoothness, not real detail.",
                DisplayUnits.Height(30), DisplayUnits.Height(4)), "os-note"));
            body.Add(m_PlaceSummary);

            void Summarise()
            {
                m_Settings.LastLatitude = m_Picker.AreaLatitude;
                m_Settings.LastLongitude = m_Picker.AreaLongitude;
                m_Settings.LastWidth = m_Picker.AreaWidth;
                m_Settings.LastLength = m_Picker.AreaLength;
                width.SetValueWithoutNotify((float)Math.Round(m_Picker.AreaWidth / unit, 1));
                length.SetValueWithoutNotify((float)Math.Round(m_Picker.AreaLength / unit, 1));
                m_PlaceSummary.text = Translations.T("{0}, centred on {1}, {2}. Elevation from Copernicus GLO-30.",
                    m_Picker.Describe(),
                    m_Picker.AreaLatitude.ToString("0.0000", CultureInfo.InvariantCulture),
                    m_Picker.AreaLongitude.ToString("0.0000", CultureInfo.InvariantCulture));
                float cell = Core.Terrain.Import.GridSpacing.ForRealPlace(m_RealCellSize, m_Picker.AreaWidth, m_Picker.AreaLength);
                if (cell != m_RealCellSize)
                {
                    m_PlaceSummary.text += " " + Translations.T("Too large for a {0} grid; it will be built at {1}.", DisplayUnits.Height(m_RealCellSize), DisplayUnits.Height(cell));
                }

                m_PlaceSummary.text += " " + Translations.T("A {0} grid: {1} million height samples, about {2} MB on disk.", DisplayUnits.Height(cell),
                    (Core.Terrain.Import.GridSpacing.Samples(m_Picker.AreaWidth, m_Picker.AreaLength, cell) / 1e6).ToString("0.#", CultureInfo.InvariantCulture),
                    Core.Terrain.Import.GridSpacing.EstimatedMegabytes(m_Picker.AreaWidth, m_Picker.AreaLength, cell).ToString("0", CultureInfo.InvariantCulture));
            }

            m_Picker.AreaChanged += Summarise;
            width.RegisterValueChangedCallback(e => m_Picker.SetArea(m_Picker.AreaLatitude, m_Picker.AreaLongitude, e.newValue * unit, m_Picker.AreaLength, false));
            length.RegisterValueChangedCallback(e => m_Picker.SetArea(m_Picker.AreaLatitude, m_Picker.AreaLongitude, m_Picker.AreaWidth, e.newValue * unit, false));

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
            var options = Core.Terrain.Import.GridSpacing.RealPlaceChoices.Select(s => (s, DisplayUnits.Height(s))).ToList();
            VisualElement chooser = Ui.Segmented(options, () => m_RealCellSize, v =>
            {
                m_RealCellSize = v;
                m_Settings.LastCellSize = v;
                changed?.Invoke();
            });
            var row = Ui.Field("Grid spacing", chooser);
            row.tooltip = Translations.T("Distance between height samples. {0} suits most maps; {1} is finer but limited to smaller maps; {2} is lighter for very large ones.",
                DisplayUnits.Height(8), DisplayUnits.Height(4), DisplayUnits.Height(16));
            return row;
        }

        VisualElement CellSizeChooser()
        {
            var options = MapCreation.CellSizes.Select(s => (s, DisplayUnits.Height(s))).ToList();
            VisualElement chooser = Ui.Segmented(options, () => m_CellSize, v =>
            {
                m_CellSize = v;
                m_Settings.LastCellSize = v;
            });
            var row = Ui.Field("Terrain grid", chooser);
            row.tooltip = Translations.T("Distance between height samples. {0} suits most maps; smaller is more detailed and uses more memory.", DisplayUnits.Height(8));
            return row;
        }

        // ---------- A generated map ----------

        void BuildGenerated(VisualElement body)
        {
            body.Add(Ui.Text("An invented landscape of hills, valleys, rivers and coast, made from a seed. The same seed always makes the same map.", "os-note"));
            body.Add(Ui.Text("It opens at once, with a main road to the outside world. For a real place, open its tab; the first time, its data takes a few minutes to download.", "os-note"));
            float unit = DisplayUnits.DistanceEntryMetres(); // km or miles, as chosen (#776)
            var width = new FloatField { value = (float)Math.Round(m_GenWidth / unit, 2) };
            var length = new FloatField { value = (float)Math.Round(m_GenLength / unit, 2) };
            var seed = new IntegerField { value = (int)m_Setup.Seed };
            m_Preview = new Image { scaleMode = ScaleMode.ScaleToFit };
            m_Preview.AddToClassList("os-preview");

            void QueuePreview()
            {
                m_PreviewUpdate?.Pause();
                m_PreviewUpdate = body.schedule.Execute(UpdatePreview).StartingIn(250);
            }

            width.RegisterValueChangedCallback(e => { m_GenWidth = Mathf.Clamp(e.newValue * unit, 1_000f, MapDefinition.MaxSide); QueuePreview(); });
            length.RegisterValueChangedCallback(e => { m_GenLength = Mathf.Clamp(e.newValue * unit, 1_000f, MapDefinition.MaxSide); QueuePreview(); });
            seed.RegisterValueChangedCallback(e => { m_Setup.Seed = (uint)e.newValue; ShowCityName(); QueuePreview(); });
            BuildCityName(body);

            // As Ui.Field, with the unit in the label.
            VisualElement Size(string label, VisualElement field)
            {
                field.AddToClassList("os-grow");
                return Ui.Box("os-row", "os-field").With(Ui.Raw(label, "os-dim", "os-field-label"), field);
            }

            body.Add(Size(Translations.T("Width ({0})", DisplayUnits.DistanceSymbol()), width));
            body.Add(Size(Translations.T("Length ({0})", DisplayUnits.DistanceSymbol()), length));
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
            Image preview = m_Preview;
            preview.image = m_PreviewTexture; // the last one, until the new one is ready
            preview.schedule.Execute(() => TakePreview(preview)).Every(50);
            preview.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                // Leaving the tab or the page: the next visit computes it again.
                if (preview != m_Preview) return;
                m_PreviewJob.Cancel();
                DestroyPreview();
            });
            UpdatePreview();
        }

        /// <summary>Asks for the preview of the choices as they are, computed off the main thread (issue #815).</summary>
        void UpdatePreview()
        {
            float width = m_GenWidth, length = m_GenLength;
            uint seed = m_Setup.Seed;
            m_PreviewJob.Run(cancel => MapCreation.PreviewPixels(width, length, seed, 320, cancel));
        }

        void TakePreview(Image preview)
        {
            if (preview != m_Preview || !m_PreviewJob.TryTake(out MapCreation.PreviewImage image, out Exception error))
            {
                return;
            }

            if (error != null)
            {
                Debug.LogException(error);
                return;
            }

            DestroyPreview();
            m_PreviewTexture = MapCreation.PreviewTexture(image);
            preview.image = m_PreviewTexture;
        }

        void DestroyPreview()
        {
            if (m_PreviewTexture != null)
            {
                UnityEngine.Object.Destroy(m_PreviewTexture);
                m_PreviewTexture = null;
            }
        }

        // ---------- The city's name (issue #626) ----------

        /// <summary>Each ruleset's country, filled as the rulesets are listed (<see cref="FindRulesets"/>).</summary>
        static readonly Dictionary<string, string> s_RulesetCountries = new Dictionary<string, string>();

        TextField m_CityNameField;
        string m_TypedCityName;
        int m_NameRoll;

        void BuildCityName(VisualElement body)
        {
            var field = new TextField { maxLength = Core.Naming.CityNameCatalog.MaxChars };
            field.AddToClassList("os-grow");
            m_CityNameField = field;
            field.RegisterValueChangedCallback(e => m_TypedCityName = e.newValue);
            body.Add(Ui.Field("City name", Ui.Box("os-row").With(field, Ui.IconButton(IconKind.Dice, "Another name", () =>
            {
                m_TypedCityName = null;
                m_NameRoll++;
                ShowCityName();
            }))));
            ShowCityName();
        }

        /// <summary>Puts the name in the field again after the seed or the rules change; the player's own stays.</summary>
        void ShowCityName() => m_CityNameField?.SetValueWithoutNotify(ShownCityName());

        /// <summary>The player's own name, else one made from the seed in the style of the ruleset's country.</summary>
        string ShownCityName()
        {
            string typed = Core.Naming.CityNameCatalog.Clean(m_TypedCityName);
            if (typed.Length > 0) return typed;
            string ruleset = m_Setup.Mode == GameMode.Scenario && SelectedScenario != null ? SelectedScenario.RulesetId
                : string.IsNullOrEmpty(m_Setup.RulesetId) ? Rules.DefaultRulesetId : m_Setup.RulesetId;
            s_RulesetCountries.TryGetValue(ruleset ?? string.Empty, out string country);
            string[] enabled = m_Setup.EnabledMods ?? new string[0];
            Core.Naming.CityNameCatalog names = s_Listings.Get("city names:" + string.Join("\n", enabled), m_PackagesStamp, () => LoadCityNames(enabled));
            return names.Generate(country, m_Setup.Seed, m_NameRoll);
        }

        /// <summary>The name styles of the packages a game started now would load.</summary>
        static Core.Naming.CityNameCatalog LoadCityNames(string[] enabledMods)
        {
            var enabled = new HashSet<string>(enabledMods);
            List<ModPackage> installed = GameContent.FindInstalled(new List<string>());
            try
            {
                return Core.Naming.CityNameCatalog.Load(
                    installed.Where(p => p.Manifest.IsCore || enabled.Contains(p.Id)).GroupBy(p => p.Id)
                        .Select(g => g.OrderByDescending(p => p.Version).First())
                        .OrderBy(p => p.Manifest.IsCore ? 0 : 1).ThenBy(p => p.Id, StringComparer.Ordinal),
                    new List<string>());
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
        }

        // ---------- An existing map ----------

        void BuildExisting(VisualElement body)
        {
            List<MapListing> maps = MapCreation.ListExisting();
            maps.AddRange(PackagedMaps()); // maps that came as packages (issue #574), after the player's own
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
                text.Add(Ui.Raw($"{DisplayUnits.Length(m.Definition.Width)} × {DisplayUnits.Length(m.Definition.Length)} · {Translations.T("grid {0}", DisplayUnits.Height(m.Definition.CellSize))} · {where} · {m.Modified:yyyy-MM-dd}", "os-note"));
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

        // ---------- Cheats ----------

        // Puts the cheat switches back to the setup's after a mode card changed them.
        Action m_ShowCheats;

        /// <summary>
        /// The cheats (issue #616): off, with the list closed, until chosen;
        /// each is explained. Switching the section off drops them all.
        /// </summary>
        void BuildCheats(VisualElement side)
        {
            side.Add(Ui.Text("CHEATS", "os-h3"));
            var list = new VisualElement { name = "cheat-list" };
            list.AddToClassList("os-col");
            var toggles = new List<Toggle>();
            bool on = m_Setup.Cheats != Cheats.None;
            VisualElement onOff = Ui.Segmented(new List<(bool, string)> { (false, "Off"), (true, "On") },
                () => on, v =>
                {
                    on = v;
                    list.SetShown(v);
                    if (v) return;
                    m_Setup.Cheats = Cheats.None;
                    toggles.ForEach(t => t.SetValueWithoutNotify(false));
                });
            onOff.name = "cheats.onoff"; // for scripted runs (-osuiscript): #0 off, #1 on
            side.Add(onOff);
            side.Add(list);
            foreach (Cheats cheat in (Cheats[])Enum.GetValues(typeof(Cheats)))
            {
                if (cheat == Cheats.None) continue;
                Cheats c = cheat;
                var toggle = Ui.CheckboxRaw(GameFlow.CheatName(c), value: m_Setup.Has(c));
                toggle.name = "cheat." + c; // for scripted runs (-osuiscript)
                toggle.RegisterValueChangedCallback(e => m_Setup.Cheats = e.newValue ? m_Setup.Cheats | c : m_Setup.Cheats & ~c);
                toggles.Add(toggle);
                list.Add(toggle);
                list.Add(Ui.Raw(GameFlow.CheatExplanation(c), "os-note"));
            }

            list.SetShown(on);
            // The mode cards set cheats too (Creative).
            m_ShowCheats = () =>
            {
                on = m_Setup.Cheats != Cheats.None;
                (onOff.userData as Action)?.Invoke();
                list.SetShown(on);
                int i = 0;
                foreach (Cheats cheat in (Cheats[])Enum.GetValues(typeof(Cheats)))
                {
                    if (cheat != Cheats.None) toggles[i++].SetValueWithoutNotify(m_Setup.Has(cheat));
                }
            };
            side.Add(Ui.Text("Chosen now, fixed for the game. Cheats turn off some achievements.", "os-note"));
        }

        // ---------- The rules ----------

        void BuildRules(VisualElement side)
        {
            if (!m_Editor)
            {
                BuildTutorialChoice(side);
            }

            side.Add(Ui.Text("GAME", "os-h3"));
            m_Scenarios = s_Listings.Get("scenarios", m_PackagesStamp, () => ScenarioCatalog.List());
            var scenarioPanel = Ui.Box("os-col");
            BuildModeCards(side);
            side.Add(scenarioPanel);
            BuildScenarioList(scenarioPanel);

            // The preset stays in sight; the editor's author builds free, so has none.
            if (!m_Editor)
            {
                BuildDifficultyChoice(side);
            }

            // Everything else folds away (issue #644).
            var advanced = new Foldout { text = Translations.T("Advanced settings"), value = false, name = "advanced" };
            side.Add(advanced);
            side = advanced;

            if (!m_Editor)
            {
                side.Add(Ui.Text("DIFFICULTY SLIDERS", "os-h3"));
                VisualElement money = AddPercentSlider(side, "Start money", "difficulty-money",
                    Difficulty.MinStartMoney, Difficulty.MaxStartMoney, Difficulty.StartMoneyStep,
                    () => m_Setup.StartMoneyPercent, v => m_Setup.StartMoneyPercent = v);
                m_StartMoneyRow = money;
                AddPercentSlider(side, "Demand", "difficulty-demand", Difficulty.MinDemand, Difficulty.MaxDemand, Difficulty.DemandStep,
                    () => m_Setup.DemandPercent, v => m_Setup.DemandPercent = v);
                AddPercentSlider(side, "Upkeep", "difficulty-upkeep", Difficulty.MinUpkeep, Difficulty.MaxUpkeep, Difficulty.UpkeepStep,
                    () => m_Setup.UpkeepPercent, v => m_Setup.UpkeepPercent = v);
                side.Add(Ui.Text("100 % is what the rules say. Start money: the sum the city begins with (a scenario that sets one keeps it). Demand: how many want to move in and how much space firms look for. Upkeep: the municipality's monthly running costs. Fixed for the game.", "os-note"));
            }

            side.Add(Ui.Text("TIME", "os-h3"));
            VisualElement pace = Ui.Segmented(new List<(CalendarPace, string)>
                {
                    (CalendarPace.DayPerHour, "1 day per hour"),
                    (CalendarPace.WeekPerHour, "1 week per hour"),
                    (CalendarPace.MonthPerHour, "1 month per hour"),
                    (CalendarPace.QuarterPerHour, "1 quarter per hour"),
                },
                () => m_Setup.Pace, v => { m_Setup.Pace = m_SandboxPace = v; m_ShowPace?.Invoke(); });
            // Named for scripted runs (#619): newgame.pace.day, .week, .month and .quarter.
            string[] paceNames = { "day", "week", "month", "quarter" };
            int paceIndex = 0;
            foreach (VisualElement b in pace.Children())
            {
                if (paceIndex < paceNames.Length) b.name = "newgame.pace." + paceNames[paceIndex++];
            }

            side.Add(pace);
            // What the chosen pace means in play terms (#634, #713), shown again when the pace or a scenario changes it.
            Label paceMeaning = Ui.Raw(string.Empty, "os-note");
            side.Add(paceMeaning);
            m_ShowPace = () => paceMeaning.text = GameFlow.PaceMeaning(m_Setup.Pace, m_Setup.ConstructionSpeed);
            m_ShowPace();
            side.Add(Ui.Text("You can change it during the game: F6, or the clock button on the top bar.", "os-note"));

            side.Add(Ui.Text("CONSTRUCTION SPEED", "os-h3"));
            VisualElement construction = Ui.Segmented(new List<(ConstructionSpeed, string)>
                {
                    (ConstructionSpeed.Realistic, "Realistic"),
                    (ConstructionSpeed.Brisk, "Brisk"),
                    (ConstructionSpeed.Fast, "Fast"),
                },
                () => m_Setup.ConstructionSpeed, v => { m_Setup.ConstructionSpeed = m_SandboxSpeed = v; m_ShowPace?.Invoke(); m_ShowDifficulty?.Invoke(); });
            side.Add(construction);
            side.Add(Ui.Text("How long building permits and works take. Realistic: a house takes months. Brisk: a fifth of that. Fast: a house takes a few days. You can change it during the game from the pause menu.", "os-note"));

            BuildCheats(side);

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
            frequency.RegisterValueChangedCallback(e => { m_Setup.DisasterFrequency = (float)Math.Round(e.newValue, 1); ShowFrequency(); m_ShowDifficulty?.Invoke(); });
            var frequencyRow = Ui.Field("How often", Ui.Box("os-row").With(frequency, frequencyLabel));
            frequency.AddToClassList("os-grow");
            ShowFrequency();
            VisualElement disasters = Ui.Segmented(new List<(DisasterSetting, string)> { (DisasterSetting.Off, "Off"), (DisasterSetting.On, "On") },
                () => m_Setup.Disasters, v => { m_Setup.Disasters = v; frequencyRow.SetShown(v == DisasterSetting.On); m_ShowDifficulty?.Invoke(); });
            side.Add(disasters);
            m_RefreshDifficultyControls += () =>
            {
                (disasters.userData as Action)?.Invoke();
                frequency.SetValueWithoutNotify(m_Setup.DisasterFrequency);
                ShowFrequency();
                frequencyRow.SetShown(m_Setup.Disasters == DisasterSetting.On);
            };
            frequencyRow.SetShown(m_Setup.Disasters == DisasterSetting.On);
            side.Add(frequencyRow);
            // Which kinds happen, and how often (#765); kept folded.
            var kinds = new Foldout { text = Translations.T("Which kinds"), value = false, name = "disaster-kinds" };
            kinds.Add(CityOptionsHud.KindRows(() => m_Setup.DisasterKinds,
                (id, percent) => m_Setup.DisasterKinds = Core.Disasters.DisasterChoices.With(m_Setup.DisasterKinds, id, percent), out _));
            side.Add(kinds);
            side.Add(Ui.Text("1 is a realistic rate for the place; disasters that cannot happen there (a tsunami far from the sea) never do. God mode disasters can set any off by hand.", "os-note"));

            side.Add(Ui.Text("CLIMATE CHANGE", "os-h3"));
            side.Add(Ui.Segmented(new List<(bool, string)> { (false, "Off"), (true, "On") },
                () => m_Setup.ClimateChange, v => m_Setup.ClimateChange = v));
            side.Add(Ui.Text("When on, the climate warms over the decades: hotter, drier summers and heavier storms.", "os-note"));

            side.Add(Ui.Text("RULES", "os-h3"));
            List<(string id, string name)> rulesets = s_Listings.Get("rulesets", m_PackagesStamp, FindRulesets);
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
            dropdown.RegisterValueChangedCallback(_ => { m_Setup.RulesetId = rules[dropdown.index].Item1; ShowCityName(); });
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
            string[] enabledMods = m_Setup.EnabledMods;
            foreach ((ModCategory category, int count) in s_Listings.Get("content:" + string.Join("\n", enabledMods ?? new string[0]),
                m_PackagesStamp, () => ContentByCategory(enabledMods)))
            {
                contentRow.Add(Ui.Raw($"{Translations.T(ModCategories.EnglishName(category))} {count}", "os-badge"));
            }

            side.Add(contentRow);

            side.Add(Ui.Text("START DATE", "os-h3"));
            long sandboxStart = m_Setup.StartCalendarMs;
            var year = new IntegerField { value = GameCalendar.ToDate(m_Setup.StartCalendarMs).Year, name = "newgame.year" }; // named for scripted runs (#619)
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
                // A scenario may set its pace and construction speed too (#653); otherwise the player's choice stands.
                CalendarPace? setPace = scenario ? chosen?.Pace : null;
                ConstructionSpeed? setSpeed = scenario ? chosen?.ConstructionSpeed : null;
                m_Setup.Pace = setPace ?? m_SandboxPace;
                m_Setup.ConstructionSpeed = setSpeed ?? m_SandboxSpeed;
                pace.SetEnabled(setPace == null);
                construction.SetEnabled(setSpeed == null);
                (pace.userData as Action)?.Invoke();
                m_ShowPace?.Invoke();
                (construction.userData as Action)?.Invoke();
                m_StartMoneyRow?.SetEnabled(!(scenario && chosen?.StartMoneyCents != null));
                m_ShowDifficulty?.Invoke();
                m_RefreshScenarioList?.Invoke();
                ShowCityName(); // a scenario's ruleset names in its own country's style
            };
            m_ModeChanged();
        }

        // ---------- The mode cards (issue #644) ----------

        readonly List<(NewGameCard, VisualElement)> m_Cards = new List<(NewGameCard, VisualElement)>();

        /// <summary>The mode card chosen.</summary>
        public NewGameCard Card { get; private set; }

        void BuildModeCards(VisualElement side)
        {
            Card = m_Setup.Mode == GameMode.Scenario ? NewGameCard.Scenario : NewGameCard.Sandbox;
            // The editor makes a new scenario (Sandbox) or edits an installed one.
            if (!m_Editor) AddModeCard(side, NewGameCard.Creative, "Creative", "Build freely: unlimited money and resources, instant construction and every asset at any date.");
            AddModeCard(side, NewGameCard.Sandbox, "Sandbox", "Everything open and no objectives, on a budget.");
            if (!m_Editor) AddModeCard(side, NewGameCard.Career, "Career", "Not available yet: services and transport that open as the city grows.");
            AddModeCard(side, NewGameCard.Scenario, "Scenario", "A starting point with objectives, from a package.");
            ShowCards();
        }

        void AddModeCard(VisualElement side, NewGameCard card, [Localised] string englishTitle, [Localised] string englishLine)
        {
            var box = Ui.Box("os-list-item", "os-col", "os-mode-card");
            box.AddToClassList("os-stretch");
            box.name = "mode-" + card.ToString().ToLowerInvariant();
            box.Add(Ui.Text(englishTitle, "os-list-item-title"));
            box.Add(Ui.Text(englishLine, "os-note"));
            box.SetEnabled(NewGameCards.IsAvailable(card));
            box.RegisterCallback<ClickEvent>(_ => ChooseCard(card));
            m_Cards.Add((card, box));
            side.Add(box);
        }

        /// <summary>Chooses a mode card, as a click on it does.</summary>
        public void ChooseCard(NewGameCard card)
        {
            NewGameCard chosen = NewGameCards.Choose(m_Setup, Card, card);
            if (chosen == Card) return;
            Card = chosen;
            if (chosen == NewGameCard.Scenario && SelectedScenario == null && m_Scenarios.Count > 0)
            {
                m_Setup.ScenarioId = m_Scenarios[0].FullId;
            }

            ShowCards();
            m_ShowCheats?.Invoke();
            m_ModeChanged?.Invoke();
        }

        void ShowCards()
        {
            foreach ((NewGameCard card, VisualElement box) in m_Cards) box.SetSelected(card == Card);
        }

        // ---------- The difficulty (issue #645) ----------

        // Writes the preset and its figures under the preset buttons.
        Action m_ShowDifficulty;

        // Puts the sliders and switches back to the setup's values after a preset.
        Action m_RefreshDifficultyControls;

        VisualElement m_StartMoneyRow;

        void BuildDifficultyChoice(VisualElement side)
        {
            side.Add(Ui.Text("DIFFICULTY", "os-h3"));
            VisualElement presets = Ui.Segmented(new List<(DifficultyPreset, string)>
                {
                    (DifficultyPreset.Relaxed, "Relaxed"),
                    (DifficultyPreset.Standard, "Standard"),
                    (DifficultyPreset.Hard, "Hard"),
                },
                () => Difficulty.Of(m_Setup), ChooseDifficulty);
            presets.name = "difficulty";
            side.Add(presets);
            Label meaning = Ui.Raw(string.Empty, "os-note");
            meaning.name = "difficulty-meaning";
            side.Add(meaning);
            m_ShowDifficulty = () =>
            {
                (presets.userData as Action)?.Invoke();
                meaning.text = DifficultyMeaning(m_Setup);
            };
            m_ShowDifficulty();
        }

        /// <summary>Sets a preset's values, as its button does.</summary>
        public void ChooseDifficulty(DifficultyPreset preset)
        {
            Difficulty.Apply(m_Setup, preset);
            m_SandboxSpeed = m_Setup.ConstructionSpeed;
            m_RefreshDifficultyControls?.Invoke();
            m_ModeChanged?.Invoke(); // a scenario's own construction speed still wins
        }

        /// <summary>The difficulty's figures in words.</summary>
        static string DifficultyMeaning(GameSetup setup)
        {
            string disasters = setup.Disasters == DisasterSetting.On
                ? Translations.T("disasters ×{0}", setup.DisasterFrequency.ToString("0.0", CultureInfo.InvariantCulture))
                : Translations.T("no disasters");
            string figures = Translations.T("Start money {0} %, demand {1} %, upkeep {2} %, construction: {3}, {4}.",
                setup.StartMoneyPercent, setup.DemandPercent, setup.UpkeepPercent,
                GameFlow.ConstructionSpeedName(setup.ConstructionSpeed), disasters);
            return Difficulty.Of(setup) == DifficultyPreset.Custom ? Translations.T("Your own settings.") + " " + figures : figures;
        }

        /// <summary>A labelled percentage slider that moves in steps; it follows the presets. Returns its row.</summary>
        VisualElement AddPercentSlider(VisualElement parent, [Localised] string english, string name, int min, int max, int step,
            Func<int> get, Action<int> set)
        {
            var slider = new SliderInt(min, max) { name = name };
            slider.AddToClassList("os-grow");
            var value = Ui.Raw(string.Empty, "os-dim");
            value.AddToClassList("os-slider-value");
            void Show()
            {
                slider.SetValueWithoutNotify(get());
                value.text = get() + " %";
            }

            slider.RegisterValueChangedCallback(e =>
            {
                set(Difficulty.Snap(e.newValue, min, max, step));
                Show();
                m_ShowDifficulty?.Invoke();
            });
            Show();
            m_RefreshDifficultyControls += Show;
            VisualElement row = Ui.Field(english, Ui.Box("os-row").With(slider, value));
            parent.Add(row);
            return row;
        }

        // ---------- The quick start (issue #636) ----------

        /// <summary>The tutorial the quick start plays; the first installed one when it is not there.</summary>
        public const string QuickStartTutorial = "core.tutorials/first-town";

        /// <summary>
        /// One click to a first city: a small generated map with its road to
        /// the outside, a planned starter area and the tutorial on
        /// (<see cref="GameSetup.QuickStart"/>). The player's remembered
        /// new-game choices are not changed. Returns false with reasons.
        /// </summary>
        public static bool QuickStart(List<string> errors)
        {
            TerrainMap map = null;
            try
            {
                GameSetup setup = GameSetup.QuickStart(UserSettings.Current.LastSetup);
                string stamp = PackagesStamp();
                // Listing the rulesets also finds each one's country, for the city's name.
                List<(string id, string name)> rulesets = s_Listings.Get("rulesets", stamp, FindRulesets);
                if (!rulesets.Any(r => r.id == setup.RulesetId)) setup.RulesetId = string.Empty;
                s_RulesetCountries.TryGetValue(string.IsNullOrEmpty(setup.RulesetId) ? Rules.DefaultRulesetId : setup.RulesetId, out string country);
                setup.CityName = s_Listings.Get("city names:" + string.Join("\n", setup.EnabledMods), stamp, () => LoadCityNames(setup.EnabledMods))
                    .Generate(country, setup.Seed, 0);

                map = MapCreation.Generate(DefaultGeneratedSide, DefaultGeneratedSide, 8f, setup.Seed, Core.Sky.ClimateCatalog.StationNames[0]);
                Core.Tutorials.TutorialCatalog tutorials = s_Listings.Get("tutorials", stamp, () => TutorialsPage.Installed(null));
                TutorialSession.Next = tutorials.Find(QuickStartTutorial) ?? tutorials.All.FirstOrDefault();
                if (GameFlow.StartGame(setup, map, Translations.T("Generated map {0}", setup.Seed), errors)) return true;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                errors.Add(e.Message);
                map?.Dispose();
            }

            TutorialSession.Next = null;
            return false;
        }

        List<ScenarioInfo> m_Scenarios = new List<ScenarioInfo>();

        // Writes what the chosen pace means under the pace buttons.
        Action m_ShowPace;

        // The player's own pace and construction speed, kept while a scenario sets others.
        CalendarPace m_SandboxPace;
        ConstructionSpeed m_SandboxSpeed;
        Core.Tutorials.TutorialCatalog m_Tutorials = Core.Tutorials.TutorialCatalog.Empty;
        string m_TutorialId;

        /// <summary>The tutorial to play in the new city: none, or one of the installed packages' (docs/TUTORIALS.md).</summary>
        void BuildTutorialChoice(VisualElement side)
        {
            m_Tutorials = s_Listings.Get("tutorials", m_PackagesStamp, () => TutorialsPage.Installed(null));
            if (m_Tutorials.Count == 0)
            {
                m_TutorialId = null;
                return;
            }

            side.Add(Ui.Text("TUTORIAL", "os-h3"));
            var choices = new List<(string id, string name)> { (null, Translations.T("None")) };
            choices.AddRange(m_Tutorials.All.Select(t => (t.FullId, Translations.TP(t.PackageId, t.Name))));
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
                card.Add(Ui.Raw(Translations.TP(s.PackageId, s.Name), "os-list-item-title")); // its own translations first (#821)
                if (!string.IsNullOrEmpty(s.Description))
                {
                    card.Add(Ui.Raw(Translations.TP(s.PackageId, s.Description), "os-note"));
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
                if (s.Pace.HasValue)
                {
                    facts.Add(Fact(IconKind.Pace, GameFlow.PaceName(s.Pace.Value)));
                }

                if (s.ConstructionSpeed.HasValue)
                {
                    facts.Add(Fact(IconKind.Building, Translations.T("Construction: {0}", GameFlow.ConstructionSpeedName(s.ConstructionSpeed.Value))));
                }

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
                    Label label = Ui.Raw(Translations.TP(s.PackageId, text), "os-note");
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

        static string PackagesStamp() => PackageListingCache.FolderStamp(ModPaths.BasePackagesFolder, ModPaths.UserModsFolder);

        /// <summary>The packages' maps, read again when the package folders changed or an unpacked map is gone.</summary>
        List<MapListing> PackagedMaps()
        {
            m_PackagesStamp = PackagesStamp();
            List<MapListing> maps = s_Listings.Get("maps", m_PackagesStamp, MapCreation.ListPackaged);
            if (maps.Any(m => !Directory.Exists(m.Folder)))
            {
                s_Listings.Clear();
                maps = s_Listings.Get("maps", m_PackagesStamp, MapCreation.ListPackaged);
            }

            return maps;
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
                    s_RulesetCountries[r.FullId] = r.Country;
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
            m_Settings.LastSetup.Pace = m_SandboxPace; // a scenario's own are not the player's choice
            m_Settings.LastSetup.ConstructionSpeed = m_SandboxSpeed;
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

            // The editor's author works at the rules' own figures, whatever the last game's difficulty (#645).
            if (m_Editor) setup.StartMoneyPercent = setup.DemandPercent = setup.UpkeepPercent = Difficulty.Usual;

            setup.EnabledMods = m_Settings.LastSetup.EnabledMods ?? new string[0];
            // The import option is shown on the real-place tab only.
            if (m_Source != Source.RealPlace) setup.ImportExistingCity = false;
            // A generated map's city has the name in the field (#626); a real or existing map's goes by the map's.
            setup.CityName = m_Source == Source.Generated ? ShownCityName() : string.Empty;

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
            modal.Add(LoadingTipsHud.WhileBuilding(setup)); // tips about the choices while waiting (#646)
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
