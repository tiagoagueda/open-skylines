using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Chronicle
{
    /// <summary>The city's figures at the moment a session of play began.</summary>
    public struct SessionMark
    {
        /// <summary>False for none (a new city, or a save from before this was kept).</summary>
        public bool Set;

        public long CalendarMs;
        public int Residents;
        public long BalanceCents;
        public bool UnlimitedMoney;

        /// <summary>Approval of the mayor, basis points; -1 without politics.</summary>
        public int ApprovalBp;

        public readonly void Write(BinaryWriter w)
        {
            w.Write(Set);
            w.Write(CalendarMs);
            w.Write(Residents);
            w.Write(BalanceCents);
            w.Write(UnlimitedMoney);
            w.Write(ApprovalBp);
        }

        public static SessionMark Read(BinaryReader r) => new SessionMark
        {
            Set = r.ReadBoolean(), CalendarMs = r.ReadInt64(), Residents = r.ReadInt32(), BalanceCents = r.ReadInt64(),
            UnlimitedMoney = r.ReadBoolean(), ApprovalBp = r.ReadInt32(),
        };
    }

    /// <summary>
    /// Where the running session of play began, and where the last one that
    /// went anywhere did (issue #804). A save keeps one mark: the running
    /// session's once the city has played on, else the one it was loaded with,
    /// so loading and saving straight back loses nothing.
    /// </summary>
    public sealed class SessionLog
    {
        /// <summary>A session that played less of the city's time than this tells nothing.</summary>
        public const long MinPlayedMs = GameCalendar.MsPerHour;

        /// <summary>The start of the running session; unset until its first look at the city.</summary>
        public SessionMark Start { get; private set; }

        /// <summary>The mark the save that was opened carried; unset for a new city.</summary>
        public SessionMark Loaded { get; private set; }

        public void Clear()
        {
            Start = default;
            Loaded = default;
        }

        /// <summary>A save was read: what it carried.</summary>
        public void Load(in SessionMark mark)
        {
            Start = default;
            Loaded = mark;
        }

        /// <summary>A session begins, with the city's figures now.</summary>
        public void Begin(in SessionMark now) => Start = now;

        /// <summary>The same session goes on in a city put back from memory (the before and after comparison).</summary>
        public void Resume() => Start = Loaded;

        /// <summary>The mark to save at <paramref name="nowMs"/>, the city's time.</summary>
        public SessionMark ToSave(long nowMs) => Start.Set && nowMs - Start.CalendarMs >= MinPlayedMs ? Start : Loaded;
    }

    /// <summary>
    /// What happened while a city was last played (issue #804): the figures
    /// then and now, and the chronicle's events between them. Unity-free.
    /// </summary>
    public sealed class SessionRecap
    {
        public SessionMark From, To;

        /// <summary>Oldest first.</summary>
        public readonly List<ChronicleEvent> Events = new List<ChronicleEvent>();

        /// <summary>Whole days of the city's time that passed.</summary>
        public int Days => (int)(GameCalendar.DayNumber(To.CalendarMs) - GameCalendar.DayNumber(From.CalendarMs));

        public int ResidentsChange => To.Residents - From.Residents;

        /// <summary>Whether the money in the bank can be compared (not with unlimited money).</summary>
        public bool HasMoney => !From.UnlimitedMoney && !To.UnlimitedMoney;

        public long BalanceChangeCents => To.BalanceCents - From.BalanceCents;

        public bool HasApproval => From.ApprovalBp >= 0 && To.ApprovalBp >= 0;

        /// <summary>The summary of the play from <paramref name="from"/> to <paramref name="to"/>, or null when there is nothing to tell.</summary>
        public static SessionRecap Build(in SessionMark from, in SessionMark to, IReadOnlyList<ChronicleEvent> events)
        {
            if (!from.Set || !to.Set || to.CalendarMs - from.CalendarMs < SessionLog.MinPlayedMs) return null;
            var recap = new SessionRecap { From = from, To = to };
            if (events != null)
            {
                foreach (ChronicleEvent e in events)
                {
                    if (e.CalendarMs > from.CalendarMs && e.CalendarMs <= to.CalendarMs) recap.Events.Add(e);
                }
            }

            return recap;
        }
    }
}
