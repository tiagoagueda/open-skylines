using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Setup;
using OpenSquare.UI;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.Tests
{
    public class TranslationTests
    {
        [TearDown]
        public void BackToEnglish() => Translations.Use(Translations.English, null);

        [Test]
        public void PoFileReadsEntriesHeadersEscapesAndSkipsFuzzy()
        {
            const string po = "msgid \"\"\nmsgstr \"\"\n\"Language: pt\\n\"\n\"Language-Name: Português\\n\"\n\n" +
                              "# a comment\nmsgid \"Start\"\nmsgstr \"Começar\"\n\n" +
                              "msgid \"Two \"\n\"lines\"\nmsgstr \"Duas \"\n\"linhas\"\n\n" +
                              "msgid \"Say \\\"hi\\\"\\n\"\nmsgstr \"Diga \\\"olá\\\"\\n\"\n\n" +
                              "#, fuzzy\nmsgid \"Unsure\"\nmsgstr \"Incerto\"\n\n" +
                              "msgid \"Empty\"\nmsgstr \"\"\n";
            PoFile file = PoFile.Parse(po);
            Assert.That(file.Headers["Language-Name"], Is.EqualTo("Português"));
            Assert.That(file.Entries["Start"], Is.EqualTo("Começar"));
            Assert.That(file.Entries["Two lines"], Is.EqualTo("Duas linhas"));
            Assert.That(file.Entries["Say \"hi\"\n"], Is.EqualTo("Diga \"olá\"\n"));
            Assert.That(file.Entries.ContainsKey("Unsure"), Is.False, "fuzzy entries are not used");
            Assert.That(file.Entries.ContainsKey("Empty"), Is.False, "untranslated entries fall back to English");
        }

        [Test]
        public void MissingTranslationsFallBackToEnglishAndFormatsFillIn()
        {
            Translations.Use("pt-PT", new Dictionary<string, string> { { "Welcome to {0}", "Bem-vindo a {0}" } });
            Assert.That(Translations.T("Welcome to {0}", "Lisboa"), Is.EqualTo("Bem-vindo a Lisboa"));
            Assert.That(Translations.T("Not translated"), Is.EqualTo("Not translated"));
        }

        [Test]
        public void ShippedLanguageFilesLoadAndTheTemplateIsThere()
        {
            // The full checks run in .NET (dotnet test DotNet/OpenSquare.Pure.sln); this one guards the shipped folder.
            // A language file's problems are warnings (issue #594): it must only load, broken entries left out.
            string folder = Path.Combine(Application.streamingAssetsPath, "Languages");
            PoFile template = PoFile.Parse(File.ReadAllText(Path.Combine(folder, "opensquare.pot")));
            Assert.That(template.Messages.Count, Is.GreaterThan(200));
            Assert.That(template.Messages.Any(m => m.Context == "unit" && m.Id == "{0} km"), Is.True);
            foreach (string po in Directory.GetFiles(folder, "*.po"))
            {
                string code = Path.GetFileNameWithoutExtension(po);
                var warnings = new System.Collections.Generic.List<string>();
                Catalog catalog = Translations.Build(code, new[] { TranslationSource.Folder(folder) }, warnings);
                Assert.That(catalog.Language, Is.Not.Empty, po);
                foreach (string warning in warnings)
                {
                    Debug.LogWarning(warning);
                }
            }

            Assert.That(Translations.Available(folder), Does.Contain(Translations.English));
        }

        [Test]
        public void CountedTextAndContexts()
        {
            Assert.That(Translations.N(1, "{0} household", "{0} households"), Is.EqualTo("1 household"));
            Assert.That(Translations.N(3, "{0} household", "{0} households"), Is.EqualTo("3 households"));
            Assert.That(Translations.TC("verb", "Load"), Is.EqualTo("Load"));
            Assert.That(UserSettings.NormaliseLanguage("en"), Is.EqualTo("en-GB"));
            Assert.That(UserSettings.NormaliseLanguage("pt_pt"), Is.EqualTo("pt-PT"));
        }

        [Test]
        public void LoadingAnUnknownLanguageStaysInEnglish()
        {
            Translations.Load("xx", Path.Combine(Application.streamingAssetsPath, "Languages"));
            Assert.That(Translations.Language, Is.EqualTo(Translations.English));
        }
    }

    public class DisplayTests
    {
        [Test]
        public void LengthsAreMetricOrImperial()
        {
            Assert.That(DisplayUnits.Length(850, UnitSystem.Metric), Is.EqualTo("850 m"));
            Assert.That(DisplayUnits.Length(12_400, UnitSystem.Metric), Is.EqualTo("12.4 km"));
            Assert.That(DisplayUnits.Length(200_000, UnitSystem.Metric), Is.EqualTo("200 km"));
            Assert.That(DisplayUnits.Length(100, UnitSystem.Imperial), Is.EqualTo("328 ft"));
            Assert.That(DisplayUnits.Length(16_093.44, UnitSystem.Imperial), Is.EqualTo("10.0 mi"));
        }

        [Test]
        public void AreasUseHectaresAndSquareKilometres()
        {
            Assert.That(DisplayUnits.Area(50_000, UnitSystem.Metric), Is.EqualTo("5 ha"));
            Assert.That(DisplayUnits.Area(96_000_000, UnitSystem.Metric), Is.EqualTo("96 km²"));
            Assert.That(DisplayUnits.Area(4046.8564224 * 10, UnitSystem.Imperial), Is.EqualTo("10 ac"));
        }

        [Test]
        public void WeekdaysAndDates()
        {
            long start = GameCalendar.ToMilliseconds(2026, 1, 1, 6, 5);
            Assert.That(GameDates.Weekday(GameCalendar.DayNumber(start)), Is.EqualTo(3), "1 January 2026 is a Thursday");
            Assert.That(GameDates.Weekday(0), Is.EqualTo(3), "1 January 1970 was a Thursday");
            Assert.That(GameDates.Day(start), Is.EqualTo("Thu 1 January 2026"));
            Assert.That(GameDates.Time(start), Is.EqualTo("06:05"));
        }
    }

    public class WebMercatorTests
    {
        [Test]
        public void PixelsRoundTrip()
        {
            foreach ((double lat, double lon) in new[] { (38.7223, -9.1393), (-33.86, 151.21), (64.13, -21.9), (0.0, 0.0) })
            {
                double2 pixel = WebMercator.ToPixel(lat, lon, 12);
                double2 back = WebMercator.ToLatLon(pixel, 12);
                Assert.That(back.x, Is.EqualTo(lat).Within(1e-9));
                Assert.That(back.y, Is.EqualTo(lon).Within(1e-9));
            }
        }

        [Test]
        public void ZoomZeroIsOneTile()
        {
            Assert.That(WebMercator.ToPixel(0, -180, 0).x, Is.EqualTo(0).Within(1e-9));
            Assert.That(WebMercator.ToPixel(0, 180, 0).x, Is.EqualTo(256).Within(1e-9));
            Assert.That(WebMercator.ToPixel(0, 0, 0).y, Is.EqualTo(128).Within(1e-9));
        }

        [Test]
        public void AreaAndRectangleAgree()
        {
            WebMercator.AreaToRectangle(38.72, -9.14, 12_000, 8_000, out double2 sw, out double2 ne);
            WebMercator.RectangleToArea(sw, ne, out double lat, out double lon, out double width, out double length);
            Assert.That(lat, Is.EqualTo(38.72).Within(1e-9));
            Assert.That(lon, Is.EqualTo(-9.14).Within(1e-9));
            Assert.That(width, Is.EqualTo(12_000).Within(0.01));
            Assert.That(length, Is.EqualTo(8_000).Within(0.01));
            // A degree of latitude is about 111 km anywhere; a degree of longitude shrinks with latitude.
            Assert.That(ne.x - sw.x, Is.EqualTo(8_000 / 111_000.0).Within(0.001));
            Assert.That(WebMercator.MetresPerDegree(60).y, Is.EqualTo(55_800).Within(200));
        }
    }

    public class NotificationTests
    {
        [SetUp]
        public void Empty() => NotificationFeed.Clear();

        [TearDown]
        public void Clean() => NotificationFeed.Clear();

        [Test]
        public void FiltersByImportanceAndAreaNewestFirst()
        {
            NotificationFeed.Post(1, NotificationArea.Finance, Importance.Info, "a");
            NotificationFeed.Post(2, NotificationArea.Transport, Importance.Warning, "b");
            NotificationFeed.Post(3, NotificationArea.Finance, Importance.Critical, "c", location: new float3(1, 2, 3));
            Assert.That(NotificationFeed.Filter(Importance.Info).Select(n => n.Title), Is.EqualTo(new[] { "c", "b", "a" }));
            Assert.That(NotificationFeed.Filter(Importance.Warning).Select(n => n.Title), Is.EqualTo(new[] { "c", "b" }));
            Assert.That(NotificationFeed.Filter(Importance.Info, new[] { NotificationArea.Finance }).Select(n => n.Title), Is.EqualTo(new[] { "c", "a" }));
            Assert.That(NotificationFeed.Items[0].HasLocation, Is.False);
            Assert.That(NotificationFeed.Items[2].HasLocation, Is.True);
            Assert.That(NotificationFeed.Items.Select(n => n.Id), Is.Ordered.Ascending);
        }

        [Test]
        public void KeepsOnlyTheMostRecent()
        {
            for (int i = 0; i < NotificationFeed.Capacity + 10; i++)
            {
                NotificationFeed.Post(i, NotificationArea.General, Importance.Info, i.ToString());
            }

            Assert.That(NotificationFeed.Items.Count, Is.EqualTo(NotificationFeed.Capacity));
            Assert.That(NotificationFeed.Items[0].Title, Is.EqualTo("10"));
        }
    }

    public class GameSetupTests
    {
        [Test]
        public void DefaultsFollowTheDecisions()
        {
            var setup = new GameSetup();
            Assert.That(setup.Mode, Is.EqualTo(GameMode.Sandbox));
            Assert.That(setup.Pace, Is.EqualTo(CalendarPace.MonthPerHour), "a month an hour (#634)");
            Assert.That(setup.Cheats, Is.EqualTo(Cheats.None));
            Assert.That(setup.TrafficSides.Road, Is.EqualTo(TrafficSide.Right));
            Assert.That(setup.TrafficSides.HeavyRail, Is.EqualTo(TrafficSide.Left));
            Assert.That(setup.TrafficSides.LightRail, Is.EqualTo(TrafficSide.Right));
            Assert.That(setup.TrafficSides.Tram, Is.EqualTo(TrafficSide.Right));
            Assert.That(setup.TrafficSides.Metro, Is.EqualTo(TrafficSide.Right));
            Assert.That(setup.Disasters, Is.EqualTo(DisasterSetting.Off));
        }

        [Test]
        public void ClonesAreIndependentAndSurviveJson()
        {
            var setup = new GameSetup
            {
                Cheats = Cheats.UnlimitedMoney | Cheats.InstantConstruction,
                Pace = CalendarPace.MonthPerHour,
                EnabledMods = new[] { "someone.props" },
            };
            setup.TrafficSides.Road = TrafficSide.Left;
            GameSetup copy = setup.Clone();
            copy.EnabledMods[0] = "changed";
            Assert.That(setup.EnabledMods[0], Is.EqualTo("someone.props"));

            var back = JsonUtility.FromJson<GameSetup>(JsonUtility.ToJson(setup));
            Assert.That(back.Has(Cheats.UnlimitedMoney), Is.True);
            Assert.That(back.Has(Cheats.GodModeDisasters), Is.False);
            Assert.That(back.Pace, Is.EqualTo(CalendarPace.MonthPerHour));
            Assert.That(back.TrafficSides, Is.EqualTo(setup.TrafficSides));
            Assert.That(back.EnabledMods, Is.EqualTo(new[] { "someone.props" }));
        }
    }

    public class MenuTests
    {
        [Test]
        public void ParsesNominatimResults()
        {
            const string json = "[{\"display_name\":\"Lisboa, Portugal\",\"lat\":\"38.7077507\",\"lon\":\"-9.1365919\"," +
                                "\"boundingbox\":[\"38.6913994\",\"38.7967584\",\"-9.2298356\",\"-9.0863328\"]},{\"display_name\":\"bad\",\"lat\":\"x\",\"lon\":\"1\"}]";
            List<PlaceSearch.Result> results = PlaceSearch.Parse(json);
            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0].Name, Is.EqualTo("Lisboa, Portugal"));
            Assert.That(results[0].Latitude, Is.EqualTo(38.7077507).Within(1e-9));
            Assert.That(results[0].Bounds[3], Is.EqualTo(-9.0863328).Within(1e-9));
        }

        [Test]
        public void ListsMapFoldersWithTheirSize()
        {
            string root = Path.Combine(Path.GetTempPath(), "os-ui-maps-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                string folder = Path.Combine(root, "Somewhere");
                Directory.CreateDirectory(folder);
                Directory.CreateDirectory(Path.Combine(root, "not a map"));
                var definition = Core.Terrain.MapDefinition.Create(12_000, 8_000);
                OpenSquare.Core.Terrain.MapStorage.WriteProcedural(folder, "Somewhere nice", definition,
                    OpenSquare.Core.Terrain.ProceduralSettings.Default(7));
                List<MapListing> maps = MapCreation.ListExisting(root);
                Assert.That(maps.Count, Is.EqualTo(1));
                Assert.That(maps[0].Name, Is.EqualTo("Somewhere nice"));
                Assert.That(maps[0].Definition.Width, Is.EqualTo(12_000));
                Assert.That(maps[0].Definition.CellSize, Is.EqualTo(8));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Test]
        public void SafeNamesAreFolderNames()
        {
            Assert.That(MapCreation.SafeName("Porto: centre/Ribeira"), Is.EqualTo("Porto_ centre_Ribeira"));
            Assert.That(MapCreation.SafeName("  "), Is.EqualTo("Real place"));
        }

        [Test]
        public void GeneratedPreviewMatchesTheMapShape()
        {
            Texture2D preview = MapCreation.Preview(24_000, 12_000, 2026, 128);
            try
            {
                Assert.That(preview.width, Is.EqualTo(128));
                Assert.That(preview.height, Is.EqualTo(64));
            }
            finally
            {
                Object.DestroyImmediate(preview);
            }
        }

        [Test]
        public void PagesBuildWithoutErrors()
        {
            Assert.That(SettingsPage.Build(null, SettingsPage.Tab.General).Query<Button>().ToList().Count, Is.GreaterThan(8));
            Assert.That(ModsPage.Build().Query<Toggle>().ToList().Count, Is.GreaterThan(0), "the core packages are listed");
            Assert.That(LoadPage.Build().Query<Label>().ToList().Count, Is.GreaterThan(0));
            foreach (NewGamePage.Source source in new[] { NewGamePage.Source.RealPlace, NewGamePage.Source.Generated, NewGamePage.Source.Existing })
            {
                var page = new NewGamePage(() => new VisualElement(), source);
                Assert.That(page.Root.Query<Button>().Where(b => b.text == "Start").ToList().Count, Is.EqualTo(1));
                if (source == NewGamePage.Source.RealPlace)
                {
                    Assert.That(page.Root.Query<PlacePicker>().ToList().Count, Is.EqualTo(1));
                }
            }
        }

        [Test]
        public void TheContentPageOpensOnTheInstalledTab()
        {
            VisualElement page = ModsPage.Build();
            TabView view = page.Q<TabView>();
            Assert.That(view.activeTab.userData, Is.EqualTo(ModsPage.Section.Installed));
            Assert.That(page.Query<Button>().Where(b => b.text == "Refresh").ToList().Count, Is.EqualTo(1), "the toolbar is with the list");
            Assert.That(page.Query<Button>().Where(b => b.text == "Check repositories").ToList(), Is.Empty);
            Ui.OpenTab(view, ModsPage.Section.Repositories);
            Assert.That(page.Query<Button>().Where(b => b.text == "Check repositories").ToList().Count, Is.EqualTo(1));
            Assert.That(page.Query<Button>().Where(b => b.text == "Refresh").ToList(), Is.Empty);
            Ui.OpenTab(view, ModsPage.Section.Git);
            Assert.That(page.Query<TextField>().ToList().Count, Is.EqualTo(4), "address, branch, user name and token");
        }

        /// <summary>
        /// Issue #597: nested under the HUD's document, the modal layer shared
        /// the HUD root's height (dialogs sat low, behind the toolbar) and its
        /// sorting order did not count against other documents. Layout is not
        /// computed in edit mode, so this checks what decides it.
        /// </summary>
        [Test]
        public void TheModalLayerIsADocumentOfItsOwnOverTheWholeScreen()
        {
            var host = new GameObject("HUD");
            UIDocument modalDocument = null;
            try
            {
                VisualElement hud = Ui.CreateDocument(host, HudLayers.Hud);
                VisualElement modal = HudLayout.ModalRoot();
                modalDocument = Object.FindObjectsByType<UIDocument>(FindObjectsSortMode.None).Single(d => d.rootVisualElement == modal);
                Assert.That(modalDocument.transform.parent, Is.Null);
                Assert.That(hud.Contains(modal), Is.False);
                Assert.That(modal.parent, Is.SameAs(hud.parent), "beside the HUD's root in the panel, not inside it");
                Assert.That(modalDocument.sortingOrder, Is.EqualTo((float)HudLayers.Modal));
                Assert.That(HudLayers.Modal, Is.GreaterThan(HudLayers.Camera).And.GreaterThan(HudLayers.Windows));
                Assert.That(modal.ClassListContains("os-fill"), Is.True);
                Assert.That(HudLayout.ModalRoot(), Is.SameAs(modal));
            }
            finally
            {
                if (modalDocument != null) Object.DestroyImmediate(modalDocument.gameObject);
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void IconsCoverEveryKind()
        {
            foreach (IconKind kind in System.Enum.GetValues(typeof(IconKind)))
            {
                var icon = new Icon(kind);
                Assert.That(icon.Kind, Is.EqualTo(kind));
            }
        }
    }
}

namespace OpenSquare.Tests
{
    using OpenSquare.Commands;
    using OpenSquare.Simulation;

    public class ConsoleTests
    {
        [SetUp]
        public void Remember() => CommandQueue.Clear();

        [TearDown]
        public void Restore()
        {
            CommandQueue.Clear();
            GameSpeed.Reset();
        }

        [Test]
        public void HelpListsTheCommandsAndUnknownOnesSaySo()
        {
            string help = ConsoleCommands.Execute("help");
            foreach (string name in new[] { "cheats", "pace", "speed", "pause", "clear", "help" })
            {
                StringAssert.Contains(name, help);
            }

            StringAssert.Contains("Unknown command", ConsoleCommands.Execute("fly"));
            Assert.That(ConsoleCommands.Execute("   "), Is.Empty);
            Assert.That(ConsoleCommands.Complete("ch"), Is.EqualTo(new[] { "cheats" }));
        }

        [Test]
        public void TheCheatsCommandSaysWhichCheatsTheGameHas()
        {
            Core.Setup.Cheats before = Core.Setup.GameSetup.Current.Cheats;
            try
            {
                Core.Setup.GameSetup.Current.Cheats = Core.Setup.Cheats.None;
                StringAssert.Contains("no cheats", ConsoleCommands.Execute("cheats"));
                Core.Setup.GameSetup.Current.Cheats = Core.Setup.Cheats.InstantConstruction;
                StringAssert.Contains(GameFlow.CheatName(Core.Setup.Cheats.InstantConstruction), ConsoleCommands.Execute("cheats"));
            }
            finally
            {
                Core.Setup.GameSetup.Current.Cheats = before;
            }
        }

        [Test]
        public void NewGameOffersEveryCheatExplainedAndOff()
        {
            var page = new NewGamePage(() => new VisualElement(), NewGamePage.Source.Generated);
            VisualElement list = page.Root.Q("cheat-list");
            Assert.That(list.ClassListContains("os-hidden"), Is.True, "the section starts off");
            var toggles = list.Query<Toggle>().ToList();
            Assert.That(toggles.Count, Is.EqualTo(System.Enum.GetValues(typeof(Core.Setup.Cheats)).Length - 1));
            Assert.That(toggles.Exists(t => t.value), Is.False);
            foreach (Core.Setup.Cheats cheat in System.Enum.GetValues(typeof(Core.Setup.Cheats)))
            {
                if (cheat != Core.Setup.Cheats.None) Assert.That(GameFlow.CheatExplanation(cheat), Is.Not.Empty, cheat.ToString());
            }
        }

        [Test]
        public void NewGameShowsFourModeCardsAndFoldsTheRestAway()
        {
            var page = new NewGamePage(() => new VisualElement(), NewGamePage.Source.Generated);
            foreach (NewGameCard card in System.Enum.GetValues(typeof(NewGameCard)))
            {
                VisualElement box = page.Root.Q("mode-" + card.ToString().ToLowerInvariant());
                Assert.That(box, Is.Not.Null, card.ToString());
                Assert.That(box.enabledSelf, Is.EqualTo(NewGameCards.IsAvailable(card)), card.ToString());
            }

            Assert.That(page.Card, Is.EqualTo(NewGameCard.Sandbox));
            Foldout advanced = page.Root.Q<Foldout>("advanced");
            Assert.That(advanced.value, Is.False, "folded away");
            Assert.That(advanced.Q("cheat-list"), Is.Not.Null);
            Assert.That(advanced.Q<DropdownField>("ruleset"), Is.Not.Null);
            Assert.That(advanced.Q<SliderInt>("difficulty-upkeep"), Is.Not.Null);
            Assert.That(page.Root.Q("difficulty"), Is.Not.Null, "the presets stay in sight");
            Assert.That(advanced.Q("difficulty"), Is.Null);

            page.ChooseCard(NewGameCard.Creative);
            VisualElement cheats = page.Root.Q("cheat-list");
            Assert.That(cheats.ClassListContains("os-hidden"), Is.False);
            Assert.That(cheats.Query<Toggle>().ToList().Count(t => t.value), Is.EqualTo(4));
            page.ChooseCard(NewGameCard.Career);
            Assert.That(page.Card, Is.EqualTo(NewGameCard.Creative), "not playable yet");
            page.ChooseCard(NewGameCard.Sandbox);
            Assert.That(cheats.Query<Toggle>().ToList().Exists(t => t.value), Is.False);

            page.ChooseDifficulty(DifficultyPreset.Hard);
            var expected = new GameSetup();
            Difficulty.Apply(expected, DifficultyPreset.Hard);
            Assert.That(page.Root.Q<SliderInt>("difficulty-money").value, Is.EqualTo(expected.StartMoneyPercent));
            Assert.That(page.Root.Q<SliderInt>("difficulty-demand").value, Is.EqualTo(expected.DemandPercent));
            Assert.That(page.Root.Q<SliderInt>("difficulty-upkeep").value, Is.EqualTo(expected.UpkeepPercent));
        }

        [Test]
        public void TheQuickStartsMapHasARoadOutAndRoomForTheStarterArea()
        {
            GameSetup quick = GameSetup.QuickStart(null);
            using var source = new Core.Terrain.ProceduralHeightSource(Core.Terrain.ProceduralSettings.Default(quick.Seed));
            Core.Terrain.MapDefinition d = Core.Terrain.MapDefinition.Create(NewGamePage.DefaultGeneratedSide, NewGamePage.DefaultGeneratedSide);
            System.Func<double, double, double> ground = (x, z) => source.HeightAt(d, new float2((float)x, (float)z)) - d.SeaLevel;
            OutsideRoadPlan road = OutsideRoadPlan.Find(d.Width, d.Length, ground);
            Assert.That(road, Is.Not.Null);
            Assert.That(road.StarterArea(d.Width, d.Length, ground).Count, Is.EqualTo(3), "homes, shops and light industry");
            Assert.That(TutorialsPage.Installed(null).Find(NewGamePage.QuickStartTutorial), Is.Not.Null);
        }

        [Test]
        public void PaceGoesThroughTheCommandQueue()
        {
            ConsoleCommands.Execute("pace week");
            Assert.That(CommandQueue.PendingCount, Is.EqualTo(1));
            ConsoleCommands.Execute("pace fortnight");
            Assert.That(CommandQueue.PendingCount, Is.EqualTo(1), "a bad pace enqueues nothing");
        }

        [Test]
        public void SpeedAndPauseAreLocal()
        {
            ConsoleCommands.Execute("speed 4");
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(4));
            ConsoleCommands.Execute("pause");
            Assert.That(GameSpeed.Paused, Is.True);
            Assert.That(CommandQueue.PendingCount, Is.EqualTo(0));
        }

        [Test]
        public void EverySettingsTabBuilds()
        {
            foreach (SettingsPage.Tab tab in System.Enum.GetValues(typeof(SettingsPage.Tab)))
            {
                VisualElement page = SettingsPage.Build(null, tab);
                TabView view = page.Q<TabView>();
                Assert.That(view, Is.Not.Null, "the tabs are a TabView");
                Assert.That(view.activeTab?.userData, Is.EqualTo(tab), "the asked-for tab is open");
                Assert.That(view.activeTab.childCount, Is.GreaterThan(0), tab + " has its page");
                Assert.That(view.activeTab.tabHeader.ClassListContains("os-selected"), Is.True, tab + " is lit");
            }
        }

        [Test]
        public void TheLanguageIsADropdownAndTheUnitsAToggleGroup()
        {
            VisualElement page = SettingsPage.Build(null, SettingsPage.Tab.General);
            Button language = page.Q<Button>("language");
            Assert.That(language, Is.Not.Null);
            var choices = (IReadOnlyList<(string name, bool enabled)>)language.userData;
            Assert.That(choices.Any(c => c.enabled), "at least English can be chosen");
            Assert.That(choices.Any(c => !c.enabled), "languages with no translation are listed greyed");
            Assert.That(page.Q<ToggleButtonGroup>("units"), Is.Not.Null);
        }

        [Test]
        public void TheThemeStylesEveryPartOfADropdownMenu()
        {
            // Popups sit outside .os-root, so the theme must darken them (#832). The class names are
            // read from Unity itself, so a Unity update that renames one fails here.
            string theme = File.ReadAllText(Path.Combine(Application.dataPath, "OpenSquare/UI/Resources/OpenSquareUI/Theme.tss"));
            var names = typeof(GenericDropdownMenu)
                .GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                .Where(f => f.FieldType == typeof(string) && f.Name.EndsWith("UssClassName", System.StringComparison.OrdinalIgnoreCase))
                .Select(f => (string)f.GetValue(null))
                .ToList();
            Assert.That(names, Is.Not.Empty);
            foreach (string part in new[] { "__container-outer", "__item", "__label", "__checkmark" })
            {
                Assert.That(names, Has.Member("unity-base-dropdown" + part));
                Assert.That(theme, Does.Contain(".unity-base-dropdown" + part), part);
            }
        }

        [Test]
        public void AchievementsAreCardsWithTheirIconInATile()
        {
            VisualElement page = AchievementsPage.Build();
            List<VisualElement> cards = page.Query<VisualElement>(className: "os-achievement").ToList();
            Assert.That(cards, Is.Not.Empty, "the core achievements are listed");
            foreach (VisualElement card in cards)
            {
                VisualElement tile = card.Q<VisualElement>(className: "os-achievement-tile");
                Assert.That(tile, Is.Not.Null);
                Assert.That(card.IndexOf(tile), Is.EqualTo(0), "the picture comes first");
                Assert.That(tile.Q<Icon>(), Is.Not.Null);
            }
        }

        [Test]
        public void TheNewGamePageOpensOnASmallGeneratedMap()
        {
            var page = new NewGamePage(() => new VisualElement());
            Assert.That(page.Root.Q<TabView>().activeTab?.userData, Is.EqualTo(NewGamePage.Source.Generated));
            Assert.That(NewGamePage.DefaultGeneratedSide, Is.EqualTo(8_000f));
            Assert.That(page.Root.Query<FloatField>().ToList().Count(f => f.value == NewGamePage.DefaultGeneratedSide / 1000f), Is.GreaterThanOrEqualTo(2));
        }

        [Test]
        public void TheNewGamePageOpensTheAskedForMapSource()
        {
            foreach (NewGamePage.Source source in System.Enum.GetValues(typeof(NewGamePage.Source)))
            {
                var page = new NewGamePage(() => new VisualElement(), source);
                TabView view = page.Root.Q<TabView>();
                Assert.That(view.activeTab?.userData, Is.EqualTo(source));
                Assert.That(view.Query<Tab>().ToList().Count(t => t.childCount > 0), Is.EqualTo(1), "only the open tab has a page");
            }

            var switching = new NewGamePage(() => new VisualElement(), NewGamePage.Source.RealPlace);
            switching.ShowSource(NewGamePage.Source.Existing);
            Assert.That(switching.Root.Q<TabView>().activeTab.userData, Is.EqualTo(NewGamePage.Source.Existing));
        }
    }
}

