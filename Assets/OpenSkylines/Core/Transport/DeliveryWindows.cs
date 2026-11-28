using System;

namespace OpenSkylines.Core.Transport
{
    /// <summary>
    /// The hours lorries may load and unload in a district (issue #182; see
    /// docs/TRANSIT.md, "Freight"): from <see cref="FromMinute"/> to
    /// <see cref="ToMinute"/> of the calendar day, past midnight when the end is
    /// before the start (22:00 to 06:00 for night deliveries). Vans (3.5 t and
    /// under) may deliver at any time. <see cref="AnyTime"/> is no window.
    /// </summary>
    public readonly struct DeliveryWindow : IEquatable<DeliveryWindow>
    {
        public const int MinutesPerDay = 24 * 60;

        /// <summary>Minute of the day the window opens, 0 to 1 439.</summary>
        public readonly short FromMinute;

        /// <summary>Minute of the day it closes (not included), 0 to 1 439.</summary>
        public readonly short ToMinute;

        /// <summary>True when there is a window at all; false for <see cref="AnyTime"/>.</summary>
        public readonly bool Limited;

        public DeliveryWindow(int fromMinute, int toMinute)
        {
            FromMinute = (short)Wrap(fromMinute);
            ToMinute = (short)Wrap(toMinute);
            Limited = FromMinute != ToMinute;
        }

        /// <summary>Lorries at any hour.</summary>
        public static readonly DeliveryWindow AnyTime = default;

        /// <summary>The window a district gets when the players turn it on without hours and the ruleset gives none: 07:00 to 11:00, before the shops are busy.</summary>
        public static readonly DeliveryWindow Typical = new(7 * 60, 11 * 60);

        static int Wrap(int minute) => ((minute % MinutesPerDay) + MinutesPerDay) % MinutesPerDay;

        /// <summary>Whether lorries may load and unload at this minute of the day.</summary>
        public bool IsOpen(int minuteOfDay)
        {
            if (!Limited)
            {
                return true;
            }

            int m = Wrap(minuteOfDay);
            return FromMinute < ToMinute ? m >= FromMinute && m < ToMinute : m >= FromMinute || m < ToMinute;
        }

        /// <summary>Minutes from this minute of the day until the window is open: 0 when it is.</summary>
        public int MinutesUntilOpen(int minuteOfDay)
        {
            if (IsOpen(minuteOfDay))
            {
                return 0;
            }

            return Wrap(FromMinute - Wrap(minuteOfDay));
        }

        /// <summary>Whether a vehicle of this kind keeps to delivery windows: lorries over 3.5 t do, vans don't.</summary>
        public static bool Applies(DeliveryVehicle vehicle) => vehicle != DeliveryVehicle.Van;

        /// <summary>
        /// Milliseconds a vehicle arriving at calendar time <paramref name="calendarMs"/> waits before
        /// it may unload: 0 for vans, with no window, or when it is open.
        /// </summary>
        public long WaitMs(DeliveryVehicle vehicle, long calendarMs)
        {
            if (!Limited || !Applies(vehicle))
            {
                return 0;
            }

            long msOfDay = ((calendarMs % 86_400_000L) + 86_400_000L) % 86_400_000L;
            int minute = (int)(msOfDay / 60_000L);
            int wait = MinutesUntilOpen(minute);
            return wait == 0 ? 0 : wait * 60_000L - msOfDay % 60_000L;
        }

        public bool Equals(DeliveryWindow other) => Limited == other.Limited && (!Limited || FromMinute == other.FromMinute && ToMinute == other.ToMinute);
        public override bool Equals(object obj) => obj is DeliveryWindow w && Equals(w);
        public override int GetHashCode() => Limited ? FromMinute * MinutesPerDay + ToMinute + 1 : 0;

        /// <summary>"07:00-11:00", or "any time".</summary>
        public override string ToString() => Limited ? $"{FromMinute / 60:00}:{FromMinute % 60:00}-{ToMinute / 60:00}:{ToMinute % 60:00}" : "any time";

        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(Limited);
            w.Write(FromMinute);
            w.Write(ToMinute);
        }

        public static DeliveryWindow Read(System.IO.BinaryReader r)
        {
            bool limited = r.ReadBoolean();
            short from = r.ReadInt16();
            short to = r.ReadInt16();
            return limited ? new DeliveryWindow(from, to) : AnyTime;
        }
    }

    /// <summary>
    /// Delivery windows from the ruleset in force (issue #182): the hours a district's
    /// window takes when the players turn it on without giving hours
    /// (<c>traffic.lorry_delivery_window</c>; <see cref="DeliveryWindow.Typical"/> when the
    /// ruleset has none). Where windows apply is the districts' policy
    /// (<see cref="Districts.District.LorryWindow"/>).
    /// </summary>
    public static class DeliveryWindows
    {
        /// <summary>The ruleset's window; null when none is in force or it gives none.</summary>
        public static DeliveryWindow? RulesetDefault { get; set; }

        /// <summary>The hours a new district window takes.</summary>
        public static DeliveryWindow Default => RulesetDefault is DeliveryWindow w && w.Limited ? w : DeliveryWindow.Typical;
    }
}
