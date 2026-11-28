using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Economy
{
    /// <summary>One closed month of the economy, for the statistics window's charts.</summary>
    public sealed class EconomyMonth
    {
        /// <summary>Months since January 1970 (see <c>GameCalendar.MonthNumber</c>).</summary>
        public int Month;

        /// <summary>Firms open when the month closed.</summary>
        public int Firms;

        /// <summary>Residents in jobs, and workers commuting in from outside.</summary>
        public int Employed;
        public int InCommuters;

        /// <summary>Jobs open and people looking for work.</summary>
        public int Vacancies;
        public int Seekers;

        /// <summary>What the month's imports cost, in cents.</summary>
        public long ImportValueCents;
    }

    /// <summary>
    /// The economy's monthly history: a few figures noted when each month
    /// closes, the last <see cref="EconomyHistoryMonths"/> kept. Deterministic
    /// (counted from the economy's own state) and saved with it.
    /// </summary>
    public sealed partial class EconomyWorld
    {
        public const int EconomyHistoryMonths = 36;

        readonly List<EconomyMonth> m_MonthHistory = new List<EconomyMonth>();

        /// <summary>Closed months, oldest first.</summary>
        public IReadOnlyList<EconomyMonth> History => m_MonthHistory;

        /// <summary>
        /// Raised when a month closes, once the budget and the labour market
        /// are counted, with the month's figures (plugin events, issue #364).
        /// Output only: nothing may change the economy from here.
        /// </summary>
        public event Action<EconomyMonth> MonthClosed;

        /// <summary>Called at the end of <c>CloseMonth</c>, once the labour market is recounted.</summary>
        void RecordMonth()
        {
            long imports = 0;
            foreach (GoodStats g in m_LastMonth) imports += g.ImportValueCents;
            var closed = new EconomyMonth
            {
                Month = (int)(GameCalendar.MonthNumber(NowMs) - 1),
                Firms = ActiveFirms.Count(),
                Employed = Labour.Sum(l => l.Employed),
                InCommuters = Labour.Sum(l => l.InCommuters),
                Vacancies = Labour.Sum(l => l.Vacancies),
                Seekers = Labour.Sum(l => l.Seekers),
                ImportValueCents = imports,
            };
            m_MonthHistory.Add(closed);
            if (m_MonthHistory.Count > EconomyHistoryMonths) m_MonthHistory.RemoveAt(0);
            MonthClosed?.Invoke(closed);
        }

        void WriteHistory(BinaryWriter w)
        {
            w.Write(m_MonthHistory.Count);
            foreach (EconomyMonth m in m_MonthHistory)
            {
                w.Write(m.Month);
                w.Write(m.Firms);
                w.Write(m.Employed);
                w.Write(m.InCommuters);
                w.Write(m.Vacancies);
                w.Write(m.Seekers);
                w.Write(m.ImportValueCents);
            }
        }

        void ReadHistory(BinaryReader r)
        {
            m_MonthHistory.Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                m_MonthHistory.Add(new EconomyMonth
                {
                    Month = r.ReadInt32(),
                    Firms = r.ReadInt32(),
                    Employed = r.ReadInt32(),
                    InCommuters = r.ReadInt32(),
                    Vacancies = r.ReadInt32(),
                    Seekers = r.ReadInt32(),
                    ImportValueCents = r.ReadInt64(),
                });
            }
        }
    }
}
