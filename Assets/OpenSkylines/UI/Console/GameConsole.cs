using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The game console: Ctrl+Shift+C opens and closes it, in the menu and in
    /// a city. Type a command and press Enter; Up and Down walk the history,
    /// Tab completes a command name, Esc closes. See <see cref="ConsoleCommands"/>.
    /// </summary>
    public sealed class GameConsole : MonoBehaviour
    {
        /// <summary>Returned by a command to empty the console.</summary>
        public const string ClearToken = "\u0001clear";

        const int MaxLines = 300;

        static GameConsole s_Instance;
        static int s_ClosedFrame = -10;

        /// <summary>
        /// True while the console has the keyboard, and in the frame it closed
        /// (so the Esc that closed it does not also open the pause menu).
        /// </summary>
        public static bool OwnsKeyboard => IsOpen || Time.frameCount - s_ClosedFrame <= 1;

        VisualElement m_Root;
        VisualElement m_Panel;
        ScrollView m_Output;
        TextField m_Input;
        readonly List<string> m_History = new List<string>();
        int m_HistoryIndex;

        public static bool IsOpen => s_Instance != null && s_Instance.m_Panel != null && !s_Instance.m_Panel.ClassListContains("os-hidden");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (s_Instance != null)
            {
                return;
            }

            var go = new GameObject("Console");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<GameConsole>();
        }

        void Awake()
        {
            s_Instance = this;
            // Above every other screen.
            m_Root = Ui.CreateDocument(gameObject, 100);
            m_Panel = Ui.Box("os-panel", "os-console", "os-hidden");
            var header = Ui.Box("os-row");
            header.Add(Ui.Text("Console", "os-h3", "os-grow"));
            header.Add(Ui.Raw("Ctrl+Shift+C", "os-tiny", "os-faint")); // i18n-ignore: key names
            m_Panel.Add(header);
            m_Output = new ScrollView(ScrollViewMode.Vertical);
            m_Output.AddToClassList("os-console-output");
            m_Panel.Add(m_Output);
            m_Input = new TextField();
            m_Input.AddToClassList("os-console-input");
            m_Input.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            // Tab completes rather than moving the focus.
            m_Input.RegisterCallback<NavigationMoveEvent>(e =>
            {
                e.StopImmediatePropagation();
                m_Input.focusController?.IgnoreEvent(e);
            }, TrickleDown.TrickleDown);
            m_Panel.Add(m_Input);
            m_Root.Add(m_Panel);
            Print(Translations.T("Type help for the commands."));

            string command = Presentation.Debugging.DevCommandLine.Value("-osuiconsole");
            if (command != null)
            {
                SetOpen(true);
                Run(command);

                // -osuiconsoleclose: run it, then get the console out of the way (for screenshots of the result).
                if (Presentation.Debugging.DevCommandLine.Has("-osuiconsoleclose"))
                {
                    SetOpen(false);
                }
            }
        }

        void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
            {
                return;
            }

            bool ctrl = keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed;
            bool shift = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
            if (ctrl && shift && keyboard.cKey.wasPressedThisFrame)
            {
                SetOpen(!IsOpen);
            }
        }

        public void SetOpen(bool open)
        {
            m_Panel.SetShown(open);
            if (open)
            {
                m_Panel.BringToFront();
                // Focus after the panel is laid out, and drop the "C" of the shortcut.
                m_Input.schedule.Execute(() =>
                {
                    m_Input.value = string.Empty;
                    m_Input.Focus();
                });
            }
            else
            {
                m_Input.Blur();
                s_ClosedFrame = Time.frameCount;
            }
        }

        void OnKey(KeyDownEvent e)
        {
            switch (e.keyCode)
            {
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    Run(m_Input.value);
                    m_Input.value = string.Empty;
                    break;
                case KeyCode.Escape:
                    SetOpen(false);
                    break;
                case KeyCode.UpArrow:
                    Recall(-1);
                    break;
                case KeyCode.DownArrow:
                    Recall(+1);
                    break;
                case KeyCode.Tab:
                    List<string> matches = ConsoleCommands.Complete(m_Input.value.Trim());
                    if (matches.Count == 1) m_Input.value = matches[0] + " ";
                    else if (matches.Count > 1) Print(string.Join("  ", matches));
                    m_Input.schedule.Execute(() => m_Input.SelectRange(m_Input.value.Length, m_Input.value.Length));
                    break;
                default:
                    // Ctrl+Shift+C while typing closes too.
                    if (e.keyCode == KeyCode.C && e.ctrlKey && e.shiftKey) SetOpen(false);
                    else return;
                    break;
            }

            e.StopImmediatePropagation();
            m_Input.focusController?.IgnoreEvent(e);
        }

        void Recall(int step)
        {
            if (m_History.Count == 0)
            {
                return;
            }

            m_HistoryIndex = Mathf.Clamp(m_HistoryIndex + step, 0, m_History.Count);
            m_Input.value = m_HistoryIndex < m_History.Count ? m_History[m_HistoryIndex] : string.Empty;
            m_Input.schedule.Execute(() => m_Input.SelectRange(m_Input.value.Length, m_Input.value.Length));
        }

        /// <summary>Runs a line as if typed, and prints the result.</summary>
        public static string Run(string line)
        {
            line = (line ?? string.Empty).Trim();
            if (line.Length == 0)
            {
                return string.Empty;
            }

            string result = ConsoleCommands.Execute(line);
            if (s_Instance != null)
            {
                s_Instance.m_History.Remove(line);
                s_Instance.m_History.Add(line);
                s_Instance.m_HistoryIndex = s_Instance.m_History.Count;
                s_Instance.Print("> " + line, "os-console-echo");
                if (result == ClearToken) s_Instance.m_Output.Clear();
                else if (result.Length > 0) s_Instance.Print(result);
            }

            return result;
        }

        void Print(string text, string extraClass = null)
        {
            Label line = Ui.Raw(text, "os-console-line");
            if (extraClass != null)
            {
                line.AddToClassList(extraClass);
            }

            line.selection.isSelectable = true;
            m_Output.Add(line);
            while (m_Output.contentContainer.childCount > MaxLines)
            {
                m_Output.contentContainer.RemoveAt(0);
            }

            m_Output.schedule.Execute(() => m_Output.scrollOffset = new Vector2(0, float.MaxValue));
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Instance = null;
    }
}
