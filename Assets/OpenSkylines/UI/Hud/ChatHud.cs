using System.Linq;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Presentation.Cameras;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The city's chat panel (issue #805): a toolbar button and a frame in the
    /// manage slot, there only while this machine plays in a multiplayer game.
    /// </summary>
    public sealed class ChatHud : MonoBehaviour
    {
        const string ToolId = "multiplayer.chat";

        /// <summary>The panel is open in the city (new lines need no notice then).</summary>
        public static bool IsOpen { get; private set; }

        LobbyController m_Controller;
        PanelFrame m_Frame;
        ChatView m_View;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<ChatHud>() != null)
            {
                return;
            }

            new GameObject("Chat").AddComponent<ChatHud>();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => IsOpen = false;

        void Update()
        {
            LobbyController c = LobbySession.Controller;
            if (c != null && c.LocalPlayer < 0) c = null;
            if (c != m_Controller)
            {
                Remove();
                m_Controller = c;
                if (c != null) Build(c);
            }

            // The HUD clears its registry when a city ends or is rebuilt: put the button back.
            if (m_Controller != null && HudRegistry.Tools.All(t => t.Id != ToolId)) Register();
            IsOpen = m_Frame != null && m_Frame.IsOpen;
        }

        void OnDestroy()
        {
            m_Frame?.Dispose();
            IsOpen = false;
        }

        void Build(LobbyController c)
        {
            m_Frame = new PanelFrame("chat", HudSlot.Manage, IconKind.Info, "Chat", scroll: false);
            m_Frame.Root.AddToClassList("os-chat-frame");
            m_View = new ChatView(c);
            m_View.AddToClassList("os-grow");
            m_Frame.Body.Add(m_View);
            m_Frame.Closed += m_View.BlurField;
        }

        void Register()
        {
            PanelFrame frame = m_Frame;
            ChatView view = m_View;
            HudRegistry.Register(new HudPanel { Id = "chat", Root = frame.Root });
            HudRegistry.Register(new HudTool
            {
                Id = ToolId, Group = "City", Order = 90, Name = "Chat", LucideIcon = "message-circle",
                IsActive = () => frame.IsOpen,
                Toggle = () =>
                {
                    if (frame.IsOpen)
                    {
                        frame.Close();
                    }
                    else
                    {
                        frame.Open();
                        view.FocusField();
                    }
                },
            });
        }

        void Remove()
        {
            if (m_Frame == null) return;
            m_Frame.Close();
            m_Frame.Root.RemoveFromHierarchy();
            m_Frame.Dispose();
            m_Frame = null;
            m_View = null;
            HudRegistry.Unregister(ToolId);
        }
    }
}
