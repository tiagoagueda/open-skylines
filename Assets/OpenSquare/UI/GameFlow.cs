using System.Collections.Generic;
using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core.Assets;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Presentation.Terrain;
using OpenSquare.Scripting;
using OpenSquare.Simulation;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSquare.UI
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
            => StartGame(setup, map, mapName, errors, mapFolder, editor, preflight: true);

        // ---------- The content pre-flight (#410) ----------

        /// <summary>What the pre-flight dialog can do; an action left null is not offered.</summary>
        public sealed class PreflightActions
        {
            /// <summary>"Fix and continue": applies the recommended fix and loads.</summary>
            public System.Action Fix;

            /// <summary>"Continue anyway": loads as asked (only when that can work).</summary>
            public System.Action Anyway;

            /// <summary>Runs when the player closes the dialog without loading.</summary>
            public System.Action Cancelled;

            /// <summary>Runs the pre-flight again and goes on (after a package was got, #410): loads when nothing is wrong any more.</summary>
            public System.Action Recheck;

            /// <summary>Keeps a package as the winner of an overlap (#410): it loads after the others from now on; then checks again.</summary>
            public System.Action<string> ChooseWinner;
        }

        /// <summary>
        /// Shows the content pre-flight dialog (<c>PreflightDialog</c>, set by
        /// the UI): the problems of the set about to load and the actions.
        /// Null: no dialog, games start as before.
        /// </summary>
        public static System.Action<ModPreflightResult, PreflightActions> ShowPreflight;

        /// <summary>Shows errors of a start or load that failed after the pre-flight dialog was answered (the caller's error line is gone by then).</summary>
        public static System.Action<List<string>> ShowLateErrors;

        /// <summary>
        /// Whether a version of a package in the range can be installed, or
        /// updated to, from a repository or git (set by the Content page's
        /// panels; null: never, and the dialog then only offers the Content page).
        /// </summary>
        public static System.Func<string, VersionRange, bool> CanGetPackage;

        /// <summary>
        /// Installs or updates a package to a version in the range, from a
        /// repository or git, as <see cref="CanGetPackage"/> said it could:
        /// the task's result is null when done, else why not (set beside it;
        /// used by the join screen, #587).
        /// </summary>
        public static System.Func<string, VersionRange, System.Threading.Tasks.Task<string>> GetPackage;

        /// <summary>The commit a git-installed package is at now (#586), by package id; null when it was not installed from git. Set by the Content page's git panel.</summary>
        public static System.Func<string, string> GitCommitOf;

        /// <summary>The overlap winners with <paramref name="winner"/> moved to the end (it wins over every earlier choice).</summary>
        public static string[] KeepLast(string[] loadLast, string winner) =>
            (loadLast ?? new string[0]).Where(id => id != winner).Concat(new[] { winner }).ToArray();

        static void LateErrors(List<string> errors)
        {
            if (errors.Count == 0) return;
            foreach (string e in errors) Debug.LogWarning("OpenSquare: " + e);
            ShowLateErrors?.Invoke(errors);
        }

        /// <summary>
        /// After content loaded with errors (assets, presets, plugins:
        /// <see cref="ModRuntimeErrors"/>), says so in the city, not only in the log.
        /// </summary>
        static void PostContentErrors(long calendarMs)
        {
            int count = ModRuntimeErrors.All.Count;
            if (count == 0 || MultiplayerStart) return;
            NotificationFeed.Post(calendarMs, NotificationArea.General, Importance.Warning,
                Translations.N(count, "{0} content error while loading", "{0} content errors while loading", count),
                Translations.T("Some content could not be loaded and is left out. The main menu's Content page lists what failed and how to fix it."));
        }

        static bool StartGame(GameSetup setup, TerrainMap map, string mapName, List<string> errors, string mapFolder, bool editor, bool preflight)
        {
            if (preflight && !MultiplayerStart && ShowPreflight != null && !Application.isBatchMode) // unattended runs have nobody to ask
            {
                ModPreflightResult check = PreflightForSetup(setup);
                if (check != null && check.NeedsAttention)
                {
                    void Retry()
                    {
                        var late = new List<string>();
                        if (!StartGame(setup, map, mapName, late, mapFolder, editor, preflight: false)) LateErrors(late);
                    }

                    System.Action fix = null;
                    if (check.HasFix)
                    {
                        fix = () =>
                        {
                            setup.EnabledMods = check.RecommendedEnabled.ToArray();
                            UserSettings.Current.LastSetup.EnabledMods = setup.EnabledMods;
                            UserSettings.Current.Save();
                            Retry();
                        };
                    }

                    ShowPreflight(check, new PreflightActions
                    {
                        Fix = fix,
                        Anyway = check.CanContinueAnyway ? Retry : (System.Action)null,
                        Cancelled = () => map?.Dispose(),
                        Recheck = () =>
                        {
                            var late = new List<string>();
                            if (!StartGame(setup, map, mapName, late, mapFolder, editor, preflight: true)) LateErrors(late);
                        },
                        ChooseWinner = winner =>
                        {
                            setup.LoadLast = KeepLast(setup.LoadLast, winner);
                            UserSettings.Current.LastSetup.LoadLast = setup.LoadLast;
                            UserSettings.Current.Save();
                            var late = new List<string>();
                            if (!StartGame(setup, map, mapName, late, mapFolder, editor, preflight: true)) LateErrors(late);
                        },
                    });
                    return true; // the dialog takes it from here
                }
            }

            if (preflight && MultiplayerStart && ShowPreflight != null && !Application.isBatchMode)
            {
                // On top of the lobby's handshake (#377): the agreed set cannot be changed here, but the player hears what is wrong.
                ModPreflightResult check = PreflightForRequests();
                if (check != null && check.NeedsAttention) ShowPreflight(check, new PreflightActions());
            }

            List<ModPackage> installed = GameContent.FindInstalled(errors);
            IEnumerable<ModRequest> requests = MultiplayerStart
                ? MultiplayerContent.Requests(installed, MultiplayerMods()) // exactly the set compared at the handshake
                : ModRequest.WithLoadLast(installed
                    .Where(p => p.Manifest.IsCore || setup.EnabledMods.Contains(p.Id))
                    .Select(p => p.Id)
                    .Distinct()
                    .Select(id => new ModRequest(id)), setup.LoadLast); // the player's overlap winners load last (#410)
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
            bool scenarioOwnMap = false;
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
                        scenarioOwnMap = true;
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
                // And its pace and construction speed, when it sets them (#653).
                setup.Pace = Scenarios.Current.Pace ?? setup.Pace;
                setup.ConstructionSpeed = Scenarios.Current.ConstructionSpeed ?? setup.ConstructionSpeed;
            }

            // A starting city goes on from the day it was made on: its buildings and people have dates.
            if (startingCity != null) setup.StartCalendarMs = startingCity.Header.CalendarMs;

            // The city's name (#626): a scenario's own map keeps its starting city's name, or the map's, not the
            // new-game screen's; a name the scenario sets wins over both.
            if (scenarioOwnMap) setup.CityName = startingCity?.Header.CityName ?? string.Empty;
            if (scenario && !string.IsNullOrEmpty(Scenarios.Current?.CityName)) setup.CityName = Scenarios.Current.CityName;

            Rules.SetGodMode(setup.Has(Cheats.GodModeGovernment));
            GameSetup.Current = setup.Clone();
            GameSetup.Current.Achievements = GameAchievements.ForNewGame(editor); // what the player's achievements unlock
            GameSession.IsScenarioEditor = editor;
            UserSettings.Current.ReloadLanguage(); // the game's packages may bring translations
            ResetClock(setup);
            GameSpeed.Reset();

            MapSession.Open(map, mapName, mapFolder);
            OutsideRoadPlan outsideRoad = null;
            if (startingCity == null)
            {
                PlaceRealWorldAssets(setup);
                // A generated map starts with its road to the outside (#637); the editor's author and a scenario's own map are left as made.
                if (!editor && !scenarioOwnMap) outsideRoad = MapCreation.QueueOutsideRoad(map);
            }
            else if (!RestoreStartingCity(startingCity, setup, editor, errors))
            {
                Scenarios.Clear();
                CommandQueue.Clear();
                return false;
            }

            NotificationFeed.Post(setup.StartCalendarMs, NotificationArea.General, Importance.Notable,
                Translations.T("Welcome to {0}", setup.CityNameOr(mapName)),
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

            if (outsideRoad != null) PostOutsideRoad(setup.StartCalendarMs, outsideRoad);
            // The quick start also plans a starter area by the road (#636).
            if (setup.StarterArea && outsideRoad != null) PostStarterArea(setup.StartCalendarMs, MapCreation.QueueStarterArea(map, outsideRoad));

            if (setup.Cheats != Cheats.None)
            {
                NotificationFeed.Post(setup.StartCalendarMs, NotificationArea.General, Importance.Info,
                    Translations.T("Cheats on: {0}", CheatList(setup.Cheats)));
            }

            PostContentErrors(setup.StartCalendarMs);
            // Tips about this map and these rules as the city opens (#646).
            LoadingTipsHud.Next = editor ? null : LoadingTipsHud.ForGame(setup, map, scenario, outsideRoad != null);
            SceneManager.LoadScene(CityScene);
            return true;
        }

        /// <summary>The pre-flight of a new game or scenario's enabled set; null when it cannot be worked out (the start then reports its own errors).</summary>
        static ModPreflightResult PreflightForSetup(GameSetup setup)
        {
            var ignored = new List<string>();
            List<ModPackage> installed = GameContent.FindInstalled(ignored);
            try
            {
                ModPreflightKind kind = setup.Mode == GameMode.Scenario && !string.IsNullOrEmpty(setup.ScenarioId) ? ModPreflightKind.Scenario : ModPreflightKind.NewGame;
                return ModPreflight.ForSet(kind, installed, setup.EnabledMods ?? new string[0], CanGetPackage, loadLast: setup.LoadLast);
            }
            catch (System.Exception e) when (!(e is System.OutOfMemoryException))
            {
                Debug.LogException(e);
                return null;
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
        }

        /// <summary>The pre-flight of a multiplayer start: the handshake's set; null when it cannot be worked out.</summary>
        static ModPreflightResult PreflightForRequests()
        {
            var ignored = new List<string>();
            List<ModPackage> installed = GameContent.FindInstalled(ignored);
            try
            {
                return ModPreflight.ForRequests(installed, MultiplayerContent.Requests(installed, MultiplayerMods()));
            }
            catch (System.Exception e) when (!(e is System.OutOfMemoryException))
            {
                Debug.LogException(e);
                return null;
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
        }

        /// <summary>The pre-flight of a save's recorded packages; null when it records none (older saves) or it cannot be worked out.</summary>
        static ModPreflightResult PreflightForSave(SaveFile file)
        {
            SaveHeader header = file.Header;
            if (string.IsNullOrWhiteSpace(header.ModSet)) return null;
            var ignored = new List<string>();
            List<ModPackage> installed = GameContent.FindInstalled(ignored);
            try
            {
                return ModPreflight.ForSave(ModSetRecord.Deserialise(header.ModSet), installed, CanGetPackage, usage: ModContentUsage.FromSave(file),
                    git: ModGitRecord.FromSave(file), installedCommit: GitCommitOf);
            }
            catch (System.Exception e) when (!(e is System.OutOfMemoryException))
            {
                Debug.LogException(e);
                return null;
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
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
        static void PostOutsideRoad(long calendarMs, OutsideRoadPlan plan)
        {
            (double x, double z) = plan.Points[0];
            var at = new float3((float)x, MapSession.GroundHeight((float)x, (float)z), (float)z);
            NotificationFeed.Post(calendarMs, NotificationArea.General, Importance.Notable,
                Translations.T("A road to the outside world"),
                plan.PowerAt.HasValue && plan.WaterAt.HasValue
                    ? Translations.T("A main road leaves the map from here. At this end stand a connection to the national grid with its transformer, and a bulk water connection: cables and mains under streets joined here are fed.")
                    : Translations.T("A main road leaves the map from here."),
                at);
        }

        static void PostStarterArea(long calendarMs, List<ChangeLandUsePlanCommand> planned)
        {
            if (planned.Count == 0) return;
            float2 centre = planned[0].Centre; // the first patch is the homes'
            NotificationFeed.Post(calendarMs, NotificationArea.General, Importance.Notable,
                Translations.T("A starter area is planned"),
                Translations.T("By the road's town end, land is planned for homes on one side, and for shops and light industry on the other. Lay your streets there and zone along them. Press L to see the land-use plan."),
                new float3(centre.x, MapSession.GroundHeight(centre.x, centre.y), centre.y));
        }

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
            Simulation.Chronicle.PlaySession.Current.Clear(); // the scenario author's session is not the player's (#804)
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
                Debug.LogWarning("OpenSquare: starting city: " + w);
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
            return file != null && OpenSave(file, errors, null, preflight: true);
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

        /// <param name="preflight">Run the content pre-flight (#410) first: a save whose packages differ from what is installed asks the player before loading.</param>
        /// <param name="requestsOverride">The packages to load instead of the save's own list (the pre-flight's fix).</param>
        static bool OpenSave(SaveFile file, List<string> errors, System.Action opened, System.Action<List<string>> failed = null, bool quiet = false,
            bool preflight = false, IEnumerable<ModRequest> requestsOverride = null)
        {
            // Everything that can fail without changing the running game first.
            MapSaveSection.Reference map = MapSaveSection.Resolve(file, errors);
            if (map == null)
            {
                return false;
            }

            SaveHeader header = file.Header;
            if (preflight && !quiet && !MultiplayerStart && ShowPreflight != null && requestsOverride == null && !Application.isBatchMode)
            {
                ModPreflightResult check = PreflightForSave(file);
                if (check != null && check.NeedsAttention)
                {
                    void OpenWith(IEnumerable<ModRequest> chosen, bool again)
                    {
                        var late = new List<string>();
                        if (!OpenSave(file, late, opened, failed, quiet, preflight: again, requestsOverride: chosen)) LateErrors(late);
                    }

                    ShowPreflight(check, new PreflightActions
                    {
                        Fix = check.HasFix ? () => OpenWith(check.RecommendedRequests, false) : (System.Action)null,
                        Anyway = check.CanContinueAnyway ? () => OpenWith(null, false) : (System.Action)null,
                        Recheck = () => OpenWith(null, true),
                    });
                    return true; // the dialog takes it from here
                }
            }

            // Opening a save of the city on screen (quickload) is no "since you last played" (#804).
            bool sameCity = !InMenu && CitySaves.CityIdOf(header) == SaveGames.CityId;
            Opening opening = quiet ? Opening.Quiet : opened != null ? Opening.Reopened : sameCity ? Opening.SameCity : Opening.Player;

            string ruleset = string.IsNullOrEmpty(header.RulesetId) ? null : header.RulesetId;
            IEnumerable<ModRequest> requests = requestsOverride ?? SaveGames.ModRequests(header);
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
                if (!Restore(file, map, errors, opening)) return false;
                opened?.Invoke();
                return true;
            }

            ReturnToMenu(() =>
            {
                var late = new List<string>();
                if (!Restore(file, map, late, opening))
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

        /// <summary>How a save came to be opened, for the summary shown on loading.</summary>
        enum Opening : byte
        {
            /// <summary>The player opened a save of a city that is not on screen.</summary>
            Player,

            /// <summary>The player opened a save of the city on screen.</summary>
            SameCity,

            /// <summary>The game put its own city back from memory.</summary>
            Reopened,

            /// <summary>A multiplayer session sent it.</summary>
            Quiet,
        }

        static bool Restore(SaveFile file, MapSaveSection.Reference map, List<string> errors, Opening opening)
        {
            bool quiet = opening == Opening.Quiet; // a multiplayer session's: nothing is posted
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

            SaveGames.UseCity(CitySaves.CityIdOf(file.Header)); // its saves stay this city's (#797)
            if (opening == Opening.Player) SinceLastPlayedPanel.ShowOnOpen();
            else if (opening == Opening.Reopened) SinceLastPlayedPanel.ResumeOnOpen();
            GameSpeed.Reset();
            GameSpeed.Paused = true;
            SceneManager.LoadScene(CityScene);
            if (!quiet)
            {
                NotificationFeed.Post(file.Header.CalendarMs, NotificationArea.General, Importance.Info,
                    Translations.T("Loaded {0}", file.Header.Title));
                PostContentErrors(file.Header.CalendarMs);
            }

            foreach (string w in warnings)
            {
                Debug.LogWarning("OpenSquare: " + w);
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

            SaveGames.AboutToOpen = path; // saving first must not prune it away (#803)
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
            if (s_QuitConfirmed || Application.isBatchMode || HasSwitch("-osscreenshot") || HasSwitch("-osuiscript") ||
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
            CalendarPace.QuarterPerHour => Translations.T("1 quarter per hour"),
            _ => Translations.T("1 day per hour"),
        };

        /// <summary>What a pace means in play terms (#634, #713), with the building times of the ruleset and the construction speed in force.</summary>
        public static string PaceMeaning(CalendarPace pace) => PaceMeaning(pace, GameSetup.Current.ConstructionSpeed);

        /// <summary>The same at a construction speed not yet in force (the new-game screen's choice).</summary>
        public static string PaceMeaning(CalendarPace pace, ConstructionSpeed construction) =>
            PaceExplanation.Full(pace, Core.Zoning.ZoneCatalog.Construction.TypicalHouseDays(construction), GameSpeed.Fastest);

        public static string ConstructionSpeedName(ConstructionSpeed speed) => speed switch
        {
            ConstructionSpeed.Brisk => Translations.T("Brisk"),
            ConstructionSpeed.Fast => Translations.T("Fast"),
            _ => Translations.T("Realistic"),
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

        /// <summary>What a cheat does, as the new-game screen explains it (issue #616).</summary>
        public static string CheatExplanation(Cheats cheat) => cheat switch
        {
            Cheats.UnlimitedMoney => Translations.T("The budget never runs out."),
            Cheats.UnlimitedResources => Translations.T("Natural resources never run out or limit where they are worked: deposits are shown as they are, gas wells go anywhere and wells do not lower the water table. Money is not included."),
            Cheats.TakeMunicipalityWithoutElection => Translations.T("You keep the mayor's office whatever the elections say. Elections still fill the assembly."),
            Cheats.InstantConstruction => Translations.T("Roads, tunnels and buildings are finished the moment they are placed."),
            Cheats.GodModeDisasters => Translations.T("Set off any disaster by hand, even one that could not happen on this map."),
            Cheats.GodModeGovernment => Translations.T("What the rules give the state becomes yours, such as national roads and motorways, heavy rail, the national grid, state services and taxes, and its decisions are yours. Services, utility works, dams, expropriations and heritage listings need no approval. It does not lift a scenario's locked features, what achievements unlock, other players' co-op roles or the first year a type of railway track is built."),
            Cheats.AnyEraAssets => Translations.T("Buildings, props and vehicles of any year, whatever the date. Policy bans still hold, and a type of railway track still waits for its first year."),
            _ => string.Empty,
        };

        public static string CheatList(Cheats cheats) => string.Join(", ",
            System.Enum.GetValues(typeof(Cheats)).Cast<Cheats>().Where(c => c != Cheats.None && (cheats & c) == c).Select(CheatName));

        static void ResetSessionState()
        {
            LoadingTipsHud.Next = null;
            SinceLastPlayedPanel.Forget();
            Simulation.Chronicle.PlaySession.Current.Clear();
            Core.People.ViewpointSession.Current.Clear();
            CityImport.Stop();
            CommandQueue.Clear();
            NotificationFeed.Clear();
            SaveGames.UseCity(null); // a new city gets its own id; a loaded one takes its save's
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            Core.Rules.ScenarioDraft.Current = null; // the scenario editor starts its draft from the new game's setup
            TerrainRenderer.Overlay = null;
            // The next tick starts a fresh economy with the new game's seed and date.
            Core.Economy.EconomySession.Reset();
            OpenSquare.Core.People.CityMarkets.Reset();
            // The neighbouring municipalities are seeded again from the new game's map and seed (or read from the save).
            OpenSquare.Core.Territory.NeighbourSession.Clear();
            // Nothing bought or sold by god mode yet (issue #330; a save reads its own).
            OpenSquare.Core.Politics.NationalAssets.Reset();
            // No utility solve yet (#445): the last one was another world's, by its entities, and billing,
            // costs, firms and growth read it until the new world's first solve.
            OpenSquare.Simulation.Utilities.UtilityStatus.Clear();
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
