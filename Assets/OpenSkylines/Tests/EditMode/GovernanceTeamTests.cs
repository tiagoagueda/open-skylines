using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The team panel's model (<see cref="GovernanceTeam"/>): offices level by
    /// level, holders, vacancies, and the actions it offers, which must be the
    /// ones <see cref="GovernanceState"/> then accepts. Plain C#; runs in Unity
    /// and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class GovernanceTeamTests
    {
        const int Me = 0, Friend = 1;

        static IReadOnlyDictionary<string, object> Map(params (string key, object value)[] entries) =>
            entries.ToDictionary(e => e.key, e => e.value);

        static IReadOnlyList<object> List(params object[] items) => items;

        static IReadOnlyDictionary<string, object> Office(string id, params (string key, object value)[] extra)
        {
            var d = new Dictionary<string, object> { ["id"] = id, ["level"] = "town" };
            foreach ((string key, object value) in extra)
            {
                d[key] = value;
            }

            return d;
        }

        /// <summary>A mayor, a treasurer, a deputy with delegation, a clerk the game runs, an adjoint that needs a vote, councillors, a state.</summary>
        static GovernanceDefinition Town() => GovernanceReader.Read(new DataTable(Map(
            ("id", "town"),
            ("levels", List(Map(("id", "nation"), ("kind", "state")), Map(("id", "town"), ("kind", "municipality"), ("parent", "nation")))),
            ("bodies", List(Map(("id", "council"), ("level", "town")))),
            ("offices", List(
                Office("pm", ("level", "nation"), ("head", true), ("playable", "god_mode"), ("permissions", List("state.*"))),
                Office("mayor", ("head", true), ("playable", true), ("body", "council"), ("elected_by", "council"),
                    ("permissions", List("politics.*", "team.*", "finance.*", "roads.*"))),
                Office("treasurer", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("finance.taxes", "team.appoint"))),
                Office("deputy", ("appointed_by", "mayor"), ("playable", true), ("max_holders", 2.0),
                    ("permissions", List("politics.vote")), ("delegable", List("roads.*", "finance.*"))),
                Office("adjoint", ("appointed_by", "mayor"), ("playable", true), ("appointment_vote", true), ("dismissal_vote", true),
                    ("permissions", List("politics.vote"))),
                Office("clerk", ("appointed_by", "treasurer"), ("playable", false), ("permissions", List("finance.fees"))),
                Office("councillor", ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 21.0),
                    ("permissions", List("politics.vote"))))),
            ("opposition_office", "councillor")), "test"), "test");

        static GovernanceState Started(VacancyPolicy policy = VacancyPolicy.AppointerActs)
        {
            var s = new GovernanceState(Town(), policy);
            s.SyncElection(Me, true);
            return s;
        }

        static TeamOffice Find(List<TeamOffice> team, string id) => team.Single(t => t.Office.Id == id);

        [Test]
        public void OfficesComeLevelByLevelFromTheTop()
        {
            List<TeamOffice> team = GovernanceTeam.Offices(Started(), Me);
            Assert.That(team.Select(t => t.Office.Id), Is.EqualTo(new[] { "pm", "mayor", "treasurer", "deputy", "adjoint", "clerk", "councillor" }));
            Assert.That(team[0].Level.Id, Is.EqualTo("nation"));
            Assert.That(Find(team, "mayor").Held, Is.True);
        }

        [Test]
        public void VacanciesShowWhoRunsThem()
        {
            List<TeamOffice> single = GovernanceTeam.Offices(Started(), Me);
            TeamOffice treasurer = Find(single, "treasurer");
            Assert.That(treasurer.Vacant, Is.True);
            Assert.That(treasurer.Acting, Is.EqualTo(new[] { Me }));
            Assert.That(treasurer.RunByGame, Is.False);
            Assert.That(Find(single, "clerk").Acting, Is.EqualTo(new[] { Me }), "the mayor runs the treasurer's clerk too while both are vacant");

            TeamOffice coop = Find(GovernanceTeam.Offices(Started(VacancyPolicy.Ai), Me), "treasurer");
            Assert.That(coop.Acting, Is.Empty);
            Assert.That(coop.RunByGame, Is.True);
        }

        [Test]
        public void TheMayorMayAppointAndTheOfferedCandidatesAreAccepted()
        {
            GovernanceState s = Started();
            List<TeamOffice> team = GovernanceTeam.Offices(s, Me, new[] { Me, Friend });
            TeamOffice treasurer = Find(team, "treasurer");
            Assert.That(treasurer.CanAppoint, Is.True);
            Assert.That(treasurer.Candidates, Is.EqualTo(new[] { GovernanceActors.Ai, Me, Friend }));
            Assert.That(Find(team, "mayor").CanAppoint, Is.False, "elected");
            Assert.That(Find(team, "clerk").Candidates, Is.EqualTo(new[] { GovernanceActors.Ai }), "the mayor runs the vacant treasurer, who fills the clerk; only the game may hold it");
            Assert.That(Find(team, "adjoint").AppointNeedsVote, Is.True);

            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            team = GovernanceTeam.Offices(s, Me, new[] { Me, Friend });
            Assert.That(Find(team, "treasurer").CanAppoint, Is.False, "full");
            Assert.That(Find(team, "clerk").Acting, Is.EqualTo(new[] { Friend }));
        }

        [Test]
        public void ATeamMemberSeesWhatTheyMayDo()
        {
            GovernanceState s = Started();
            s.Appoint(Me, "treasurer", Friend);
            List<TeamOffice> theirs = GovernanceTeam.Offices(s, Friend);
            TeamOffice treasurer = Find(theirs, "treasurer");
            TeamSeat seat = treasurer.Seats.Single();
            Assert.That(seat.IsViewer, Is.True);
            Assert.That(seat.CanResign, Is.True);
            Assert.That(seat.CanDismiss, Is.False);
            Assert.That(Find(theirs, "deputy").CanAppoint, Is.False);
            Assert.That(Find(theirs, "mayor").Seats.Single().CanResign, Is.False, "an elected office is left at the election");

            TeamSeat mine = Find(GovernanceTeam.Offices(s, Me), "treasurer").Seats.Single();
            Assert.That(mine.CanDismiss, Is.True);
            Assert.That(s.Dismiss(Me, "treasurer", Friend).IsDone, Is.True);
        }

        [Test]
        public void DelegationTogglesWhatTheAppointerCanHand()
        {
            GovernanceState s = Started();
            Assert.That(s.Appoint(Me, "deputy", Friend, new[] { "roads.build" }).IsDone, Is.True);
            TeamOffice deputy = Find(GovernanceTeam.Offices(s, Me), "deputy");
            TeamSeat seat = deputy.Seats.Single();
            Assert.That(seat.CanDelegate, Is.True);
            Assert.That(seat.Delegated, Is.EqualTo(new[] { "roads.build" }));
            Assert.That(deputy.Delegable, Does.Contain("finance.taxes").And.Contain("roads.demolish"));
            Assert.That(deputy.FreeSeats, Is.EqualTo(1));

            List<string> more = GovernanceTeam.Toggle(seat.Delegated, "finance.taxes");
            Assert.That(more, Is.EqualTo(new[] { "finance.taxes", "roads.build" }));
            Assert.That(s.Delegate(Me, "deputy", Friend, more).IsDone, Is.True);
            Assert.That(GovernanceTeam.Toggle(more, "roads.build"), Is.EqualTo(new[] { "finance.taxes" }));

            Assert.That(Find(GovernanceTeam.Offices(s, Friend), "deputy").Seats.Single().CanDelegate, Is.False);
        }

        [Test]
        public void TheGameRunsWhatPeopleCannotHold()
        {
            GovernanceState s = Started();
            s.Appoint(Me, "treasurer", Friend);
            TeamOffice clerk = Find(GovernanceTeam.Offices(s, Friend, new[] { Me, Friend }), "clerk");
            Assert.That(clerk.CanAppoint, Is.True);
            Assert.That(clerk.Candidates, Is.EqualTo(new[] { GovernanceActors.Ai }), "people may not hold an office the game runs");
            Assert.That(s.Appoint(Friend, "clerk", GovernanceActors.Ai).IsDone, Is.True);
        }

        [Test]
        public void AreasHavePictograms()
        {
            Assert.That(GovernanceTeam.AreaIcon("finance.taxes"), Is.EqualTo("coins"));
            Assert.That(GovernanceTeam.AreaIcon("roads.build"), Is.EqualTo("route"));
            Assert.That(GovernanceTeam.AreaIcon("harbour.build_quay"), Is.EqualTo("package"));
            Assert.That(GovernanceTeam.AreaIcon(null), Is.EqualTo("package"));
        }

        [Test]
        public void TheTooltipSaysHowAnOfficeIsFilled()
        {
            GovernanceDefinition d = Town();
            string adjoint = GovernanceTeam.Describe(d, d.Office("adjoint"));
            Assert.That(adjoint, Does.Contain("Appointed by"));
            Assert.That(adjoint, Does.Contain("needs a vote"));
            Assert.That(GovernanceTeam.Describe(d, d.Office("clerk")), Does.Contain("Run by the game"));
        }
    }
}
