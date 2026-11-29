using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.People
{
    /// <summary>How a household was pushed out of its home (issue #754).</summary>
    public enum DisplacementKind : byte
    {
        /// <summary>It moved within the city because its home cost more than it could afford.</summary>
        MovedForCost = 1,

        /// <summary>It left the city while its home cost more than it could afford.</summary>
        LeftForCost = 2,

        /// <summary>Its home was lost: demolished, redeveloped or no longer fit to live in.</summary>
        LostHome = 3,
    }

    /// <summary>One household pushed out of one home: the day, where the home was and why.</summary>
    public readonly struct DisplacementEvent
    {
        public readonly int Day;
        public readonly float X, Z;
        public readonly DisplacementKind Kind;

        public DisplacementEvent(int day, float x, float z, DisplacementKind kind)
        {
            Day = day;
            X = x;
            Z = z;
            Kind = kind;
        }
    }

    /// <summary>
    /// The households displaced in the past year (issue #754): how long an
    /// event is kept, and its saved form. Only the rent and displacement map
    /// modes read them; nothing in the simulation does.
    /// </summary>
    public static class DisplacementHistory
    {
        /// <summary>Days an event is kept and shown.</summary>
        public const int KeepDays = 365;

        /// <summary>Most events kept; the oldest go first.</summary>
        public const int MaxEvents = 4000;

        /// <summary>Bytes one event takes in a save.</summary>
        public const int EventBytes = sizeof(int) + 2 * sizeof(float) + sizeof(byte);

        /// <summary>Whether an event of <paramref name="day"/> still counts on <paramref name="today"/>.</summary>
        public static bool Recent(int day, int today) => today - day < KeepDays;

        /// <summary>
        /// How many of the oldest events to drop from a list in the order they
        /// happened, so that none is older than a year and there is room for
        /// <paramref name="adding"/> more under <see cref="MaxEvents"/>.
        /// <paramref name="dayOf"/> gives the day of the event at an index.
        /// </summary>
        public static int Expired(int count, Func<int, int> dayOf, int today, int adding = 0)
        {
            int drop = Math.Max(0, Math.Min(count, count + adding - MaxEvents));
            while (drop < count && !Recent(dayOf(drop), today)) drop++;
            return drop;
        }

        /// <summary>Writes the events, in order.</summary>
        public static void Write(BinaryWriter w, IReadOnlyList<DisplacementEvent> events)
        {
            w.Write(events.Count);
            foreach (DisplacementEvent e in events)
            {
                w.Write(e.Day);
                w.Write(e.X);
                w.Write(e.Z);
                w.Write((byte)e.Kind);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote.</summary>
        public static List<DisplacementEvent> Read(BinaryReader r)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > MaxEvents) throw new InvalidDataException($"{count} displaced households");
            var list = new List<DisplacementEvent>(count);
            for (int i = 0; i < count; i++)
            {
                int day = r.ReadInt32();
                float x = r.ReadSingle();
                float z = r.ReadSingle();
                byte kind = r.ReadByte();
                if (kind < (byte)DisplacementKind.MovedForCost || kind > (byte)DisplacementKind.LostHome) throw new InvalidDataException($"displacement kind {kind}");
                list.Add(new DisplacementEvent(day, x, z, (DisplacementKind)kind));
            }

            return list;
        }
    }
}
