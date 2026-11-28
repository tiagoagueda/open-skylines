using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #328: the game acting in the offices it runs, team members
    /// disagreeing in public, and fired members running against the head or
    /// changing party. Plain C#; runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class GovernanceTeamPoliticsTests
    {
        const int Me = 0, Friend = 1;
        const long Day = 86_400_000L;
        const int Ai = GovernanceActors.Ai;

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

        /// <summary>A mayor, a treasurer, a transport manager, a deputy with delegation, councillors, a state.</summary>
        static GovernanceDefinition Town() =>
            GovernanceReader.Read(new DataTable(Map(
                ("id", "town"),
                ("levels", List(Map(("id", "nation"), ("kind", "state")), Map(("id", "town"), ("kind", "municipality"), ("parent", "nation")))),
                ("bodies", List(Map(("id", "council"), ("level", "town")))),
                ("offices", List(
                    Office("pm", ("level", "nation"), ("head", true), ("playable", "god_mode"), ("permissions", List("state.*"))),
                    Office("mayor", ("head", true), ("playable", true), ("body", "council"), ("elected_by", "council"),
                        ("permissions", List("politics.*", "team.*", "finance.budget"))),
                    Office("treasurer", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("finance.*", "politics.vote"))),
                    Office("transport", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("transport.*"))),
                    Office("deputy", ("appointed_by", "mayor"), ("playable", true), ("max_holders", 3.0),
                        ("permissions", List("politics.vote")), ("delegable", List("transport.*", "roads.*", "finance.*"))),
                    Office("councillor", ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 21.0),
                        ("permissions", List("politics.vote", "politics.petition", "politics.motion"))))),
                ("opposition_office", "councillor")), "test"), "test");

        static GovernanceState Started(VacancyPolicy policy = VacancyPolicy.AppointerActs)
        {
            var s = new GovernanceState(Town(), policy);
            s.SyncElection(Me, true);
            return s;
        }

        static List<Party> Parties() => new List<Party>
        {
            new Party { Id = 0, Name = "Ours", ShortName = "O", Ideology = new Ideology(40, 0, 0, 0), IsPlayer = true },
            new Party { Id = 1, Name = "Far", ShortName = "F", Ideology = new Ideology(-80, 0, 0, 0) },
            new Party { Id = 2, Name = "Near", ShortName = "N", Ideology = new Ideology(30, 10, 0, 0) },
        };

        static TeamClimate Climate(int approvalBp, bool campaign = false, int elections = 0) => new TeamClimate
        {
            ApprovalBp = approvalBp,
            MayorPartyId = 0,
            InCampaign = campaign,
            ElectionsHeld = elections,
            Parties = Parties(),
        };

        /// <summary>Steps month <paramref name="month"/> (30-day months from day 0).</summary>
        static bool Month(GovernanceState s, int month, TeamClimate climate)
        {
            s.NowMs = month * 30L * Day;
            return s.StepTeam(climate);
        }

        static List<TeamStatement> Listen(GovernanceState s)
        {
            var said = new List<TeamStatement>();
            s.Spoke += said.Add;
            return said;
        }

        static TreasuryView Treasury(long balance, long debt = 0, long limit = 100_000_000, long expenses = 2_000_000, params LoanView[] loans) => new TreasuryView
        {
            BalanceCents = balance,
            DebtCents = debt,
            DebtLimitCents = limit,
            MonthlyExpensesCents = expenses,
            MaxLoanYears = 20,
            Loans = loans,
        };

        // ---- the AI acting in the offices it runs -----------------------------

        [Test]
        public void TheGameHasTheOfficesPowersWhereItRunsThem()
        {
            GovernanceState coop = Started(VacancyPolicy.Ai);
            Assert.That(coop.Allows(Ai, Permissions.FinanceLoans), Is.True, "a vacant treasurer in co-op is the game's");
            Assert.That(coop.Allows(Ai, Permissions.TeamAppoint), Is.False, "the head office is held by a person");

            Assert.That(coop.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            Assert.That(coop.Allows(Ai, Permissions.FinanceLoans), Is.False, "a person holds it now");

            GovernanceState single = Started();
            Assert.That(single.Allows(Ai, Permissions.FinanceLoans), Is.False, "single player: the mayor runs the vacant treasurer");
            Assert.That(single.Appoint(Me, "treasurer", Ai).IsDone, Is.True);
            Assert.That(single.Allows(Ai, Permissions.FinanceLoans), Is.True, "a party colleague the game plays");
        }

        [Test]
        public void ATreasurerRunByTheGameBorrowsWhenTheCityIsOverdrawn()
        {
            GovernanceState s = Started(VacancyPolicy.Ai);
            Assert.That(OfficeAi.OfficeFor(s, Permissions.FinanceLoans), Is.EqualTo("treasurer"));

            List<OfficeAiAction> plan = OfficeAi.Plan(s, Treasury(-5_500_000));
            Assert.That(plan.Count, Is.EqualTo(1));
            Assert.That(plan[0].Office, Is.EqualTo("treasurer"));
            Assert.That(plan[0].Duty, Is.EqualTo(OfficeDuty.TakeLoan));
            Assert.That(plan[0].AmountCents, Is.EqualTo(8_000_000), "the overdraft and a month's spending, rounded up to 10 000");
            Assert.That(plan[0].Years, Is.EqualTo(10));

            TreasuryView pending = Treasury(-5_500_000);
            pending.LoanProposalOpen = true;
            Assert.That(OfficeAi.Plan(s, pending), Is.Empty, "a loan already waits for a vote");

            TreasuryView oversight = Treasury(-5_500_000);
            oversight.UnderOversight = true;
            Assert.That(OfficeAi.Plan(s, oversight), Is.Empty, "no loans under the state's oversight");

            List<OfficeAiAction> capped = OfficeAi.Plan(s, Treasury(-5_500_000, debt: 97_500_000));
            Assert.That(capped.Single().AmountCents, Is.EqualTo(2_000_000), "within the debt limit");
            Assert.That(OfficeAi.Plan(s, Treasury(-5_500_000, debt: 100_000_000)), Is.Empty, "at the limit: nothing to borrow");
        }

        [Test]
        public void ATreasurerRunByTheGameRepaysTheSmallestLoanWithMoneyToSpare()
        {
            GovernanceState s = Started(VacancyPolicy.Ai);
            var loans = new[]
            {
                new LoanView { Id = 1, OutstandingCents = 900_000, Restructuring = true },
                new LoanView { Id = 2, OutstandingCents = 4_000_000 },
                new LoanView { Id = 3, OutstandingCents = 3_000_000 },
            };

            List<OfficeAiAction> plan = OfficeAi.Plan(s, Treasury(9_000_000, debt: 7_900_000, loans: loans));
            Assert.That(plan.Single().Duty, Is.EqualTo(OfficeDuty.RepayLoan));
            Assert.That(plan.Single().LoanId, Is.EqualTo(3), "the smallest, not the restructuring loan");

            Assert.That(OfficeAi.Plan(s, Treasury(8_999_999, debt: 7_900_000, loans: loans)), Is.Empty, "keeps three months' spending");
        }

        [Test]
        public void TheGameDoesNothingInOfficesAPersonRuns()
        {
            GovernanceState s = Started();
            Assert.That(OfficeAi.OfficeFor(s, Permissions.FinanceLoans), Is.Null, "the mayor runs the vacant treasurer");
            Assert.That(OfficeAi.Plan(s, Treasury(-5_000_000)), Is.Empty);

            Assert.That(s.Appoint(Me, "deputy", Ai, new[] { "finance.*" }).IsDone, Is.True);
            Assert.That(OfficeAi.OfficeFor(s, Permissions.FinanceLoans), Is.EqualTo("deputy"), "a deputy the game plays with finance delegated");
        }

        // ---- disagreement --------------------------------------------------------

        [Test]
        public void APopularHeadKeepsTheTeamQuiet()
        {
            GovernanceState s = Started();
            s.Appoint(Me, "treasurer", Ai);
            List<TeamStatement> said = Listen(s);
            for (int m = 0; m < 24; m++)
            {
                Month(s, m, Climate(6_000));
            }

            Assert.That(said, Is.Empty);
            Assert.That(s.LoyaltyOf("treasurer"), Is.GreaterThan(GovernanceState.SpeakOutBelowBp));
            Assert.That(s.LoyaltyOf("transport"), Is.EqualTo(-1), "nobody the game plays there");
        }

        [Test]
        public void AnUnpopularHeadIsCriticisedInPublicAndAColleagueQuits()
        {
            GovernanceState s = Started();
            s.Appoint(Me, "treasurer", Ai);
            List<TeamStatement> said = Listen(s);
            Assert.That(Month(s, 0, Climate(0)), Is.False, "the first month seen only starts the count");
            Assert.That(Month(s, 1, Climate(0)), Is.True);
            Assert.That(Month(s, 1, Climate(0)), Is.False, "once a month");

            for (int m = 2; m < 12 && s.Holds(Ai, "treasurer"); m++)
            {
                Month(s, m, Climate(0));
            }

            TeamStatement spoke = said.First(t => t.Kind == TeamStatementKind.SpokeOut);
            Assert.That(spoke.Player, Is.EqualTo(Ai));
            Assert.That(spoke.Office, Is.EqualTo("treasurer"));
            Assert.That(spoke.MayorSentiment, Is.LessThan(0));

            Assert.That(said.Any(t => t.Kind == TeamStatementKind.ResignedInProtest), Is.True);
            Assert.That(s.IsVacant("treasurer"), Is.True);
            Assert.That(s.History.Last().Kind, Is.EqualTo(GovernanceEventKind.Resigned));
            FormerMember former = s.FormerMembers.Single();
            Assert.That(former.Dismissed, Is.False);

            // A month later they join the rival party closest to the old line.
            int left = (int)(former.LeftMs / Day / 30);
            Month(s, left + 1, Climate(0));
            Month(s, left + 2, Climate(0));
            TeamStatement defected = said.Single(t => t.Kind == TeamStatementKind.ChangedParty);
            Assert.That(defected.PartyId, Is.EqualTo(2));
            Assert.That(defected.PartySentiment, Is.GreaterThan(0));
            Assert.That(former.Fate, Is.EqualTo(FormerMemberFate.ChangedParty));
        }

        [Test]
        public void TakingResponsibilitiesBackCostsLoyalty()
        {
            GovernanceState s = Started();
            Assert.That(s.Appoint(Me, "deputy", Ai, new[] { "transport.*" }).IsDone, Is.True);
            Assert.That(s.LoyaltyOf("deputy"), Is.EqualTo(GovernanceState.StartLoyaltyBp));
            Assert.That(s.Delegate(Me, "deputy", Ai, new string[0]).IsDone, Is.True);
            Assert.That(s.LoyaltyOf("deputy"), Is.EqualTo(GovernanceState.StartLoyaltyBp - GovernanceState.DelegationCutShockBp));
            Assert.That(s.Delegate(Me, "deputy", Ai, new[] { "finance.*" }).IsDone, Is.True);
            Assert.That(s.LoyaltyOf("deputy"), Is.EqualTo(GovernanceState.StartLoyaltyBp - GovernanceState.DelegationCutShockBp + GovernanceState.DelegationGiftBp));
        }

        // ---- fired members ---------------------------------------------------------

        [Test]
        public void AFiredColleagueRunsAgainstTheHeadAndCampaigns()
        {
            GovernanceState s = Started();
            s.Appoint(Me, "treasurer", Ai);
            s.Appoint(Me, "transport", Ai);
            List<TeamStatement> said = Listen(s);
            Month(s, 0, Climate(5_000));

            s.NowMs = 10 * Day;
            Assert.That(s.Dismiss(Me, "transport", Ai).IsDone, Is.True);
            Assert.That(s.FormerMembers.Single().Dismissed, Is.True);
            Assert.That(s.LoyaltyOf("treasurer"), Is.EqualTo(GovernanceState.StartLoyaltyBp - GovernanceState.DismissalShockBp), "the rest of the team is shaken");

            Month(s, 1, Climate(5_000));
            Assert.That(said.Any(t => t.Kind == TeamStatementKind.RunsAgainstMayor), Is.False, "they take a month to decide");
            Month(s, 2, Climate(5_000));
            TeamStatement runs = said.Single(t => t.Kind == TeamStatementKind.RunsAgainstMayor);
            Assert.That(runs.Former, Is.True);
            Assert.That(runs.Office, Is.EqualTo("transport"));
            Assert.That(s.FormerMembers.Single().Fate, Is.EqualTo(FormerMemberFate.RunsAgainstMayor));

            Month(s, 3, Climate(5_000, campaign: true));
            Assert.That(said.Count(t => t.Kind == TeamStatementKind.Campaigns), Is.EqualTo(1));

            // After the election their campaign is over.
            Month(s, 4, Climate(5_000, elections: 1));
            Assert.That(s.FormerMembers, Is.Empty);
        }

        [Test]
        public void PeopleSpeakOutChangePartyAndRunThemselves()
        {
            GovernanceState s = Started();
            List<TeamStatement> said = Listen(s);
            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);

            Assert.That(s.CanSpeakOut(Friend), Is.True);
            Assert.That(s.SpeakOut(Friend).IsDone, Is.True);
            Assert.That(said.Single().Kind, Is.EqualTo(TeamStatementKind.SpokeOut));
            Assert.That(s.SpeakOut(Friend).IsDone, Is.False, "not again so soon");
            s.NowMs += 31 * Day;
            Assert.That(s.SpeakOut(Friend).IsDone, Is.True);
            Assert.That(s.SpeakOut(Me).IsDone, Is.False, "the head does not speak out against themselves");
            Assert.That(s.CanChangeParty(Me), Is.False);
            Assert.That(s.CanRunAgainstMayor(Me), Is.False);

            Assert.That(s.ChangeParty(Friend, 2, homePartyId: 0).IsDone, Is.True);
            Assert.That(s.Holds(Friend, "treasurer"), Is.False, "a defector leaves the team");
            Assert.That(s.PartyOf(Friend), Is.EqualTo(2));
            Assert.That(said.Last().Kind, Is.EqualTo(TeamStatementKind.ChangedParty));
            Assert.That(said.Last().Office, Is.EqualTo("treasurer"));
            Assert.That(s.ChangeParty(Friend, 2, homePartyId: 0).IsDone, Is.False, "already there");

            Assert.That(s.RunAgainstMayor(Friend).IsDone, Is.True);
            Assert.That(s.IsRunningAgainstHead(Friend), Is.True);
            Assert.That(said.Last().PartyId, Is.EqualTo(2), "for the party they joined");
            Assert.That(s.RunAgainstMayor(Friend).IsDone, Is.False);

            Assert.That(s.ChangeParty(Friend, 0, homePartyId: 0).IsDone, Is.True, "back home");
            Assert.That(s.PartyOf(Friend), Is.EqualTo(-1));
        }

        // ---- news and saves -----------------------------------------------------------

        [Test]
        public void StatementsBecomeNewsForBothParties()
        {
            GovernanceState s = Started();
            s.Appoint(Me, "treasurer", Friend);
            List<TeamStatement> said = Listen(s);
            s.ChangeParty(Friend, 2, 0);

            List<NewsItem> news = GovernanceText.StatementNews(said.Single(), s.Definition, Parties(), 0, 12);
            Assert.That(news.Count, Is.EqualTo(2));
            Assert.That(news[0].Kind, Is.EqualTo(NewsKind.Team));
            Assert.That(news[0].PartyId, Is.EqualTo(0));
            Assert.That(news[0].Sentiment, Is.LessThan(0));
            Assert.That(news[0].Importance, Is.GreaterThanOrEqualTo(0));
            Assert.That(news[1].PartyId, Is.EqualTo(2));
            Assert.That(news[1].Sentiment, Is.GreaterThan(0));
            Assert.That(news[1].Importance, Is.LessThan(0), "a quiet copy for the other party");
            Assert.That(news[0].Text(), Does.Contain("Near"));

            var feed = new NewsFeed();
            foreach (NewsItem n in news)
            {
                feed.Publish(n);
            }

            Assert.That(feed.EffectOn(0, default, 12), Is.LessThan(0), "it moves opinion against the governing party");
            Assert.That(feed.EffectOn(2, default, 12), Is.GreaterThan(0));
        }

        [Test]
        public void TheTeamsPoliticsSurviveASave()
        {
            GovernanceState s = Started();
            s.Appoint(Me, "treasurer", Ai);
            s.Appoint(Me, "transport", Ai);
            s.Appoint(Me, "deputy", Friend);
            Month(s, 0, Climate(5_000));
            s.Dismiss(Me, "transport", Ai);
            s.ChangeParty(Friend, 1, 0);
            s.RunAgainstMayor(Friend);
            Month(s, 1, Climate(2_000));

            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes))
            {
                s.Write(w);
            }

            GovernanceState loaded;
            using (var r = new BinaryReader(new MemoryStream(bytes.ToArray())))
            {
                loaded = GovernanceState.Read(r, Town());
            }

            Assert.That(loaded.LoyaltyOf("treasurer"), Is.EqualTo(s.LoyaltyOf("treasurer")));
            Assert.That(loaded.FormerMembers.Count, Is.EqualTo(s.FormerMembers.Count));
            Assert.That(loaded.FormerMembers[0].Office, Is.EqualTo("transport"));
            Assert.That(loaded.FormerMembers[0].Dismissed, Is.True);
            Assert.That(loaded.PartyOf(Friend), Is.EqualTo(1));
            Assert.That(loaded.IsRunningAgainstHead(Friend), Is.True);

            // Both go on the same way.
            List<TeamStatement> a = Listen(s), b = Listen(loaded);
            for (int m = 2; m < 8; m++)
            {
                Month(s, m, Climate(1_000, campaign: m >= 5));
                Month(loaded, m, Climate(1_000, campaign: m >= 5));
            }

            Assert.That(b.Select(t => $"{t.Kind}/{t.Office}/{t.PartyId}/{t.MayorSentiment}"),
                Is.EqualTo(a.Select(t => $"{t.Kind}/{t.Office}/{t.PartyId}/{t.MayorSentiment}")));
            Assert.That(a, Is.Not.Empty, "the test data reaches the team's politics");
        }
    }
}
