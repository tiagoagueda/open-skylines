using System;
using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Commands.Multiplayer;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Net;
using OpenSkylines.Simulation.Multiplayer;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Plugs the desync check (#372; <see cref="MultiplayerHash"/>,
    /// <see cref="MultiplayerDesync"/>, in the simulation layer) into the
    /// runtime through its hooks: the hash it reports at each hash turn,
    /// watching each session it creates, the command log for the report and
    /// the player's setting. docs/MULTIPLAYER.md, "Desync detection".
    /// Reloading a diverged machine (<see cref="MultiplayerDesync.Resync"/>)
    /// is the runtime's: it holds the address, number and token to rejoin.
    /// </summary>
    static class MultiplayerDesyncHooks
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            MultiplayerRuntime.HashSource = Hash;
            MultiplayerRuntime.SessionCreated += Attach;
            MultiplayerRuntime.SessionEnded += (reason, text) => MultiplayerDesync.Detach();
            MultiplayerDesync.RecentCommands = Recent;
        }

        static void Attach(LockstepSession session)
        {
            MultiplayerDesync.SaveLocalState = UserSettings.Current.MultiplayerSaveOnDesync;
            var identity = new LocalIdentity
            {
                GameVersion = GameVersion.Current.ToString(),
                ModSetDigest = MultiplayerRuntime.ModSetDigest?.Invoke() ?? Array.Empty<byte>(),
            };
            if (identity.ModSetDigest.Length == 0)
            {
                // As the Host/Join dialogs fill it; for the report only.
                try
                {
                    OpenSkylines.Scripting.MultiplayerContent.Fill(identity, UserSettings.Current.LastSetup.EnabledMods, new List<string>());
                }
                catch (Exception e)
                {
                    Debug.LogWarning("Desync report: no mod-set digest: " + e.Message);
                }
            }

            MultiplayerDesync.Attach(session, identity);
        }

        /// <summary>Called between ticks at the first tick after a hash turn: the state is the one after that turn.</summary>
        static ulong Hash()
        {
            LockstepSession s = MultiplayerRuntime.Session;
            EntityManager em = World.DefaultGameObjectInjectionWorld.EntityManager;
            long done = s.TurnOf(s.NextTick) - 1;
            return MultiplayerHash.Compute(em, done, s.Settings.HashEveryTurns);
        }

        static IReadOnlyList<DesyncCommandEntry> Recent(ulong fromTick)
        {
            IReadOnlyList<CommandQueue.Entry> history = CommandQueue.History;
            int first = history.Count;
            while (first > CommandQueue.HistoryStart && history[first - 1].Tick >= fromTick)
            {
                first--;
            }

            var list = new List<DesyncCommandEntry>(history.Count - first);
            for (int i = first; i < history.Count; i++)
            {
                CommandQueue.Entry e = history[i];
                list.Add(new DesyncCommandEntry(e.Tick, e.Issuer, e.Command?.GetType().FullName ?? "(none)"));
            }

            return list;
        }
    }
}
