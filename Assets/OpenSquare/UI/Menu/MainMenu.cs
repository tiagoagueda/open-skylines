using System.Collections;
using System.Collections.Generic;
using OpenSquare.Core.Modding;
using OpenSquare.Presentation.Debugging;
using OpenSquare.Presentation.Tools;
using OpenSquare.Simulation;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using OpenSquare.Core.Localization;

namespace OpenSquare.UI
{
    /// <summary>
    /// The start menu: new game, scenario editor, load, mods, settings, credits, quit. Installs itself in
    /// the menu scene, so the scene needs only a camera.
    ///
    /// Developer switches: any map switch of <see cref="DevCommandLine"/>
    /// (-osmap, -osnewmap, -osrealmap, -osdemo) skips the menu straight to the
    /// city. -osuipage new|editor|load|multiplayer|mods|achievements|tutorials|settings|credits opens a page, -osuitab
    /// real|generated|existing a new-game tab (graphics|sound|music a settings
    /// tab, licence|credits|thirdparty a credits tab), -osuiconsole "command" opens the console and runs it, -osuistart presses Start on
    /// it, and -osuishot file.png saves a screenshot after a few seconds and quits.
    /// </summary>
    public sealed class MainMenu : MonoBehaviour
    {
        public enum Page
        {
            Home,
            NewGame,
            Load,
            Mods,
            Settings,
            Credits,
            ScenarioEditor,
            Achievements,
            Tutorials,
            Multiplayer,
        }

        VisualElement m_Root;
        VisualElement m_Content;
        readonly Dictionary<Page, Button> m_Nav = new Dictionary<Page, Button>();
        Page m_Page = Page.Home;
        NewGamePage.Source m_NewGameSource = NewGamePage.DefaultSource;
        NewGamePage m_NewGamePage;
        string m_PendingScenario;
        string m_PendingTutorial;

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
            if (scene.name != GameFlow.MenuScene || FindAnyObjectByType<MainMenu>() != null)
            {
                return;
            }

            if (DevCommandLine.Has("-osmap") || DevCommandLine.Has("-osnewmap") || DevCommandLine.Has("-osrealmap") || DevCommandLine.Has("-osdemo"))
            {
                SceneManager.LoadScene(GameFlow.CityScene);
                return;
            }

            new GameObject("Main Menu").AddComponent<MainMenu>();
        }

        void Awake()
        {
            GameSpeed.Paused = true;
            GitContentPanel.UpdateOnLoad(); // #405: pull content installed from git, in the background
            RepositoryPanel.CheckOnLoad(); // #362: look for updates in the repositories, in the background (never installs)
            m_Root = Ui.CreateDocument(gameObject);
            GameCatalog.OpenScenario = (entry, errors) =>
            {
                m_PendingScenario = entry.Path;
                Show(Page.NewGame);
                return true;
            };
            Build();

            string page = DevCommandLine.Value("-osuipage");
            string tab = DevCommandLine.Value("-osuitab");
            if (tab == "real") m_NewGameSource = NewGamePage.Source.RealPlace;
            if (tab == "generated") m_NewGameSource = NewGamePage.Source.Generated;
            if (tab == "existing") m_NewGameSource = NewGamePage.Source.Existing;
            switch (page)
            {
                case "new": Show(Page.NewGame); break;
                case "editor": Show(Page.ScenarioEditor); break;
                case "load": Show(Page.Load); break;
                case "mods":
                case "content": Show(Page.Mods); break;
                case "settings": Show(Page.Settings); break;
                case "credits": Show(Page.Credits); break;
                case "achievements": Show(Page.Achievements); break;
                case "tutorials": Show(Page.Tutorials); break;
                case "multiplayer": Show(Page.Multiplayer); break;
            }
        }

        IEnumerator Start()
        {
            if (DevCommandLine.Has("-osuistart") && m_NewGamePage != null)
            {
                yield return new WaitForSecondsRealtime(2f);
                m_NewGamePage.PressStart();
                yield break;
            }

            string shot = DevCommandLine.Value("-osuishot");
            if (shot == null)
            {
                yield break;
            }

            yield return new WaitForSecondsRealtime(6f);
            yield return new WaitForEndOfFrame();
            var texture = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
            texture.Apply();
            System.IO.File.WriteAllBytes(shot, texture.EncodeToPNG());
            Destroy(texture);
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }

