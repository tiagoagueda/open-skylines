using System;
using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Commands.Multiplayer;
using OpenSkylines.Core.Net;
using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.Multiplayer;
using Unity.Entities;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Gives the multiplayer snapshots (<see cref="MultiplayerSnapshots"/>, in
    /// the simulation layer, which cannot see the UI) the game's own save and
    /// load code: the save menu's capture (<see cref="SaveGames.Capture"/>),
    /// the load dialog's flow from memory (<see cref="GameFlow.OpenSessionSave"/>,
    /// finished once the city scene is up) and the command queue's count of
    /// commands the save would not hold. docs/MULTIPLAYER.md, "Join in progress".
    /// </summary>
    static class MultiplayerSnapshotHooks
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            MultiplayerSnapshots.CaptureFile = (em, warnings) => SaveGames.Capture(em, "Multiplayer", false, warnings);
            MultiplayerSnapshots.OpenFile = Open;
            MultiplayerSnapshots.PendingCommands = () => CommandQueue.PendingCount;

            // The runtime's hooks (docs/MULTIPLAYER.md, "Hooks for the other parts").
            MultiplayerRuntime.SnapshotProvider = Provide;
            MultiplayerRuntime.SnapshotLoader = LoadReceived;
        }

        /// <summary>The city as bytes at the session's next tick; null while it cannot be taken yet (the request waits).</summary>
        static byte[] Provide()
        {
            LockstepSession session = MultiplayerRuntime.Session;
            World world = World.DefaultGameObjectInjectionWorld;
            if (session == null || world == null || !world.IsCreated)
            {
                return null;
            }

            if (MultiplayerSnapshots.TryCapture(world.EntityManager, out byte[] save, out string notReady))
            {
                s_LastWait = null;
                Debug.Log($"OpenSkylines multiplayer: snapshot of tick {session.NextTick}: {save.Length / 1024} KB in {MultiplayerSnapshots.LastCaptureMs:0} ms");
                return save;
            }

            if (notReady != s_LastWait)
            {
                s_LastWait = notReady;
                Debug.Log("OpenSkylines multiplayer: the snapshot waits: " + notReady);
            }

            return null;
        }

        static string s_LastWait;

        /// <summary>Opens the city a session sent, then lets the runtime catch up; a city that does not open ends the session here.</summary>
        static void LoadReceived(ulong tick, byte[] save)
        {
            LockstepSession session = MultiplayerRuntime.Session;
            if (session == null)
            {
                return;
            }

            MultiplayerSnapshots.Load(save, tick, MultiplayerSnapshots.LocalPlayerOf(session), result =>
            {
                if (result.Ok)
                {
                    Debug.Log($"OpenSkylines multiplayer: opened the city at tick {tick} in {result.Milliseconds:0} ms");
                    MultiplayerRuntime.NotifyLoaded();
                    return;
                }

                Debug.LogWarning("OpenSkylines multiplayer: could not open the city: " + string.Join(" ", result.Errors));
                MultiplayerRuntime.Leave();
            });
        }

        static bool Open(SaveFile file, List<string> errors, Action opened, Action<List<string>> failed) =>
            GameFlow.OpenSessionSave(file, errors, () => WhenCityIsUp(opened), failed);

        /// <summary>The world is restored and the city scene asked for; runs <paramref name="then"/> once it has loaded.</summary>
        static void WhenCityIsUp(Action then)
        {
            void Loaded(Scene scene, LoadSceneMode mode)
            {
                if (scene.name != GameFlow.CityScene)
                {
                    return;
                }

                SceneManager.sceneLoaded -= Loaded;
                then?.Invoke();
            }

            SceneManager.sceneLoaded += Loaded;
        }
    }
}
