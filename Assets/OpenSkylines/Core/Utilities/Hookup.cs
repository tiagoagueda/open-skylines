using System;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>The networks every building is expected to be on: one bit each.</summary>
    [Flags]
    public enum HookupNetworks : byte
    {
        None = 0,
        Power = 1,
        Water = 2,
        Sewage = 4,
        All = Power | Water | Sewage,
    }

    /// <summary>
    /// Whether a building has ever been reached by the electricity grid, the
    /// water mains and the sewers, so a building never connected (built where
    /// no road carries them, or out of reach of any line) can be told from one
    /// whose supply failed later (an outage). Kept with the building and saved.
    /// </summary>
    public struct HookupState
    {
        /// <summary>Networks that have reached it at least once since it was finished.</summary>
        public HookupNetworks Ever;

        /// <summary>Networks the player was already warned it never got, so each building is reported once.</summary>
        public HookupNetworks Warned;

        /// <summary>When it was first looked at, finished: the grace period runs from here. Only when <see cref="Seen"/>.</summary>
        public long SinceMs;

        public bool Seen;

        /// <summary>Records what reaches it now (<see cref="Hookup.Reached"/>).</summary>
        public void Observe(HookupNetworks reached, long nowMs)
        {
            if (!Seen)
            {
                Seen = true;
                SinceMs = nowMs;
            }

            Ever |= reached;
        }

        /// <summary>
        /// The networks among <paramref name="applicable"/> that have never
        /// reached it, once it has stood <see cref="Hookup.GraceMs"/> since it was
        /// finished (time for the next solve to connect it from its street).
        /// </summary>
        public readonly HookupNetworks NeverConnected(HookupNetworks applicable, long nowMs) =>
            Seen && nowMs - SinceMs >= Hookup.GraceMs ? applicable & ~Ever & HookupNetworks.All : HookupNetworks.None;

        /// <summary>Never-connected networks the player has not been told about yet.</summary>
        public readonly HookupNetworks Unreported(HookupNetworks applicable, long nowMs) => NeverConnected(applicable, nowMs) & ~Warned;
    }

    /// <summary>The rules of the "never connected" warning.</summary>
    public static class Hookup
    {
        /// <summary>How long a finished building may stand unconnected before it counts as never connected.</summary>
        public const long GraceMs = 12 * GameCalendar.MsPerHour;

        /// <summary>The least time between two warnings, so a district growing off the networks gives one a day, not one a solve.</summary>
        public const long WarnIntervalMs = GameCalendar.MsPerDay;

        /// <summary>
        /// The networks that reach a building now: any service but "not
        /// connected" counts, a cut (trip, rota, dry main, sewer leading
        /// nowhere) included, since that is an outage, not a missing connection.
        /// </summary>
        public static HookupNetworks Reached(PowerService power, WaterService water, DrainService sewage)
        {
            HookupNetworks r = HookupNetworks.None;
            if (power != PowerService.NotConnected)
            {
                r |= HookupNetworks.Power;
            }

            if (water != WaterService.NotConnected)
            {
                r |= HookupNetworks.Water;
            }

            if (sewage != DrainService.NotConnected)
            {
                r |= HookupNetworks.Sewage;
            }

            return r;
        }

        /// <summary>
        /// Whether a warning may be posted now: something new to report, and
        /// the last warning (<paramref name="lastWarnMs"/>, null for none yet) a day back or more.
        /// </summary>
        public static bool MayWarn(int unreported, long? lastWarnMs, long nowMs) =>
            unreported > 0 && (lastWarnMs == null || nowMs - lastWarnMs.Value >= WarnIntervalMs);
    }
}