namespace OpenSquare.Tests
{
    public class CommandsDocTests
    {
        [Test]
        public void EveryConsoleCommandIsInTheCommandsDocument()
        {
            string doc = File.ReadAllText(Path.Combine(Application.dataPath, "..", "docs", "COMMANDS.md"));
            foreach (ConsoleCommand command in ConsoleCommands.All)
            {
                StringAssert.Contains("`" + command.Name, doc, $"docs/COMMANDS.md does not describe the console command '{command.Name}'");
            }
        }

        [Test]
        public void TheCreditsLeadToTheSourceAndToReportingAnIssue()
        {
            VisualElement page = CreditsPage.Build(CreditsPage.Tab.Licence);
            Button source = page.Q<Button>("source-code"), report = page.Q<Button>("report-issue");
            Assert.That(source, Is.Not.Null);
            Assert.That(report, Is.Not.Null);
            Assert.That(source.tooltip, Is.EqualTo(CreditsPage.SourceCodeUrl));
            Assert.That(report.tooltip, Is.EqualTo(CreditsPage.ReportIssueUrl));

            // The non-affiliation notice travels with the build in the credits text (#621).
            Core.Licences.LicenceFiles.Entry credits = CreditsPage.Files().Find(f => f.Name == Core.Licences.LicenceFiles.Credits);
            string text = Regex.Replace(File.ReadAllText(credits.Path), @"\s+", " ");
            Assert.That(text, Does.Contain("not affiliated with, endorsed by or sponsored by Colossal Order"));
        }

