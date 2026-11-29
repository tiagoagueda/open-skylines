using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Economy
{
    /// <summary>Why a firm closed at its monthly review (issue #749). Saved as a byte: add new ones at the end.</summary>
    public enum ClosureReason : byte
    {
        /// <summary>Four months idle, with nobody working there.</summary>
        NoStaff,

        /// <summary>Four months idle, with staff and nothing sold.</summary>
        NoSales,

        /// <summary>Three months or more at a loss, and the cash ran out.</summary>
        Losses,

        /// <summary>Debts above three months of wages.</summary>
        Debts,
    }

    /// <summary>One firm that closed: when, why, and its last month's figures.</summary>
    public sealed class FirmClosure
    {
        /// <summary>The month whose close it was, in months since January 1970.</summary>
        public int Month;

        public int FirmId;
        public string IndustryId;
        public ClosureReason Reason;
        public MapPoint Position;

        /// <summary>Workers it laid off.</summary>
        public int Workers;

        /// <summary>Its cash when it closed, in cents; negative for debts.</summary>
        public long CashCents;

        /// <summary>Its last month's books.</summary>
        public FirmAccounts LastMonth;
    }

    /// <summary>
    /// The firms that closed in the last year and why, for the economy panel
    /// (issue #749). Noted at the monthly review and saved with the economy
    /// (save version 12).
    /// </summary>
    public sealed partial class EconomyWorld
    {
        /// <summary>Months a closure is kept.</summary>
        public const int ClosureMonths = 12;

        /// <summary>Most closures kept: a collapsing city cannot grow the save without end.</summary>
        public const int MaxClosures = 400;

        readonly List<FirmClosure> m_Closures = new List<FirmClosure>();

        /// <summary>Closures of the last <see cref="ClosureMonths"/> months, oldest first.</summary>
        public IReadOnlyList<FirmClosure> Closures => m_Closures;

        /// <summary>The reason of a firm the review is closing, from the same figures the review goes by.</summary>
        public static ClosureReason ClosureReasonFor(int workers, int idleMonths, int lossMonths, long cashCents)
        {
            if (idleMonths >= 4) return workers == 0 ? ClosureReason.NoStaff : ClosureReason.NoSales;
            return lossMonths >= 3 && cashCents < 0 ? ClosureReason.Losses : ClosureReason.Debts;
        }

        /// <summary>Before the workers are laid off.</summary>
        void NoteClosure(Firm f)
        {
            m_Closures.Add(new FirmClosure
            {
                Month = (int)(GameCalendar.MonthNumber(NowMs) - 1),
                FirmId = f.Id,
                IndustryId = f.Industry.Id,
                Reason = ClosureReasonFor(f.Workers, f.IdleMonths, f.LossMonths, f.Cash),
                Position = f.Position,
                Workers = f.Workers,
                CashCents = f.Cash,
                LastMonth = f.LastMonth,
            });
            if (m_Closures.Count > MaxClosures) m_Closures.RemoveRange(0, m_Closures.Count - MaxClosures);
        }

        /// <summary>At each month's close: closures older than a year are forgotten.</summary>
        void ForgetOldClosures()
        {
            long closing = GameCalendar.MonthNumber(NowMs) - 1;
            m_Closures.RemoveAll(c => c.Month <= closing - ClosureMonths);
        }

        void WriteClosures(BinaryWriter w)
        {
            w.Write(m_Closures.Count);
            foreach (FirmClosure c in m_Closures)
            {
                w.Write(c.Month);
                w.Write(c.FirmId);
                w.Write(c.IndustryId);
                w.Write((byte)c.Reason);
                WritePoint(w, c.Position);
                w.Write(c.Workers);
                w.Write(c.CashCents);
                WriteAccounts(w, c.LastMonth);
            }
        }

        void ReadClosures(BinaryReader r)
        {
            m_Closures.Clear();
            int n = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 0, MaxClosures, "the firm closures");
            for (int i = 0; i < n; i++)
            {
                m_Closures.Add(new FirmClosure
                {
                    Month = r.ReadInt32(),
                    FirmId = r.ReadInt32(),
                    IndustryId = r.ReadString(),
                    Reason = (ClosureReason)r.ReadByte(),
                    Position = ReadPoint(r),
                    Workers = r.ReadInt32(),
                    CashCents = r.ReadInt64(),
                    LastMonth = ReadAccounts(r),
                });
            }
        }

        // ---------- Trade (issue #748) ----------

        /// <summary>
        /// The goods traded with outside in <paramref name="stats"/> (a month's
        /// figures), the most traded by value first.
        /// </summary>
        public static List<TradeLine> TradeLines(IReadOnlyList<GoodStats> stats)
        {
            var lines = new List<TradeLine>();
            for (int g = 0; g < stats.Count; g++)
            {
                GoodStats s = stats[g];
                if (s.ImportCents == 0 && s.ExportCents == 0) continue;
                lines.Add(new TradeLine { Good = g, ImportCents = s.ImportCents, ExportCents = s.ExportCents, ImportedMu = s.ImportedMu, ExportedMu = s.ExportedMu });
            }

            return lines.OrderByDescending(l => l.ImportCents + l.ExportCents).ThenBy(l => l.Good).ToList();
        }

        void WriteTradeValues(BinaryWriter w)
        {
            foreach (GoodStats[] stats in new[] { m_ThisMonth, m_LastMonth })
            {
                foreach (GoodStats s in stats)
                {
                    w.Write(s.ImportCents);
                    w.Write(s.ExportCents);
                }
            }
        }

        /// <summary>After <c>ReadStats</c> has filled this month's and last month's figures.</summary>
        void ReadTradeValues(BinaryReader r, int[] goodMap)
        {
            foreach (GoodStats[] stats in new[] { m_ThisMonth, m_LastMonth })
            {
                foreach (int to in goodMap)
                {
                    long imports = r.ReadInt64();
                    long exports = r.ReadInt64();
                    if (to < 0) continue;
                    stats[to].ImportCents = imports;
                    stats[to].ExportCents = exports;
                }
            }
        }
    }

    /// <summary>One good's trade with outside in a month.</summary>
    public struct TradeLine
    {
        /// <summary>The good's index in the catalogue.</summary>
        public int Good;

        public long ImportCents;
        public long ExportCents;
        public long ImportedMu;
        public long ExportedMu;

        public long BalanceCents => ExportCents - ImportCents;
    }
}
