using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Keeps tools from fighting: only one is active at a time, and none acts on
    /// clicks that land on a tool panel.
    /// </summary>
    public static class ToolCoordinator
    {
        public static event Action<object> Activated;

        /// <summary>
        /// Set by the game UI: whether a screen position (origin bottom left) is
        /// over one of its panels. Tools ignore clicks there, as for IMGUI panels.
        /// </summary>
        public static Func<Vector2, bool> PointerOverUi;

        /// <summary>
        /// True when the game UI shows the tool buttons, so tools hide their
        /// IMGUI stand-in toolbars.
        /// </summary>
        public static bool GameUiShowsToolbar;

        /// <summary>
        /// True while the player types in a text field (the console, a search
        /// box): keyboard shortcuts and camera keys are ignored meanwhile.
        /// </summary>
        public static bool TextInputActive;

        /// <summary>
        /// True when no Ctrl or Alt is held, so a plain shortcut (a digit for a tool) may act;
        /// Ctrl and Alt with a digit save and recall camera bookmarks.
        /// </summary>
        public static bool PlainKeys(Keyboard keyboard) =>
            keyboard != null && !keyboard.ctrlKey.isPressed && !keyboard.altKey.isPressed;

        static readonly Dictionary<object, Rect> s_Panels = new Dictionary<object, Rect>();

        public static void Activate(object tool) => Activated?.Invoke(tool);

        /// <summary>Records where a tool's panel is, in GUI coordinates (origin top left).</summary>
        public static void SetPanel(object owner, Rect rect) => s_Panels[owner] = rect;

        /// <summary>Whether a screen position (origin bottom left, as the Input System reports it) is over a panel.</summary>
        public static bool IsOverPanel(Vector2 screen)
        {
            if (PointerOverUi != null && PointerOverUi(screen))
            {
                return true;
            }

            var gui = new Vector2(screen.x, Screen.height - screen.y);
            foreach (Rect rect in s_Panels.Values)
            {
                if (rect.Contains(gui))
                {
                    return true;
                }
            }

            return false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Activated = null;
            PointerOverUi = null;
            GameUiShowsToolbar = false;
            TextInputActive = false;
            s_Panels.Clear();
        }
    }
}
