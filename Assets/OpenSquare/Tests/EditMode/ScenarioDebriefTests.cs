using System.Linq;
using NUnit.Framework;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Chronicle;
using OpenSquare.Core.Rules;

namespace OpenSquare.Tests
{
    /// <summary>#661: what a scenario's debrief says went well and failed, and which key moments it replays.</summary>
    public class ScenarioDebriefTests
    {
        static long At(int year, int month, int day = 1) => GameCalendar.ToMilliseconds(year, month, day);

        static DebriefInput Input()
        {
            var i = new DebriefInput
            {
                StartMs = At(2030, 1), EndMs = At(2030, 12, 5), Residents = 900, BalanceCents = 100, MonthsClosed = 11, MonthsInSurplus = 8, ApprovalBp = 6_000,
            };
            i.Population.Add(((int)GameCalendar.MonthNumber(At(2029, 12)), 10));
            i.Population.Add(((int)GameCalendar.MonthNumber(At(2030, 1)), 500));
            i.Population.Add(((int)GameCalendar.MonthNumber(At(2030, 6)), 700));
            i.Objectives.Add(new DebriefObjective { Text = "grow", Settled = true, CalendarMs = At(2030, 6, 3) });
            i.Objectives.Add(new DebriefObjective { Text = "save", Settled = true, Failed = true, CalendarMs = At(2030, 12, 5) });
            i.Objectives.Add(new DebriefObjective { Text = "bonus", Optional = true });
            return i;
        }

        [Test]
        public void ItSortsWhatWentWellFromWhatFailed()
        {
            ScenarioDebrief d = ScenarioDebrief.Build(Input());
            Assert.That(d.WentWell, Has.Member("Objective met: grow"));
            Assert.That(d.WentWell, Has.Member("The population grew from 500 to 900."), "measured from the scenario's start, not before it");
            Assert.That(d.WentWell, Has.Member("The city ended with money in the bank."));
            Assert.That(d.WentWell, Has.Member("The budget was not in the red in 8 of 11 months."));
            Assert.That(d.WentWell, Has.Member("The mayor ended with 60% approval."));
            Assert.That(d.Failed, Has.Member("Objective missed: save"));
            Assert.That(d.Failed, Has.Member("Optional objective not reached: bonus"));
            Assert.That(d.Failed.Count, Is.EqualTo(2));
        }

        [Test]
        public void ABadYearReadsAsOne()
        {
            DebriefInput i = Input();
            i.Residents = 400;
            i.BalanceCents = -1;
            i.Bankrupt = true;
            i.MonthsInSurplus = 2;
            i.ApprovalBp = 3_000;
            i.Events = new[]
            {
                new ChronicleEvent { CalendarMs = At(2030, 3), Kind = ChronicleKind.Disaster, Name = "Flood", Place = "" },
                new ChronicleEvent { CalendarMs = At(2029, 3), Kind = ChronicleKind.Disaster, Name = "Before", Place = "" },
            };
            ScenarioDebrief d = ScenarioDebrief.Build(i);
            Assert.That(d.Failed, Has.Member("The population fell from 500 to 400."));
            Assert.That(d.Failed, Has.Member("The city ended in the red."));
            Assert.That(d.Failed, Has.Member("The municipality went bankrupt."));
            Assert.That(d.Failed, Has.Member("The budget was not in the red in 2 of 11 months."));
            Assert.That(d.Failed, Has.Member("The mayor ended with only 30% approval."));
            Assert.That(d.Failed, Has.Member("1 disaster struck the city."), "one from before the scenario does not count");
            Assert.That(d.Moments.Any(m => m.Text.Contains("Before")), Is.False);
        }

        [Test]
        public void UnlimitedMoneyAndNoPoliticsAreNotJudged()
        {
            DebriefInput i = Input();
            i.UnlimitedMoney = true;
            i.ApprovalBp = -1;
            ScenarioDebrief d = ScenarioDebrief.Build(i);
            Assert.That(d.WentWell.Concat(d.Failed).Any(l => l.Contains("bank") || l.Contains("budget") || l.Contains("approval")), Is.False);
        }

        [Test]
        public void TheKeyMomentsRunFromStartToEndInOrder()
        {
            DebriefInput i = Input();
            i.Unlocks.Add(new DebriefUnlock { Text = "Unlocked: trams", CalendarMs = At(2030, 2) });
            ScenarioDebrief d = ScenarioDebrief.Build(i);
            Assert.That(d.Moments.Select(m => m.Kind), Is.EqualTo(new[]
            {
                DebriefMomentKind.Start, DebriefMomentKind.Unlock, DebriefMomentKind.ObjectiveMet, DebriefMomentKind.ObjectiveMissed, DebriefMomentKind.End,
            }));
            Assert.That(d.Moments[0].Residents, Is.EqualTo(500));
            Assert.That(d.Moments[2].Residents, Is.EqualTo(700));
            Assert.That(d.Moments[4].Residents, Is.EqualTo(900), "the end has the residents now");
            Assert.That(d.Omitted, Is.EqualTo(0));
        }

        [Test]
        public void OnlyAPolicyMomentHasAPlaceToShow()
        {
            DebriefInput i = Input();
            i.Events = new[]
            {
                new ChronicleEvent { CalendarMs = At(2030, 3), Kind = ChronicleKind.PolicyEnacted, Name = "Speed limit 30", Place = "Alfama" },
                new ChronicleEvent { CalendarMs = At(2030, 4), Kind = ChronicleKind.Disaster, Name = "Flood" },
            };
            ScenarioDebrief d = ScenarioDebrief.Build(i);
            Assert.That(d.Moments.Single(m => m.Kind == DebriefMomentKind.Policy).District, Is.EqualTo("Alfama"));
            Assert.That(d.Moments.Single(m => m.Kind == DebriefMomentKind.Disaster).District, Is.Null, "a disaster has no place in the chronicle");
            Assert.That(d.Moments.Single(m => m.Kind == DebriefMomentKind.Start).District, Is.Null);
        }

        [Test]
        public void TooManyMomentsKeepTheWeightiest()
        {
            DebriefInput i = Input();
            for (int n = 0; n < 40; n++) i.Unlocks.Add(new DebriefUnlock { Text = "u" + n, CalendarMs = At(2030, 2) + n });
            ScenarioDebrief d = ScenarioDebrief.Build(i);
            Assert.That(d.Moments.Count, Is.EqualTo(ScenarioDebrief.MaxMoments));
            Assert.That(d.Omitted, Is.EqualTo(44 - ScenarioDebrief.MaxMoments));
            Assert.That(d.Moments[0].Kind, Is.EqualTo(DebriefMomentKind.Start));
            Assert.That(d.Moments[d.Moments.Count - 1].Kind, Is.EqualTo(DebriefMomentKind.End));
            Assert.That(d.Moments.Count(m => m.Kind == DebriefMomentKind.ObjectiveMet || m.Kind == DebriefMomentKind.ObjectiveMissed), Is.EqualTo(2));
            Assert.That(d.Moments[1].Text, Is.EqualTo("u0"), "of alike moments the earlier stay");
        }
    }
}
