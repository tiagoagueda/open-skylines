using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.UI
{
    /// <summary>
    /// One thing holding a firm back today and what it leaves of its work:
    /// <see cref="English"/> is a text marked for translation;
    /// <see cref="WorkPermille"/> the share of its usual work it could do
    /// with only this wrong (thousandths).
    /// </summary>
    public readonly struct FirmHoldback
    {
        public readonly string English;
        public readonly int WorkPermille;

        public FirmHoldback(string english, int workPermille)
        {
            English = english;
            WorkPermille = workPermille;
        }

        public override string ToString() => $"{English} ({WorkPermille})";
    }

    /// <summary>
    /// What the firm inspect panel says (issue #91), Unity-free so it can be
    /// tested: its kind, staffing, opening hours and whether it is open now,
    /// how long its stock lasts, how it is doing, and every outage holding it
    /// back with what each costs it (<see cref="FirmOutages"/>). Every text is
    /// English marked for translation unless it says otherwise; the panel
    /// translates it.
    /// </summary>
    public static class FirmFacts
    {
        /// <summary>What a firm of an industry does (<see cref="IndustryKind"/>).</summary>
        public static string Kind(IndustryKind kind) => kind switch
        {
            IndustryKind.Producer => Translations.Mark("Makes goods"),
            IndustryKind.Retail => Translations.Mark("Shop"),
            IndustryKind.Service => Translations.Mark("Serves customers who come in"),
            _ => Translations.Mark("Office: services for other firms"),
        };

        /// <summary>Workers against the jobs it wants, a format of {0} workers and {1} jobs wanted: full, short, or nobody at all.</summary>
        public static Fact Staffing(int workers, int target) =>
            target > 0 && workers == 0 ? new Fact(Translations.Mark("Nobody works here: {1} jobs open"), FactTone.Bad)
            : workers < target ? new Fact(Translations.Mark("{0} of {1} workers: hiring"), FactTone.Warning)
            : new Fact(Translations.Mark("{0} of {1} workers"), FactTone.Good);

        /// <summary>A minute of the day as "09:30"; the end of the day is "24:00".</summary>
        public static string Clock(int minuteOfDay) =>
            minuteOfDay >= OpeningHours.MinutesPerDay ? "24:00" : $"{minuteOfDay / 60:00}:{minuteOfDay % 60:00}";

        /// <summary>The hours as "09:00–20:00" (not translated), or null when they are not set.</summary>
        public static string Times(in OpeningHours hours) =>
            !hours.IsSet ? null : hours.AlwaysOpen ? null : Clock(hours.OpenMinute) + "–" + Clock(hours.CloseMinute);

        /// <summary>The usual sets of days, or null when the days are some other mix (list them with <see cref="DayName"/>).</summary>
        public static string Days(byte days) => days switch
        {
            OpeningHours.EveryDay => Translations.Mark("every day"),
            OpeningHours.Weekdays => Translations.Mark("Monday to Friday"),
            OpeningHours.MondayToSaturday => Translations.Mark("Monday to Saturday"),
            0x60 => Translations.Mark("weekends"),
            _ => null,
        };

        /// <summary>A day of the week, Monday 0 to Sunday 6, short.</summary>
        public static string DayName(int day) => day switch
        {
            0 => Translations.Mark("weekday", "Mon"),
            1 => Translations.Mark("weekday", "Tue"),
            2 => Translations.Mark("weekday", "Wed"),
            3 => Translations.Mark("weekday", "Thu"),
            4 => Translations.Mark("weekday", "Fri"),
            5 => Translations.Mark("weekday", "Sat"),
            _ => Translations.Mark("weekday", "Sun"),
        };

        /// <summary>
        /// The hours in words, translated: "Open 09:00–20:00, Monday to
        /// Saturday", "Open around the clock", or with the days listed.
        /// </summary>
        public static string HoursText(in OpeningHours hours)
        {
            if (!hours.IsSet) return Translations.T("No set hours");
            if (hours.AlwaysOpen) return Translations.T("Open around the clock");
            string days = Days(hours.Days);
            if (days == null)
            {
                var names = new List<string>(7);
                for (int d = 0; d < 7; d++)
                {
                    if (hours.OpensOn(d)) names.Add(Translations.TC("weekday", DayName(d)));
                }

                days = string.Join(", ", names);
            }
            else
            {
                days = Translations.T(days);
            }

            return hours.PastMidnight
                ? Translations.T("Open {0} (past midnight), {1}", Times(hours), days)
                : Translations.T("Open {0}, {1}", Times(hours), days);
        }

        /// <summary>Whether it is open at a calendar time, and if not, why.</summary>
        public static Fact OpenNow(FirmState state, int workPermille, in OpeningHours hours, long calendarMs)
        {
            if (state != FirmState.Active) return new Fact(Translations.Mark("Closed for good"), FactTone.Bad);
            if (workPermille <= 0) return new Fact(Translations.Mark("Shut today by an outage"), FactTone.Bad);
            return hours.IsOpenAt(calendarMs)
                ? new Fact(Translations.Mark("Open now"), FactTone.Good)
                : new Fact(Translations.Mark("Closed now: outside its hours"), FactTone.Normal);
        }

        /// <summary>How many days a stock lasts at a daily rate, in tenths of a day; -1 when nothing is used.</summary>
        public static long StockTenthsOfDays(long stockMu, long dailyMu) =>
            dailyMu <= 0 ? -1 : System.Math.Max(0, stockMu) * 10 / dailyMu;

        /// <summary>An input or shelf stock: under a day is short, under two low.</summary>
        public static FactTone StockTone(long tenthsOfDays) =>
            tenthsOfDays < 0 ? FactTone.Normal : tenthsOfDays < 10 ? FactTone.Bad : tenthsOfDays < 20 ? FactTone.Warning : FactTone.Normal;

        /// <summary>
        /// How it is doing, from its last month and its cash, by the rules
        /// that close firms (<c>EconomyWorld.Review</c>): four idle months,
        /// three months of losses with no cash, or debts over three months
        /// of wages.
        /// </summary>
        public static Fact Outlook(FirmState state, int lossMonths, int idleMonths, long cashCents, long monthlyWagesCents)
        {
            if (state != FirmState.Active) return new Fact(Translations.Mark("Closed"), FactTone.Bad);
            long wages = System.Math.Max(1, monthlyWagesCents);
            if (idleMonths > 0) return new Fact(Translations.Mark("Idle: no sales or no workers"), idleMonths >= 2 ? FactTone.Bad : FactTone.Warning);
            if (cashCents < -2 * wages || (lossMonths >= 2 && cashCents < 0)) return new Fact(Translations.Mark("Close to bankruptcy: losing money and in debt"), FactTone.Bad);
            if (cashCents < 0) return new Fact(Translations.Mark("In debt"), FactTone.Warning);
            if (lossMonths > 0) return new Fact(Translations.Mark("Losing money"), FactTone.Warning);
            return new Fact(Translations.Mark("Doing well"), FactTone.Good);
        }

        /// <summary>A profit or loss: a loss is bad.</summary>
        public static FactTone ProfitTone(long profitCents) => profitCents < 0 ? FactTone.Bad : profitCents > 0 ? FactTone.Good : FactTone.Normal;

        /// <summary>
        /// Every utility missing at its premises (power, water, broadband,
        /// flood repairs), worst first, each with the work it would leave on
        /// its own. Empty when nothing is wrong. Together they multiply into
        /// <see cref="FirmOutages.WorkPermille"/>.
        /// </summary>
        public static List<FirmHoldback> Holdbacks(IndustryDef industry, in SiteServices s)
        {
            var list = new List<FirmHoldback>(4);
            if (industry == null) return list;
            SiteServices all = SiteServices.All;
            if (!s.Power)
            {
                SiteServices only = all;
                only.Power = false;
                list.Add(new FirmHoldback(Translations.Mark("No power at its premises"), FirmOutages.WorkPermille(industry, only)));
            }

            if (!s.Water)
            {
                SiteServices only = all;
                only.Water = false;
                list.Add(new FirmHoldback(Translations.Mark("No water at its premises"), FirmOutages.WorkPermille(industry, only)));
            }

            if (!s.Broadband)
            {
                SiteServices only = all;
                only.Broadband = false;
                list.Add(new FirmHoldback(Translations.Mark("Broadband slower than businesses expect"), FirmOutages.WorkPermille(industry, only)));
            }

            if (s.FloodDamagePermille > 0)
            {
                SiteServices only = all;
                only.FloodDamagePermille = s.FloodDamagePermille;
                list.Add(new FirmHoldback(Translations.Mark("Flood repairs at its premises"), FirmOutages.WorkPermille(industry, only)));
            }

            // Stable: worst first, then in the order above.
            for (int i = 1; i < list.Count; i++)
            {
                FirmHoldback h = list[i];
                int j = i - 1;
                while (j >= 0 && list[j].WorkPermille > h.WorkPermille)
                {
                    list[j + 1] = list[j];
                    j--;
                }

                list[j + 1] = h;
            }

            return list;
        }
    }
}