        void Build()
        {
            m_Root.Clear();
            m_Nav.Clear();
            m_Root.Add(new Backdrop().Classes("os-fill"));

            var menu = Ui.Box("os-fill", "os-menu");
            menu.Add(BuildSidebar());

            m_Content = Ui.Box("os-content", "os-col");
            menu.Add(m_Content);
            m_Root.Add(menu);
            Tooltips.Enable(m_Root);
            Show(m_Page);
        }

        VisualElement BuildSidebar()
        {
            var frame = Ui.Box("os-sidebar", "os-col");
            var sidebar = new ScrollView(ScrollViewMode.Vertical);
            sidebar.AddToClassList("os-sidebar-scroll");
            frame.Add(sidebar);
            sidebar.Add(Ui.Raw("Open<color=#F2B544>Square</color>", "os-title")); // i18n-ignore: the name
            sidebar.Add(Ui.Text("A city builder at real scale, on real places.", "os-subtitle"));
            sidebar.Add(BuildContinue());
            sidebar.Add(BuildQuickStart());
            AddNav(sidebar, Page.NewGame, "New game");
            AddNav(sidebar, Page.Tutorials, "Tutorials");
            AddNav(sidebar, Page.ScenarioEditor, "Scenario editor");
            AddNav(sidebar, Page.Load, "Load");
            AddNav(sidebar, Page.Multiplayer, "Multiplayer");
            AddNav(sidebar, Page.Mods, "Content");
            AddNav(sidebar, Page.Achievements, "Achievements");
            AddNav(sidebar, Page.Settings, "Settings");
            AddNav(sidebar, Page.Credits, "Credits");
            sidebar.Add(Ui.Box("os-grow"));
            sidebar.Add(Ui.Button("Quit", GameFlow.Quit, "os-nav", "os-quiet"));
            sidebar.Add(Ui.Raw($"v{GameVersion.Current} · MIT · {Application.unityVersion}", "os-version")); // i18n-ignore: version and licence names
            return frame;
        }

        VisualElement m_Continue;
        Label m_ContinueDetail;
        Label m_ContinueError;

        /// <summary>
        /// "Continue" (issue #640): one click opens the newest save of any city
        /// (<see cref="SaveGames.Newest"/>), named under the button. Hidden when
        /// there is none.
        /// </summary>
        VisualElement BuildContinue()
        {
            m_Continue = Ui.Box("os-col", "os-continue");
            m_ContinueDetail = Ui.Raw(string.Empty, "os-note");
            m_ContinueError = Ui.Raw(string.Empty, "os-error", "os-wrap");
            m_Continue.With(Ui.Button("Continue", Continue, "os-big", "os-primary"), m_ContinueDetail, m_ContinueError);
            return m_Continue;
        }

        Button m_QuickStart;
        Label m_QuickStartError;

        /// <summary>"Quick start" (issue #636): one click to a first city (<see cref="NewGamePage.QuickStart"/>).</summary>
        VisualElement BuildQuickStart()
        {
            var box = Ui.Box("os-col", "os-continue");
            m_QuickStart = Ui.Button("Quick start", QuickStart, "os-big");
            // A tooltip rather than a line under it: the sidebar is already tall.
            m_QuickStart.tooltip = Translations.T("A small new town: a road to the outside, a planned starter area and the tutorial.");
            m_QuickStartError = Ui.Raw(string.Empty, "os-error", "os-wrap");
            return box.With(m_QuickStart, m_QuickStartError);
        }

        void QuickStart()
        {
            m_QuickStartError.text = string.Empty;
            var errors = new List<string>();
            if (!NewGamePage.QuickStart(errors))
            {
                m_QuickStartError.text = Translations.T("Could not start: {0}", string.Join(" ", errors));
            }
        }

