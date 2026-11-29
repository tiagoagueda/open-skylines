using System;
using System.Collections.Generic;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The favourites bar's list (issue #695): the ids of the toolbar tools
    /// and submenu options (road presets among them) the player pinned, in the
    /// order pinned, kept in the player's settings. An id whose tool is not
    /// registered now (another city, a package switched off) is kept and not
    /// shown. Unity-free, tested in .NET (<c>HudFavouritesTests</c>).
    /// </summary>
    public static class HudFavourites
    {
        /// <summary>The bar is short: at most this many pins.</summary>
        public const int Max = 10;

        /// <summary>A list as read from the settings file: no blanks, no repeats, no more than <see cref="Max"/>.</summary>
        public static string[] Clean(IEnumerable<string> pins)
        {
            var kept = new List<string>();
            if (pins != null)
            {
                foreach (string id in pins)
                {
                    if (kept.Count < Max && !string.IsNullOrEmpty(id) && !kept.Contains(id)) kept.Add(id);
                }
            }

            return kept.ToArray();
        }

        /// <summary>
        /// Unpins <paramref name="id"/> if it is pinned, else pins it at the
        /// end. False when it could not be pinned because the bar is full.
        /// </summary>
        public static bool Toggle(ref string[] pins, string id)
        {
            var list = new List<string>(pins ?? Array.Empty<string>());
            if (!list.Remove(id))
            {
                if (list.Count >= Max) return false;
                list.Add(id);
            }

            pins = list.ToArray();
            return true;
        }
    }
}