        [Test]
        public void EveryInspectCardCanBeCreated()
        {
            // A card's shared instance is built in its static constructor: a static field declared
            // after it, but read while it is built, throws there and the card never opens (#617).
            var cards = typeof(InspectPanel).Assembly.GetTypes()
                .Where(t => !t.IsAbstract && typeof(IInspector).IsAssignableFrom(t))
                .ToList();
            Assert.That(cards, Is.Not.Empty);
            foreach (System.Type card in cards)
            {
                Assert.DoesNotThrow(() => System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(card.TypeHandle), card.Name);
            }
        }

        [Test]
        public void EveryIconHasAShape()
        {
            foreach (KeyValuePair<IconKind, string> pair in Icon.Lucide)
            {
                Assert.That(LucideIcons.Shapes.ContainsKey(pair.Value), $"{pair.Key}: Lucide icon '{pair.Value}' is not generated");
                Assert.That(SvgShapes.Parse(LucideIcons.Shapes[pair.Value]).Count, Is.GreaterThan(0), pair.Value);
            }
        }

        [Test]
        public void SvgArcsEndWhereTheyShould()
        {
            var segments = new List<SvgShapes.Segment>();
            SvgShapes.ParsePath("M2 12a10 10 0 0 1 20 0M4 4l2 2h3v-1c0 1 2 2 3 2s1 1 2 1q1 1 2 2t2 2z", segments);
            Assert.That(segments[0].Op, Is.EqualTo(SvgShapes.Op.Move));
            Vector2 arcEnd = segments[segments.FindIndex(1, x => x.Op == SvgShapes.Op.Move) - 1].C;
            Assert.That(arcEnd.x, Is.EqualTo(22f).Within(1e-3f));
            Assert.That(arcEnd.y, Is.EqualTo(12f).Within(1e-3f));
            Assert.That(segments.Last().Op, Is.EqualTo(SvgShapes.Op.Close));

            // Packed arc flags, as Lucide writes them.
            segments.Clear();
            SvgShapes.ParsePath("M10 10a2 2 0 012-2", segments);
            Assert.That(segments.Last().C.x, Is.EqualTo(12f).Within(1e-3f));
            Assert.That(segments.Last().C.y, Is.EqualTo(8f).Within(1e-3f));
        }
    }
}

