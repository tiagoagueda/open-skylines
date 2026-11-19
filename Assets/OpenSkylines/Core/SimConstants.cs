namespace OpenSkylines.Core
{
    /// <summary>
    /// Fixed numbers the whole simulation agrees on. Changing any of these changes
    /// game behaviour and invalidates saves and replays, so treat them as part of
    /// the save format.
    /// </summary>
    public static class SimConstants
    {
        /// <summary>Simulation ticks per real second at 1x speed.</summary>
        public const int TicksPerSecond = 30;

        /// <summary>Length of one tick in real seconds at 1x speed.</summary>
        public const float TickSeconds = 1f / TicksPerSecond;

        /// <summary>Simulation ticks per in-game minute (the plan's "30 ticks per in-game minute").</summary>
        public const int TicksPerGameMinute = 30;

        public const int TicksPerGameHour = TicksPerGameMinute * 60;
        public const int TicksPerGameDay = TicksPerGameHour * 24;

        /// <summary>Side length of the buildable map in metres (4 km by 4 km).</summary>
        public const float MapSizeMetres = 4000f;

        /// <summary>Half the map size; the map spans [-MapHalfSize, MapHalfSize] on X and Z.</summary>
        public const float MapHalfSize = MapSizeMetres * 0.5f;
    }
}
