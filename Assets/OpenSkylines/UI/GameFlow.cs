using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation;
using Unity.Entities;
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

        /// <summary>
        /// Starts a game on <paramref name="map"/> (already built or loaded)
        /// with <paramref name="setup"/>: loads the chosen packages and ruleset,
        /// resets the clocks and the command log, opens the map and the city
        /// scene. Returns false with reasons when the packages or ruleset
        /// cannot be loaded; the map is then left closed.
        /// </summary>
        public static bool StartGame(GameSetup setup, TerrainMap map, string mapName, List<string> errors)
        {
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            IEnumerable<ModRequest> requests = installed
                .Where(p => p.Manifest.IsCore || setup.EnabledMods.Contains(p.Id))
                .Select(p => p.Id)
                .Distinct()
                .Select(id => new ModRequest(id));
            installed.ForEach(p => p.Dispose());

            if (!GameContent.StartGame(requests.ToList(), null, string.IsNullOrEmpty(setup.RulesetId) ? null : setup.RulesetId, errors))
            {
                map?.Dispose();
                return false;
            }

            Rules.SetGodMode(setup.Has(Cheats.GodModeGovernment));
            GameSetup.Current = setup.Clone();
            UserSettings.Current.ReloadLanguage(); // the game's packages may bring translations
            ResetSessionState();
            ResetClock(setup);
            GameSpeed.Reset();

            MapSession.Open(map, mapName);
            NotificationFeed.Post(setup.StartCalendarMs, NotificationArea.General, Importance.Notable,
                Translations.T("Welcome to {0}", mapName),
                setup.Mode == GameMode.Sandbox
                    ? Translations.T("Sandbox: build what you like. Time runs at {0}.", PaceName(setup.Pace))
                    : Translations.T("Scenario {0}.", setup.ScenarioId));
            if (setup.Cheats != Cheats.None)
            {
                NotificationFeed.Post(setup.StartCalendarMs, NotificationArea.General, Importance.Info,
                    Translations.T("Cheats on: {0}", CheatList(setup.Cheats)));
            }

            SceneManager.LoadScene(CityScene);
            return true;
        }

        /// <summary>Leaves the city for the start menu, throwing the world away.</summary>
        public static void ReturnToMenu()
        {
            void Loaded(Scene scene, LoadSceneMode mode)
            {
                SceneManager.sceneLoaded -= Loaded;
                // The city's views are gone now, so nothing reads the map any more.
                MapSession.Close();
                RecreateWorld();
                ResetSessionState();
                GameSpeed.Paused = true;
            }

            SceneManager.sceneLoaded += Loaded;
            SceneManager.LoadScene(MenuScene);
        }

        public static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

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
            _ => cheat.ToString(),
        };

        static string CheatList(Cheats cheats) => string.Join(", ",
            System.Enum.GetValues(typeof(Cheats)).Cast<Cheats>().Where(c => c != Cheats.None && (cheats & c) == c).Select(CheatName));

        static void ResetSessionState()
        {
            CommandQueue.Clear();
            NotificationFeed.Clear();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            TerrainRenderer.Overlay = null;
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