namespace OpenSquare.Tests
{
    public class ScenarioMenuTests
    {
        [Test]
        public void TheShippedScenarioIsListed()
        {
            var errors = new List<string>();
            List<ScenarioInfo> scenarios = ScenarioCatalog.List(errors);
            ScenarioInfo river = scenarios.FirstOrDefault(s => s.FullId == "core.scenarios/river-town");
            Assert.That(river, Is.Not.Null, string.Join("; ", errors));
            Assert.That(river.RulesetId, Is.EqualTo("core.rules-portugal/portugal"));
            Assert.That(river.StartCalendarMs.HasValue, Is.True);
            Assert.That(river.Objectives.Count, Is.GreaterThan(0));
            Assert.That(river.LockedFeatures, Is.GreaterThan(0));
            Assert.That(GameCatalog.ListScenarios().Any(e => e.Path == river.FullId), Is.True);
        }

        [Test]
        public void ChoosingAScenarioFixesTheRulesAndTheStart()
        {
            var page = new NewGamePage(() => new VisualElement(), NewGamePage.Source.Generated, "core.scenarios/river-town");
            DropdownField rules = page.Root.Q<DropdownField>("ruleset");
            Assert.That(rules.enabledSelf, Is.False, "a scenario imposes its ruleset");
            Assert.That(page.Root.Query<Label>().Where(l => l.text == "River town").ToList().Count, Is.EqualTo(1));
        }

