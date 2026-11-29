using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Advisors;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Co-op roles (issue #375, <see cref="CoopRoles"/>): which tools, panels
    /// and advisors are the local player's, from the offices they hold, and
    /// the advisor board's routing. Plain C#; runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class CoopRolesTests
    {
        const int Me = 0, Friend = 1, Other = 2;

        static IReadOnlyDictionary<string, object> Map(params (string key, object value)[] entries) =>
            entries.ToDictionary(e => e.key, e => e.value);

        static IReadOnlyList<object> List(params object[] items) => items;

        static IReadOnlyDictionary<string, object> Office(string id, string name, params (string key, object value)[] extra)
        {
            var d = new Dictionary<string, object> { ["id"] = id, ["name"] = name, ["level"] = "town" };
            foreach ((string key, object value) in extra)
            {
                d[key] = value;
            }

            return d;
        }

        /// <summary>Like core.rules/generic: a mayor with politics, the team, services and the budget; a treasurer; a transport manager; councillors.</summary>
        static GovernanceDefinition Town() => GovernanceReader.Read(new DataTable(Map(
            ("id", "town"),
            ("levels", List(Map(("id", "town"), ("kind", "municipality")))),
            ("bodies", List(Map(("id", "council"), ("level", "town")))),
            ("offices", List(
                Office("mayor", "Mayor", ("head", true), ("playable", true), ("body", "council"), ("elected_by", "council"),
                    ("permissions", List("politics.*", "team.*", "services.*", "finance.budget"))),
                Office("treasurer", "Treasurer", ("appointed_by", "mayor"), ("playable", true),
                    ("permissions", List("finance.*", "politics.vote"))),
                Office("transport", "Public transport manager", ("appointed_by", "mayor"), ("playable", true),
                    ("permissions", List("transport.*", "politics.vote"))),
                Office("councillor", "Councillor", ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 21.0),
                    ("permissions", List("politics.vote"))))),
            ("opposition_office", "councillor")), "test"), "test");

        static GovernanceState Started(VacancyPolicy policy)
        {
            var s = new GovernanceState(Town(), policy);
            s.SyncElection(Me, true);
            return s;
        }

        /// <summary>Co-op: I am mayor, my friend treasurer, transport is the game's.</summary>
        static GovernanceState Coop()
        {
            GovernanceState s = Started(VacancyPolicy.Ai);
            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            return s;
        }

        // ---- single player: exactly as before ----

        [Test]
        public void WithoutAGovernmentEverythingIsEveryonesAndHeard()
        {
            Assert.That(CoopRoles.IsCoop(null, Me), Is.False);
            Assert.That(CoopRoles.StandingOfTool(null, Me, "economy.budget", null), Is.EqualTo(RoleStanding.Everyone));
            Assert.That(CoopRoles.Hears(null, Me, "finance.deficit", NotificationArea.Finance, 1), Is.EqualTo(AdvisorHearing.Heard));
            Assert.That(CoopRoles.Signature(null, Me), Is.Empty);
        }

        [Test]
        public void ASinglePlayerMayorSeesAndHearsEverything()
        {
            GovernanceState s = Started(VacancyPolicy.AppointerActs);
            Assert.That(CoopRoles.IsCoop(s, Me), Is.False);
            Assert.That(CoopRoles.StandingOfTool(s, Me, "transport.bus.line", Permissions.TransportLines), Is.EqualTo(RoleStanding.Everyone));
            Assert.That(CoopRoles.StandingOfTool(s, Me, "economy.budget", null), Is.EqualTo(RoleStanding.Everyone));
            foreach (NotificationArea area in new[] { NotificationArea.Finance, NotificationArea.Transport, NotificationArea.Politics, NotificationArea.General })
            {
                Assert.That(CoopRoles.Hears(s, Me, null, area, 1), Is.EqualTo(AdvisorHearing.Heard), area.ToString());
            }
        }

        [Test]
        public void AnotherHumanInAnOfficeMakesItCoop()
        {
            GovernanceState s = Started(VacancyPolicy.AppointerActs);
            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            Assert.That(CoopRoles.IsCoop(s, Me), Is.True);
            Assert.That(CoopRoles.IsCoop(s, Friend), Is.True);
            Assert.That(CoopRoles.Humans(s), Is.EqualTo(new[] { Me, Friend }));
        }

        // ---- panels and toolbar groups ----

        [Test]
        public void EachRoleOwnsItsToolsAndPanels()
        {
            GovernanceState s = Coop();
            Assert.That(CoopRoles.StandingOfTool(s, Friend, "economy.budget", null), Is.EqualTo(RoleStanding.Own), "the budget panel is the treasurer's");
            Assert.That(CoopRoles.StandingOfTool(s, Friend, "transport.bus.line", Permissions.TransportLines), Is.EqualTo(RoleStanding.Others));
            Assert.That(CoopRoles.StandingOfTool(s, Friend, "politics.panel", null), Is.EqualTo(RoleStanding.Own), "every member votes");
            Assert.That(CoopRoles.StandingOfTool(s, Friend, "statistics", null), Is.EqualTo(RoleStanding.Everyone));
            Assert.That(CoopRoles.StandingOfTool(s, Me, "economy.budget", null), Is.EqualTo(RoleStanding.Own), "the mayor shares out the budget");
            Assert.That(CoopRoles.StandingOfTool(s, Me, "transport.bus.line", Permissions.TransportLines), Is.EqualTo(RoleStanding.Others), "the game runs transport");
        }

        [Test]
        public void AGroupIsOwnWhenOneToolIsAndEveryonesWhenOneIs()
        {
            Assert.That(CoopRoles.StandingOfGroup(new[] { RoleStanding.Others, RoleStanding.Own }), Is.EqualTo(RoleStanding.Own));
            Assert.That(CoopRoles.StandingOfGroup(new[] { RoleStanding.Others, RoleStanding.Everyone }), Is.EqualTo(RoleStanding.Everyone));
            Assert.That(CoopRoles.StandingOfGroup(new[] { RoleStanding.Others, RoleStanding.Others }), Is.EqualTo(RoleStanding.Others));
            Assert.That(CoopRoles.StandingOfGroup(new RoleStanding[0]), Is.EqualTo(RoleStanding.Everyone));
        }

        [Test]
        public void HoldersNameTheTeammateOrTheGame()
        {
            GovernanceState s = Coop();
            string treasury = CoopRoles.Holders(s, Me, new[] { Permissions.FinanceTaxes });
            Assert.That(treasury, Does.Contain("Player 2"));
            Assert.That(treasury, Does.Contain("Treasurer"));
            Assert.That(CoopRoles.Holders(s, Me, new[] { Permissions.TransportLines }), Is.EqualTo("run by the game"));
            Assert.That(CoopRoles.Holders(s, Friend, new[] { Permissions.PoliticsDecide }), Does.Contain("Mayor"));
            Assert.That(CoopRoles.Holders(s, Me, new string[0]), Is.Null);
        }

        // ---- advisors ----

        [Test]
        public void AdvisorsSpeakToWhoeverCanFixIt()
        {
            GovernanceState s = Coop();
            Assert.That(CoopRoles.Hears(s, Friend, "finance.deficit", NotificationArea.Finance, 1), Is.EqualTo(AdvisorHearing.Heard));
            Assert.That(CoopRoles.Hears(s, Friend, "transport.crowding", NotificationArea.Transport, 3), Is.EqualTo(AdvisorHearing.NotHeard));
            Assert.That(CoopRoles.Hears(s, Friend, "politics.approval", NotificationArea.Politics, 2), Is.EqualTo(AdvisorHearing.NotHeard));
            Assert.That(CoopRoles.Hears(s, Me, "politics.approval", NotificationArea.Politics, 1), Is.EqualTo(AdvisorHearing.Heard));
            Assert.That(CoopRoles.Hears(s, Me, "services.budget.services", NotificationArea.Services, 1), Is.EqualTo(AdvisorHearing.Heard), "the budget share is the mayor's too");
            Assert.That(CoopRoles.Hears(s, Friend, "services.budget.services", NotificationArea.Services, 1), Is.EqualTo(AdvisorHearing.Heard));
        }

        [Test]
        public void TheHeadHearsWhatNoHumanCanFixAndATeammatesOnlyWhenSerious()
        {
            GovernanceState s = Coop();
            Assert.That(CoopRoles.Hears(s, Me, "transport.crowding", NotificationArea.Transport, 1), Is.EqualTo(AdvisorHearing.Heard), "the game runs transport");
            Assert.That(CoopRoles.Hears(s, Me, null, NotificationArea.General, 1), Is.EqualTo(AdvisorHearing.Heard));
            Assert.That(CoopRoles.Hears(s, Me, "finance.deficit", NotificationArea.Finance, 1), Is.EqualTo(AdvisorHearing.NotHeard));
            Assert.That(CoopRoles.Hears(s, Me, "finance.deficit", NotificationArea.Finance, CoopRoles.EscalatedSeverity), Is.EqualTo(AdvisorHearing.Summary));
            Assert.That(CoopRoles.SummaryNote(s, Me, "finance.deficit", NotificationArea.Finance), Does.Contain("Player 2"));
            Assert.That(CoopRoles.Hears(s, Friend, null, NotificationArea.General, 3), Is.EqualTo(AdvisorHearing.NotHeard), "only the head hears the general advisor");
        }

        [Test]
        public void ChecksWithoutAnEntryTakeTheirAreasGrants()
        {
            Assert.That(CoopRoles.FixersOf("utilities.power", NotificationArea.Utilities), Has.Member(Permissions.UtilitiesBuild));
            Assert.That(CoopRoles.FixersOf("mod.harbour", NotificationArea.Transport), Has.Member("transport.*"));
            Assert.That(CoopRoles.FixersOf(null, NotificationArea.Citizens), Is.Empty);
        }

        [Test]
        public void RolesFollowTheOfficesWhenTheyChangeHands()
        {
            GovernanceState s = Coop();
            string before = CoopRoles.Signature(s, Me);
            Assert.That(s.Dismiss(Me, "treasurer", Friend).IsDone, Is.True);
            Assert.That(CoopRoles.Signature(s, Me), Is.Not.EqualTo(before));
            Assert.That(CoopRoles.Hears(s, Me, "finance.deficit", NotificationArea.Finance, 1), Is.EqualTo(AdvisorHearing.Heard), "nobody else can fix it now");
            Assert.That(CoopRoles.Hears(s, Friend, "finance.deficit", NotificationArea.Finance, 1), Is.EqualTo(AdvisorHearing.NotHeard));
            Assert.That(CoopRoles.StandingOfTool(s, Friend, "economy.budget", null), Is.EqualTo(RoleStanding.Others));

            Assert.That(s.Appoint(Me, "transport", Other).IsDone, Is.True);
            Assert.That(CoopRoles.Hears(s, Other, "transport.crowding", NotificationArea.Transport, 1), Is.EqualTo(AdvisorHearing.Heard));
            Assert.That(CoopRoles.Hears(s, Me, "transport.crowding", NotificationArea.Transport, 1), Is.EqualTo(AdvisorHearing.NotHeard));
            Assert.That(CoopRoles.StandingOfTool(s, Other, "transport.bus.line", Permissions.TransportLines), Is.EqualTo(RoleStanding.Own));
        }

        [Test]
        public void ADroppedTeammatesAdviceGoesToTheHeadWhileTheGameCovers()
        {
            GovernanceState s = Coop();
            string before = CoopRoles.Signature(s, Me);
            Assert.That(s.Drop(Friend), Is.True);
            Assert.That(CoopRoles.Signature(s, Me), Is.Not.EqualTo(before));
            Assert.That(CoopRoles.Hears(s, Me, "finance.deficit", NotificationArea.Finance, 1), Is.EqualTo(AdvisorHearing.Heard));
            Assert.That(CoopRoles.Holders(s, Me, new[] { Permissions.FinanceTaxes }), Is.EqualTo("run by the game"));

            Assert.That(s.Return(Friend), Is.True);
            Assert.That(CoopRoles.Hears(s, Me, "finance.deficit", NotificationArea.Finance, 1), Is.EqualTo(AdvisorHearing.NotHeard));
            Assert.That(CoopRoles.Hears(s, Friend, "finance.deficit", NotificationArea.Finance, 1), Is.EqualTo(AdvisorHearing.Heard));
        }

        [Test]
        public void AnotherRolesPanelSaysWhoseItIs()
        {
            GovernanceState s = Coop();
            s.Appoint(Me, "transport", Other);
            Assert.That(CoopRoles.PanelNote(s, Other, "economy.budget"), Does.Contain("Player 2").And.Contain("Treasurer"));
            Assert.That(CoopRoles.PanelNote(s, Friend, "economy.budget"), Is.Null, "the treasurer's own");
            Assert.That(CoopRoles.PanelNote(s, Other, "statistics"), Is.Null, "everyone's");
            Assert.That(CoopRoles.PanelNote(Started(VacancyPolicy.AppointerActs), Me, "economy.budget"), Is.Null, "single player");
        }

        [Test]
        public void NamesComeFromTheLobbyWithPlayerNAsTheFallback()
        {
            try
            {
                Assert.That(PlayerNames.Of(1), Is.EqualTo("Player 2"));
                OpenSkylines.Core.Multiplayer.LobbyState lobby = OpenSkylines.Core.Multiplayer.LobbyState.SinglePlayer("Ana");
                PlayerNames.Use(lobby);
                Assert.That(PlayerNames.Of(0), Is.EqualTo("Ana"));
                Assert.That(PlayerNames.Of(5), Is.EqualTo("Player 6"), "a number the lobby does not know");
                Assert.That(GovernanceText.Who(0, 1), Is.EqualTo("Ana"));
                Assert.That(GovernanceText.Who(0, 0), Is.EqualTo("You"));

                PlayerNames.Source = n => "  <b>" + new string('x', 60);
                Assert.That(PlayerNames.Of(3), Does.Not.Contain("<"));
                Assert.That(PlayerNames.Of(3).Length, Is.LessThanOrEqualTo(OpenSkylines.Core.Multiplayer.LobbyState.MaxNameChars));
                PlayerNames.Source = n => throw new System.InvalidOperationException();
                Assert.That(PlayerNames.Of(3), Is.EqualTo("Player 4"));
            }
            finally
            {
                PlayerNames.Clear();
            }
        }

        // ---- the board's routing ----

        sealed class AlwaysCheck : AdvisorCheck
        {
            public int Severity = 1;
            public override string Id => "finance.deficit";
            public override NotificationArea Area => NotificationArea.Finance;

            public override bool Evaluate(AdvisorReadings readings, out Advice advice)
            {
                advice = new Advice(Severity, Importance.Warning, "t", "b", "f");
                return true;
            }
        }

        [Test]
        public void TheBoardDropsUnheardAdviceAndPostsItOnceItIsHeard()
        {
            var check = new AlwaysCheck();
            var board = new AdvisorBoard();
            board.Checks.Add(check);
            var r = new AdvisorReadings();
            AdvisorHearing hearing = AdvisorHearing.NotHeard;
            AdvisorRoute route = (id, area, severity) => hearing;

            r.CalendarMs = 0;
            Assert.That(board.Run(r, null, route), Is.Empty);

            hearing = AdvisorHearing.Summary;
            r.CalendarMs = GameCalendar.MsPerDay;
            r.PlayTick = AdvisorBoard.LookTicks;
            List<PostedAdvice> posted = board.Run(r, null, route);
            Assert.That(posted.Count, Is.EqualTo(1), "heard for the first time: news, even within the cool-down");
            Assert.That(posted[0].Hearing, Is.EqualTo(AdvisorHearing.Summary));

            hearing = AdvisorHearing.Heard;
            r.CalendarMs = 2 * GameCalendar.MsPerDay;
            r.PlayTick = 2 * AdvisorBoard.LookTicks;
            Assert.That(board.Run(r, null, route), Is.Empty, "already said, same severity");

            Assert.That(board.Run(new AdvisorReadings { CalendarMs = 3 * GameCalendar.MsPerDay, PlayTick = 3 * AdvisorBoard.LookTicks }, area => true, route),
                Is.Empty, "mutes still win");
        }
    }
}
