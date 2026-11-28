using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Commands.Multiplayer;
using OpenSkylines.Core.Net;
using OpenSkylines.Scripting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The game's side of a multiplayer session (docs/MULTIPLAYER.md, "Running
    /// a game"): hosts and joins for the menu and the command line, tells the
    /// runtime when a city runs, leaves the session when the player goes back
    /// to the start menu, and shows the session's notices
    /// (<see cref="MultiplayerNotices"/>).
    ///
    /// Command-line switches:
    ///
    ///   -osplayername NAME       the name others see
    ///   -oshost [port]           host a serverless game (default port 47625); with -oskind server, a server game you play in
    ///   -osserver [port]         a dedicated server: a server game with no player, headless in batch mode
    ///   -osjoin host:port        join a game, whichever kind it is
    ///   -oslisten port           the port a joiner listens on for the other peers of a serverless game (default: any)
    ///   -osmaxplayers N          players at most (hosting; default 8, at most 16)
    ///   -osload path             after hosting, open this saved game (otherwise start one from the menu, or with -osnewmap / -osmap)
    ///
    /// Smoke test on one machine: "OpenSkylines.exe -oshost -osnewmap 4000,4000 -osplayername A" and
    /// "OpenSkylines.exe -osjoin 127.0.0.1:47625 -osplayername B"; both logs show
    /// "OpenSkylines multiplayer: turn T tick N hash H" lines to compare.
    /// </summary>
    public sealed class MultiplayerFlow : MonoBehaviour
    {
        static bool s_Installed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (s_Installed)
            {
                return;
            }

            s_Installed = true;
            MultiplayerRuntime.CityRunning = () => !GameFlow.InMenu;
            LobbyScreen.LeaveSession = MultiplayerRuntime.Leave;
            System.Func<IEnumerable<string>> ownMods = GameFlow.MultiplayerMods;
            MultiplayerRuntime.SessionEnded += (reason, text) => GameFlow.MultiplayerMods = ownMods;
            SceneManager.sceneLoaded += OnSceneLoaded;

            var go = new GameObject("Multiplayer Flow");
            DontDestroyOnLoad(go);
            go.AddComponent<MultiplayerFlow>();
            go.AddComponent<MultiplayerNotices>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Installed = false;
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        /// <summary>Back in the start menu with a city behind: the game is over for this machine.</summary>
        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == GameFlow.MenuScene && MultiplayerRuntime.InSession && MultiplayerRuntime.HadCity && !MultiplayerRuntime.AwaitingLoad)
            {
                MultiplayerRuntime.Leave();
            }
        }

        /// <summary>Hosts with this machine's content in the handshake; null, or the reasons it cannot.</summary>
        public static string Host(MultiplayerHostOptions options)
        {
            options.Identity = new LocalIdentity { PlayerName = options.PlayerName };
            string problem = FillContent(options.Identity, out string[] mods);
            if (problem != null)
            {
                return problem;
            }

            problem = MultiplayerRuntime.Host(options);
            if (problem == null)
            {
                GameFlow.MultiplayerMods = () => mods;
            }

            return problem;
        }

        /// <summary>Joins with this machine's content in the handshake; null, or the reasons it cannot.</summary>
        public static string Join(MultiplayerJoinOptions options)
        {
            options.Identity = new LocalIdentity { PlayerName = options.PlayerName };
            string problem = FillContent(options.Identity, out string[] mods);
            if (problem != null)
            {
                return problem;
            }

            problem = MultiplayerRuntime.Join(options);
            if (problem == null)
            {
                GameFlow.MultiplayerMods = () => mods;
            }

            return problem;
        }

        /// <summary>The mod set for the handshake; the game then loads exactly that list (<see cref="GameFlow.MultiplayerMods"/>).</summary>
        static string FillContent(LocalIdentity me, out string[] mods)
        {
            var errors = new List<string>();
            mods = (string[])(UserSettings.Current.LastSetup.EnabledMods ?? System.Array.Empty<string>()).Clone();
            return MultiplayerContent.Fill(me, mods, errors) ? null : string.Join("\n", errors);
        }

        bool m_Hosted;
        bool m_Failed;

        // In Awake, which runs inside Install: before a map switch's city starts running on its own.
        void Awake()
        {
            string name = Value("-osplayername");
            int maxPlayers = Number("-osmaxplayers", 8);
            string problem = null;
            bool hosted = false;
            if (Has("-osserver"))
            {
                // Headless: nothing to draw, so do not spin the CPU.
                Application.targetFrameRate = 60;
                problem = Host(new MultiplayerHostOptions { Dedicated = true, Port = Number("-osserver", NetAddress.DefaultPort), PlayerName = name, MaxPlayers = maxPlayers });
                hosted = problem == null;
            }
            else if (Has("-oshost"))
            {
                var kind = Value("-oskind") == "server" ? SessionKind.Star : SessionKind.Mesh;
                problem = Host(new MultiplayerHostOptions { Kind = kind, Port = Number("-oshost", NetAddress.DefaultPort), PlayerName = name, MaxPlayers = maxPlayers });
                hosted = problem == null;
            }
            else if (Value("-osjoin") is string address)
            {
                problem = Join(new MultiplayerJoinOptions { Address = address, PlayerName = name, ListenPort = Number("-oslisten", 0) });
            }

            m_Hosted = hosted;
            if (problem != null)
            {
                m_Failed = true;
                Debug.LogError("OpenSkylines multiplayer: " + problem);
                if (Application.isBatchMode)
                {
                    Application.Quit(1);
                }
            }
        }

        IEnumerator Start()
        {
            bool hosted = m_Hosted && !m_Failed;
            string load = Value("-osload");
            bool gameFromSwitches = load != null || Has("-osnewmap") || Has("-osmap") || Has("-osrealmap") || Has("-osdemo");
            if (!hosted || !gameFromSwitches)
            {
                yield break;
            }

            // The game comes from the switches, not the lobby screen: start the lobby here. A dedicated
            // server waits until its lobby may start (someone seated), retrying each second.
            string lastProblem = null;
            while (MultiplayerRuntime.InSession)
            {
                Core.Multiplayer.LobbyController lobby = Core.Multiplayer.LobbySession.Controller;
                string startProblem = lobby == null ? "no lobby" : lobby.Started ? null : lobby.StartGame();
                if (startProblem == null)
                {
                    break;
                }

                if (startProblem != lastProblem)
                {
                    lastProblem = startProblem;
                    Debug.Log("OpenSkylines multiplayer: the lobby cannot start yet: " + startProblem);
                }

                yield return new WaitForSecondsRealtime(1f);
            }

            if (load != null)
            {
                // Let the start menu come up first.
                yield return null;
                yield return null;
                var errors = new List<string>();
                if (!GameFlow.LoadGame(load, errors))
                {
                    Debug.LogError("OpenSkylines multiplayer: cannot open " + load + ": " + string.Join("; ", errors));
                }
            }
        }

        static bool Has(string flag) => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), flag) >= 0;

        static string Value(string flag)
        {
            string[] args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, flag);
            return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("-", System.StringComparison.Ordinal) ? args[i + 1] : null;
        }

        /// <summary>The number after <paramref name="flag"/>, or <paramref name="fallback"/> when there is none.</summary>
        static int Number(string flag, int fallback) =>
            Value(flag) is string text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : fallback;
    }
}
