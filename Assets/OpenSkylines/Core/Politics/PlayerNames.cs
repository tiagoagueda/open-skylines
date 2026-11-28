using System;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Multiplayer;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// What players are called in the interface: the name they chose in the
    /// lobby (issue #375), or "Player N" when there is none (single player,
    /// a number the lobby does not know, no lobby yet). The multiplayer
    /// runtime sets the source when a game starts (<see cref="Use(LobbyState)"/>)
    /// and clears it when it ends. Display only: nothing in the simulation
    /// reads a name, so machines may differ without a desync.
    /// </summary>
    public static class PlayerNames
    {
        /// <summary>The source of names, by player number; null or an empty answer falls back to "Player N".</summary>
        public static Func<int, string> Source { get; set; }

        /// <summary>Names from the lobby (its players' chosen names, already checked by the lobby).</summary>
        public static void Use(LobbyState lobby) => Source = lobby == null ? (Func<int, string>)null : n => lobby.Player(n)?.Name;

        /// <summary>Back to "Player N" (a game ended).</summary>
        public static void Clear() => Source = null;

        /// <summary>Player <paramref name="player"/>'s name, or "Player N" (numbers count from 1 for people).</summary>
        public static string Of(int player)
        {
            string name = null;
            try
            {
                name = Source?.Invoke(player);
            }
            catch (Exception)
            {
                name = null;   // a broken source must not break a tooltip
            }

            name = Clean(name);
            return name ?? Translations.T("Player {0}", player + 1);
        }

        // A peer chose the name: bound it, drop control characters, and keep it from opening rich-text tags.
        static string Clean(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            name = name.Trim();
            if (name.Length > LobbyState.MaxNameChars)
            {
                name = name.Substring(0, LobbyState.MaxNameChars);
            }

            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (char.IsControl(chars[i])) chars[i] = ' ';
                else if (chars[i] == '<') chars[i] = '‹';
                else if (chars[i] == '>') chars[i] = '›';
            }

            name = new string(chars).Trim();
            return name.Length == 0 ? null : name;
        }
    }
}