        // Read again whenever a page opens: saves may have been deleted on the load page.
        void RefreshContinue()
        {
            GameEntry newest = SaveGames.Newest();
            // With no save to continue, the quick start is the first thing to press.
            m_QuickStart.EnableInClassList("os-primary", newest == null);
            m_Continue.SetShown(newest != null);
            m_ContinueDetail.text = newest == null ? string.Empty : newest.Title + "\n" + newest.Detail;
            m_ContinueError.text = string.Empty;
        }

        void Continue()
        {
            // Looked up again: the file may be gone since the button was drawn.
            GameEntry newest = SaveGames.Newest();
            if (newest == null)
            {
                RefreshContinue();
                return;
            }

            var errors = new List<string>();
            if (!GameCatalog.Open(newest, errors))
            {
                m_ContinueError.text = string.Join(" ", errors);
            }
        }

        void AddNav(VisualElement parent, Page page, [Localised] string english)
        {
            Button b = Ui.Button(english, () => Show(m_Page == page ? Page.Home : page), "os-nav");
            m_Nav[page] = b;
            parent.Add(b);
        }

        public void Show(Page page)
        {
            m_Page = page;
            RefreshContinue();
            foreach (KeyValuePair<Page, Button> pair in m_Nav)
            {
                pair.Value.SetSelected(pair.Key == page);
            }

            m_Content.Clear();
            m_Content.EnableInClassList("os-content--empty", page == Page.Home);
            switch (page)
            {
                case Page.NewGame:
                    m_NewGamePage = new NewGamePage(() => m_Root, m_NewGameSource, m_PendingScenario, tutorialId: m_PendingTutorial);
                    m_PendingScenario = null;
                    m_PendingTutorial = null;
                    m_Content.Add(m_NewGamePage.Root);
                    break;
                case Page.ScenarioEditor:
                    // The new-game flow, opening the city in the scenario editor (F9 stays a developer shortcut).
                    m_NewGamePage = new NewGamePage(() => m_Root, m_NewGameSource, editor: true);
                    m_Content.Add(m_NewGamePage.Root);
                    break;
                case Page.Load:
                    m_Content.Add(LoadPage.Build());
                    break;
                case Page.Mods:
                    m_Content.Add(ModsPage.Build());
                    break;
                case Page.Achievements:
                    m_Content.Add(AchievementsPage.Build());
                    break;
                case Page.Multiplayer:
                    m_Content.Add(MultiplayerPage.Build(() => Show(Page.Multiplayer)));
                    break;
                case Page.Tutorials:
                    // Start opens the new-game page with the tutorial chosen, on a generated map (quick, needs no download).
                    m_Content.Add(TutorialsPage.Build(t =>
                    {
                        m_PendingTutorial = t.FullId;
                        m_NewGameSource = NewGamePage.Source.Generated;
                        Show(Page.NewGame);
                    }));
                    break;
                case Page.Settings:
                    SettingsPage.Tab? tab = DevCommandLine.Value("-osuitab") switch
                    {
                        "graphics" => SettingsPage.Tab.Graphics,
                        "camera" => SettingsPage.Tab.Camera,
                        "sound" => SettingsPage.Tab.Sound,
                        "music" => SettingsPage.Tab.Music,
                        _ => null,
                    };
                    m_Content.Add(SettingsPage.Build(() => Build(), tab));
                    break;
                case Page.Credits:
                    CreditsPage.Tab? creditsTab = DevCommandLine.Value("-osuitab") switch
                    {
                        "licence" => CreditsPage.Tab.Licence,
                        "credits" => CreditsPage.Tab.Credits,
                        "thirdparty" => CreditsPage.Tab.ThirdParty,
                        "support" => CreditsPage.Tab.Support,
                        _ => null,
                    };
                    m_Content.Add(CreditsPage.Build(creditsTab));
                    break;
            }
        }

        void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame && m_Page != Page.Home && !GameConsole.OwnsKeyboard && !ToolCoordinator.TextInputActive)
            {
                Show(Page.Home);
            }
        }
    }
}
