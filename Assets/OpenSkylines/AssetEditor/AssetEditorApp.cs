using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.AssetEditor
{
    /// <summary>
    /// The standalone asset editor: import a glTF model, check it is true to
    /// scale, describe it (type, zones, capacity, basements, underground
    /// footprint; a vehicle's [vehicle] tables; a landmark's real-world
    /// location; the package's dependencies and conflicts), preview it, and pack it as a .osmod package. It runs in
    /// its own scene (<see cref="SceneName"/>) and its own player build; see
    /// docs/ASSETS.md. All the rules it applies live in Core/Assets, which
    /// the game uses too.
    /// </summary>
    public sealed class AssetEditorApp : MonoBehaviour
    {
        public const string SceneName = "AssetEditor";
        /// <summary>The game's product name, to find its Mods folder from the editor's build.</summary>
        public const string GameProductName = "OpenSkylines";

        static readonly string[] ModelExtensions = { ".glb", ".gltf" };

        static readonly (BuildingType type, IconKind icon, string name)[] Types =
        {
            (BuildingType.Residential, IconKind.Home, Translations.Mark("Residential")),
            (BuildingType.Commercial, IconKind.Shop, Translations.Mark("Commercial")),
            (BuildingType.Office, IconKind.Building, Translations.Mark("Offices")),
            (BuildingType.Industrial, IconKind.Pollution, Translations.Mark("Industrial")),
            (BuildingType.Agricultural, IconKind.Tractor, Translations.Mark("Farm")),
            (BuildingType.Service, IconKind.Hospital, Translations.Mark("Public service")),
            (BuildingType.Transport, IconKind.Train, Translations.Mark("Transport")),
            (BuildingType.Utility, IconKind.Utilities, Translations.Mark("Utility")),
            (BuildingType.Landmark, IconKind.Politics, Translations.Mark("Landmark")),
            (BuildingType.Prop, IconKind.Trees, Translations.Mark("Street furniture and trees")),
            (BuildingType.Vehicle, IconKind.Train, Translations.Mark("Vehicle")),
        };

        static readonly (string zone, IconKind icon, string name)[] Zones =
        {
            ("residential", IconKind.Home, Translations.Mark("Residential zone")),
            ("commercial", IconKind.Shop, Translations.Mark("Commercial zone")),
            ("industrial", IconKind.Pollution, Translations.Mark("Industrial zone")),
            ("mixed", IconKind.Zoning, Translations.Mark("Mixed-use zone")),
            ("agricultural", IconKind.Tractor, Translations.Mark("Agricultural zone")),
            ("natural", IconKind.Environment, Translations.Mark("Natural zone")),
            ("protected", IconKind.Notable, Translations.Mark("Protected (heritage) zone")),
        };

        VisualElement m_Root;
        AssetPreview m_Preview;
        FileBrowser m_Browser;
        VisualElement m_PackagePanel;
        VisualElement m_AssetPanel;
        VisualElement m_ChecksList;
        Label m_ChecksSummary;
        Label m_Title;
        Label m_Status;
        Label m_WidthLabel, m_DepthLabel, m_HeightLabel;
        VisualElement m_AskBackdrop;
        readonly List<Button> m_NeedsPackage = new List<Button>();
        readonly List<Button> m_NeedsAsset = new List<Button>();
        Button m_Install;

        string m_Folder;
        ModManifestDraft m_Manifest;
        readonly List<AssetDefinition> m_Assets = new List<AssetDefinition>();
        /// <summary>Folder name each asset was loaded from, to rename the folder when its id changes.</summary>
        readonly Dictionary<AssetDefinition, string> m_SavedIds = new Dictionary<AssetDefinition, string>();
        AssetDefinition m_Asset;
        GltfInfo m_Model;
        readonly List<string> m_Missing = new List<string>();
        bool m_Dirty;
        string m_LastPacked;

        /// <summary>
        /// Where new packages are made: Documents/OpenSkylines Assets, with
        /// Documents found per system (<see cref="AssetEditorPlatform.DocumentsFolder()"/>;
        /// on Linux the XDG documents folder, not the home folder).
        /// </summary>
        public static string Workspace => Path.Combine(AssetEditorPlatform.DocumentsFolder(), "OpenSkylines Assets");
        public static string PackedFolder => Path.Combine(Workspace, "Packed");

        /// <summary>The game's community Mods folder (see ModPaths.UserModsFolder), found from this build's data folder.</summary>
        public static string GameModsFolder =>
            Path.Combine(AssetEditorPlatform.GameDataFolder(Application.persistentDataPath, Application.productName, GameProductName), "Mods");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallIn(SceneManager.GetActiveScene());
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallIn(scene);

        static void InstallIn(Scene scene)
        {
            if (scene.name == SceneName && FindAnyObjectByType<AssetEditorApp>() == null)
            {
                new GameObject("Asset Editor").AddComponent<AssetEditorApp>();
            }
        }

        void Awake()
        {
            m_Preview = gameObject.AddComponent<AssetPreview>();
            m_Root = Ui.CreateDocument(gameObject);
            StyleSheet style = Resources.Load<StyleSheet>("OpenSkylinesAssetEditor/AssetEditor");
            if (style != null)
            {
                m_Root.styleSheets.Add(style);
            }

            Build();
            Tooltips.Enable(m_Root);
            m_Preview.PointerOverUi = p => Ui.IsPointerOver(m_Root, p) || m_Browser.IsOpen || m_AskBackdrop.ClassListContains("os-hidden") == false;
            m_Preview.TextInputActive = () => ToolCoordinator.TextInputActive;
            Refresh();
        }

        void Start()
        {
            string folder = Arg("-osassetfolder");
            if (folder != null)
            {
                OpenPackage(folder);
            }

            string import = Arg("-osassetimport");
            if (import != null && m_Folder != null)
            {
                ImportModel(import, newAsset: true);
            }

            if (Has("-osassetunderground"))
            {
                m_Preview.ShowUnderground = true;
            }

            string pack = Arg("-osassetpack");
            if (pack != null)
            {
                StartCoroutine(PackAndQuit(pack));
                return;
            }

            string shot = Arg("-osassetshot");
            if (shot != null)
            {
                StartCoroutine(Screenshot(shot));
            }
        }

        /// <summary>Packs from the command line once the preview model has loaded, so the thumbnail shows it.</summary>
        System.Collections.IEnumerator PackAndQuit(string outputFolder)
        {
            float until = Time.realtimeSinceStartup + 20;
            yield return null;
            while (m_Preview.IsLoading && Time.realtimeSinceStartup < until) yield return null;
            yield return new WaitForEndOfFrame();
            bool ok = Pack(outputFolder);
            Application.Quit(ok ? 0 : 1);
        }

        System.Collections.IEnumerator Screenshot(string path)
        {
            // Let the model load and the UI lay out.
            float until = Time.realtimeSinceStartup + 20;
            while (m_Preview.IsLoading && Time.realtimeSinceStartup < until) yield return null;
            m_Preview.Frame();
            yield return new WaitForSecondsRealtime(3f);
            yield return new WaitForEndOfFrame();
            var texture = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
            texture.Apply();
            File.WriteAllBytes(Path.GetFullPath(path), texture.EncodeToPNG());
            Destroy(texture);
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }

        static bool Has(string flag) => Array.IndexOf(Environment.GetCommandLineArgs(), flag) >= 0;

        static string Arg(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, flag);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        // ---------- Layout ----------

        void Build()
        {
            var top = Ui.Box("os-panel", "ae-top");
            top.Add(Ui.IconButton(IconKind.PackageNew, "New package", AskNewPackage));
            top.Add(Ui.IconButton(IconKind.FolderOpen, "Open a package folder", () =>
                m_Browser.PickFolder(T("Open a package folder"), m_Folder ?? Workspace, OpenPackage)));
            top.Add(Sep());
            m_NeedsPackage.Add(Add(top, Ui.IconButton(IconKind.AssetImport, "Import a glTF model as a new asset (.glb or .gltf)", () =>
                m_Browser.PickFile(T("Import a glTF model"), Workspace, ModelExtensions, p => ImportModel(p, newAsset: true)))));
            m_NeedsPackage.Add(Add(top, Ui.IconButton(IconKind.Save, "Save (Ctrl+S)", () => Save())));
            m_NeedsPackage.Add(Add(top, Ui.IconButton(IconKind.Package, "Check and pack as .osmod", () => Pack(PackedFolder))));
            m_Install = Ui.IconButton(IconKind.Play, "Copy the packed .osmod into the game's content folder", InstallInGame);
            top.Add(m_Install);
            top.Add(Sep());
            m_Title = Ui.Raw(string.Empty, "ae-title", "os-grow");
            top.Add(m_Title);
            top.Add(Toggle(IconKind.Grid, "Metre grid", () => m_Preview.ShowGrid, v => m_Preview.ShowGrid = v));
            top.Add(Toggle(IconKind.Person, "A 1.75 m person, for scale", () => m_Preview.ShowPerson, v => m_Preview.ShowPerson = v));
            top.Add(Toggle(IconKind.Layers, "Underground view: basements and footprint", () => m_Preview.ShowUnderground, v => m_Preview.ShowUnderground = v));
            top.Add(Ui.IconButton(IconKind.ResetView, "Frame the model (F)", () => m_Preview.Frame()));
            m_Root.Add(top);

            m_PackagePanel = Ui.Box("os-panel", "ae-side", "ae-left");
            m_Root.Add(m_PackagePanel);
            m_AssetPanel = Ui.Box("os-panel", "ae-side", "ae-right");
            m_Root.Add(m_AssetPanel);

            var checks = Ui.Box("os-panel", "ae-checks");
            var header = Ui.Box("os-row");
            header.Add(new Icon(IconKind.CheckCircle));
            m_ChecksSummary = Ui.Raw(string.Empty, "os-grow", "ae-checks-summary");
            header.Add(m_ChecksSummary);
            checks.Add(header);
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            m_ChecksList = scroll.contentContainer;
            checks.Add(scroll);
            m_Root.Add(checks);

            m_Status = Ui.Raw(string.Empty, "ae-status", "os-hidden");
            m_Root.Add(m_Status);

            m_WidthLabel = Ui.Raw(string.Empty, "ae-dim-label");
            m_DepthLabel = Ui.Raw(string.Empty, "ae-dim-label");
            m_HeightLabel = Ui.Raw(string.Empty, "ae-dim-label");
            m_Root.Add(m_WidthLabel);
            m_Root.Add(m_DepthLabel);
            m_Root.Add(m_HeightLabel);

            m_AskBackdrop = Ui.Box("os-modal-backdrop", "os-fill", "os-hidden");
            m_Root.Add(m_AskBackdrop);
            m_Browser = new FileBrowser(m_Root);

            m_Root.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.ctrlKey && e.keyCode == KeyCode.S)
                {
                    Save();
                    e.StopPropagation();
                }
            }, TrickleDown.TrickleDown);
        }

        static string T([Localised] string english) => Translations.T(english);
        static string T([Localised] string englishFormat, params object[] args) => Translations.T(englishFormat, args);

        static T Add<T>(VisualElement parent, T child) where T : VisualElement
        {
            parent.Add(child);
            return child;
        }

        static VisualElement Sep() => Ui.Box("ae-sep");

        static Button Toggle(IconKind icon, [Localised] string tooltip, Func<bool> get, Action<bool> set)
        {
            Button b = null;
            b = Ui.IconButton(icon, tooltip, () =>
            {
                set(!get());
                b.SetSelected(get());
            });
            b.schedule.Execute(() => b.SetSelected(get()));
            return b;
        }

        /// <summary>An icon (its name in the tooltip) and a control on one line.</summary>
        static VisualElement IconRow(IconKind icon, [Localised] string tooltip, VisualElement control)
        {
            var row = Ui.Box("os-row", "ae-field");
            var i = new Icon(icon);
            i.pickingMode = PickingMode.Position;
            Ui.LocaliseTooltip(i, tooltip);
            row.Add(i);
            control.style.flexGrow = 1;
            control.style.flexShrink = 1;
            Ui.LocaliseTooltip(control, tooltip);
            row.Add(control);
            return row;
        }

        static VisualElement Section(IconKind icon, [Localised] string title)
        {
            var row = Ui.Box("os-row", "ae-section");
            row.Add(new Icon(icon));
            row.Add(Ui.Text(title, "os-h3"));
            return row;
        }

        TextField Text(string value, Action<string> changed, bool multiline = false)
        {
            var field = new TextField { value = value ?? string.Empty, multiline = multiline, isDelayed = !multiline };
            if (multiline)
            {
                field.AddToClassList("ae-multiline");
            }

            field.RegisterValueChangedCallback(e =>
            {
                changed(e.newValue);
                Changed();
            });
            return field;
        }

        /// <summary>An asset date ("1966", "1966-08", "1966-08-06"); empty clears it, anything unreadable is put back.</summary>
        TextField DateText(AssetDate? value, Action<AssetDate?> changed)
        {
            var field = new TextField { value = value?.ToString() ?? string.Empty, isDelayed = true };
            AssetDate? current = value;
            field.RegisterValueChangedCallback(e =>
            {
                string text = (e.newValue ?? string.Empty).Trim();
                if (text.Length == 0)
                {
                    current = null;
                }
                else if (AssetDate.TryParse(text, out AssetDate d))
                {
                    current = d;
                }

                field.SetValueWithoutNotify(current?.ToString() ?? string.Empty);
                changed(current);
                Changed();
            });
            return field;
        }

        IntegerField Int(int value, int min, Action<int> changed)
        {
            var field = new IntegerField { value = value, isDelayed = true };
            field.RegisterValueChangedCallback(e =>
            {
                int v = Math.Max(min, e.newValue);
                if (v != e.newValue) field.SetValueWithoutNotify(v);
                changed(v);
                Changed();
            });
            return field;
        }

        DoubleField Metres(double value, Action<double> changed)
        {
            var field = new DoubleField { value = value, isDelayed = true, formatString = "0.##" };
            field.RegisterValueChangedCallback(e =>
            {
                changed(AssetDefinition.Round(e.newValue));
                Changed();
            });
            return field;
        }

        /// <summary>A figure that cannot be negative (speeds, masses, costs), to three decimals.</summary>
        DoubleField Amount(double value, Action<double> changed, bool rebuild = false)
        {
            var field = new DoubleField { value = value, isDelayed = true, formatString = "0.###" };
            field.RegisterValueChangedCallback(e =>
            {
                double v = double.IsNaN(e.newValue) || double.IsInfinity(e.newValue) ? 0 : Math.Max(0, e.newValue);
                if (v != e.newValue) field.SetValueWithoutNotify(v);
                changed(v);
                Changed(rebuild);
            });
            return field;
        }

        /// <summary>Text read by <paramref name="set"/>; when it is not read, the field shows <paramref name="current"/> again.</summary>
        TextField Checked(string value, Func<string, bool> set, Func<string> current, bool rebuild = false)
        {
            var field = new TextField { value = value ?? string.Empty, isDelayed = true };
            field.RegisterValueChangedCallback(e =>
            {
                bool read = set(e.newValue ?? string.Empty);
                field.SetValueWithoutNotify(current());
                if (!read) Status(T("'{0}' was not read; the field is back as it was.", e.newValue), error: true);
                Changed(rebuild && read);
            });
            return field;
        }

        /// <summary>One of a list of file words (roles, cargo kinds, energy sources), shown through <paramref name="label"/>.</summary>
        DropdownField Pick(List<string> choices, string current, Func<string, string> label, Action<string> changed, bool rebuild = false)
        {
            var field = new DropdownField(choices, Math.Max(0, choices.IndexOf(current ?? string.Empty)))
            {
                formatListItemCallback = label,
                formatSelectedValueCallback = label,
            };
            field.RegisterValueChangedCallback(e =>
            {
                changed(e.newValue ?? string.Empty);
                Changed(rebuild);
            });
            return field;
        }

        // ---------- Panels ----------

        void Refresh()
        {
            m_Title.text = m_Manifest == null
                ? T("No package open")
                : $"{(string.IsNullOrWhiteSpace(m_Manifest.Name) ? m_Manifest.Id : m_Manifest.Name)}  {m_Manifest.Version}{(m_Dirty ? "  •" : string.Empty)}";
            foreach (Button b in m_NeedsPackage) b.SetEnabled(m_Manifest != null);
            m_Install.SetEnabled(m_LastPacked != null && File.Exists(m_LastPacked));
            BuildPackagePanel();
            BuildAssetPanel();
            RunChecks();
        }

        void BuildPackagePanel()
        {
            m_PackagePanel.Clear();
            if (m_Manifest == null)
            {
                m_PackagePanel.Add(Section(IconKind.Package, "Package"));
                m_PackagePanel.Add(Ui.Text("Make a new package or open one to start.", "os-dim", "os-wrap"));
                var row = Ui.Box("os-row");
                row.Add(Ui.Button("New package", AskNewPackage, "os-primary"));
                row.Add(Ui.Button("Open", () => m_Browser.PickFolder(T("Open a package folder"), Workspace, OpenPackage)));
                m_PackagePanel.Add(row);
                return;
            }

            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            VisualElement c = scroll.contentContainer;
            c.Add(Section(IconKind.Package, "Package"));
            c.Add(IconRow(IconKind.Info, "Package name, as players see it", Text(m_Manifest.Name, v => m_Manifest.Name = v)));
            c.Add(IconRow(IconKind.Tag, "Package id: lower-case, reverse-name style, such as yourname.my-buildings", Text(m_Manifest.Id, v => m_Manifest.Id = v.Trim())));
            c.Add(IconRow(IconKind.Tag, "Version (semantic: major.minor.patch). Raise it for every release", Text(m_Manifest.Version, v => m_Manifest.Version = v.Trim())));
            c.Add(IconRow(IconKind.GameVersion, "Compatible game versions, a range such as \">=0.1, <0.2\"", Text(m_Manifest.Game, v => m_Manifest.Game = v.Trim())));
            c.Add(Ui.Raw(T("This game is {0}", GameVersion.Current), "os-tiny", "os-faint"));
            c.Add(IconRow(IconKind.Person, "Author", Text(m_Manifest.Author, v => m_Manifest.Author = v)));
            c.Add(IconRow(IconKind.Info, "Description", Text(m_Manifest.Description, v => m_Manifest.Description = v, multiline: true)));
            c.Add(IconRow(IconKind.Screenshot, "Thumbnail in the game's Content list: a 16:9 PNG or JPEG inside the package, at most 640×360. Leave empty, or keep thumbnail.png, to render one from the preview when packing", Text(m_Manifest.Thumbnail, v => m_Manifest.Thumbnail = v.Trim())));

            c.Add(Section(IconKind.Link, "Dependencies"));
            AddEntryRows(c, m_Manifest.Dependencies, IconKind.Link);
            c.Add(Ui.IconButton(IconKind.Plus, "Add a package this one needs: its id and a version range, such as someone.props and ^2.1", () =>
            {
                AssetEditing.AddEntry(m_Manifest.Dependencies);
                Changed(rebuild: true);
            }));
            c.Add(Section(IconKind.Ban, "Conflicts"));
            AddEntryRows(c, m_Manifest.Conflicts, IconKind.Ban);
            c.Add(Ui.IconButton(IconKind.Plus, "Add a package this one cannot load with: its id and a version range (* for every version)", () =>
            {
                AssetEditing.AddEntry(m_Manifest.Conflicts);
                Changed(rebuild: true);
            }));

            var achievements = Ui.Box("os-row", "ae-field");
            achievements.Add(new Icon(IconKind.Trophy));
            Label achievementNote = Ui.Text("Asset package: counts for achievements that allow asset packages.", "os-small", "os-dim", "os-wrap");
            achievementNote.style.flexShrink = 1;
            achievementNote.style.flexGrow = 1;
            achievements.Add(achievementNote);
            Ui.LocaliseTooltip(achievements, "Packages carry no achievement flag. Each achievement says which kinds of packages it allows; this one is of kind \"assets\".");
            c.Add(achievements);

            c.Add(Section(IconKind.Building, "Assets"));
            foreach (AssetDefinition a in m_Assets)
            {
                AssetDefinition asset = a;
                var b = new Button(() => Select(asset));
                b.AddToClassList("ae-asset-item");
                b.Add(new Icon(TypeIcon(asset.Type)));
                b.Add(Ui.Raw(string.IsNullOrWhiteSpace(asset.Name) ? asset.Id : asset.Name, "os-grow"));
                b.SetSelected(asset == m_Asset);
                c.Add(b);
            }

            c.Add(Ui.IconButton(IconKind.Plus, "Import a glTF model as a new asset", () =>
                m_Browser.PickFile(T("Import a glTF model"), Workspace, ModelExtensions, p => ImportModel(p, newAsset: true))));
            c.Add(Ui.Raw(m_Folder, "os-tiny", "os-faint", "os-wrap"));
            m_PackagePanel.Add(scroll);
        }

        void BuildAssetPanel()
        {
            m_AssetPanel.Clear();
            m_AssetPanel.SetShown(m_Asset != null);
            if (m_Asset == null)
            {
                return;
            }

            AssetDefinition a = m_Asset;
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            VisualElement c = scroll.contentContainer;

            c.Add(Section(IconKind.Building, "Asset"));
            c.Add(IconRow(IconKind.Info, "Name, as players see it", Text(a.Name, v => a.Name = v)));
            c.Add(IconRow(IconKind.Tag, "Asset id inside the package: lower-case letters, digits, - and _", Text(a.Id, v => a.Id = v.Trim())));

            // Building type: one pictogram per type.
            var types = Ui.Box("os-row", "ae-chips");
            foreach ((BuildingType type, IconKind icon, string name) in Types)
            {
                BuildingType t = type;
                Button b = Ui.IconButton(icon, name, () =>
                {
                    if (a.Type == t) return;
                    AssetEditing.SetType(a, t);
                    Changed(rebuild: true);
                });
                b.SetSelected(a.Type == t);
                types.Add(b);
            }

            c.Add(IconRow(IconKind.Building, "Building type", types));
            bool vehicle = a.Type == BuildingType.Vehicle;

            var zones = Ui.Box("os-row", "ae-chips");
            foreach ((string zone, IconKind icon, string name) in Zones)
            {
                string z = zone;
                Button b = Ui.IconButton(icon, name, () =>
                {
                    if (!a.Zones.Remove(z)) a.Zones.Add(z);
                    a.Zones = AssetDefinition.ZoneGroups.Where(a.Zones.Contains).ToList();
                    Changed(rebuild: true);
                });
                b.SetSelected(a.Zones.Contains(z));
                zones.Add(b);
            }

            if (!vehicle) c.Add(IconRow(IconKind.Zoning, "Zones it may grow in (land-use plan groups)", zones));

            // Dates of the real thing: a year, a year and month, or a full date. Empty: not known.
            c.Add(IconRow(IconKind.Calendar, "Available from: a year, year-month or date, such as 1966 or 1966-08-06. Empty if not known", DateText(a.Available, v => a.Available = v)));
            c.Add(IconRow(IconKind.Ban, "Discontinued: when it stopped being made or built, as a year, year-month or date. Empty if it still is", DateText(a.Discontinued, v => a.Discontinued = v)));

            // Size: measured from the model, in metres.
            c.Add(Section(IconKind.Ruler, "True size"));
            c.Add(IconRow(IconKind.Ruler, "Width x depth x height in metres, from the model", Ui.Raw(
                string.Format(CultureInfo.InvariantCulture, "{0:0.##} x {1:0.##} x {2:0.##} m", a.WidthMetres, a.DepthMetres, a.HeightMetres), "ae-big")));
            var units = Ui.Segmented(
                Enum.GetValues(typeof(ModelUnits)).Cast<ModelUnits>().Select(u => (u, AssetDefinition.UnitsName(u))).ToList(),
                () => a.Units,
                u =>
                {
                    a.Units = u;
                    Measure();
                });
            c.Add(IconRow(IconKind.Measure, "Units the model was made in. A wrong unit is converted, never scaled: the game is 1:1", units));
            var measure = Ui.Box("os-row");
            measure.Add(Ui.IconButton(IconKind.Measure, "Take the size and footprint from the model again", Measure));
            measure.Add(Ui.IconButton(IconKind.AssetImport, "Replace the model", () =>
                m_Browser.PickFile(T("Replace the model"), Workspace, ModelExtensions, p => ImportModel(p, newAsset: false))));
            c.Add(measure);
            if (vehicle)
            {
                // A vehicle has [vehicle] tables instead of storeys, capacity and underground.
                BuildVehicleFields(c, a);
            }
            else
            {
                BuildBuildingFields(c, a);
                BuildLandmarkFields(c, a);
                BuildRoleFields(c, a);
            }

            AddAnimationFields(c, a);

            if (m_Model != null)
            {
                c.Add(Section(IconKind.Box, "Model"));
                c.Add(Ui.Raw(a.Model, "os-small", "os-dim"));
                c.Add(Ui.Raw(T("{0} triangles, {1} materials, {2} images", DisplayUnits.Number(m_Model.Triangles), m_Model.MaterialCount, m_Model.ImageCount), "os-small", "os-dim", "os-wrap"));
                if (!string.IsNullOrEmpty(m_Model.Generator)) c.Add(Ui.Raw(m_Model.Generator, "os-tiny", "os-faint", "os-wrap"));
            }

            m_AssetPanel.Add(scroll);
        }

        void BuildBuildingFields(VisualElement c, AssetDefinition a)
        {
            c.Add(IconRow(IconKind.Layers, "Storeys above ground", Int(a.Storeys, 1, v => a.Storeys = v)));

            c.Add(Section(IconKind.Residents, "Capacity"));
            c.Add(IconRow(IconKind.Residents, "Households", Int(a.Households, 0, v => a.Households = v)));
            c.Add(IconRow(IconKind.Briefcase, "Jobs", Int(a.Jobs, 0, v => a.Jobs = v)));
            c.Add(IconRow(IconKind.Ticket, "Visitors or places (shoppers, pupils, beds) at once", Int(a.Visitors, 0, v => a.Visitors = v)));

            c.Add(Section(IconKind.Lower, "Underground"));
            c.Add(IconRow(IconKind.Layers, "Basement levels", Int(a.BasementLevels, 0, v =>
            {
                // Keep the depth in step while it is the default for the old count.
                if (Math.Abs(a.UndergroundDepthMetres - AssetDefinition.DepthFor(a.BasementLevels)) < 0.01) a.UndergroundDepthMetres = AssetDefinition.DepthFor(v);
                a.BasementLevels = v;
                Changed(rebuild: true);
            })));
            c.Add(IconRow(IconKind.Lower, "Depth below ground in metres, foundations included", Metres(a.UndergroundDepthMetres, v => a.UndergroundDepthMetres = v)));
            c.Add(IconRow(IconKind.DrawArea, "Underground footprint for clash checks with tunnels and pipes: one x, z corner per line, in metres", Text(Footprint(a), v => a.UndergroundFootprint = ParseFootprint(v, a.UndergroundFootprint), multiline: true)));
            c.Add(Ui.Raw(T("{0}, {1} deep", AssetChecks.Area(a.FootprintArea()), AssetChecks.Metres(a.UndergroundDepthMetres)), "os-small", "os-dim"));
        }

        /// <summary>[landmark] and [location]: unique, its own name, and where it stands in the real world (real maps place it there).</summary>
        void BuildLandmarkFields(VisualElement c, AssetDefinition a)
        {
            c.Add(Section(IconKind.Notable, "Landmark"));
            if (!AssetDefinition.IsGrowable(a.Type))
            {
                c.Add(IconRow(IconKind.Notable, "Unique: at most one on a map, as a real building exists once",
                    Ui.Segmented(new List<(bool, string)> { (false, "Off"), (true, "On") }, () => a.Unique, v =>
                    {
                        a.Unique = v;
                        Changed();
                    })));
            }

            c.Add(IconRow(IconKind.Tag, "Its own name in its own language, untranslated, such as Torre de Telecomunicações de Monsanto. Empty when none", Text(a.RealName, v => a.RealName = v.Trim())));

            TextField coordinates = Checked(AssetEditing.CoordinatesText(a.Location), v => AssetEditing.TrySetCoordinates(a, v), () => AssetEditing.CoordinatesText(a.Location), rebuild: true);
            c.Add(IconRow(IconKind.Globe, "Where it stands in the real world: latitude, longitude in degrees, such as 38.7272065, -9.1890835 (or 38.7272065 N, 9.1890835 W). Empty when it stands for nothing real. Real maps place it there by themselves", coordinates));

            AssetLocation l = a.Location;
            var heading = Checked(l == null ? string.Empty : AssetEditing.OptionalText(l.HeadingDegrees), v =>
            {
                if (a.Location == null || !AssetEditing.TryParseOptional(v, out double d)) return false;
                a.Location.HeadingDegrees = d;
                return true;
            }, () => a.Location == null ? string.Empty : AssetEditing.OptionalText(a.Location.HeadingDegrees));
            var elevation = Checked(l == null ? string.Empty : AssetEditing.OptionalText(l.ElevationMetres), v =>
            {
                if (a.Location == null || !AssetEditing.TryParseOptional(v, out double d)) return false;
                a.Location.ElevationMetres = double.IsNaN(d) ? d : AssetDefinition.Round(d);
                return true;
            }, () => a.Location == null ? string.Empty : AssetEditing.OptionalText(a.Location.ElevationMetres));
            var osm = Checked(l?.Osm ?? string.Empty, v =>
            {
                string o = AssetEditing.NormaliseOsm(v);
                if (a.Location == null || o == null) return false;
                a.Location.Osm = o;
                return true;
            }, () => a.Location?.Osm ?? string.Empty);
            heading.SetEnabled(l != null);
            elevation.SetEnabled(l != null);
            osm.SetEnabled(l != null);
            c.Add(IconRow(IconKind.Follow, "Heading: where the model's front (+Z) faces, degrees clockwise from north. Empty for north", heading));
            c.Add(IconRow(IconKind.Mountain, "Ground height above sea level there, in metres, for reference only (it stands on the map's own terrain). Empty if not known", elevation));
            c.Add(IconRow(IconKind.Link, "The OpenStreetMap object it stands for: node/123, way/123 or relation/123, or paste its openstreetmap.org link", osm));
        }

        /// <summary>
        /// The roles panel (#418): [attraction] (visitors: off, open on these
        /// terms, or not open to visitors) and [commerce] (business units
        /// inside). [structure] and [broadcast] are read from the file as before.
        /// </summary>
        void BuildRoleFields(VisualElement c, AssetDefinition a)
        {
            c.Add(Section(IconKind.Ticket, "Roles: visitors"));
            int mode = a.Attraction == null ? 0 : a.Attraction.None ? 2 : 1;
            c.Add(IconRow(IconKind.Ticket, "Whether people come to visit it. Unsaid: a landmark draws visitors by its size, anything else none",
                Ui.Segmented(new List<(int, string)> { (0, "Unsaid"), (1, "Open to visitors"), (2, "Not open to visitors") }, () => mode, v =>
                {
                    a.Attraction = v == 0 ? null : v == 2 ? new AssetAttraction { None = true }
                        : new AssetAttraction { AutoPoints = true, Spec = new Core.Services.AttractionSpec { Kind = Core.Services.AttractionKind.Landmark, Outdoor = true } };
                    Changed(rebuild: true);
                })));

            Core.Services.AttractionSpec s = a.Attraction != null && !a.Attraction.None ? a.Attraction.Spec : null;
            if (s != null)
            {
                var kinds = new List<string> { "landmark", "museum", "park", "beach", "venue", "other" };
                c.Add(IconRow(IconKind.Tag, "What kind of sight it is", Pick(kinds, s.Kind.ToString().ToLowerInvariant(), k => k,
                    k => { if (Core.Services.AttractionSpec.TryParseKind(k, out Core.Services.AttractionKind kind)) s.Kind = kind; })));
                c.Add(IconRow(IconKind.Notable, "How much it draws, 1 to 1000; 0 for the landmark guess from its size", Int(a.Attraction.AutoPoints ? 0 : s.Points, 0, v =>
                {
                    a.Attraction.AutoPoints = v == 0;
                    s.Points = Math.Min(Core.Services.AttractionSpec.MaxPoints, v);
                })));
                c.Add(IconRow(IconKind.Residents, "Visitors a day", Int(s.CapacityPerDay, 1, v => s.CapacityPerDay = v)));
                c.Add(IconRow(IconKind.Clock, "Opens, hour of the day (9.5 is 09:30)", Amount(s.Hours.OpenMinute / 60.0, v =>
                    s.Hours = new Core.Economy.OpeningHours((int)Math.Round(Math.Min(23.99, v) * 60), s.Hours.CloseMinute, s.Hours.Days))));
                c.Add(IconRow(IconKind.Clock, "Closes, hour of the day", Amount(s.Hours.CloseMinute / 60.0, v =>
                    s.Hours = new Core.Economy.OpeningHours(s.Hours.OpenMinute, (int)Math.Round(Math.Min(24, v) * 60), s.Hours.Days))));
                c.Add(IconRow(IconKind.Calendar, "Days: daily, weekdays, mon-sat, tue-sun or a list such as fri,sat", Text(s.Hours.Days == Core.Economy.OpeningHours.EveryDay ? "daily" : string.Empty, v =>
                {
                    if (Core.Economy.OpeningHours.TryParseDays(v, out byte days)) s.Hours = new Core.Economy.OpeningHours(s.Hours.OpenMinute, s.Hours.CloseMinute, days);
                })));
                c.Add(IconRow(IconKind.Money, "Ticket in euros; 0 for free", Amount(s.TicketCents / 100.0, v => s.TicketCents = (long)Math.Round(v * 100))));
                c.Add(IconRow(IconKind.Clock, "How long a visit lasts, minutes (15 to 720)", Int(s.StayMinutes, 15, v => s.StayMinutes = Math.Min(720, v))));
                c.Add(IconRow(IconKind.Weather, "Open air: bad weather keeps some visitors away",
                    Ui.Segmented(new List<(bool, string)> { (false, "Indoors"), (true, "Open air") }, () => s.Outdoor, v => { s.Outdoor = v; Changed(); })));
                c.Add(IconRow(IconKind.Storm, "Closed on days of storms (an observation deck); its other roles go on",
                    Ui.Segmented(new List<(bool, string)> { (false, "Off"), (true, "On") }, () => s.ClosesInStorms, v => { s.ClosesInStorms = v; Changed(); })));
                c.Add(IconRow(IconKind.Politics, "Who runs it and takes its tickets",
                    Ui.Segmented(new List<(Core.Services.AttractionOwner, string)> { (Core.Services.AttractionOwner.Municipal, "The city"), (Core.Services.AttractionOwner.State, "The state"), (Core.Services.AttractionOwner.Private, "Private") },
                        () => s.Owner, v => { s.Owner = v; Changed(); })));
            }

            c.Add(Section(IconKind.Shop, "Roles: businesses inside"));
            string kindsText = a.Commerce == null ? string.Empty : string.Join(", ", a.Commerce.Units.Select(u => AssetCommerce.KindKey(u.Kind) + " " + u.FloorAreaM2));
            c.Add(IconRow(IconKind.Shop, "Business units inside it, each a kind (restaurant, cafe, bar or shop) and its floor in square metres, such as: restaurant 400, shop 150. Empty for none",
                Checked(kindsText, v => TrySetCommerce(a, v), () => a.Commerce == null ? string.Empty : string.Join(", ", a.Commerce.Units.Select(u => AssetCommerce.KindKey(u.Kind) + " " + u.FloorAreaM2)), rebuild: true)));
            if (a.Commerce != null)
            {
                AssetCommerce commerce = a.Commerce;
                c.Add(IconRow(IconKind.Politics, "Who lets them: the city (the rents are its), the state or a private owner",
                    Ui.Segmented(new List<(Core.Services.AttractionOwner, string)> { (Core.Services.AttractionOwner.Municipal, "The city"), (Core.Services.AttractionOwner.State, "The state"), (Core.Services.AttractionOwner.Private, "Private") },
                        () => commerce.Owner, v => { commerce.Owner = v; Changed(); })));
            }
        }

        /// <summary>Reads "restaurant 400, shop 150" into [commerce]; empty removes it. False, changing nothing, when it cannot be read.</summary>
        static bool TrySetCommerce(AssetDefinition a, string text)
        {
            string t = (text ?? string.Empty).Trim();
            if (t.Length == 0)
            {
                a.Commerce = null;
                return true;
            }

            var kinds = new List<object>();
            var areas = new List<object>();
            foreach (string part in t.Split(','))
            {
                string[] bits = part.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (bits.Length != 2 || !long.TryParse(bits[1], NumberStyles.None, CultureInfo.InvariantCulture, out long area)) return false;
                kinds.Add(bits[0].ToLowerInvariant());
                areas.Add(area);
            }

            try
            {
                AssetCommerce read = AssetCommerce.Read(a.Id, new Dictionary<string, object> { ["kinds"] = kinds, ["floor_area_m2"] = areas });
                read.Owner = a.Commerce?.Owner ?? read.Owner;
                a.Commerce = read;
                return true;
            }
            catch (ModException)
            {
                return false;
            }
        }

        /// <summary>[vehicle] and the [vehicle_*] tables. Figures still at their role's typicals follow role, mode, load and length.</summary>
        void BuildVehicleFields(VisualElement c, AssetDefinition a)
        {
            VehicleSpec s = a.Spec;
            bool rail = a.Mode == VehicleMode.Rail;

            c.Add(Section(IconKind.Train, "Vehicle"));
            c.Add(IconRow(IconKind.Transport, "What it moves on",
                Ui.Segmented(new List<(VehicleMode, string)>
                {
                    (VehicleMode.Road, Translations.Mark("Road")), (VehicleMode.Rail, Translations.Mark("Rail")),
                    (VehicleMode.Water, Translations.Mark("Water")), (VehicleMode.Air, Translations.Mark("Air")),
                }, () => a.Mode, m =>
                {
                    if (a.Mode == m) return;
                    AssetEditing.EditVehicle(a, x => x.Mode = m);
                    Changed(rebuild: true);
                })));
            var roles = new List<string> { string.Empty };
            roles.AddRange(AssetDefinition.VehicleRoles);
            c.Add(IconRow(IconKind.Tag, "Role: what traffic and transit use it for. The first choice guesses it from mode, size and load", Pick(roles, a.Role,
                r => r.Length == 0 ? T("Guessed: {0}", AssetDefinition.GuessRole(a)) : r,
                r => AssetEditing.EditVehicle(a, x => x.Role = r), rebuild: true)));
            c.Add(IconRow(IconKind.Speed3, "Top speed in service, km/h", Amount(a.MaxSpeedKmh, v => AssetEditing.EditVehicle(a, x => x.MaxSpeedKmh = v), rebuild: true)));

            c.Add(Section(IconKind.Residents, "Capacity"));
            c.Add(IconRow(IconKind.Seat, "Seats for passengers (driver and crew not counted)", Int(s.Seats, 0, v => AssetEditing.SetSeats(a, v))));
            c.Add(IconRow(IconKind.Residents, "Standing places, at about 4 people per square metre", Int(s.Standing, 0, v => AssetEditing.SetStanding(a, v))));
            Label passengers = Ui.Raw(T("{0} passengers", a.Passengers), "os-small", "os-dim");
            passengers.schedule.Execute(() => passengers.text = T("{0} passengers", a.Passengers)).Every(500);
            c.Add(passengers);
            c.Add(IconRow(IconKind.Person, "Wheelchair or pram spaces, part of the standing area", Int(s.WheelchairSpaces, 0, v => s.WheelchairSpaces = v)));
            c.Add(IconRow(IconKind.Team, "Crew on board in service: drivers and staff (jobs for an operator)", Int(s.Crew, 0, v => s.Crew = v)));
            c.Add(IconRow(IconKind.Connection, "Passenger doors on the platform or kerb side; a wide double door counts as two", Int(s.Doors, 0, v => s.Doors = v)));
            c.Add(IconRow(IconKind.Clock, "Seconds for one passenger to board or alight through one door", Amount(s.BoardingSeconds, v => s.BoardingSeconds = v)));
            c.Add(IconRow(IconKind.Person, "Step-free boarding from a kerb or platform (low floor, level boarding)",
                Ui.Segmented(new List<(bool, string)> { (false, "Off"), (true, "On") }, () => s.StepFree, v =>
                {
                    s.StepFree = v;
                    Changed();
                })));
            c.Add(IconRow(IconKind.Freight, "Payload in tonnes", Amount(a.CargoTonnes, v => AssetEditing.EditVehicle(a, x => x.CargoTonnes = v), rebuild: true)));
            c.Add(IconRow(IconKind.Box, "Cargo volume in cubic metres (0 when only the mass matters)", Amount(s.CargoCubicMetres, v => s.CargoCubicMetres = AssetDefinition.Round(v))));
            var kinds = new List<string> { string.Empty };
            kinds.AddRange(VehicleSpec.CargoKinds);
            c.Add(IconRow(IconKind.Freight, "Kind of cargo it takes: it decides where it can load. Empty without cargo", Pick(kinds, s.CargoKind, k => k.Length == 0 ? T("None") : k, k => s.CargoKind = k)));
            c.Add(IconRow(IconKind.Wait, "Minutes to load or unload a full cargo", Amount(s.LoadingMinutes, v => s.LoadingMinutes = v)));
            c.Add(IconRow(IconKind.Join, "Most vehicles of this kind that run together as one (rail cars in a train)", Int(s.MaxUnits, 1, v => s.MaxUnits = v)));

            if (rail)
            {
                c.Add(Section(IconKind.Train, "Rail"));
                c.Add(IconRow(IconKind.Ruler, "Track gauge in millimetres: 1435 standard, 1668 Iberian, 1000 metre gauge", Int(s.GaugeMm, 0, v => s.GaugeMm = v)));
                c.Add(IconRow(IconKind.Ruler, "The other gauge of a variable-gauge train, in millimetres; 0 for one gauge", Int(s.SecondGaugeMm, 0, v => s.SecondGaugeMm = v)));
                c.Add(IconRow(IconKind.SwitchView, "Driving cabs: 1 (turns on a loop) or 2 (changes ends); 0 if not given, taken as 2", Int(s.Cabs, 0, v => s.Cabs = Math.Min(2, v))));
                c.Add(IconRow(IconKind.Electric, "Electrification systems it takes, separated by commas, such as 25kV 50Hz, 1.5kV DC. Empty for any of its kind",
                    Checked(AssetEditing.PowerSystemsText(s), v => AssetEditing.TrySetPowerSystems(s, v), () => AssetEditing.PowerSystemsText(s))));
                var lineKinds = new List<string> { string.Empty };
                lineKinds.AddRange(VehicleSpec.LineKindWords);
                c.Add(IconRow(IconKind.BusLine, "The kind of line it is built for; lines of that kind offer it. Empty if not given", Pick(lineKinds, s.LineKind, k => k.Length == 0 ? T("Any") : k, k => s.LineKind = k)));
                c.Add(IconRow(IconKind.Split, "Cars in its usual train (a whole unit or trainset); 0 for one car on its own", Int(s.TrainCars, 0, v => s.TrainCars = v)));
                c.Add(IconRow(IconKind.Split, "How many of the train's cars are this model, at its ends: 2 for a cab each end, 1 for a locomotive; 0 if not given", Int(s.EndCars, 0, v => s.EndCars = v)));
                c.Add(IconRow(IconKind.Link, "Asset id, in this package, of the cars between the end cars when they differ. Empty for all alike", Text(s.MiddleCar, v => s.MiddleCar = v.Trim())));
            }

            c.Add(Section(IconKind.Speed3, "Performance"));
            c.Add(IconRow(IconKind.Speed1, "Acceleration from standstill at full load, m/s²", Amount(s.AccelerationMs2, v => s.AccelerationMs2 = v)));
            c.Add(IconRow(IconKind.Pause, "Service braking, comfortable for passengers, m/s²", Amount(s.BrakingMs2, v => s.BrakingMs2 = v)));
            c.Add(IconRow(IconKind.Critical, "Emergency braking, m/s²", Amount(s.EmergencyBrakingMs2, v => s.EmergencyBrakingMs2 = v)));
            c.Add(IconRow(IconKind.Electric, "Traction power, kW (0 when hauled)", Amount(s.PowerKw, v => s.PowerKw = v)));
            c.Add(IconRow(IconKind.Box, "Mass empty, ready to run, tonnes", Amount(s.EmptyMassTonnes, v => s.EmptyMassTonnes = v)));
            c.Add(IconRow(IconKind.Freight, "Most mass allowed fully loaded, tonnes", Amount(s.GrossMassTonnes, v => s.GrossMassTonnes = v)));
            c.Add(IconRow(IconKind.Road, "Axles on the ground (0 for ships and aircraft)", Int(s.Axles, 0, v => s.Axles = v)));
            c.Add(IconRow(IconKind.CurvedRoad, "Tightest turn radius, metres", Amount(s.TurningRadiusMetres, v => s.TurningRadiusMetres = v)));
            c.Add(IconRow(IconKind.Mountain, "Steepest gradient it can start on at full load, percent", Amount(s.MaxGradientPercent, v => s.MaxGradientPercent = v)));

            var sources = Enum.GetValues(typeof(EnergySource)).Cast<EnergySource>().ToList();
            List<string> sourceNames = sources.Select(VehicleSpec.SourceName).ToList();
            c.Add(Section(IconKind.Battery, "Energy"));
            c.Add(IconRow(IconKind.Battery, "Main energy source", Pick(sourceNames, VehicleSpec.SourceName(s.Primary), n => n,
                n => s.Primary = sources[sourceNames.IndexOf(n)], rebuild: true)));
            string unit = VehicleSpec.UnitName(VehicleSpec.UnitOf(s.Primary));
            c.Add(IconRow(IconKind.Speed2, "Main source drawn per km in normal service, in its unit (litres, kg or kWh)", Amount(s.PrimaryPerKm, v => s.PrimaryPerKm = v)));
            if (unit.Length > 0) c.Add(Ui.Raw(Translations.T("{0} per km", unit), "os-tiny", "os-faint"));
            c.Add(IconRow(IconKind.Road, "Range on a full tank or battery, km; 0 when it is not stored (wires, rails, muscle, wind)", Amount(s.PrimaryRangeKm, v => s.PrimaryRangeKm = v)));
            c.Add(IconRow(IconKind.Battery, "Second energy source of a hybrid or dual-mode vehicle; none for one source", Pick(sourceNames, VehicleSpec.SourceName(s.Secondary), n => n,
                n => AssetEditing.SetSecondary(a, sources[sourceNames.IndexOf(n)]), rebuild: true)));
            if (s.Secondary != EnergySource.None)
            {
                c.Add(IconRow(IconKind.Speed2, "Second source drawn per km, in its unit", Amount(s.SecondaryPerKm, v => s.SecondaryPerKm = v)));
                c.Add(IconRow(IconKind.Road, "Range on the second source, km", Amount(s.SecondaryRangeKm, v => s.SecondaryRangeKm = v)));
                var powertrains = Enum.GetValues(typeof(PowertrainKind)).Cast<PowertrainKind>().Where(p => p != PowertrainKind.Single).ToList();
                List<string> powertrainNames = powertrains.Select(VehicleSpec.PowertrainName).ToList();
                c.Add(IconRow(IconKind.Parallel, "How the two work together: series (the second only makes electricity), parallel (both drive), dual mode (one or the other)",
                    Pick(powertrainNames, VehicleSpec.PowertrainName(s.Powertrain), n => n, n => s.Powertrain = powertrains[powertrainNames.IndexOf(n)])));
            }

            c.Add(Section(IconKind.Pollution, "Emissions"));
            c.Add(IconRow(IconKind.Pollution, "Tailpipe CO2, grams per km", Amount(s.Co2GramsPerKm, v => s.Co2GramsPerKm = v)));
            c.Add(IconRow(IconKind.Pollution, "Tailpipe NOx, grams per km", Amount(s.NoxGramsPerKm, v => s.NoxGramsPerKm = v)));
            c.Add(IconRow(IconKind.Fog, "Exhaust particulates, milligrams per km", Amount(s.ParticulatesMgPerKm, v => s.ParticulatesMgPerKm = v)));
            c.Add(IconRow(IconKind.Sound, "Sound level beside it in normal running, dB(A) at 7.5 m", Amount(s.NoiseDb, v => s.NoiseDb = v)));

            var curves = Enum.GetValues(typeof(DepreciationCurve)).Cast<DepreciationCurve>().ToList();
            List<string> curveNames = curves.Select(VehicleSpec.DepreciationName).ToList();
            c.Add(Section(IconKind.Money, "Costs"));
            c.Add(IconRow(IconKind.Money, "Price new, euros at 2025 prices", Amount(s.PriceEuros, v => s.PriceEuros = v)));
            c.Add(IconRow(IconKind.Calendar, "Service life in years (whichever of years and km comes first)", Amount(s.LifeYears, v => s.LifeYears = v)));
            c.Add(IconRow(IconKind.Road, "Service life in km", Amount(s.LifeKm, v => s.LifeKm = v)));
            c.Add(IconRow(IconKind.Expense, "How it loses value: straight line, or declining balance (steep at first)",
                Pick(curveNames, VehicleSpec.DepreciationName(s.Depreciation), n => n, n => s.Depreciation = curves[curveNames.IndexOf(n)], rebuild: true)));
            if (s.Depreciation == DepreciationCurve.DecliningBalance)
            {
                c.Add(IconRow(IconKind.Expense, "Share of the remaining value lost each year, percent", Amount(s.DepreciationPercentPerYear, v => s.DepreciationPercentPerYear = v)));
            }

            c.Add(IconRow(IconKind.Savings, "Value left at the end of its life, percent of the price", Amount(s.ResidualPercent, v => s.ResidualPercent = v)));
            c.Add(IconRow(IconKind.Construction, "Maintenance per km when new, euros", Amount(s.MaintenanceEurosPerKm, v => s.MaintenanceEurosPerKm = v)));
            c.Add(IconRow(IconKind.Construction, "Maintenance per year when new, euros", Amount(s.MaintenanceEurosPerYear, v => s.MaintenanceEurosPerYear = v)));
            c.Add(IconRow(IconKind.Later, "Maintenance growth per year of age, percent of the new cost", Amount(s.MaintenanceGrowthPercentPerYear, v => s.MaintenanceGrowthPercentPerYear = v)));
            c.Add(IconRow(IconKind.Warning, "Reliability: mean km between failures, when new and well kept", Amount(s.MdbfKm, v => s.MdbfKm = v)));
            c.Add(IconRow(IconKind.Clock, "Wear: condition lost per year of age, percent", Amount(s.WearPercentPerYear, v => s.WearPercentPerYear = v)));
            c.Add(IconRow(IconKind.Road, "Wear: condition lost per 100 000 km, percent", Amount(s.WearPercentPer100kKm, v => s.WearPercentPer100kKm = v)));

            var reset = Ui.Box("os-row");
            reset.Add(Ui.IconButton(IconKind.Restore, "Take the typical figures for its role, mode, load and length again", () =>
            {
                AssetEditing.ResetVehicleSpec(a);
                Changed(rebuild: true);
            }));
            reset.Add(Ui.Raw(AssetEditing.IsDefaultSpec(a) ? T("Typical figures for a {0}.", AssetEditing.EffectiveRole(a)) : T("Own figures."), "os-small", "os-dim", "os-grow"));
            c.Add(reset);
        }

        /// <summary>Living animations ([animation], [animation-points]): edited as text, one entry per line; a line that is not read keeps the last good list.</summary>
        void AddAnimationFields(VisualElement c, AssetDefinition a)
        {
            AssetAnimation anim = a.Animation ?? new AssetAnimation();
            void Animation(Func<AssetAnimation, bool> set)
            {
                AssetAnimation edited = a.Animation ?? anim;
                if (set(edited)) a.Animation = edited.IsEmpty ? null : edited;
            }

            c.Add(Section(IconKind.Play, "Animation"));
            c.Add(IconRow(IconKind.Cloud, "Effects at named points, one per line: effect:point, or effect:point:driver, such as smoke:chimney", Text(anim.LivingText, v => Animation(x => x.TrySetLiving(v)), multiline: true)));
            c.Add(IconRow(IconKind.Wind, "Moving parts, one per line: the model's node name and what drives it, such as vane:wind or shutter:hours", Text(anim.PartsText, v => Animation(x => x.TrySetParts(v)), multiline: true)));
            c.Add(IconRow(IconKind.Measure, "Points effects come from, one per line: name = x, y, z in metres from the model's origin, +Y up", Text(anim.PointsText, v => Animation(x => x.TrySetPoints(v)), multiline: true)));
            c.Add(IconRow(IconKind.Construction, "Damage it shows: fire, flood, ageing, neglect. Empty for all of them, none for none", Text(anim.DegradationText, v => Animation(x =>
            {
                x.SetDegradation(v);
                return true;
            }))));
            c.Add(Ui.Raw(T("Effects: {0}. Drivers: {1}.", string.Join(", ", AssetAnimation.Effects), string.Join(", ", AssetAnimation.DriverNames)), "os-tiny", "os-faint", "os-wrap"));
        }

        static IconKind TypeIcon(BuildingType type) => Types.First(t => t.type == type).icon;

        /// <summary>One row per dependency or conflict: package id, version range, remove; a note under a row the game would refuse.</summary>
        void AddEntryRows(VisualElement c, List<KeyValuePair<string, string>> entries, IconKind icon)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                int index = i;
                var row = Ui.Box("os-row", "ae-field");
                row.Add(new Icon(icon));
                var id = new TextField { value = entries[i].Key, isDelayed = true };
                var range = new TextField { value = entries[i].Value, isDelayed = true };
                id.style.flexGrow = 2;
                id.style.flexShrink = 1;
                range.style.flexGrow = 1;
                range.style.flexShrink = 1;
                Ui.LocaliseTooltip(id, "Package id, such as someone.props");
                Ui.LocaliseTooltip(range, "Version range, such as ^2.1, >=1.0, <2.0 or * for any");
                row.Add(id);
                row.Add(range);
                row.Add(Ui.IconButton(IconKind.Remove, "Remove", () =>
                {
                    entries.RemoveAt(index);
                    Changed(rebuild: true);
                }));
                c.Add(row);
                Label problem = Ui.Raw(string.Empty, "os-small", "ae-error", "os-wrap");
                c.Add(problem);

                void Update()
                {
                    AssetEditing.SetEntry(entries, index, id.value, range.value);
                    KeyValuePair<string, string> e = entries[index];
                    DependencyProblem p = AssetEditing.CheckEntry(e.Key, e.Value, m_Manifest.Id);
                    problem.text = p switch
                    {
                        DependencyProblem.Id => T("'{0}' is not a package id: lower-case, dotted, such as someone.props.", e.Key),
                        DependencyProblem.Self => T("A package cannot list itself."),
                        DependencyProblem.Range => T("'{0}' is not a version range, such as ^2.1, >=1.0 or *.", e.Value),
                        _ => string.Empty,
                    };
                    problem.SetShown(problem.text.Length > 0);
                }

                Update();
                id.RegisterValueChangedCallback(_ =>
                {
                    Update();
                    Changed();
                });
                range.RegisterValueChangedCallback(_ =>
                {
                    Update();
                    Changed();
                });
            }
        }

        static string Footprint(AssetDefinition a) => string.Join("\n", a.UndergroundFootprint.Select(p =>
            string.Format(CultureInfo.InvariantCulture, "{0:0.##}, {1:0.##}", p.X, p.Z)));

        static List<(double X, double Z)> ParseFootprint(string text, List<(double X, double Z)> previous)
        {
            var points = new List<(double, double)>();
            foreach (string line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                string[] parts = line.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 ||
                    !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                    !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
                {
                    return previous; // keep the last good outline while typing
                }

                points.Add((AssetDefinition.Round(x), AssetDefinition.Round(z)));
            }

            return points;
        }

        // ---------- Checks ----------

        void RunChecks()
        {
            m_ChecksList.Clear();
            var results = new List<(string where, CheckResult result)>();
            if (m_Manifest != null)
            {
                results.AddRange(m_Manifest.Validate().Select(p => (string.Empty, new CheckResult(CheckSeverity.Error, "manifest", p))));
                if (ModThumbnail.ShouldGenerate(m_Manifest.Thumbnail))
                {
                    results.Add((string.Empty, new CheckResult(CheckSeverity.Info, "thumbnail", T("The thumbnail is rendered from the preview when you pack."))));
                }
                else if (m_Folder != null)
                {
                    try
                    {
                        results.AddRange(AssetPackageFolder.CheckThumbnail(m_Folder, m_Manifest.Thumbnail).Select(r => (string.Empty, r)));
                    }
                    catch (Exception e) when (e is ModException || e is IOException || e is UnauthorizedAccessException)
                    {
                        results.Add((string.Empty, new CheckResult(CheckSeverity.Error, "thumbnail", e.Message)));
                    }
                }
            }

            foreach (AssetDefinition a in m_Assets)
            {
                if (m_Assets.Count(o => o.Id == a.Id) > 1)
                {
                    results.Add((a.Id, new CheckResult(CheckSeverity.Error, "id", T("Two assets share this id."))));
                }
            }

            if (m_Asset != null)
            {
                results.AddRange(AssetChecks.Run(m_Asset, m_Model, m_Missing).Select(r => (m_Asset.Id, r)));
            }

            int errors = results.Count(r => r.result.Severity == CheckSeverity.Error);
            int warnings = results.Count(r => r.result.Severity == CheckSeverity.Warning);
            m_ChecksSummary.text = m_Manifest == null ? string.Empty
                : errors == 0 && warnings == 0 ? T("True to scale and ready to pack.")
                : string.Format(T("{0} to fix, {1} to look at"), errors, warnings);

            foreach ((string where, CheckResult r) in results.OrderByDescending(r => r.result.Severity))
            {
                var row = Ui.Box("os-row", "ae-check", "ae-check--" + r.Severity.ToString().ToLowerInvariant());
                row.Add(new Icon(r.Severity == CheckSeverity.Error ? IconKind.Critical : r.Severity == CheckSeverity.Warning ? IconKind.Warning : IconKind.Info));
                row.Add(Ui.Raw(r.Message, "os-wrap", "os-grow", "os-small"));
                m_ChecksList.Add(row);
            }

            m_Preview.SetAsset(m_Asset);
        }

        void LateUpdate()
        {
            bool shown = m_Asset != null && m_Model != null && m_Root.panel != null;
            Place(m_WidthLabel, shown, m_Preview.WidthLabelAt, m_Asset?.WidthMetres ?? 0);
            Place(m_DepthLabel, shown, m_Preview.DepthLabelAt, m_Asset?.DepthMetres ?? 0);
            Place(m_HeightLabel, shown, m_Preview.HeightLabelAt, m_Asset?.HeightMetres ?? 0);
        }

        void Place(Label label, bool shown, Vector3 world, double metres)
        {
            Vector3 s = m_Preview.WorldToScreen(world, out bool inFront);
            label.SetShown(shown && inFront);
            if (!shown || !inFront)
            {
                return;
            }

            Vector2 p = RuntimePanelUtils.ScreenToPanel(m_Root.panel, new Vector2(s.x, Screen.height - s.y));
            label.text = metres.ToString("0.##", CultureInfo.InvariantCulture) + " m";
            label.style.left = p.x;
            label.style.top = p.y;
        }

        // ---------- Actions ----------

        void Changed(bool rebuild = false)
        {
            m_Dirty = true;
            if (rebuild)
            {
                Refresh();
            }
            else
            {
                m_Title.text = m_Manifest == null ? string.Empty : $"{(string.IsNullOrWhiteSpace(m_Manifest.Name) ? m_Manifest.Id : m_Manifest.Name)}  {m_Manifest.Version}  •";
                RunChecks();
            }
        }

        void Status(string message, bool error = false)
        {
            m_Status.text = message;
            m_Status.EnableInClassList("ae-status--error", error);
            m_Status.SetShown(true);
            m_Status.schedule.Execute(() => m_Status.SetShown(false)).StartingIn(error ? 12000 : 6000);
            if (error) Debug.LogWarning("Asset editor: " + message);
            else Debug.Log("Asset editor: " + message);
        }

        void AskNewPackage()
        {
            m_AskBackdrop.Clear();
            var panel = Ui.Box("os-panel", "ae-ask");
            panel.Add(Ui.Text("New package", "os-h2"));
            var id = new TextField { value = "yourname.my-buildings" };
            var name = new TextField { value = T("My buildings") };
            panel.Add(IconRow(IconKind.Tag, "Package id: lower-case, reverse-name style, such as yourname.my-buildings", id));
            panel.Add(IconRow(IconKind.Info, "Package name", name));
            var error = Ui.Raw(string.Empty, "os-small", "ae-error", "os-wrap");
            panel.Add(error);
            panel.Add(Ui.Raw(string.Format(T("Made in {0}"), Workspace), "os-tiny", "os-faint", "os-wrap"));
            var row = Ui.Box("os-row");
            row.Add(Ui.Box("os-grow"));
            row.Add(Ui.Button("Cancel", () => m_AskBackdrop.SetShown(false)));
            row.Add(Ui.Button("Create", () =>
            {
                var draft = new ModManifestDraft { Id = id.value.Trim(), Name = name.value.Trim(), Version = "0.1.0", Game = ModManifestDraft.DefaultGameRange() };
                List<string> problems = draft.Validate();
                string folder = Path.Combine(Workspace, draft.Id);
                if (problems.Count == 0 && AssetPackageFolder.IsPackageFolder(folder))
                {
                    problems.Add(string.Format(T("{0} already exists; open it instead."), folder));
                }

                if (problems.Count > 0)
                {
                    error.text = string.Join("\n", problems);
                    return;
                }

                AssetPackageFolder.WriteManifest(folder, draft);
                m_AskBackdrop.SetShown(false);
                OpenPackage(folder);
            }, "os-primary"));
            panel.Add(row);
            m_AskBackdrop.Add(panel);
            m_AskBackdrop.SetShown(true);
        }

        void OpenPackage(string folder)
        {
            if (!AssetPackageFolder.IsPackageFolder(folder))
            {
                Status(string.Format(T("{0} has no manifest.toml. Make a new package instead."), folder), error: true);
                return;
            }

            try
            {
                var errors = new List<string>();
                ModManifestDraft manifest = AssetPackageFolder.ReadManifest(folder);
                List<AssetDefinition> assets = AssetPackageFolder.ReadAssets(folder, errors);
                m_Folder = Path.GetFullPath(folder);
                m_Manifest = manifest;
                m_Assets.Clear();
                m_Assets.AddRange(assets);
                m_SavedIds.Clear();
                foreach (AssetDefinition a in assets) m_SavedIds[a] = a.Id;
                m_Dirty = false;
                m_LastPacked = null;
                Select(m_Assets.FirstOrDefault());
                if (errors.Count > 0) Status(string.Join("\n", errors), error: true);
            }
            catch (ModException e)
            {
                Status(e.Message, error: true);
            }
        }

        void Select(AssetDefinition asset)
        {
            m_Asset = asset;
            m_Model = null;
            m_Missing.Clear();
            m_Preview.ClearModel();
            if (asset != null && m_Folder != null)
            {
                string savedId = m_SavedIds.TryGetValue(asset, out string id) ? id : asset.Id;
                var probe = new AssetDefinition { Id = savedId, Model = asset.Model };
                m_Model = AssetPackageFolder.ReadModel(m_Folder, probe, m_Missing);
                string path = ModelPath(asset);
                if (m_Model != null)
                {
                    LoadPreview(path, asset);
                }
            }

            Refresh();
        }

        string ModelPath(AssetDefinition asset)
        {
            string savedId = m_SavedIds.TryGetValue(asset, out string id) ? id : asset.Id;
            return Path.Combine(AssetPackageFolder.AssetFolder(m_Folder, savedId), asset.Model.Replace('/', Path.DirectorySeparatorChar));
        }

        async void LoadPreview(string path, AssetDefinition asset)
        {
            bool ok = await m_Preview.LoadModel(path, asset);
            if (!ok && m_Preview.LoadError != null)
            {
                Status(m_Preview.LoadError, error: true);
            }
        }

        void ImportModel(string source, bool newAsset)
        {
            if (m_Folder == null)
            {
                return;
            }

            try
            {
                AssetDefinition asset = newAsset ? null : m_Asset;
                string id;
                if (asset == null)
                {
                    id = Slug(Path.GetFileNameWithoutExtension(source));
                    string baseId = id;
                    for (int n = 2; m_Assets.Any(a => a.Id == id) || Directory.Exists(AssetPackageFolder.AssetFolder(m_Folder, id)); n++)
                    {
                        id = $"{baseId}-{n}";
                    }
                }
                else
                {
                    id = m_SavedIds.TryGetValue(asset, out string saved) ? saved : asset.Id;
                }

                var missing = new List<string>();
                string model = AssetPackageFolder.ImportModel(m_Folder, id, source, missing);
                GltfInfo info = GltfInfo.ReadFile(Path.Combine(AssetPackageFolder.AssetFolder(m_Folder, id), model));

                if (asset == null)
                {
                    asset = new AssetDefinition
                    {
                        Id = id,
                        Name = Title(Path.GetFileNameWithoutExtension(source)),
                        Type = BuildingType.Residential,
                        Zones = AssetDefinition.DefaultZones(BuildingType.Residential),
                    };
                    asset.Model = model;
                    var probe = new AssetDefinition { Units = ModelUnits.Metres, Storeys = 0 }; // storeys unknown yet
                    ModelUnits? units = AssetChecks.SuggestUnits(probe, info.Bounds);
                    asset.Units = units ?? ModelUnits.Metres;
                    asset.FitTo(info.Bounds.Scaled(AssetDefinition.UnitsToMetres(asset.Units)));
                    asset.Storeys = Math.Max(1, (int)Math.Round(asset.HeightMetres / 3.2));
                    asset.Households = Math.Max(1, (int)(asset.FloorArea / 90));
                    asset.BasementLevels = 1;
                    asset.UndergroundDepthMetres = AssetDefinition.DepthFor(1);
                    m_Assets.Add(asset);
                    m_SavedIds[asset] = id;
                    if (units.HasValue)
                    {
                        Status(string.Format(T("The model looks like it was made in {0}; its size was converted to metres."), AssetDefinition.UnitsName(units.Value)));
                    }
                }
                else
                {
                    asset.Model = model;
                    asset.FitTo(info.Bounds.Scaled(AssetDefinition.UnitsToMetres(asset.Units)));
                }

                AssetPackageFolder.WriteAsset(m_Folder, asset);
                m_SavedIds[asset] = asset.Id;
                if (missing.Count > 0)
                {
                    Status(string.Format(T("Missing next to the model: {0}"), string.Join(", ", missing)), error: true);
                }

                m_Dirty = true;
                Select(asset);
            }
            catch (Exception e) when (e is ModException || e is IOException || e is FormatException || e is UnauthorizedAccessException)
            {
                Status(e.Message, error: true);
            }
        }

        /// <summary>Takes the size and a rectangular footprint from the model again, in the asset's units.</summary>
        void Measure()
        {
            if (m_Asset == null || m_Model == null)
            {
                return;
            }

            Bounds3 metres = m_Model.Bounds.Scaled(AssetDefinition.UnitsToMetres(m_Asset.Units));
            if (m_Asset.Type == BuildingType.Vehicle)
            {
                // A vehicle's typical mass follows its length.
                AssetEditing.EditVehicle(m_Asset, x => x.FitTo(metres));
            }
            else
            {
                m_Asset.FitTo(metres);
            }

            Changed(rebuild: true);
        }

        bool Save()
        {
            if (m_Folder == null || m_Manifest == null)
            {
                return false;
            }

            try
            {
                AssetPackageFolder.WriteManifest(m_Folder, m_Manifest);
                foreach (AssetDefinition a in m_Assets)
                {
                    if (!AssetDefinition.IsValidId(a.Id))
                    {
                        Status(string.Format(T("'{0}' is not a valid asset id; it was not saved."), a.Id), error: true);
                        continue;
                    }

                    if (m_SavedIds.TryGetValue(a, out string old) && old != a.Id)
                    {
                        string from = AssetPackageFolder.AssetFolder(m_Folder, old), to = AssetPackageFolder.AssetFolder(m_Folder, a.Id);
                        if (Directory.Exists(to))
                        {
                            Status(string.Format(T("An asset called '{0}' already exists."), a.Id), error: true);
                            continue;
                        }

                        if (Directory.Exists(from)) Directory.Move(from, to);
                    }

                    AssetPackageFolder.WriteAsset(m_Folder, a);
                    m_SavedIds[a] = a.Id;
                }

                m_Dirty = false;
                Refresh();
                Status(T("Saved."));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Status(e.Message, error: true);
                return false;
            }
        }

        bool Pack(string outputFolder)
        {
            // The listing picture (#404): rendered from the preview unless the author named their own.
            if (m_Folder != null && m_Manifest != null && ModThumbnail.ShouldGenerate(m_Manifest.Thumbnail))
            {
                try
                {
                    AssetPackageFolder.WriteGeneratedThumbnail(m_Folder, m_Manifest, m_Preview.RenderThumbnail(ModThumbnail.MaxWidth, ModThumbnail.MaxHeight));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Status(e.Message, error: true);
                    return false;
                }
            }

            if (!Save())
            {
                return false;
            }

            // The game's own verification on this build (#409), so the author finds problems before players do.
            try
            {
                using (ModPackage package = ModPackage.Open(m_Folder))
                {
                    ModVerificationResult check = ModVerification.Verify(package);
                    if (!check.Passed)
                    {
                        Status(string.Format(T("Not packed: the game's check failed. {0}"), string.Join(" ", check.Failures.Take(5))), error: true);
                        return false;
                    }
                }
            }
            catch (ModException e)
            {
                Status(e.Message, error: true);
                return false;
            }

            try
            {
                m_LastPacked = AssetPackageFolder.Pack(m_Folder, outputFolder);
                long size = new FileInfo(m_LastPacked).Length;
                Status(string.Format(T("Packed {0} ({1:N0} KB)."), m_LastPacked, size / 1024));
                Refresh();
                return true;
            }
            catch (Exception e) when (e is ModException || e is IOException || e is UnauthorizedAccessException)
            {
                Status(e.Message, error: true);
                return false;
            }
        }

        void InstallInGame()
        {
            if (m_LastPacked == null || !File.Exists(m_LastPacked))
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(GameModsFolder);
                string target = Path.Combine(GameModsFolder, Path.GetFileName(m_LastPacked));
                File.Copy(m_LastPacked, target, overwrite: true);
                Status(string.Format(T("Copied to {0}. Switch it on in the game's Content page."), target));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Status(e.Message, error: true);
            }
        }

        /// <summary>A file name as an asset id: "Corner House (v2)" becomes "corner-house-v2".</summary>
        public static string Slug(string name)
        {
            var sb = new StringBuilder();
            foreach (char ch in name.ToLowerInvariant())
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')) sb.Append(ch);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
            }

            string slug = sb.ToString().Trim('-');
            if (slug.Length > 64) slug = slug.Substring(0, 64).Trim('-');
            return slug.Length == 0 ? "asset" : slug;
        }

        static string Title(string fileName)
        {
            string words = string.Join(" ", fileName.Replace('_', ' ').Replace('-', ' ').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            return words.Length == 0 ? fileName : char.ToUpperInvariant(words[0]) + words.Substring(1);
        }
    }
}
