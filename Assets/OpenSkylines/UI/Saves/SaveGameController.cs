using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Lives in the city: autosaves every few minutes of play (time while the
    /// game is not paused, <see cref="UserSettings.AutosaveMinutes"/>) into
    /// rotating slots, and handles quicksave (F5) and quickload (F8, which asks
    /// to save the running city first when it has changed).
    /// </summary>
    public sealed class SaveGameController : MonoBehaviour
    {
        float m_PlaySeconds;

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
            if (SceneManager.GetActiveScene().name != GameFlow.CityScene || FindAnyObjectByType<SaveGameController>() != null)
            {
                return;
            }

            new GameObject("Saves").AddComponent<SaveGameController>();
        }

        // A city that has just opened (new or loaded) has nothing to save yet.
        void Start() => SaveGames.MarkSaved();

        void Update()
        {
            Keyboard keyboard = GameConsole.OwnsKeyboard || ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.f5Key.wasPressedThisFrame)
                {
                    Quicksave();
                }
                else if (keyboard.f8Key.wasPressedThisFrame)
                {
                    Quickload();
                }
            }

            int minutes = UserSettings.Current.AutosaveMinutes;
            if (minutes <= 0 || GameSpeed.Paused)
            {
                return;
            }

            m_PlaySeconds += Time.unscaledDeltaTime;
            if (m_PlaySeconds >= minutes * 60f)
            {
                m_PlaySeconds = 0f;
                var errors = new List<string>();
                string path = SaveGames.Autosave(errors, UserSettings.Current.AutosaveSlots);
                if (path == null)
                {
                    Notify(Importance.Warning, Translations.T("Autosave failed"), string.Join(" ", errors));
                }
            }
        }

        public static void Quicksave()
        {
            var errors = new List<string>();
            if (SaveGames.Save(SaveGames.QuicksaveTitle, errors) != null)
            {
                Notify(Importance.Info, Translations.T("Saved {0}", SaveGames.QuicksaveTitle));
            }
            else
            {
                Notify(Importance.Warning, Translations.T("Could not save"), string.Join(" ", errors));
            }
        }

        public static void Quickload()
        {
            string path = SaveGames.PathFor(SaveGames.QuicksaveTitle);
            if (!File.Exists(path))
            {
                Notify(Importance.Info, Translations.T("No quicksave yet. F5 makes one."));
                return;
            }

            var errors = new List<string>();
            if (!GameFlow.AskThenLoadGame(path, SaveGames.QuicksaveTitle, errors))
            {
                Notify(Importance.Warning, Translations.T("Could not open {0}", SaveGames.QuicksaveTitle), string.Join(" ", errors));
            }
        }

        static void Notify(Importance importance, string title, string body = null)
        {
            long now = 0;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated)
            {
                using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock));
                if (query.TryGetSingleton(out SimClock clock)) now = clock.CalendarMs;
            }

            NotificationFeed.Post(now, NotificationArea.General, importance, title, body);
        }
    }
}
