using System;
using System.Collections.Generic;
using UnityEngine;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Keeps tools from fighting: only one is active at a time, and none acts on
    /// clicks that land on a tool panel.
    /// </summary>
    public static class ToolCoordinator
    {
        public static event Action<object> Activated;

        static readonly Dictionary<object, Rect> s_Panels = new Dictionary<object, Rect>();

        public static void Activate(object tool) => Activated?.Invoke(tool);

        /// <summary>Records where a tool's panel is, in GUI coordinates (origin top left).</summary>
        public static void SetPanel(object owner, Rect rect) => s_Panels[owner] = rect;

        /// <summary>Whether a screen position (origin bottom left, as the Input System reports it) is over a panel.</summary>
        public static bool IsOverPanel(Vector2 screen)
        {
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
            s_Panels.Clear();
        }
    }
}
