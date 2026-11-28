using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #558: <see cref="GovernanceState"/> keeps the permission sets it
    /// works out, and drops them the moment anything they depend on changes:
    /// holders, delegations, players dropping out and back, the host. Plain
    /// C#; runs in Unity and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class GovernancePermissionCacheTests
    {
        const int Me = 0, Friend = 1, Rival = 2;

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
                    Office("works", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("roads.*", "terrain.shape"))),
                    Office("deputy", ("appointed_by", "mayor"), ("playable", true), ("max_holders", 3.0),
                        ("permissions", List("politics.vote")), ("delegable", List("transport.*", "roads.*"))),
                    Office("councillor", ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 21.0),
                        ("permissions", List("politics.vote", "politics.petition", "politics.motion"))))),
                ("opposition_office", "councillor")), "test"), "test");

        static GovernanceState Started(VacancyPolicy policy = VacancyPolicy.Ai)
        {
            var s = new GovernanceState(Town(), policy);
            s.SyncElection(Me, true);
            return s;
        }

        [Test]
        public void AnAppointmentAndADismissalAreSeenAtOnce()
        {
            GovernanceState s = Started();
            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.False, "asked once: now kept");

            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.True);

            Assert.That(s.Dismiss(Me, "treasurer", Friend).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.False);
        }

        [Test]
        public void ADelegationIsSeenAtOnce()
        {
            GovernanceState s = Started(VacancyPolicy.AppointerActs);
            Assert.That(s.Appoint(Me, "deputy", Friend, new[] { "transport.*" }).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.TransportLines), Is.True);
            Assert.That(s.Allows(Friend, Permissions.RoadsBuild), Is.False);

            Assert.That(s.Delegate(Me, "deputy", Friend, new[] { "roads.build" }).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.TransportLines), Is.False);
            Assert.That(s.Allows(Friend, Permissions.RoadsBuild), Is.True);
        }

        [Test]
        public void DroppingOutAndReturningAreSeenAtOnce()
        {
            GovernanceState s = Started();
            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.True);

            Assert.That(s.Drop(Friend), Is.True);
            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.False);

            Assert.That(s.Return(Friend), Is.True);
            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.True);
        }

        [Test]
        public void ANewHostIsSeenAtOnce()
        {
            GovernanceState s = Started();
            Assert.That(s.Allows(Me, Permissions.GamePace), Is.True);
            Assert.That(s.Allows(Rival, Permissions.GamePace), Is.False);

            s.Host = Rival;
            Assert.That(s.Allows(Me, Permissions.GamePace), Is.False);
            Assert.That(s.Allows(Rival, Permissions.GamePace), Is.True);
        }

        [Test]
        public void ChangingAReturnedSetLeavesTheStateAlone()
        {
            GovernanceState s = Started();
            SortedSet<string> mine = s.PermissionsOf(Me);
            Assert.That(mine, Has.Member(Permissions.GamePace));

            mine.Clear();
            mine.Add(Permissions.FinanceTaxes);
            Assert.That(s.Allows(Me, Permissions.GamePace), Is.True);
            Assert.That(s.Allows(Me, Permissions.FinanceTaxes), Is.False);
            Assert.That(s.PermissionsOf(Me), Has.Member(Permissions.GamePace));
        }

        [Test]
        public void KeptAnswersMatchAFreshState()
        {
            GovernanceState s = Started();
            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            foreach (int p in new[] { Me, Friend, Rival, GovernanceActors.Ai })
            {
                s.PermissionsAt(p, GovernedPlace.CityWide);
            }

            GovernanceState fresh = Started();
            Assert.That(fresh.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            foreach (int p in new[] { Me, Friend, Rival, GovernanceActors.Ai })
            {
                Assert.That(s.PermissionsAt(p, GovernedPlace.CityWide), Is.EqualTo(fresh.PermissionsAt(p, GovernedPlace.CityWide)), "player " + p);
                Assert.That(s.PermissionsAt(p, 3), Is.EqualTo(fresh.PermissionsAt(p, 3)), "player " + p + " in district 3");
            }
        }
    }
}
