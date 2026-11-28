using System;

namespace OpenSkylines.Core.Modding
{
    /// <summary>How a plugin's tool takes the map (docs/MODDING.md, "Plugin tools").</summary>
    public enum PluginToolShape
    {
        /// <summary>One click on the map: <c>on_click(at, keys)</c>.</summary>
        Point,

        /// <summary>A press, a drag and a release: <c>on_line(from, to, keys)</c>.</summary>
        Line,

        /// <summary>A rectangle dragged out on the ground, square to the map: <c>on_area(area, keys)</c>.</summary>
        Area,
    }

    /// <summary>The modifier keys held when a plugin tool acted.</summary>
    public readonly struct PluginToolKeys
    {
        public readonly bool Shift;
        public readonly bool Ctrl;
        public readonly bool Alt;

        public PluginToolKeys(bool shift, bool ctrl, bool alt)
        {
            Shift = shift;
            Ctrl = ctrl;
            Alt = alt;
        }
    }

    /// <summary>
    /// The rules a plugin's tool (issue #366) is read and run by, kept free
    /// of Lua and Unity so they can be tested on their own: ids, shapes,
    /// limits, the toolbar id and the area a drag covers.
    /// </summary>
    public static class PluginToolRules
    {
        /// <summary>Tools one plugin may add.</summary>
        public const int MaxToolsPerPlugin = 16;

        /// <summary>Largest preview ring, metres.</summary>
        public const double MaxRadiusM = 5000;

        /// <summary>Longest tool id.</summary>
        public const int MaxIdLength = 40;

        /// <summary>The toolbar group plugin tools go in unless they name another.</summary>
        public const string DefaultGroup = "Plugins";

        /// <summary>Where the plugins' group sits on the toolbar (after the game's own groups).</summary>
        public const int DefaultOrder = 95;

        /// <summary>Every plugin tool's toolbar id starts with this.</summary>
        public const string HudIdPrefix = "plugin.";

        /// <summary>
        /// How far (metres, on the ground) the pointer must move before a
        /// tool's <c>on_hover</c> is asked again.
        /// </summary>
        public const double HoverStepM = 1.0;

        /// <summary>Shortest time between two <c>on_hover</c> calls, seconds.</summary>
        public const double HoverIntervalS = 0.1;

        /// <summary>A tool id: 1 to 40 of a-z, 0-9, '_' and '-', starting with a letter.</summary>
        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || id[0] < 'a' || id[0] > 'z')
            {
                return false;
            }

            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>The toolbar id of a plugin's tool: <c>plugin.package/plugin/tool</c>.</summary>
        public static string HudId(string pluginFullId, string toolId) => HudIdPrefix + pluginFullId + "/" + toolId;

        /// <summary>Whether a toolbar id is a plugin tool's.</summary>
        public static bool IsPluginTool(string hudId) => hudId != null && hudId.StartsWith(HudIdPrefix, StringComparison.Ordinal);

        /// <summary>Reads "point", "line" or "area".</summary>
        public static bool TryParseShape(string word, out PluginToolShape shape)
        {
            switch (word)
            {
                case "point": shape = PluginToolShape.Point; return true;
                case "line": shape = PluginToolShape.Line; return true;
                case "area": shape = PluginToolShape.Area; return true;
                default: shape = PluginToolShape.Point; return false;
            }
        }

        /// <summary>The Lua function a shape calls.</summary>
        public static string Callback(PluginToolShape shape) => shape switch
        {
            PluginToolShape.Line => "on_line",
            PluginToolShape.Area => "on_area",
            _ => "on_click",
        };

        /// <summary>The ground rectangle two corners of a drag span, square to the map's axes.</summary>
        public static void AreaBounds(double ax, double az, double bx, double bz,
            out double minX, out double minZ, out double maxX, out double maxZ)
        {
            minX = Math.Min(ax, bx);
            maxX = Math.Max(ax, bx);
            minZ = Math.Min(az, bz);
            maxZ = Math.Max(az, bz);
        }

        /// <summary>Whether the pointer moved far enough on the ground to ask on_hover again.</summary>
        public static bool HoverMoved(double ax, double az, double bx, double bz)
        {
            double dx = ax - bx, dz = az - bz;
            return dx * dx + dz * dz >= HoverStepM * HoverStepM;
        }
    }
}