        [Test]
        public void TerraformIsALockableTool()
        {
            Assert.That(Core.Rules.Features.Terraform, Is.EqualTo("tool.terraform"));
            Assert.That(new HudTool().Feature, Is.Empty, "tools are open unless they name a feature");
        }

        [Test]
        public void AGroupWithAMenuFoldsIntoOneButtonWithOptions()
        {
            HudRegistry.Clear();
            try
            {
                HudRegistry.Register(new HudTool { Id = "t.a", Group = "Roads" });
                HudRegistry.Register(new HudTool { Id = "t.b", Group = "Roads" });
                Assert.That(HudRegistry.MenuOf("Roads"), Is.Null, "groups sit on the toolbar unless folded");

                HudRegistry.Register(new HudMenu { Group = "Roads", Name = "Roads", Icon = IconKind.Road });
                HudRegistry.Register(new HudMenu { Group = "Roads", Name = "Roads", Icon = IconKind.CurvedRoad });
                Assert.That(HudRegistry.Menus.Count, Is.EqualTo(1), "a second menu for a group replaces the first");
                Assert.That(HudRegistry.MenuOf("Roads").Icon, Is.EqualTo(IconKind.CurvedRoad));

                HudRegistry.Register(new HudMenuOption { Id = "o.1", Group = "Roads", Row = "presets", Name = "One" });
                HudRegistry.Register(new HudMenuOption { Id = "o.1", Group = "Roads", Row = "presets", Name = "Uno" });
                HudRegistry.Register(new HudMenuOption { Id = "o.2", Group = "Roads", Row = "vertical", Name = "Two" });
                Assert.That(HudRegistry.Options.Select(o => o.Name), Is.EqualTo(new[] { "Uno", "Two" }), "same id replaces, in place");

                HudRegistry.UnregisterOption("o.2");
                Assert.That(HudRegistry.Options.Count, Is.EqualTo(1));
            }
            finally
            {
                HudRegistry.Clear();
            }
        }

