using OpenSquare.Core.Localization;
using OpenSquare.Core.Multiplayer;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The session's chat (issue #805, docs/MULTIPLAYER.md "Chat"): the lines
    /// heard, a field and a send button; used by the lobby and by the city's
    /// chat panel. Everything another player wrote is shown as plain text.
    /// </summary>
    public sealed class ChatView : VisualElement
    {
        readonly LobbyController m_Controller;
        readonly ScrollView m_Lines;
        readonly TextField m_Field;
        readonly Label m_Error;

        /// <summary>The field has the keyboard.</summary>
        public bool Typing { get; private set; }

        public ChatView(LobbyController controller)
        {
            m_Controller = controller;
            AddToClassList("os-col");
            AddToClassList("os-chat");
            m_Lines = new ScrollView(ScrollViewMode.Vertical);
            m_Lines.AddToClassList("os-chat-lines");
            Add(m_Lines);
            m_Error = Ui.Raw(string.Empty, "os-note");
            m_Error.SetShown(false);
            Add(m_Error);

            var row = Ui.Box("os-row");
            m_Field = new TextField { maxLength = ChatText.MaxChars };
            m_Field.AddToClassList("os-grow");
            Ui.LocaliseTooltip(m_Field, "Type /mute and a name to hide that player's lines here, /unmute to show them again.");
            m_Field.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            m_Field.RegisterCallback<FocusInEvent>(_ => Typing = true);
            m_Field.RegisterCallback<FocusOutEvent>(_ => Typing = false);
            row.Add(m_Field);
            row.Add(Ui.Button("Send", Send));

            // A dedicated server has no player to speak as.
            row.SetShown(controller.LocalPlayer >= 0);
            Add(row);

            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                m_Controller.Chat.Added -= OnAdded;
                m_Controller.Chat.Added += OnAdded;
                Fill();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => m_Controller.Chat.Added -= OnAdded);
        }

        /// <summary>Puts the keyboard in the field, once the layout is done.</summary>
        public void FocusField() => m_Field.schedule.Execute(() => m_Field.Focus());

        public void BlurField() => m_Field.Blur();

        void Fill()
        {
            m_Lines.Clear();
            foreach (ChatMessage message in m_Controller.Chat.Messages) AddLine(message);
            ScrollToEnd();
        }

        void OnAdded(ChatMessage message)
        {
            AddLine(message);
            while (m_Lines.contentContainer.childCount > ChatLog.MaxMessages) m_Lines.contentContainer.RemoveAt(0);
            ScrollToEnd();
        }

        void AddLine(ChatMessage message)
        {
            Label line = Ui.Raw(message.Line, "os-wrap", "os-chat-line");
            line.enableRichText = false;   // another player wrote it: no markup
            m_Lines.Add(line);
        }

        void ScrollToEnd() => m_Lines.schedule.Execute(() => m_Lines.scrollOffset = new Vector2(0, float.MaxValue)).ExecuteLater(20);

        void Send()
        {
            if (string.IsNullOrWhiteSpace(m_Field.value)) return;
            if (ChatMute.TryParse(m_Field.value, out bool muted, out string who))
            {
                Mute(muted, who);
                return;
            }

            string why = m_Controller.Say(m_Field.value);
            m_Error.text = why == null ? string.Empty : Translations.T(why);
            m_Error.SetShown(why != null);
            if (why == null) m_Field.value = string.Empty;
        }

        /// <summary>"/mute Name" or "/unmute Name": this machine hides, or shows again, that player's lines (issue #805).</summary>
        void Mute(bool muted, string who)
        {
            LobbyPlayer player = ChatMute.Find(m_Controller.State, who);
            string why = player == null ? Translations.Mark("No player in the lobby has that name.")
                : player.Number == m_Controller.LocalPlayer ? Translations.Mark("You cannot mute yourself.")
                : null;
            if (why == null)
            {
                m_Controller.Chat.SetMuted(player.Number, muted);
                m_Field.value = string.Empty;
            }

            m_Error.text = why == null
                ? Translations.T(muted ? "{0} is muted here." : "{0} is heard again.", player.Name)
                : Translations.T(why);
            m_Error.SetShown(true);
        }

        void OnKey(KeyDownEvent e)
        {
            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
            {
                Send();
            }
            else if (e.keyCode == KeyCode.Escape)
            {
                m_Field.Blur();
            }
            else
            {
                return;
            }

            e.StopImmediatePropagation();
            m_Field.focusController?.IgnoreEvent(e);
        }
    }
}
