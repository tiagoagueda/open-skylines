using NUnit.Framework;
using OpenSquare.Core.Notifications;

namespace OpenSquare.Tests
{
    /// <summary>The news ticker (issue #668).</summary>
    public class NewsTickerTests
    {
        [Test]
        public void OnlyNewsAndWhatResidentsSay()
        {
            Assert.That(TickerRules.Wants(Importance.Info, NotificationArea.General), Is.False, "a game saved, a month begun");
            Assert.That(TickerRules.Wants(Importance.Info, NotificationArea.Finance), Is.False);
            Assert.That(TickerRules.Wants(Importance.Info, NotificationArea.Citizens), Is.True);
            Assert.That(TickerRules.Wants(Importance.Notable, NotificationArea.General), Is.True);
            Assert.That(TickerRules.Wants(Importance.Critical, NotificationArea.Environment), Is.True);
        }

        [Test]
        public void AMutedAreaIsNotReadOut()
        {
            var muted = new[] { NotificationArea.Politics };
            Assert.That(TickerRules.Wants(Importance.Critical, NotificationArea.Politics, muted), Is.False);
            Assert.That(TickerRules.Wants(Importance.Notable, NotificationArea.Finance, muted), Is.True);
            Assert.That(TickerRules.Wants(Importance.Notable, NotificationArea.Politics, null), Is.True);

            var ticker = new NewsTicker<(NotificationArea area, int n)>();
            ticker.Add((NotificationArea.Politics, 1), Importance.Notable);
            ticker.Add((NotificationArea.Finance, 2), Importance.Notable);
            ticker.Add((NotificationArea.Politics, 3), Importance.Notable);
            ticker.Drop(l => l.area == NotificationArea.Politics);
            Assert.That(ticker.Showing, Is.True);
            Assert.That(ticker.Current.n, Is.EqualTo(2), "the line on screen goes, the next takes its place");
            Assert.That(ticker.Waiting, Is.Zero, "its lines waiting go too");
        }

        [Test]
        public void TheLeadNamesTheCityAndTheDistrict()
        {
            foreach (NotificationArea area in (NotificationArea[])System.Enum.GetValues(typeof(NotificationArea)))
            {
                string even = TickerRules.Lead(area, 2, "Porto Novo", null);
                string odd = TickerRules.Lead(area, 3, "Porto Novo", string.Empty);
                Assert.That(even, Does.Contain("Porto Novo"));
                Assert.That(odd, Does.Contain("Porto Novo"));
                Assert.That(odd, Is.Not.EqualTo(even), area + " has two voices");
            }

            Assert.That(TickerRules.Lead(NotificationArea.Transport, 2, "Porto Novo", "Harbour"), Does.Contain("Harbour"));
        }

        [Test]
        public void OneLineAtATimeTheMostImportantFirst()
        {
            var ticker = new NewsTicker<string>();
            Assert.That(ticker.Add("a", Importance.Notable), Is.True);
            Assert.That(ticker.Add("b", Importance.Info), Is.False);
            Assert.That(ticker.Add("c", Importance.Warning), Is.False);
            Assert.That(ticker.Add("d", Importance.Warning), Is.False);
            Assert.That(ticker.Pass(NewsTicker<string>.LineSeconds - 1f), Is.False);
            Assert.That(ticker.Current, Is.EqualTo("a"));
            Assert.That(ticker.Pass(1f), Is.True);
            Assert.That(ticker.Current, Is.EqualTo("c"), "the older of the two warnings");
            ticker.Next();
            Assert.That(ticker.Current, Is.EqualTo("d"));
            ticker.Next();
            Assert.That(ticker.Current, Is.EqualTo("b"));
            Assert.That(ticker.Pass(NewsTicker<string>.LineSeconds), Is.True);
            Assert.That(ticker.Showing, Is.False);
        }

        [Test]
        public void ACriticalLineCutsInAndAFullQueueDropsTheLeast()
        {
            var ticker = new NewsTicker<int>();
            ticker.Add(0, Importance.Notable);
            Assert.That(ticker.Add(1, Importance.Critical), Is.True);
            Assert.That(ticker.Add(2, Importance.Critical), Is.False, "a critical line is not cut off by another");
            ticker.Add(3, Importance.Info);
            for (int i = 4; i < 4 + NewsTicker<int>.MaxWaiting; i++) ticker.Add(i, Importance.Notable);
            Assert.That(ticker.Waiting, Is.EqualTo(NewsTicker<int>.MaxWaiting));
            ticker.Next();
            Assert.That(ticker.Current, Is.EqualTo(2));
            for (int i = 0; i < NewsTicker<int>.MaxWaiting - 1; i++)
            {
                ticker.Next();
                Assert.That(ticker.Current, Is.Not.EqualTo(3), "the info line was dropped");
            }

            ticker.Clear();
            Assert.That(ticker.Showing, Is.False);
            Assert.That(ticker.Waiting, Is.EqualTo(0));
        }

        [Test]
        public void AnAreaCanBeMutedOnTheTickerAlone()
        {
            NotificationArea[] none = null;
            NotificationArea[] transport = TickerRules.WithAreaMuted(none, NotificationArea.Transport, true);
            Assert.That(TickerRules.AreaMuted(NotificationArea.Transport, transport), Is.True);
            Assert.That(TickerRules.AreaMuted(NotificationArea.Finance, transport), Is.False, "the other areas still read out");
            Assert.That(TickerRules.AreaMuted(NotificationArea.Transport, none), Is.False, "nothing muted by default");
            Assert.That(TickerRules.WithAreaMuted(transport, NotificationArea.Transport, true), Is.SameAs(transport), "muting twice changes nothing");

            NotificationArea[] back = TickerRules.WithAreaMuted(transport, NotificationArea.Transport, false);
            Assert.That(TickerRules.AreaMuted(NotificationArea.Transport, back), Is.False);
            Assert.That(back, Is.Empty);
        }
    }
}