        [Test]
        public void TheRoadsSubmenuShowsOnlyTheRowsOfTheToolInHand()
        {
            // #875: the straight road's submenu covered the middle of the screen with every row.
            const Presentation.Tools.RoadTool.Mode straight = Presentation.Tools.RoadTool.Mode.StraightRoad;
            const Core.Roads.RoadVerticalMode terrain = Core.Roads.RoadVerticalMode.FollowTerrain;
            const Core.Roads.RoadVerticalMode tunnel = Core.Roads.RoadVerticalMode.ConstantSlopeTunnel;

            Assert.That(Hud.RoadRowShown("presets", straight, terrain, false), Is.True);
            Assert.That(Hud.RoadRowShown("street", straight, terrain, false), Is.True);
            Assert.That(Hud.RoadRowShown("tram-gauge", straight, terrain, false), Is.True, "the tram gauge with the road being drawn");
            Assert.That(Hud.RoadRowShown("tram-gauge", Presentation.Tools.RoadTool.Mode.Bulldoze, terrain, false), Is.False);
            Assert.That(Hud.RoadRowShown("roundabout", straight, terrain, false), Is.False, "roundabout sizes with the roundabout only");
            Assert.That(Hud.RoadRowShown("roundabout", Presentation.Tools.RoadTool.Mode.Roundabout, terrain, false), Is.True);
            Assert.That(Hud.RoadRowShown("grid", straight, terrain, false), Is.False);
            Assert.That(Hud.RoadRowShown("grid", Presentation.Tools.RoadTool.Mode.Grid, terrain, false), Is.True);
            Assert.That(Hud.RoadRowShown("dig", straight, terrain, false), Is.False, "the dig method in tunnel mode only");
            Assert.That(Hud.RoadRowShown("dig", straight, tunnel, false), Is.True);
            Assert.That(Hud.RoadRowShown("bridge", straight, terrain, false), Is.False, "following the terrain builds no viaduct");
            Assert.That(Hud.RoadRowShown("bridge", Presentation.Tools.RoadTool.Mode.CurvedRoad, tunnel, false), Is.True);
            Assert.That(Hud.RoadRowShown("speed", Presentation.Tools.RoadTool.Mode.Upgrade, terrain, false), Is.True, "the upgrade tool signs roads at it");
            Assert.That(Hud.RoadRowShown("vertical", Presentation.Tools.RoadTool.Mode.Upgrade, terrain, false), Is.False);
            Assert.That(Hud.RoadRowShown("street", Presentation.Tools.RoadTool.Mode.Bulldoze, terrain, false), Is.False);
            Assert.That(Hud.RoadRowShown("street", Presentation.Tools.RoadTool.Mode.None, terrain, true), Is.True, "a second deck takes the chosen road");
            Assert.That(Hud.RoadRowShown("presets", Presentation.Tools.RoadTool.Mode.None, terrain, false), Is.True);
            Assert.That(Hud.RoadRowShown("a-package-row", Presentation.Tools.RoadTool.Mode.Junction, terrain, false), Is.True, "rows it does not know stay");
        }

