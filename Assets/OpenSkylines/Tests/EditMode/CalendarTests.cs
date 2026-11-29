using System;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Simulation;

namespace OpenSkylines.Tests
{
    public class CalendarTests
    {
        [Test]
        public void PacesGiveOneDayWeekOrMonthPerRealHour()
        {
            const long ticksPerHour = 3600L * SimConstants.TicksPerSecond;
            Assert.That(GameCalendar.MsPerTick(CalendarPace.DayPerHour) * ticksPerHour, Is.EqualTo(GameCalendar.MsPerDay));
            Assert.That(GameCalendar.MsPerTick(CalendarPace.WeekPerHour) * ticksPerHour, Is.EqualTo(7 * GameCalendar.MsPerDay));
            Assert.That(GameCalendar.MsPerTick(CalendarPace.MonthPerHour) * ticksPerHour, Is.EqualTo(30 * GameCalendar.MsPerDay));
        }

        [Test]
        public void DefaultStartIsFirstOfJanuary2026()
        {
            Assert.That(GameCalendar.DefaultStartMs, Is.EqualTo(GameCalendar.ToMilliseconds(2026, 1, 1, 6, 0)));
        }

        [Test]
        public void DatesMatchTheDotNetCalendar()
        {
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var random = new System.Random(1234);
            for (int i = 0; i < 2000; i++)
            {
                long days = random.Next(-200_000, 200_000);
                long ms = days * GameCalendar.MsPerDay + random.Next(0, (int)GameCalendar.MsPerDay);
                DateTime expected = epoch.AddMilliseconds(ms);
                CalendarDate date = GameCalendar.ToDate(ms);
                Assert.That(date, Is.EqualTo(new CalendarDate(expected.Year, expected.Month, expected.Day, expected.Hour, expected.Minute, expected.Second)), $"ms {ms}");
                Assert.That(GameCalendar.ToMilliseconds(date), Is.EqualTo(GameCalendar.FloorDiv(ms, 1000) * 1000));
                Assert.That(GameCalendar.DaysInMonth(expected.Year, expected.Month), Is.EqualTo(DateTime.DaysInMonth(expected.Year, expected.Month)));
            }
        }

        [Test]
        public void ClockFlagsDayMonthAndYearBoundaries()
        {
            // One tick before midnight on New Year's Eve.
            SimClock clock = SimClock.Create(1, GameCalendar.ToMilliseconds(2026, 12, 31, 23, 59, 59) + 500);
            clock.Advance();
            Assert.That(clock.StartedNewDay, Is.True);
            Assert.That(clock.StartedNewMonth, Is.True);
            Assert.That(clock.StartedNewYear, Is.True);
            Assert.That(clock.Date.Year, Is.EqualTo(2027));

            clock.Advance();
            Assert.That(clock.StartedNewDay, Is.False);
            Assert.That(clock.StartedNewMonth, Is.False);
        }

        [Test]
        public void OneRealHourOfABareClockIsOneDay()
        {
            SimClock clock = SimClock.Create(1, GameCalendar.ToMilliseconds(2026, 3, 1));
            int newDays = 0;
            for (int i = 0; i < 3600 * SimConstants.TicksPerSecond; i++)
            {
                clock.Advance();
                newDays += clock.StartedNewDay ? 1 : 0;
            }

            Assert.That(clock.Date, Is.EqualTo(new CalendarDate(2026, 3, 2)));
            Assert.That(newDays, Is.EqualTo(1));
            Assert.That(clock.MovementSeconds, Is.EqualTo(3600.0));
        }

        [Test]
        public void SeasonsFlipInTheSouthernHemisphere()
        {
            Assert.That(GameCalendar.SeasonOf(1), Is.EqualTo(Season.Winter));
            Assert.That(GameCalendar.SeasonOf(7), Is.EqualTo(Season.Summer));
            Assert.That(GameCalendar.SeasonOf(1, southernHemisphere: true), Is.EqualTo(Season.Summer));
            Assert.That(GameCalendar.SeasonOf(10, southernHemisphere: true), Is.EqualTo(Season.Spring));
        }

        [Test]
        public void GameSpeedStepsAndPauses()
        {
            GameSpeed.Reset();
            Assert.That(GameSpeed.TicksPerRealSecond, Is.EqualTo(30));
            GameSpeed.Step(+1);
            GameSpeed.Step(+1);
            GameSpeed.Step(+1);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(8));
            GameSpeed.TogglePause();
            Assert.That(GameSpeed.TicksPerRealSecond, Is.EqualTo(0));
            GameSpeed.Step(-1);
            Assert.That(GameSpeed.Paused, Is.False);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(4));
            GameSpeed.Reset();
        }

        [Test]
        public void TheSpeedButtonCyclesThroughPauseAndEverySpeed()
        {
            GameSpeed.Reset();
            GameSpeed.Cycle(+1);
            Assert.That(GameSpeed.Paused, Is.False);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(2));
            GameSpeed.Cycle(+1);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(4));
            GameSpeed.Cycle(+1);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(8));
            GameSpeed.Cycle(+1);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(16));
            GameSpeed.Cycle(+1);
            Assert.That(GameSpeed.Paused, Is.True, "after the fastest comes pause");
            GameSpeed.Cycle(+1);
            Assert.That(GameSpeed.Paused, Is.False);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(1), "after pause comes 1x");

            GameSpeed.Cycle(-1);
            Assert.That(GameSpeed.Paused, Is.True, "backwards from 1x is pause");
            Assert.That(GameSpeed.CycleTarget(-1), Is.EqualTo(16), "and backwards from pause is the fastest");
            Assert.That(GameSpeed.Paused, Is.True, "CycleTarget changes nothing");

            GameSpeed.Paused = false;
            GameSpeed.Multiplier = 12; // console speed off the steps counts as 8x
            Assert.That(GameSpeed.CycleTarget(+1), Is.EqualTo(16));
            GameSpeed.Reset();
        }

        [Test]
        public void ARunStopsAtTheFirstNotificationThatMattersAndLeavesTheEarlierSpeedReady()
        {
            GameSpeed.Reset();
            NotificationFeed.Clear();
            GameSpeed.Multiplier = 2;
            Assert.That(RunUntil.Start(Importance.Warning), Is.True);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(GameSpeed.Fastest));

            NotificationFeed.Post(0, NotificationArea.General, Importance.Notable, "News");
            Assert.That(RunUntil.Active, Is.True, "news does not need the player");
            Assert.That(GameSpeed.Paused, Is.False);

            NotificationFeed.Post(0, NotificationArea.Finance, Importance.Warning, "Money is running out");
            Assert.That(RunUntil.Active, Is.False);
            Assert.That(GameSpeed.Paused, Is.True);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(2));

            // The player choosing a pace ends a run and keeps their choice.
            RunUntil.Start();
            GameSpeed.TogglePause();
            Assert.That(RunUntil.Active, Is.False);
            Assert.That(GameSpeed.Paused, Is.True);
            NotificationFeed.Post(0, NotificationArea.Finance, Importance.Critical, "Later");
            Assert.That(GameSpeed.Paused, Is.True, "and the old run does nothing more");

            // Cancelling goes back to the pace from before the run.
            GameSpeed.Set(false, 4);
            RunUntil.Start();
            RunUntil.Cancel();
            Assert.That(GameSpeed.Paused, Is.False);
            Assert.That(GameSpeed.Multiplier, Is.EqualTo(4));

            NotificationFeed.Clear();
            GameSpeed.Reset();
        }
    }
}
