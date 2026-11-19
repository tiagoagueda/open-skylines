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

        /// <summary>
        /// Length of one tick in seconds of the movement clock: everything that
        /// moves advances by its real speed times this, every tick, at any pace.
        /// </summary>
        public const float TickSeconds = 1f / TicksPerSecond;

        /// <summary>Side length of the buildable map in metres (4 km by 4 km).</summary>
        public const float MapSizeMetres = 4000f;

        /// <summary>Half the map size; the map spans [-MapHalfSize, MapHalfSize] on X and Z.</summary>
        public const float MapHalfSize = MapSizeMetres * 0.5f;
    }
}
