using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>The plugin event bus (issue #364): open only in a tick, in order, bounded, and what the game's sources publish.</summary>
    public class PluginEventsTests
    {
        const long Start = 1_800_000_000_000L;

        [NotDiscovered]
        sealed class Quake : DisasterKind
        {
            public override string Id => "test.quake";
            public override string Name => "Quake";
            public override double YearlyRate => 1;
            public override long LeadTimeMs(double severity) => DisasterTime.Hour;
            public override long ImpactMs(double severity) => DisasterTime.Hour;
            public override long AftermathMs(double severity) => DisasterTime.Hour;
        }

        [SetUp]
        public void SetUp() => PluginEvents.Reset();

        [TearDown]
        public void TearDown()
        {
            PluginEventSources.Unfollow();
            PluginEvents.Reset();
        }

        [Test]
        public void TheBusTakesEventsOnlyWhileATickRuns()
        {
            Assert.That(PluginEvents.Publish(PluginEvents.News, Start), Is.Null, "closed between ticks: a menu or a load never reaches a plugin");
            PluginEvents.BeginTick(Start);
            Assert.That(PluginEvents.Open, Is.True);
            PluginEvents.Publish(PluginEvents.News).Set("id", 1);
            PluginEvents.Publish(PluginEvents.ElectionHeld, Start + 5).Set("turnout", 7L).Set("player_won", true);
            List<PluginEvent> events = PluginEvents.EndTick();

            Assert.That(PluginEvents.Open, Is.False);
            Assert.That(events.Select(e => e.Name), Is.EqualTo(new[] { PluginEvents.News, PluginEvents.ElectionHeld }), "in the order they were published");
            Assert.That(events.Select(e => e.Sequence), Is.EqualTo(new[] { 0L, 1L }));
            Assert.That(events[0].CalendarMs, Is.EqualTo(Start), "the tick's time when the source gives none");
            Assert.That(events[1]["turnout"], Is.EqualTo(7L));
            Assert.That(events[1]["player_won"], Is.EqualTo(true));
            Assert.That(PluginEvents.PendingCount, Is.Zero, "nothing outlives its tick, so nothing needs saving");
            Assert.That(PluginEvents.Publish(PluginEvents.News), Is.Null);
        }

        [Test]
        public void ATickStartsEmptyAndKeepsAtMostItsLimit()
        {
            PluginEvents.BeginTick(Start);
            for (int i = 0; i < PluginEvents.MaxPerTick + 3; i++) PluginEvents.Publish(PluginEvents.Notification);
            Assert.That(PluginEvents.PendingCount, Is.EqualTo(PluginEvents.MaxPerTick));
            Assert.That(PluginEvents.Dropped, Is.EqualTo(3));

            PluginEvents.BeginTick(Start + 1);
            Assert.That(PluginEvents.PendingCount, Is.Zero, "a tick never sees the last one's events");
            Assert.That(PluginEvents.Dropped, Is.Zero);
        }

        [Test]
        public void FieldsKeepTheirOrderAndOnlySimpleValues()
        {
            var e = new PluginEvent(PluginEvents.News, Start, 0);
            e.Set("b", 2).Set("a", 1.5).Set("c", "x").Set("b", 3).Set("nan", double.NaN).Set("none", (string)null);
            Assert.That(e.Fields.Select(f => f.Key), Is.EqualTo(new[] { "b", "a", "c", "nan", "none" }), "set order, a repeat replaces in place");
            Assert.That(e["b"], Is.EqualTo(3L), "ints are stored as whole numbers");
            Assert.That(e["nan"], Is.EqualTo(0d));
            Assert.That(e["none"], Is.EqualTo(string.Empty));
            Assert.That(e["missing"], Is.Null);
            Assert.Throws<ArgumentException>(() => e.Set("name", 1), "name is the event's own");
            Assert.Throws<ArgumentException>(() => e.Set("date", 1));
        }

        [Test]
        public void OnlyKnownEventsArePublished()
        {
            PluginEvents.BeginTick(Start);
            Assert.Throws<ArgumentException>(() => PluginEvents.Publish("made_up"));
            Assert.That(PluginEvents.Names, Has.Member(PluginEvents.BuildingFinished));
            Assert.That(PluginEvents.Names.Distinct().Count(), Is.EqualTo(PluginEvents.Names.Count));
            Assert.That(PluginEvents.Names.All(n => n == n.ToLowerInvariant()), Is.True);
        }

        [Test]
        public void DisastersArePublishedThroughTheirPhases()
        {
            var registry = new DisasterRegistry();
            registry.Register(new Quake());
            var s = new DisasterScheduler(registry, 1)
            {
                Settings = new DisasterSettings { Natural = false, Frequency = 1 },
                Site = new DisasterSite(-5_000, -5_000, 5_000, 5_000),
            };
            PluginEventSources.Follow(null, null);

            PluginEvents.BeginTick(Start);
            Disaster d = s.Start("test.quake", 0.5, new DisasterPlace(100, -200, 300), DisasterOrigin.ByHand, Start, out string reason);
            Assert.That(d, Is.Not.Null, reason);
            s.Step(Start + DisasterTime.Hour);
            s.Report(d, new DisasterToll { Damaged = 2, Deaths = 1, CostCents = 900 }, Start + DisasterTime.Hour);
            s.Step(Start + 2 * DisasterTime.Hour);
            s.Step(Start + 3 * DisasterTime.Hour);
            List<PluginEvent> events = PluginEvents.EndTick();

            Assert.That(events.Select(e => e.Name).ToArray(), Is.EqualTo(new[]
            {
                PluginEvents.DisasterScheduled, PluginEvents.DisasterImpact, PluginEvents.DisasterToll,
                PluginEvents.DisasterAftermath, PluginEvents.DisasterOver,
            }));
            PluginEvent first = events[0];
            Assert.That(first["kind"], Is.EqualTo("test.quake"));
            Assert.That(first["id"], Is.EqualTo((long)d.Id));
            Assert.That(first["origin"], Is.EqualTo("by_hand"));
            Assert.That(first["x"], Is.EqualTo(100d));
            Assert.That(first["z"], Is.EqualTo(-200d));
            Assert.That(first["radius"], Is.EqualTo(300d));
            Assert.That(first["severity"], Is.EqualTo(0.5d));
            Assert.That(events[2]["deaths"], Is.EqualTo(1L), "a toll carries what was added");
            Assert.That(events[4]["cost"], Is.EqualTo(900L), "the end carries the whole toll");

            PluginEventSources.Unfollow();
            PluginEvents.BeginTick(Start);
            s.Start("test.quake", 0.5, new DisasterPlace(0, 0, 300), DisasterOrigin.ByHand, Start, out _);
            Assert.That(PluginEvents.EndTick(), Is.Empty, "unfollowed");
        }

        [Test]
        public void NewsKeepsTheEnglishHeadlineAndLeavesQuietCopiesOut()
        {
            PluginEvents.BeginTick(Start);
            var item = new NewsItem
            {
                Id = 4, Kind = NewsKind.Election, Headline = "Election in {0}", Args = new object[] { "Lisbon" },
                PartyId = 1, Sentiment = 250, Importance = 1, HasLocation = true, Location = new MapPoint(10, 20), RadiusM = 500,
            };
            PluginEventSources.News(item);
            PluginEventSources.News(new NewsItem { Headline = "Quiet", Importance = -1 });
            List<PluginEvent> events = PluginEvents.EndTick();

            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(events[0]["headline"], Is.EqualTo("Election in {0}"), "the template is the same in every language");
            Assert.That(events[0].Fields.Any(f => f.Key == "text"), Is.False, "the text in the player's language is left out (#513)");
            Assert.That(events[0]["args"], Is.EqualTo(1L));
            Assert.That(events[0]["arg1"], Is.EqualTo("Lisbon"), "the values are, so the headline can be filled the same everywhere");
            Assert.That(events[0]["kind"], Is.EqualTo("election"));
            Assert.That(events[0]["x"], Is.EqualTo(10L));
            Assert.That(events[0]["radius"], Is.EqualTo(500L));
        }

        [Test]
        public void MessageValuesArePlainDataTheSameInEveryLanguage()
        {
            object[] plain = Core.Notifications.NotificationMessage.PlainArgs(new object[]
            {
                "Lisbon", 3, 2.5f, 1_000_000L, true, null, new LocalText("Housing costs"), new DateTime(2026, 11, 28),
            });
            Assert.That(plain, Is.EqualTo(new object[] { "Lisbon", 3d, 2.5d, 1_000_000d, true, "", "Housing costs", new DateTime(2026, 11, 28).ToString(null, System.Globalization.CultureInfo.InvariantCulture) }));
            Assert.That(Core.Notifications.NotificationMessage.PlainArgs(new object[40]).Length, Is.EqualTo(Core.Notifications.NotificationMessage.MaxArgs));

            PluginEvents.BeginTick(Start);
            PluginEvent e = PluginEventSources.SetMessageArgs(PluginEvents.Publish(PluginEvents.Notification), plain);
            PluginEvents.EndTick();
            Assert.That(e["args"], Is.EqualTo((long)plain.Length));
            Assert.That(e["arg2"], Is.EqualTo(3d));
            Assert.That(e["arg5"], Is.EqualTo(true));
            Assert.That(e["arg7"], Is.EqualTo("Housing costs"));
        }

        [Test]
        public void AClosedMonthNamesItsCalendarMonth()
        {
            PluginEvents.BeginTick(Start);
            // Months since January 1970: 56 years and 2 months is March 2026.
            PluginEventSources.Month(new EconomyMonth { Month = 56 * 12 + 2, Firms = 3, Employed = 40, ImportValueCents = 1234 }, -500);
            PluginEventSources.Month(new EconomyMonth { Month = 56 * 12 + 11 }, 0);
            List<PluginEvent> events = PluginEvents.EndTick();

            Assert.That(events[0]["year"], Is.EqualTo(2026L));
            Assert.That(events[0]["month"], Is.EqualTo(3L));
            Assert.That(events[0]["firms"], Is.EqualTo(3L));
            Assert.That(events[0]["imports"], Is.EqualTo(1234L));
            Assert.That(events[0]["balance"], Is.EqualTo(-500L));
            Assert.That(events[1]["month"], Is.EqualTo(12L));
        }

        [Test]
        public void FinishedBuildingsCarryTheirIdAndPlace()
        {
            PluginEvents.BeginTick(Start);
            PluginEventSources.BuildingFinished(Start, 77, "residential.low", 3, 6, 0, 1.5f, -2f);
            PluginEvent e = PluginEvents.EndTick().Single();
            Assert.That(e.Name, Is.EqualTo(PluginEvents.BuildingFinished));
            Assert.That(e["id"], Is.EqualTo(77L));
            Assert.That(e["zone"], Is.EqualTo("residential.low"));
            Assert.That(e["homes"], Is.EqualTo(6L));
            Assert.That(e["z"], Is.EqualTo(-2d));
        }

        [Test]
        public void SnakeCaseNamesEnums()
        {
            Assert.That(PluginEventSources.SnakeCase("ByHand"), Is.EqualTo("by_hand"));
            Assert.That(PluginEventSources.SnakeCase("AwaitingVote"), Is.EqualTo("awaiting_vote"));
            Assert.That(PluginEventSources.SnakeCase("Natural"), Is.EqualTo("natural"));
        }
    }
}
