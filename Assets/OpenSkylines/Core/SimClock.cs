using Unity.Entities;

namespace OpenSkylines.Core
{
    /// <summary>
    /// Singleton holding the simulation's notion of time. Advanced only by the
    /// simulation tick; presentation code reads it and never writes it.
    /// </summary>
    public struct SimClock : IComponentData
    {
        /// <summary>Number of ticks simulated since the city was founded.</summary>
        public ulong Tick;

        /// <summary>Seed the city was created with. Every random stream derives from it.</summary>
        public uint WorldSeed;

        public readonly ulong GameMinutes => Tick / (ulong)SimConstants.TicksPerGameMinute;
        public readonly ulong GameDays => Tick / (ulong)SimConstants.TicksPerGameDay;

        /// <summary>Minute of the current in-game day, 0 to 1439.</summary>
        public readonly int MinuteOfDay => (int)(GameMinutes % (24 * 60));
    }
}