        [Test]
        public void EveryRoadPresetHasAPictogramOfItsOwn()
        {
            var icons = Core.Roads.Lanes.RoadPresets.BuiltIn().Select(Hud.RoadPresetIcon).ToList();
            Assert.That(icons, Is.Unique, "presets are told apart by their pictograms");
            foreach (string icon in icons)
            {
                Assert.That(LucideIcons.Shapes.ContainsKey(icon), Is.True, $"{icon} is in the Lucide set");
            }
        }
    }
}

namespace OpenSquare.Tests
{
    public class StyleSheetTests
    {
        const string UssPath = "Assets/OpenSquare/UI/Resources/OpenSquareUI/Common.uss";

        [Test]
        public void TheUiStyleSheetLoads()
        {
            StyleSheet sheet = Resources.Load<StyleSheet>(Ui.ResourceFolder + "Common");
            Assert.That(sheet, Is.Not.Null, "Resources/" + Ui.ResourceFolder + "Common.uss did not import; every screen would draw unstyled");
            // Unity marks a sheet that parsed with errors; a player build then skips its broken rules.
            var flag = typeof(StyleSheet).GetProperty("importedWithErrors",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (flag != null)
            {
                Assert.That((bool)flag.GetValue(sheet), Is.False, UssPath + " has parse errors; see the Console when it imports");
            }
        }

        /// <summary>
        /// Declarations outside any rule (a selector cut off by a merge) make
        /// the whole sheet fail to parse in a player build.
        /// </summary>
        [Test]
        public void EveryDeclarationIsInsideARule()
        {
            string text = Regex.Replace(File.ReadAllText(UssPath), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
            int depth = 0, line = 1;
            var outside = new System.Text.StringBuilder();
            foreach (char c in text)
            {
                if (c == '\n') line++;
                if (c == '{')
                {
                    Assert.That(depth, Is.EqualTo(0), $"{UssPath}:{line}: a rule opens inside another rule");
                    Assert.That(outside.ToString().Trim(), Is.Not.Empty, $"{UssPath}:{line}: a rule has no selector");
                    depth++;
                    outside.Clear();
                }
                else if (c == '}')
                {
                    depth--;
                    Assert.That(depth, Is.EqualTo(0), $"{UssPath}:{line}: a closing brace has no rule");
                }
                else if (depth == 0)
                {
                    outside.Append(c);
                    Assert.That(c, Is.Not.EqualTo(';'), $"{UssPath}:{line}: a declaration outside any rule (selector missing?)");
                }
            }

            Assert.That(depth, Is.EqualTo(0), $"{UssPath}: a rule is not closed");
        }
    }
}
