using System;
using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Commands.Multiplayer;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Net;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The start menu's Multiplayer page: host a game (serverless or with a
    /// server) or join one by address, under a name. Once connected the lobby
    /// opens (<see cref="MultiplayerRuntime.OpenLobby"/>); the host then starts
    /// a game from New game or Load, and every player who joined receives it.
    /// See docs/MULTIPLAYER.md.
    /// </summary>
    public static class MultiplayerPage
    {
        static string s_Name;
        static string s_Address = "127.0.0.1:" + NetAddress.DefaultPort.ToString(CultureInfo.InvariantCulture);
        static string s_Port = NetAddress.DefaultPort.ToString(CultureInfo.InvariantCulture);
        static SessionKind s_Kind = SessionKind.Mesh;

        public static VisualElement Build(Action refresh)
        {
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Multiplayer", "os-h2"));
            page.Add(Ui.Text("Play one city together, live. Players connect to each other directly by address: on the same network, through a forwarded port, or over a VPN such as NetBird, Tailscale or ZeroTier.", "os-note"));

            var status = Ui.Raw(string.Empty, "os-note");
            if (MultiplayerRuntime.InSession)
            {
                LockstepSession s = MultiplayerRuntime.Session;
                page.Add(Ui.Raw(s.IsServer || s.IsCoordinator
                    ? Translations.T("Hosting on port {0}. Start a game from New game or Load: everyone who joined receives it.", MultiplayerRuntime.ListenPort)
                    : Translations.T("In a game as player {0}.", s.LocalPlayer + 1), "os-mt-m"));
                page.Add(Ui.Button("Leave the game", () =>
                {
                    MultiplayerRuntime.Leave();
                    refresh();
                }, "os-mt-m"));
                return page;
            }

            s_Name ??= Environment.UserName;
            var name = new TextField { value = s_Name, maxLength = 32 };
            name.RegisterValueChangedCallback(e => s_Name = e.newValue);
            page.Add(Ui.Field("Your name", name).Classes("os-mt-m"));

            // Hosting.
            var host = Ui.Box("os-card", "os-col", "os-mt-m");
            host.Add(Ui.Text("Host a game", "os-h2"));
            var kindNote = Ui.Raw(KindNote(s_Kind), "os-note");
            host.Add(Ui.Segmented(new List<(SessionKind, string)>
            {
                (SessionKind.Mesh, "Serverless"),
                (SessionKind.Star, "With a server"),
            }, () => s_Kind, v =>
            {
                s_Kind = v;
                kindNote.text = KindNote(v);
            }));
            host.Add(kindNote);
            var port = new TextField { value = s_Port, maxLength = 5 };
            port.RegisterValueChangedCallback(e => s_Port = e.newValue);
            host.Add(Ui.Field("Port", port));
            host.Add(Ui.Button("Host", () =>
            {
                if (!int.TryParse(s_Port, NumberStyles.None, CultureInfo.InvariantCulture, out int p) || p < 1 || p > 65535)
                {
                    status.text = Translations.T("A port is a number from 1 to 65535.");
                    return;
                }

                string problem = MultiplayerFlow.Host(new MultiplayerHostOptions { Kind = s_Kind, Port = p, PlayerName = s_Name });
                if (problem != null)
                {
                    status.text = problem;
                    return;
                }

                refresh();
            }, "os-primary", "os-mt-m"));
            page.Add(host);

            // Joining.
            var join = Ui.Box("os-card", "os-col", "os-mt-m");
            join.Add(Ui.Text("Join a game", "os-h2"));
            join.Add(Ui.Text("The address of any player of the game (or its server), as host:port.", "os-note"));
            var address = new TextField { value = s_Address, maxLength = 300 };
            address.RegisterValueChangedCallback(e => s_Address = e.newValue);
            join.Add(Ui.Field("Address", address));
            join.Add(Ui.Button("Join", () =>
            {
                string problem = MultiplayerFlow.Join(new MultiplayerJoinOptions { Address = s_Address, PlayerName = s_Name });
                if (problem != null)
                {
                    status.text = problem;
                    return;
                }

                refresh();
            }, "os-primary", "os-mt-m"));
            page.Add(join);
            page.Add(status);
            return page;
        }

        static string KindNote(SessionKind kind) => kind == SessionKind.Mesh
            ? Translations.T("No server: every player connects to every other, so each must be reachable at their address. Best for a few friends, up to about 8. The game goes on when its creator leaves.")
            : Translations.T("This machine is the server: players connect only to it, so only it needs a reachable address. For more players, or players behind routers. The game ends when the server leaves.");
    }
}
