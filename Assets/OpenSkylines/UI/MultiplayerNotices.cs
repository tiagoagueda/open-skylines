using System.Collections.Generic;
using OpenSkylines.Commands.Multiplayer;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Net;
using OpenSkylines.Core.Politics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// One line at the top of the screen about the multiplayer session, in
    /// the menu and in the city: connecting, receiving the city, catching up,
    /// whom the game waits for, a lost quorum, and how a session ended
    /// (refused, connection failed, the server gone, dropped). A join refused
    /// for its content opens the content refusal screen
    /// (<see cref="ModSetRefusalView"/>) instead.
    /// </summary>
    public sealed class MultiplayerNotices : MonoBehaviour
    {
        const float EndShownSeconds = 15f;

        /// <summary>The game waited this long for someone before it says so (short waits are normal).</summary>
        const float WaitShownAfterSeconds = 1f;

        VisualElement m_Root;
        VisualElement m_Box;
        Label m_Line;
        float m_NextUpdate;
        float m_WaitingSince = -1f;
        float m_RefusalShownFor = -1f;

        void Awake()
        {
            m_Root = Ui.CreateDocument(gameObject, 90);
            m_Root.pickingMode = PickingMode.Ignore;
            var row = Ui.Box("os-row");
            row.pickingMode = PickingMode.Ignore;
            row.style.position = Position.Absolute;
            row.style.top = 56;
            row.style.left = 0;
            row.style.right = 0;
            row.style.justifyContent = Justify.Center;
            m_Box = Ui.Box("os-card");
            m_Box.pickingMode = PickingMode.Ignore;
            m_Box.style.maxWidth = Length.Percent(60);
            m_Line = Ui.Raw(string.Empty, "os-wrap");
            m_Line.enableRichText = false;   // it shows names and chat lines other players wrote
            m_Box.Add(m_Line);
            row.Add(m_Box);
            m_Root.Add(row);
            m_Box.SetShown(false);
        }

        void Update()
        {
            if (Time.unscaledTime < m_NextUpdate)
            {
                return;
            }

            m_NextUpdate = Time.unscaledTime + 0.25f;
            string heard = NewChatLine();   // asked every time, so it never shows old lines late
            string text = Line() ?? heard;
            m_Line.text = text ?? string.Empty;
            m_Box.SetShown(text != null);
        }

        const float ChatShownSeconds = 8f;
        Core.Multiplayer.ChatLog m_Chat;
        long m_ChatSeen;
        float m_ChatUntil;
        string m_ChatLine;

        /// <summary>In the city with the chat closed, the latest line another player wrote, for a few seconds (#805).</summary>
        string NewChatLine()
        {
            Core.Multiplayer.ChatLog chat = Core.Multiplayer.LobbySession.Controller?.Chat;
            if (chat != m_Chat)
            {
                m_Chat = chat;
                m_ChatSeen = 0;
                m_ChatLine = null;
            }

            if (chat == null)
            {
                return null;
            }

            if (chat.Total != m_ChatSeen)
            {
                m_ChatSeen = chat.Total;
                Core.Multiplayer.ChatMessage last = chat.Messages[chat.Messages.Count - 1];
                if (!last.Own)
                {
                    m_ChatLine = last.Line;
                    m_ChatUntil = Time.unscaledTime + ChatShownSeconds;
                }
            }

            if (GameFlow.InMenu || ChatHud.IsOpen)
            {
                m_ChatLine = null;
            }

            return m_ChatLine != null && Time.unscaledTime < m_ChatUntil ? m_ChatLine : null;
        }

        string Line()
        {
            LockstepSession s = MultiplayerRuntime.Session;
            if (s == null)
            {
                m_WaitingSince = -1f;
                return Ended();
            }

            switch (s.Phase)
            {
                case SessionPhase.Joining:
                    return Translations.T("Connecting…");
                case SessionPhase.Linking:
                    return Translations.T("Connecting to the other players…");
                case SessionPhase.AwaitingSnapshot:
                    return Translations.T("Connected. The city comes when the game starts.");
                case SessionPhase.Loading:
                    return Translations.T("Receiving the city…");
            }

            if (MultiplayerRuntime.AwaitingLoad)
            {
                return Translations.T("Opening the city…");
            }

            if (!s.HasQuorum)
            {
                return Translations.T("Lost contact with most of the other players: the game cannot go on here. Save it, and join again when the connection is back.");
            }

            if (s.Phase == SessionPhase.CatchingUp)
            {
                return Translations.T("Catching up with the others…");
            }

            if (MultiplayerRuntime.GameRunning && s.WaitingFor.Count > 0)
            {
                if (m_WaitingSince < 0f)
                {
                    m_WaitingSince = Time.unscaledTime;
                }

                if (Time.unscaledTime - m_WaitingSince >= WaitShownAfterSeconds)
                {
                    return Translations.T("Waiting for {0}…", Names(s.WaitingFor));
                }
            }
            else
            {
                m_WaitingSince = -1f;
            }

            return null;
        }

        static string Names(IReadOnlyList<int> players)
        {
            var names = new List<string>();
            foreach (int p in players)
            {
                names.Add(p == LockstepSession.NoPlayer ? Translations.T("the server") : PlayerNames.Of(p));
            }

            return string.Join(", ", names);
        }

        string Ended()
        {
            if (MultiplayerRuntime.LastEndReason == null || Time.realtimeSinceStartup - MultiplayerRuntime.LastEndTime > EndShownSeconds)
            {
                return null;
            }

            SessionEndReason reason = MultiplayerRuntime.LastEndReason.Value;

            string text = MultiplayerRuntime.LastEndText ?? string.Empty;
            if (reason == SessionEndReason.Refused && ModSetRefusalView.IsContentRefusal(text))
            {
                // Once per refusal: the full screen says what differs and what to do.
                if (m_RefusalShownFor != MultiplayerRuntime.LastEndTime)
                {
                    m_RefusalShownFor = MultiplayerRuntime.LastEndTime;
                    MainMenu menu = FindAnyObjectByType<MainMenu>();
                    ModSetRefusalView.Show(m_Root, text, menu == null ? null : () => menu.Show(MainMenu.Page.Mods));
                }

                return null;
            }

            switch (reason)
            {
                case SessionEndReason.Refused:
                    return Translations.T("The game refused to let you in: {0}", text);
                case SessionEndReason.ConnectionFailed:
                    return Translations.T("Could not connect: {0}", text) + "\n" +
                           Translations.T("Check the address. From another network the game's port must be forwarded on its router, or every player on one VPN (NetBird, Tailscale, ZeroTier); in a game with a server, only the server must be reachable.");
                case SessionEndReason.ServerLost:
                    return Translations.T("The server is gone. The city stays here, paused: you can save it and play on alone.");
                case SessionEndReason.Dropped:
                    return Translations.T("The other players went on without this machine. The city stays here, paused: save it, or join again.");
                case SessionEndReason.Diverged:
                    return Translations.T("This machine's city no longer matches the others'. Join again to get theirs.");
                case SessionEndReason.ProtocolError:
                    return Translations.T("The connection broke: {0}", text);
                default:
                    return null;
            }
        }
    }
}
