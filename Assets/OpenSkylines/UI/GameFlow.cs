using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Moves between the start menu and a running city. The UI never changes
    /// simulation state while a game runs (that is what commands are for);
    /// these are the two moments where a world is set up or thrown away.
    /// </summary>
    public static class GameFlow
    {
        public const string MenuScene = "Menu";
        public const string CityScene = "Sandbox";

        /// <summary>True while the start menu is showing (the simulation is paused and holds no city).</summary>
        public static bool InMenu => SceneManager.GetActiveScene().name == MenuScene;

        /// <summary>This machine is starting a multiplayer game from the lobby (docs/MULTIPLAYER.md, "Lobby"): new games and saves then load the handshake's content set.</summary>
        static bool MultiplayerStart => Core.Multiplayer.LobbyStart.IsArmed;

        /// <summary>
        /// The community packages the handshake's digest was made from
        /// (<c>MultiplayerContent.Fill</c>). The multiplayer runtime
        /// may set it to what it hashed; by default the Content page's choice.
        /// </summary>
        public static System.Func<IEnumerable<string>> MultiplayerMods = () => UserSettings.Current.LastSetup.EnabledMods;

        /// <summary>
        /// Starts a game on <paramref name="map"/> (already built or loaded)
        /// with <paramref name="setup"/>: loads the chosen packages and ruleset,
        /// resets the clocks and the command log, opens the map and the city
        /// scene. Returns false with reasons when the packages or ruleset
        /// cannot be loaded; the map is then left closed.
        /// With <paramref name="editor"/> the city opens in the scenario editor
        /// (<see cref="GameSession.IsScenarioEditor"/>); a chosen scenario then
        /// gives only its ruleset, date and money: its locks and objectives
        /// are not applied, since the editor is where the starting point is made.
        /// A scenario that brings its own map (<see cref="Scenario.MapPath"/>)
        /// starts on it instead of <paramref name="map"/> (which may then be
        /// null), and from its starting city when it has one.
        /// </summary>
        public static bool StartGame(GameSetup setup, TerrainMap map, string mapName, List<string> errors, string mapFolder = null, bool editor = false)
        {
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            IEnumerable<ModRequest> requests = MultiplayerStart
                ? MultiplayerContent.Requests(installed, MultiplayerMods()) // exactly the set compared at the handshake
                : installed
                    .Where(p => p.Manifest.IsCore || setup.EnabledMods.Contains(p.Id))
                    .Select(p => p.Id)
                    .Distinct()
                    .Select(id => new ModRequest(id))
                    .ToList();
            installed.ForEach(p => p.Dispose());

            // Clear the old session first: starting a scenario queues the command that locks its features.
            ResetSessionState();
            Scenarios.Clear();
            bool scenario = setup.Mode == GameMode.Scenario && !string.IsNullOrEmpty(setup.ScenarioId);
            string ruleset = string.IsNullOrEmpty(setup.RulesetId) ? null : setup.RulesetId;
            bool started = scenario && !editor
                ? GameContent.StartScenario(requests.ToList(), setup.ScenarioId, errors)
                : scenario // editing a scenario: its ruleset is imposed, nothing locked
                    ? GameContent.StartGame(requests.ToList(), ruleset, null, errors)
                    : GameContent.StartGame(requests.ToList(), null, ruleset, errors);
            if (!started)
            {
                map?.Dispose();
                CommandQueue.Clear();
                return false;
            }

            // A scenario that names its map starts on it, whatever was picked (map may be null then),
            // and from its starting city when it has one (docs/RULESETS.md "A scenario's map and city").
            SaveFile startingCity = null;
            if (scenario)
            {
                bool found;
                try
                {
                    found = ScenarioContent.Find(setup.ScenarioId, errors, out string scenarioMap, out byte[] cityBytes);
                    if (found && scenarioMap != null)
                    {
                        TerrainMap own = MapStorage.Load(scenarioMap, out string ownName);
                        map?.Dispose();
                        map = own;
                        mapName = ownName;
                        mapFolder = scenarioMap;
                        if (cityBytes != null)
                        {
                            startingCity = SaveFile.Read(new System.IO.MemoryStream(cityBytes));
                        }
                    }
                }
                catch (System.Exception e)
                {
                    Debug.LogException(e);
                    errors.Add(e.Message);
                    found = false;
                }

                if (!found)
                {
                    map?.Dispose();
                    Scenarios.Clear();
                    CommandQueue.Clear();
                    return false;
                }
            }

            if (map == null)
            {
                errors.Add(Translations.T("Pick a map first."));
                Scenarios.Clear();
                CommandQueue.Clear();
                return false;
            }

            if (scenario && Scenarios.Current != null)
            {
                // The scenario's start wins over the screen's; its ruleset is now imposed.
                setup.StartCalendarMs = Scenarios.Current.StartCalendarMs ?? setup.StartCalendarMs;
                setup.StartMoneyCents = Scenarios.Current.StartMoneyCents ?? setup.StartMoneyCents;
                setup.RulesetId = Rules.Current?.FullId ?? setup.RulesetId;
            }

            // A starting city goes on from the day it was made on: its buildings and people have dates.
            if (startingCity != null) setup.StartCalendarMs = startingCity.Header.CalendarMs;

            Rules.SetGodMode(setup.Has(Cheats.GodModeGovernment));
            GameSetup.Current = setup.Clone();
            GameSetup.Current.Achievements = GameAchievements.ForNewGame(editor); // what the player's achievements unlock
            GameSession.IsScenarioEditor = editor;
            UserSettings.Current.ReloadLanguage(); // the game's packages may bring translations
            ResetClock(setup);
            GameSpeed.Reset();

            MapSession.Open(map, mapName, mapFolder);
            if (startingCity == null)
            {
                PlaceRealWorldAssets(setup);
            }
            else if (!RestoreStartingCity(startingCity, setup, editor, errors))
            {
                Scenarios.Clear();
                CommandQueue.Clear();
                return false;
            }

            NotificationFeed.Post(setup.StartCalendarMs, NotificationArea.General, Importance.Notable,
                Translations.T("Welcome to {0}", mapName),
                editor
                    ? Translations.T("Scenario editor: terraforming and building are free. F9 switches to game prices.")
                    : setup.Mode == GameMode.Sandbox || Scenarios.Current == null
                        ? Translations.T("Sandbox: build what you like. Time runs at {0}.", PaceName(setup.Pace))
                        : Translations.T("Scenario {0}: {1}", Scenarios.Current.Name, Scenarios.Current.Description));
            if (scenario && Scenarios.Current != null)
            {
                foreach (Objective objective in Scenarios.Current.Objectives)
                {
                    NotificationFeed.Post(setup.StartCalendarMs, NotificationArea.General, objective.Optional ? Importance.Info : Importance.Notable,
                        objective.Optional ? Translations.T("Optional objective: {0}", objective.Text) : Translations.T("Objective: {0}", objective.Text),
                        source: "scenario");
                }
            }

            if (setup.Cheats != Cheats.None)
            {
                NotificationFeed.Post(setup.StartCalendarMs, NotificationArea.General, Importance.Info,
                    Translations.T("Cheats on: {0}", CheatList(setup.Cheats)));
            }

            SceneManager.LoadScene(CityScene);
            return true;
        }

        /// <summary>
        /// On a map made from a real place, queues the placing of every asset
        /// whose [location] lies on it (a landmark where it stands in reality,
        /// docs/ASSETS.md "Real-world location"). When the new game imports the
        /// existing city (<see cref="GameSetup.ImportExistingCity"/>, or the
        /// developer switch -osimportcity), <see cref="CityImport"/> then builds
        /// its streets, stands its buildings (after the landmarks, so a building
        /// under one is left out) and settles the census population in their
        /// homes, in batches with a progress panel (docs/MAPS.md "Importing the
        /// existing city"). Only for a new game: a saved game keeps what the
        /// player left standing.
        /// </summary>
        static void PlaceRealWorldAssets(GameSetup setup)
        {
            PlaceAssetsCommand.EnqueueRealWorld();
            if (setup.ImportExistingCity || Presentation.Debugging.DevCommandLine.Has("-osimportcity")) CityImport.Begin();
        }

        /// <summary>
        /// Builds a scenario's starting city (a save made in the scenario
        /// editor and exported with it) into the world of a game being started.
        /// Everything in the city comes from the save; what belongs to the new
        /// game stays the new game's: its setup, editor or game mode, nothing
        /// terraformed yet, an empty timeline and the pace chosen now. The
        /// scenario's locks, queued already, apply on the first tick. The map
        /// must be open.
        /// </summary>
        static bool RestoreStartingCity(SaveFile city, GameSetup setup, bool editor, List<string> errors)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                RecreateWorld();
                world = World.DefaultGameObjectInjectionWorld;
            }

            GameSetup current = GameSetup.Current;
            var warnings = new List<string>();
            try
            {
                WorldSaver.Restore(world.EntityManager, city.Chunks, SaveRegistry.Sections, warnings);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                errors.Add(Translations.T("The scenario's starting city could not be read: {0}", e.Message));
                MapSession.Close();
                RecreateWorld();
                return false;
            }

            GameSetup.Current = current;
            GameSession.IsScenarioEditor = editor;
            GameSession.TerraformSpent = 0;
            NotificationFeed.Clear();
            using (EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock)))
            {
                if (query.TryGetSingleton(out SimClock clock))
                {
                    clock.Pace = setup.Pace;
                    ClockSaveSection.Set(world.EntityManager, clock);
                }
            }

            foreach (string w in warnings)
            {
                Debug.LogWarning("OpenSkylines: starting city: " + w);
            }

            return true;
        }

        /// <summary>
        /// Leaves the city for the start menu, throwing the world away. No
        /// asset date rule or override outlives the game (loading another
        /// game from the city instead begins its own, before it leaves).
        /// </summary>
        public static void ReturnToMenu() => ReturnToMenu(AssetDateOverrides.EndGame);

        static void ReturnToMenu(System.Action then)
        {
            void Loaded(Scene scene, LoadSceneMode mode)
            {
                SceneManager.sceneLoaded -= Loaded;
                // The city's views are gone now, so nothing reads the map any more.
                MapSession.Close();
                Scenarios.Clear();
                RecreateWorld();
                ResetSessionState();
                GameSpeed.Paused = true;
                then?.Invoke();
            }

            SceneManager.sceneLoaded += Loaded;
            SceneManager.LoadScene(MenuScene);
        }

        /// <summary>
        /// Opens a saved game: checks that its map and packages are here,
        /// loads the packages and ruleset it was played with, then builds a
        /// fresh world from it and opens the city, paused. From a running
        /// city, the city is left first. Returns false with reasons when the
        /// save cannot be opened; the running game is then untouched.
        /// </summary>
        public static bool LoadGame(string path, List<string> errors)
        {
            SaveFile file = SaveGames.Open(path, errors);
            return file != null && OpenSave(file, errors, null);
        }

        /// <summary>
        /// Opens a city from a save held in memory, as <see cref="LoadGame"/>
        /// opens one from a file: the before and after comparison
        /// (<see cref="BeforeAfterSession"/>) puts the city back this way after
        /// its replays. <paramref name="opened"/> runs once the world is restored.
        /// </summary>
        public static bool ReopenCity(SaveFile file, List<string> errors, System.Action opened) => OpenSave(file, errors, opened);

        /// <summary>
        /// Opens a save a multiplayer session sent (a join in progress, a game
        /// start, a resync; docs/MULTIPLAYER.md "Join in progress") as
        /// <see cref="LoadGame"/> opens a file, but quietly: nothing is posted
        /// to the timeline, which is part of the state every machine must
        /// share (warnings go to the log). <paramref name="opened"/> runs once
        /// the world is restored; <paramref name="failed"/> when it fails after
        /// this returned true (leaving a running city first).
        /// </summary>
        public static bool OpenSessionSave(SaveFile file, List<string> errors, System.Action opened, System.Action<List<string>> failed) =>
            OpenSave(file, errors, opened, failed, quiet: true);

        static bool OpenSave(SaveFile file, List<string> errors, System.Action opened, System.Action<List<string>> failed = null, bool quiet = false)
        {
            // Everything that can fail without changing the running game first.
            MapSaveSection.Reference map = MapSaveSection.Resolve(file, errors);
            if (map == null)
            {
                return false;
            }

            SaveHeader header = file.Header;
            string ruleset = string.IsNullOrEmpty(header.RulesetId) ? null : header.RulesetId;
            IEnumerable<ModRequest> requests = SaveGames.ModRequests(header);
            if (MultiplayerStart)
            {
                // A multiplayer game loads exactly the set compared at the handshake, not the save's own list.
                List<ModPackage> installed = GameContent.FindInstalled(errors);
                requests = MultiplayerContent.Requests(installed, MultiplayerMods());
                installed.ForEach(p => p.Dispose());
            }

            if (!GameContent.StartGame(requests, header.RulesetImposed ? ruleset : null,
                    header.RulesetImposed ? null : ruleset, errors))
            {
                return false;
            }

            if (InMenu)
            {
                if (!Restore(file, map, errors, quiet)) return false;
                opened?.Invoke();
                return true;
            }

            ReturnToMenu(() =>
            {
                var late = new List<string>();
                if (!Restore(file, map, late, quiet))
                {
                    if (failed != null)
                    {
                        failed(late);
                        return;
                    }

                    NotificationFeed.Post(header.CalendarMs, NotificationArea.General, Importance.Warning,
                        Translations.T("Could not open {0}", header.Title), string.Join(" ", late));
                    return;
                }

                opened?.Invoke();
            });
            return true;
        }

        static bool Restore(SaveFile file, MapSaveSection.Reference map, List<string> errors, bool quiet = false)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                RecreateWorld();
                world = World.DefaultGameObjectInjectionWorld;
            }

            ResetSessionState();
            var warnings = new List<string>();
            try
            {
                MapSession.Open(map.Open(out string mapName), mapName, map.Folder);
                WorldSaver.Restore(world.EntityManager, file.Chunks, SaveRegistry.Sections, warnings);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                errors.Add(e.Message);
                MapSession.Close();
                RecreateWorld();
                return false;
            }

            GameSpeed.Reset();
            GameSpeed.Paused = true;
            SceneManager.LoadScene(CityScene);
            if (!quiet)
            {
                NotificationFeed.Post(file.Header.CalendarMs, NotificationArea.General, Importance.Info,
                    Translations.T("Loaded {0}", file.Header.Title));
            }

            foreach (string w in warnings)
            {
                Debug.LogWarning("OpenSkylines: " + w);
                if (!quiet) NotificationFeed.Post(file.Header.CalendarMs, NotificationArea.General, Importance.Warning, w);
            }

            return true;
        }

        public static void Quit()
        {
            s_QuitConfirmed = true;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        // ---------- Asking to save before leaving a city ----------

        /// <summary>
        /// Set by the HUD while a city runs: asks whether to save first, then
        /// calls the action it is given (after saving, or straight away), or
        /// nothing when the player cancels.
        /// </summary>
        public static System.Action<System.Action> AskBeforeLeaving;

        static bool s_QuitConfirmed;

        /// <summary>
        /// Runs <paramref name="leave"/> now, or once the player has chosen to
        /// save or not when the city has changed since it was last saved.
        /// </summary>
        public static void LeaveCity(System.Action leave)
        {
            if (InMenu || AskBeforeLeaving == null || !SaveGames.HasUnsavedChanges)
            {
                leave();
                return;
            }

            AskBeforeLeaving(leave);
        }

        // ---------- The end of a scenario ----------

        /// <summary>
        /// The scenario-end question's "Keep playing": queues the command that
        /// records the choice and switches to sandbox rules after a loss, or
        /// after a win when the scenario's <c>continue_with</c> says so.
        /// </summary>
        public static void PlayOnAfterScenario(Core.Rules.ScenarioOutcome outcome, Core.Rules.UnlockMode current)
        {
            Core.Rules.ScenarioContinuation continuation = Scenarios.Current?.ContinueWith ?? Core.Rules.ScenarioContinuation.ScenarioRules;
            CommandQueue.Enqueue(new PlayOnAfterScenarioCommand(Core.Rules.ScenarioEnd.ModeAfterPlayingOn(outcome, continuation, current)));
        }

        /// <summary>The scenario-end question's "Main menu": asks to save first, as leaving always does.</summary>
        public static void StopAfterScenario() => AskThenReturnToMenu();

        /// <summary>The pause menu's "Quit to the main menu": asks to save first.</summary>
        public static void AskThenReturnToMenu() => LeaveCity(ReturnToMenu);

        /// <summary>The pause menu's "Quit the game": asks to save first.</summary>
        public static void AskThenQuit() => LeaveCity(Quit);

        /// <summary>
        /// Opens a saved game, asking first to save the running city. Returns
        /// false with reasons when it fails straight away; once the player
        /// was asked, a later failure is posted to the timeline instead.
        /// </summary>
        public static bool AskThenLoadGame(string path, string title, List<string> errors)
        {
            if (InMenu || AskBeforeLeaving == null || !SaveGames.HasUnsavedChanges)
            {
                return LoadGame(path, errors);
            }

            AskBeforeLeaving(() =>
            {
                var late = new List<string>();
                if (!LoadGame(path, late))
                {
                    NotificationFeed.Post(CalendarNow(), NotificationArea.General, Importance.Warning,
                        Translations.T("Could not open {0}", title), string.Join(" ", late));
                }
            });
            return true;
        }

        static long CalendarNow()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return 0;
            using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }

        // The window's close button and Alt+F4 ask too.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void InstallQuitGuard()
        {
            s_QuitConfirmed = false;
            AskBeforeLeaving = null;
            Application.wantsToQuit -= WantsToQuit;
            Application.wantsToQuit += WantsToQuit;
        }

        static bool WantsToQuit()
        {
            // Unattended runs (a screenshot from the command line) quit on their own.
            if (s_QuitConfirmed || Application.isBatchMode || HasSwitch("-osscreenshot") ||
                InMenu || AskBeforeLeaving == null || !SaveGames.HasUnsavedChanges)
            {
                return true;
            }

            AskBeforeLeaving(Quit);
            return false;
        }

        static bool HasSwitch(string name) => System.Environment.GetCommandLineArgs().Contains(name);

        public static string PaceName(CalendarPace pace) => pace switch
        {
            CalendarPace.WeekPerHour => Translations.T("1 week per hour"),
            CalendarPace.MonthPerHour => Translations.T("1 month per hour"),
            _ => Translations.T("1 day per hour"),
        };

        public static string CheatName(Cheats cheat) => cheat switch
        {
            Cheats.UnlimitedMoney => Translations.T("Unlimited money"),
            Cheats.UnlimitedResources => Translations.T("Unlimited resources"),
            Cheats.TakeMunicipalityWithoutElection => Translations.T("Take the municipality without an election"),
            Cheats.InstantConstruction => Translations.T("Instant construction"),
            Cheats.GodModeDisasters => Translations.T("God mode disasters"),
            Cheats.GodModeGovernment => Translations.T("God mode: act as the central government"),
            Cheats.AnyEraAssets => Translations.T("Every asset at any date"),
            _ => cheat.ToString(),
        };

        static string CheatList(Cheats cheats) => string.Join(", ",
            System.Enum.GetValues(typeof(Cheats)).Cast<Cheats>().Where(c => c != Cheats.None && (cheats & c) == c).Select(CheatName));

        static void ResetSessionState()
        {
            CityImport.Stop();
            CommandQueue.Clear();
            NotificationFeed.Clear();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            Core.Rules.ScenarioDraft.Current = null; // the scenario editor starts its draft from the new game's setup
            TerrainRenderer.Overlay = null;
            // The next tick starts a fresh economy with the new game's seed and date.
            Core.Economy.EconomySession.Reset();
            OpenSkylines.Core.People.CityMarkets.Reset();
            // The neighbouring municipalities are seeded again from the new game's map and seed (or read from the save).
            OpenSkylines.Core.Territory.NeighbourSession.Clear();
            // Nothing bought or sold by god mode yet (issue #330; a save reads its own).
            OpenSkylines.Core.Politics.NationalAssets.Reset();
        }

        /// <summary>Starts both clocks again from the setup's seed, date and pace.</summary>
        static void ResetClock(GameSetup setup)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            EntityManager entities = world.EntityManager;
            using EntityQuery query = entities.CreateEntityQuery(typeof(SimClock));
            SimClock clock = SimClock.Create(setup.Seed, setup.StartCalendarMs, setup.Pace);
            if (query.TryGetSingletonEntity<SimClock>(out Entity entity))
            {
                entities.SetComponentData(entity, clock);
            }
            else
            {
                Entity created = entities.CreateEntity(typeof(SimClock));
                entities.SetComponentData(created, clock);
            }
        }

        /// <summary>
        /// Throws away every entity (roads, the clock...) by replacing the
        /// default world with a fresh one, the cleanest way back to an empty city.
        /// </summary>
        static void RecreateWorld()
        {
            World old = World.DefaultGameObjectInjectionWorld;
            if (old != null && old.IsCreated)
            {
                old.Dispose();
            }

            DefaultWorldInitialization.Initialize("Default World", false);
        }
    }
}
