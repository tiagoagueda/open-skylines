using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The government hierarchy: reading and checking definitions, who may
    /// do what, appointments, dismissals, delegation, elections and saves.
    /// Plain C#; runs in Unity and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class GovernanceModelTests
    {
        const int Me = 0, Friend = 1, Rival = 2;

        // ---- building definitions in tests ------------------------------------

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

        /// <summary>A small town: a mayor, a treasurer, a transport manager, a deputy with delegation, councillors, a state.</summary>
        static GovernanceDefinition Town(params IReadOnlyDictionary<string, object>[] moreOffices)
        {
            var offices = new List<object>
            {
                Office("pm", ("level", "nation"), ("head", true), ("playable", "god_mode"), ("permissions", List("state.*"))),
                Office("mayor", ("head", true), ("playable", true), ("body", "council"), ("elected_by", "council"),
                    ("permissions", List("politics.*", "team.*", "finance.budget"))),
                Office("treasurer", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("finance.*", "politics.vote"))),
                Office("transport", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("transport.*"))),
                Office("works", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("roads.*", "terrain.shape"))),
                Office("deputy", ("appointed_by", "mayor"), ("playable", true), ("max_holders", 3.0),
                    ("permissions", List("politics.vote")), ("delegable", List("transport.*", "roads.*", "finance.*"))),
                Office("councillor", ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 21.0),
                    ("permissions", List("politics.vote", "politics.petition", "politics.motion"))),
                Office("clerk", ("appointed_by", "treasurer"), ("playable", false), ("permissions", List("finance.fees"))),
            };
            offices.AddRange(moreOffices);
            return GovernanceReader.Read(new DataTable(Map(
                ("id", "town"),
                ("levels", List(Map(("id", "nation"), ("kind", "state")), Map(("id", "town"), ("kind", "municipality"), ("parent", "nation")))),
                ("bodies", List(Map(("id", "council"), ("level", "town")))),
                ("offices", offices),
                ("opposition_office", "councillor")), "test"), "test");
        }

        static GovernanceState Started(GovernanceDefinition d, VacancyPolicy policy, int mayor = Me)
        {
            var s = new GovernanceState(d, policy);
            s.SyncElection(mayor, true);
            return s;
        }

        static string ReadError(IReadOnlyDictionary<string, object> root) =>
            Assert.Throws<GovernanceException>(() => GovernanceReader.Read(new DataTable(root, "bad"))).Message;

        // ---- permissions -------------------------------------------------------

        [Test]
        public void GrantsCoverAreasAndEverything()
        {
            Assert.That(Permissions.Covers("finance.*", "finance.taxes"), Is.True);
            Assert.That(Permissions.Covers("finance.*", "financed.x"), Is.False);
            Assert.That(Permissions.Covers("*", "roads.build"), Is.True);
            Assert.That(Permissions.Covers("roads.build", "roads.demolish"), Is.False);
            Assert.That(Permissions.IsWellFormed("harbour.build_quay"), Is.True);
            Assert.That(Permissions.IsWellFormed("Roads.Build"), Is.False);
            Assert.That(Permissions.IsWellFormed("roads..build"), Is.False);
        }

        [Test]
        public void ToolsNeedTheRightPermission()
        {
            Assert.That(ToolPermissions.For("road.straight"), Is.EqualTo(Permissions.RoadsBuild));
            Assert.That(ToolPermissions.For("road.bulldoze"), Is.EqualTo(Permissions.RoadsDemolish));
            Assert.That(ToolPermissions.For("zoning.zone.residential_low"), Is.EqualTo(Permissions.PlanningZone));
            Assert.That(ToolPermissions.For("zoning.build"), Is.EqualTo(Permissions.BuildingsPlace));
            Assert.That(ToolPermissions.For("transport.bus.line"), Is.EqualTo(Permissions.TransportLines));
            Assert.That(ToolPermissions.For("transport.remove.parking"), Is.EqualTo(Permissions.TransportRemove));
            Assert.That(ToolPermissions.For("transport.bus_stop"), Is.EqualTo(Permissions.TransportFacilities));
            Assert.That(ToolPermissions.For("utility.demand"), Is.Null);
            Assert.That(ToolPermissions.For("camera.photo"), Is.Null);
            Assert.That(ToolPermissions.For("politics.panel"), Is.Null);
        }

        // ---- reading -----------------------------------------------------------

        [Test]
        public void ReadsAHierarchy()
        {
            GovernanceDefinition d = Town();
            Assert.That(d.Id, Is.EqualTo("test/town"));
            Assert.That(d.HeadOffice, Is.EqualTo("mayor"));
            Assert.That(d.StateOffice, Is.EqualTo("pm"));
            Assert.That(d.OppositionOffice, Is.EqualTo("councillor"));
            Assert.That(d.Office("treasurer").Filling, Is.EqualTo(OfficeFilling.Appointment));
            Assert.That(d.Office("treasurer").DismissedBy, Is.EqualTo(new[] { "mayor" }));
            Assert.That(d.Office("clerk").ReportsTo, Is.EqualTo("treasurer"));
            Assert.That(d.IsAbove("mayor", "clerk"), Is.True);
            Assert.That(d.IsAbove("clerk", "mayor"), Is.False);
            Assert.That(d.PathTo("town").Select(t => t.Id), Is.EqualTo(new[] { "nation", "town" }));
            Assert.That(d.PermissionsOf(d.Office("treasurer")), Does.Contain(Permissions.FinanceTaxes));
        }

        [Test]
        public void TheMinimalHierarchyLetsTheMayorDoEverything()
        {
            GovernanceDefinition d = GovernanceDefaults.Minimal();
            GovernanceState s = Started(d, VacancyPolicy.AppointerActs);
            Assert.That(s.PermissionsOf(Me), Is.SupersetOf(Permissions.Builtin));
        }

        [Test]
        public void RejectsBrokenHierarchies()
        {
            IReadOnlyDictionary<string, object> Root(params object[] offices) => Map(
                ("id", "x"),
                ("levels", List(Map(("id", "town"), ("kind", "municipality")))),
                ("offices", List(offices)));
            IReadOnlyDictionary<string, object> Mayor = Office("mayor", ("head", true), ("playable", true), ("permissions", List("*")));

            void Bad(string expected, params object[] offices) => Assert.That(ReadError(Root(offices)), Does.Contain(expected));

            Bad("'appointed_by' names no office: 'nobody'", Mayor, Office("a", ("appointed_by", "nobody")));
            Bad("matches nothing", Mayor, Office("a", ("permissions", List("roads.fly"))));
            Bad("not well formed", Mayor, Office("a", ("permissions", List("Roads"))));
            Bad("head office", Office("a", ("playable", true)));
            Bad("only an appointed office", Mayor, Office("a", ("delegable", List("roads.*"))));
            Bad("circle", Mayor, Office("a", ("appointed_by", "b")), Office("b", ("appointed_by", "a")));
            Bad("defined twice", Mayor, Office("mayor"));
            Bad("unknown key 'powers'", Mayor, Office("a", ("powers", List("roads.*"))));
            Bad("'playable' must be", Mayor, Office("a", ("playable", "sometimes")));
            Bad("election, appointment, ex_officio", Mayor, Office("a", ("filled_by", "lottery")));
        }

        [Test]
        public void ModsAddTheirOwnPermissions()
        {
            GovernanceDefinition d = GovernanceReader.Read(new DataTable(Map(
                ("id", "harbour"),
                ("levels", List(Map(("id", "town"), ("kind", "municipality")))),
                ("permissions", List(Map(("id", "harbour.build_quay")))),
                ("offices", List(
                    Office("mayor", ("head", true), ("playable", true), ("permissions", List("politics.*"))),
                    Office("harbourmaster", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("harbour.*")))))), "mod"));
            var s = new GovernanceState(d, VacancyPolicy.Ai);
            s.SyncElection(Me, true);
            Assert.That(s.Appoint(Me, "harbourmaster", Friend).IsDone, Is.False, "the mayor here holds no team.appoint");
            Assert.That(s.Appoint(GovernanceActors.Rules, "harbourmaster", Friend).IsDone, Is.True);
            Assert.That(s.Allows(Friend, "harbour.build_quay"), Is.True);
            Assert.That(s.Allows(Me, "harbour.build_quay"), Is.False);
        }

        // ---- single player -----------------------------------------------------

        [Test]
        public void AloneTheMayorRunsEveryVacantDepartment()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.AppointerActs);
            Assert.That(s.Allows(Me, Permissions.FinanceTaxes), Is.True);
            Assert.That(s.Allows(Me, Permissions.TransportLines), Is.True);
            Assert.That(s.Allows(Me, Permissions.RoadsBuild), Is.True);
            Assert.That(s.Allows(Me, Permissions.FinanceFees), Is.True, "the clerk under the vacant treasurer, too");
            Assert.That(s.Allows(Me, Permissions.StateRoads), Is.False, "never the state's, outside god mode");
            Assert.That(s.ActingFor(Me).Select(o => o.Id), Does.Contain("treasurer"));
        }

        [Test]
        public void TheHostAloneSetsThePaceOfTheGame()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.Ai);
            s.Appoint(Me, "treasurer", Friend);
            Assert.That(s.Allows(Me, Permissions.GamePace), Is.True);
            Assert.That(s.Allows(Friend, Permissions.GamePace), Is.False);
        }

        // ---- co-op -------------------------------------------------------------

        [Test]
        public void PowersFollowTheRole()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.Ai);
            Assert.That(s.Appoint(Me, "treasurer", Friend).IsDone, Is.True);
            Assert.That(s.Appoint(Me, "transport", Rival).IsDone, Is.True);

            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.True);
            Assert.That(s.Allows(Friend, Permissions.TransportLines), Is.False);
            Assert.That(s.Allows(Rival, Permissions.TransportLines), Is.True);
            Assert.That(s.Allows(Rival, Permissions.FinanceTaxes), Is.False);

            // With the AI running vacancies, the mayor leads but does not do the departments' work.
            Assert.That(s.Allows(Me, Permissions.FinanceTaxes), Is.False);
            Assert.That(s.Allows(Me, Permissions.RoadsBuild), Is.False);
            Assert.That(s.RunByAi("works"), Is.True);
            Assert.That(s.Allows(Me, Permissions.PoliticsDecide), Is.True);
        }

        [Test]
        public void AFilledDepartmentLeavesTheMayorsHands()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.AppointerActs);
            s.Appoint(Me, "treasurer", Friend);
            Assert.That(s.Allows(Me, Permissions.FinanceTaxes), Is.False);
            Assert.That(s.Allows(Me, Permissions.FinanceFees), Is.False, "the clerk is the treasurer's to run now");
            Assert.That(s.Allows(Friend, Permissions.FinanceFees), Is.True);
            Assert.That(s.Allows(Me, Permissions.RoadsBuild), Is.True, "still running public works");
        }

        [Test]
        public void OnlyTheAppointerAppoints()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.Ai);
            s.Appoint(Me, "treasurer", Friend);
            Assert.That(s.Appoint(Friend, "transport", Rival).Outcome, Is.EqualTo(GovernanceOutcome.Refused));
            Assert.That(s.Appoint(Me, "clerk", Rival).Outcome, Is.EqualTo(GovernanceOutcome.Refused), "the clerk is the treasurer's to appoint");
            Assert.That(s.Appoint(Me, "mayor", Rival).Outcome, Is.EqualTo(GovernanceOutcome.Refused), "elected offices are not appointed");
            Assert.That(s.Appoint(Me, "treasurer", Rival).Reason, Is.EqualTo("This office is full"));
        }

        [Test]
        public void OfficesRunByTheGameTakeNoPlayers()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.Ai);
            s.Appoint(Me, "treasurer", Friend);
            Assert.That(s.Appoint(Friend, "clerk", Rival).Reason, Is.EqualTo("This office is run by the game"));
            Assert.That(s.Appoint(Friend, "clerk", GovernanceActors.Ai).IsDone, Is.False, "a treasurer holds no team.appoint");
            Assert.That(s.Appoint(GovernanceActors.Rules, "clerk", GovernanceActors.Ai).IsDone, Is.True);
        }

        [Test]
        public void TheMayorCanFireAnyoneBelow()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.Ai);
            s.Appoint(Me, "treasurer", Friend);
            s.Appoint(GovernanceActors.Rules, "clerk", GovernanceActors.Ai);
            Assert.That(s.Dismiss(Friend, "mayor", Me).Outcome, Is.EqualTo(GovernanceOutcome.Refused));
            Assert.That(s.Dismiss(Me, "clerk", GovernanceActors.Ai).IsDone, Is.True, "two levels down");
            Assert.That(s.Dismiss(Me, "treasurer", Friend).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.False);
            Assert.That(s.History.Last().Kind, Is.EqualTo(GovernanceEventKind.Dismissed));

            // A fired member stays in the game and can resign or run again; here they take a seat.
            Assert.That(s.Seat("councillor", Friend), Is.True);
            Assert.That(s.Allows(Friend, Permissions.PoliticsMotion), Is.True);
        }

        [Test]
        public void ResignOnlyFromAppointedOffices()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.Ai);
            s.Appoint(Me, "transport", Friend);
            Assert.That(s.Resign(Me, "mayor").Outcome, Is.EqualTo(GovernanceOutcome.Refused));
            Assert.That(s.Resign(Friend, "transport").IsDone, Is.True);
            Assert.That(s.IsVacant("transport"), Is.True);
        }

        [Test]
        public void DelegationIsBoundedByTheOfficeAndTheAppointer()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.AppointerActs);
            Assert.That(s.Appoint(Me, "deputy", Friend, new[] { "transport.*" }).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.TransportLines), Is.True);
            Assert.That(s.Allows(Friend, Permissions.RoadsBuild), Is.False);

            Assert.That(s.Appoint(Me, "deputy", Rival, new[] { "planning.*" }).Reason, Is.EqualTo("That cannot be delegated to this office"));
            Assert.That(s.Delegate(Me, "deputy", Friend, new[] { "roads.build" }).IsDone, Is.True, "a pelouro swapped");
            Assert.That(s.Allows(Friend, Permissions.TransportLines), Is.False);
            Assert.That(s.Allows(Friend, Permissions.RoadsBuild), Is.True);

            // Once the treasurer is a player, the mayor no longer has finance to hand out.
            s.Appoint(Me, "treasurer", Rival);
            Assert.That(s.Delegate(Me, "deputy", Friend, new[] { "finance.taxes" }).Reason, Is.EqualTo("You cannot delegate what you may not do yourself"));
            Assert.That(s.Delegate(Rival, "deputy", Friend, new[] { "finance.taxes" }).Outcome, Is.EqualTo(GovernanceOutcome.Refused), "only the appointer");
        }

        [Test]
        public void SomeOfficesNeedAVote()
        {
            GovernanceDefinition d = Town(Office("adjoint", ("appointed_by", "mayor"), ("playable", true), ("max_holders", 5.0),
                ("appointment_vote", true), ("dismissal_vote", true), ("delegable", List("roads.*"))));
            // The mayor runs public works, so has roads to hand out.
            GovernanceState s = Started(d, VacancyPolicy.AppointerActs);

            GovernanceResult asked = s.Appoint(Me, "adjoint", Friend, new[] { "roads.*" });
            Assert.That(asked.Outcome, Is.EqualTo(GovernanceOutcome.NeedsVote));
            Assert.That(asked.DecisionKind, Is.EqualTo(GovernanceDecisions.Appointment));
            Assert.That(s.IsVacant("adjoint"), Is.True, "nothing changes before the vote");

            Assert.That(s.Appoint(Me, "adjoint", Friend, new[] { "roads.*" }, approved: true).IsDone, Is.True);
            Assert.That(s.Dismiss(Me, "adjoint", Friend).DecisionKind, Is.EqualTo(GovernanceDecisions.Dismissal));
            Assert.That(s.Delegate(Me, "adjoint", Friend, new string[0]).IsDone, Is.True, "withdrawing a délégation needs no vote");
            Assert.That(s.Allows(Friend, Permissions.RoadsBuild), Is.False);
            Assert.That(s.Holds(Friend, "adjoint"), Is.True, "still adjoint until the council votes");
        }

        // ---- elections and god mode ----------------------------------------------

        [Test]
        public void LosingTheElectionEndsTheWholeTeamsTerm()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.Ai);
            s.Appoint(Me, "treasurer", Friend);
            s.Appoint(Me, "transport", Rival);

            s.SyncElection(Me, false);
            Assert.That(s.Head, Is.EqualTo(GovernanceActors.Ai));
            Assert.That(s.IsVacant("treasurer"), Is.True);
            Assert.That(s.IsVacant("transport"), Is.True);
            Assert.That(s.History.Count(e => e.Kind == GovernanceEventKind.TermEnded), Is.EqualTo(2));

            // In opposition: politics, not the town's tools.
            Assert.That(s.Holds(Me, "councillor"), Is.True);
            Assert.That(s.Allows(Me, Permissions.PoliticsMotion), Is.True);
            Assert.That(s.Allows(Me, Permissions.RoadsBuild), Is.False);
            Assert.That(s.Allows(Me, Permissions.PoliticsDecide), Is.False);

            // Winning it back.
            s.SyncElection(Me, true);
            Assert.That(s.Head, Is.EqualTo(Me));
            Assert.That(s.Holds(Me, "councillor"), Is.False);
        }

        [Test]
        public void GodModeGivesTheStatesOffice()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.AppointerActs);
            Assert.That(s.Allows(Me, Permissions.StateRail), Is.False);
            s.SetGodMode(Me);
            Assert.That(s.Allows(Me, Permissions.StateRail), Is.True);
            Assert.That(s.Allows(Me, Permissions.RoadsBuild), Is.True);
        }

        [Test]
        public void TakingAnOfficeOnTheConsoleShowsThatRolesTools()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.AppointerActs);
            s.TakeOffice(Me, "transport");
            Assert.That(s.Head, Is.EqualTo(GovernanceActors.Ai));
            Assert.That(s.PermissionsOf(Me).Where(p => !p.StartsWith("game.")), Is.EqualTo(new[] { "transport.facilities", "transport.lines", "transport.remove" }));
            s.TakeOffice(Me, "mayor");
            Assert.That(s.Head, Is.EqualTo(Me));
            Assert.That(s.Allows(Me, Permissions.FinanceTaxes), Is.True);
        }

        [Test]
        public void TheRulesAreNeverRefused()
        {
            GovernanceState s = Started(Town(), VacancyPolicy.Ai);
            Assert.That(s.Allows(GovernanceActors.Rules, Permissions.StateGrid), Is.True);
            Assert.That(s.Allows(Rival, null), Is.True);
        }

        // ---- saves ---------------------------------------------------------------

        [Test]
        public void ATownCannotRemoveAStateDam()
        {
            // Issue #827: the permission by the dam's owner, against the offices a town holds.
            string states = Core.Terrain.DamDesign.RemovePermission(stateOwned: true, editor: false);
            string towns = Core.Terrain.DamDesign.RemovePermission(stateOwned: false, editor: false);
            Assert.That(states, Is.EqualTo(Permissions.StateGrid));
            Assert.That(towns, Is.EqualTo(Permissions.UtilitiesRemove));
            Assert.That(Core.Terrain.DamDesign.RemovePermission(stateOwned: true, editor: true), Is.EqualTo(Permissions.UtilitiesRemove), "the scenario editor sets the scene");

            GovernanceState s = Started(Town(Office("engineer", ("appointed_by", "mayor"), ("playable", true), ("permissions", List("utilities.*")))),
                VacancyPolicy.AppointerActs);
            Assert.That(s.Allows(Me, towns), Is.True, "the town's own weirs and small dams");
            Assert.That(s.Allows(Me, states), Is.False);
            s.SetGodMode(Me);
            Assert.That(s.Allows(Me, states), Is.True, "god mode holds the state's office");
            Assert.That(s.Allows(GovernanceActors.Rules, states), Is.True, "the state itself, as the rules");
        }

        [Test]
        public void SavesAndLoadsWhoHoldsWhat()
        {
            GovernanceDefinition d = Town();
            GovernanceState s = Started(d, VacancyPolicy.AppointerActs);
            s.NowMs = 12_345;
            Assert.That(s.Appoint(Me, "deputy", Friend, new[] { "roads.*" }).IsDone, Is.True);
            Assert.That(s.Appoint(Me, "treasurer", Rival).IsDone, Is.True);
            s.SetGodMode(Me);
            s.Vacancies = VacancyPolicy.Ai;

            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
            {
                s.Write(w);
            }

            bytes.Position = 0;
            GovernanceState loaded = GovernanceState.Read(new BinaryReader(bytes), d);
            Assert.That(loaded.Vacancies, Is.EqualTo(VacancyPolicy.Ai));
            Assert.That(loaded.GodModePlayer, Is.EqualTo(Me));
            Assert.That(loaded.Head, Is.EqualTo(Me));
            Assert.That(loaded.HoldersOf("deputy").Single().Delegated, Is.EqualTo(new[] { "roads.*" }));
            Assert.That(loaded.HoldersOf("deputy").Single().SinceMs, Is.EqualTo(12_345));
            Assert.That(loaded.History.Count, Is.EqualTo(s.History.Count));
            foreach (int p in new[] { Me, Friend, Rival })
            {
                Assert.That(loaded.PermissionsOf(p), Is.EqualTo(s.PermissionsOf(p)));
            }
        }

        // ---- territory (issue #327) --------------------------------------------

        /// <summary>A town with parishes: a parish manager the mayor appoints, a parish president elected in each, a deputy who is territorial by choice.</summary>
        static GovernanceDefinition Parishes() =>
            GovernanceReader.Read(new DataTable(Map(
                ("id", "parishes"),
                ("levels", List(Map(("id", "town"), ("kind", "municipality")), Map(("id", "parish"), ("kind", "sub_municipal"), ("parent", "town")))),
                ("offices", List(
                    Office("mayor", ("head", true), ("playable", true), ("permissions", List("*"))),
                    Office("manager", ("level", "parish"), ("appointed_by", "mayor"), ("playable", true),
                        ("permissions", List("services.level", "props.place", "politics.vote")), ("delegable", List("buildings.*"))),
                    Office("president", ("level", "parish"), ("playable", true), ("permissions", List("props.place", "politics.campaign"))),
                    Office("citywide_parish", ("level", "parish"), ("appointed_by", "mayor"), ("playable", true), ("territorial", false), ("permissions", List("props.place"))),
                    Office("ward_deputy", ("appointed_by", "mayor"), ("playable", true), ("territorial", true), ("permissions", List("roads.build")))))), "test"), "test");

        [Test]
        public void SubMunicipalOfficesServeOneTerritory()
        {
            GovernanceDefinition d = Parishes();
            Assert.That(d.Office("manager").Territorial, Is.True);
            Assert.That(d.Office("president").Territorial, Is.True);
            Assert.That(d.Office("citywide_parish").Territorial, Is.False, "'territorial = false' overrides the level");
            Assert.That(d.Office("ward_deputy").Territorial, Is.True, "'territorial = true' on a municipal office");
            Assert.That(d.Office("mayor").Territorial, Is.False);
            Assert.That(Permissions.IsPlaceBound(Permissions.PropsPlace), Is.True);
            Assert.That(Permissions.IsPlaceBound(Permissions.PoliticsVote), Is.False);
            Assert.That(Permissions.IsPlaceBound(Permissions.TeamAppoint), Is.False);
        }

        [Test]
        public void AParishManagerActsOnlyInTheirParish()
        {
            GovernanceState s = Started(Parishes(), VacancyPolicy.Ai);
            GovernanceResult noPlace = s.Appoint(Me, "manager", Friend);
            Assert.That(noPlace.IsDone, Is.False, "a territorial office needs its district");
            Assert.That(noPlace.Reason, Does.Contain("district"));
            Assert.That(s.Appoint(Me, "manager", Friend, new[] { "buildings.place" }, territory: 3).IsDone, Is.True);
            Assert.That(s.TerritoryOf(Friend, "manager"), Is.EqualTo(3));

            Assert.That(s.AllowsAt(Friend, Permissions.PropsPlace, 3), Is.True, "in their parish");
            Assert.That(s.AllowsAt(Friend, Permissions.BuildingsPlace, 3), Is.True, "what was delegated, in their parish");
            Assert.That(s.AllowsAt(Friend, Permissions.PropsPlace, 4), Is.False, "another parish");
            Assert.That(s.AllowsAt(Friend, Permissions.BuildingsPlace, 4), Is.False);
            Assert.That(s.AllowsAt(Friend, Permissions.PropsPlace, GovernedPlace.NoDistrict), Is.False, "land in no district");
            Assert.That(s.AllowsAt(Friend, Permissions.ServicesLevel, GovernedPlace.CityWide), Is.False, "a city-wide service level is not a parish's");
            Assert.That(s.AllowsAt(Friend, Permissions.PoliticsVote, GovernedPlace.CityWide), Is.True, "politics is not about places");
            Assert.That(s.Allows(Friend, Permissions.PropsPlace), Is.True, "the toolbar: allowed somewhere");

            // The mayor's own grants are not territorial.
            Assert.That(s.AllowsAt(Me, Permissions.PropsPlace, 4), Is.True);
            Assert.That(s.AllowsAt(Me, Permissions.FinanceTaxes, GovernedPlace.CityWide), Is.True);
            Assert.That(s.AllowsAt(GovernanceActors.Rules, Permissions.PropsPlace, 4), Is.True);
        }

        [Test]
        public void SeatsCountPerTerritory()
        {
            GovernanceState s = Started(Parishes(), VacancyPolicy.Ai);
            Assert.That(s.Appoint(Me, "manager", Friend, territory: 3).IsDone, Is.True);
            Assert.That(s.CanAppoint(Me, "manager"), Is.True, "other parishes still have a free seat");
            Assert.That(s.CanAppointIn(Me, "manager", 3), Is.False);
            Assert.That(s.CanAppointIn(Me, "manager", 4), Is.True);
            Assert.That(s.Appoint(Me, "manager", Rival, territory: 3).Reason, Is.EqualTo("This office is full in that district"));
            Assert.That(s.Appoint(Me, "manager", Friend, territory: 4).Reason, Is.EqualTo("They already hold this office"));
            Assert.That(s.Appoint(Me, "manager", Rival, territory: 4).IsDone, Is.True);

            // Party colleagues may serve several parishes; dismissing one seat leaves the others.
            Assert.That(s.Appoint(Me, "manager", GovernanceActors.Ai, territory: 5).IsDone, Is.True);
            Assert.That(s.Appoint(Me, "manager", GovernanceActors.Ai, territory: 6).IsDone, Is.True);
            Assert.That(s.AllowsAt(GovernanceActors.Ai, Permissions.ServicesLevel, 6), Is.True);
            Assert.That(s.AllowsAt(GovernanceActors.Ai, Permissions.ServicesLevel, 3), Is.False);
            Assert.That(s.Dismiss(Me, "manager", GovernanceActors.Ai, territory: 7).IsDone, Is.False, "no colleague serves parish 7");
            Assert.That(s.Dismiss(Me, "manager", GovernanceActors.Ai, territory: 5).IsDone, Is.True);
            Assert.That(s.HoldersIn("manager", 5), Is.Empty);
            Assert.That(s.HoldersIn("manager", 6).Single().Player, Is.EqualTo(GovernanceActors.Ai));
            Assert.That(s.HoldersOf("manager").Count, Is.EqualTo(3));

            // A non-territorial office ignores the district.
            Assert.That(s.Appoint(Me, "citywide_parish", Friend, territory: 9).IsDone, Is.True);
            Assert.That(s.TerritoryOf(Friend, "citywide_parish"), Is.EqualTo(0));
            Assert.That(s.AllowsAt(Friend, Permissions.PropsPlace, GovernedPlace.CityWide), Is.True);
        }

        [Test]
        public void EachParishElectsItsOwnPresident()
        {
            GovernanceState s = Started(Parishes(), VacancyPolicy.Ai);
            s.SetElected("president", Friend, 2);
            s.SetElected("president", Rival, 3);
            Assert.That(s.HoldersOf("president").Select(h => (h.Player, h.Territory)), Is.EquivalentTo(new[] { (Friend, (byte)2), (Rival, (byte)3) }));

            s.SetElected("president", GovernanceActors.Ai, 2);
            Assert.That(s.HoldersIn("president", 2).Single().Player, Is.EqualTo(GovernanceActors.Ai), "the parish's seat changed hands");
            Assert.That(s.Holds(Friend, "president"), Is.False);
            Assert.That(s.HoldersIn("president", 3).Single().Player, Is.EqualTo(Rival), "the other parish keeps its president");
            Assert.That(s.AllowsAt(Rival, Permissions.PropsPlace, 3), Is.True);
            Assert.That(s.AllowsAt(Rival, Permissions.PropsPlace, 2), Is.False);
            Assert.That(s.AllowsAt(Rival, Permissions.PoliticsCampaign, GovernedPlace.CityWide), Is.True);

            // The console's role: a territorial office taken in a district.
            s.TakeOffice(Friend, "president", 3);
            Assert.That(s.HoldersIn("president", 3).Single().Player, Is.EqualTo(Friend), "the holder there makes way");
            Assert.That(s.AllowsAt(Friend, Permissions.PropsPlace, 3), Is.True);
        }

        [Test]
        public void TheTeamPanelOffersTheDistrictsWithAFreeSeat()
        {
            GovernanceState s = Started(Parishes(), VacancyPolicy.Ai);
            Assert.That(s.Appoint(Me, "manager", Friend, territory: 3).IsDone, Is.True);

            TeamOffice manager = GovernanceTeam.Offices(s, Me, null, new byte[] { 4, 3, 0 }).Single(t => t.Office.Id == "manager");
            Assert.That(manager.FreeTerritories, Is.EqualTo(new byte[] { 4 }));
            Assert.That(manager.FreeSeats, Is.EqualTo(1));
            Assert.That(manager.CanAppoint, Is.True);
            Assert.That(manager.Candidates, Has.Member(GovernanceActors.Ai));
            Assert.That(manager.Seats.Single().Territory, Is.EqualTo(3));

            TeamOffice noMap = GovernanceTeam.Offices(s, Me).Single(t => t.Office.Id == "manager");
            Assert.That(noMap.CanAppoint, Is.False, "no district, no seat to fill");
        }

        [Test]
        public void TerritoriesAreSavedAndOldSavesHaveNone()
        {
            GovernanceDefinition d = Parishes();
            GovernanceState s = Started(d, VacancyPolicy.Ai);
            Assert.That(s.Appoint(Me, "manager", Friend, territory: 7).IsDone, Is.True);
            s.SetElected("president", Rival, 8);

            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
            {
                s.Write(w);
            }

            bytes.Position = 0;
            GovernanceState loaded = GovernanceState.Read(new BinaryReader(bytes), d);
            Assert.That(loaded.TerritoryOf(Friend, "manager"), Is.EqualTo(7));
            Assert.That(loaded.TerritoryOf(Rival, "president"), Is.EqualTo(8));
            Assert.That(loaded.PermissionsAt(Friend, 7), Is.EqualTo(s.PermissionsAt(Friend, 7)));
            Assert.That(loaded.AllowsAt(Friend, Permissions.PropsPlace, 8), Is.False);

            // Version 1, before territories: a holder of a territorial office serves no district.
            var old = new MemoryStream();
            using (var w = new BinaryWriter(old, System.Text.Encoding.UTF8, true))
            {
                w.Write(1);                         // version
                w.Write(d.Id);
                w.Write((byte)VacancyPolicy.Ai);
                w.Write(Me);                        // host
                w.Write(GovernanceActors.Ai);       // god mode
                w.Write(0L);                        // now
                w.Write(1);                         // offices
                w.Write("manager");
                w.Write(1);                         // holders
                w.Write(Friend);
                w.Write(5L);                        // since
                w.Write(0);                         // delegated
                w.Write(0);                         // history
            }

            old.Position = 0;
            GovernanceState v1 = GovernanceState.Read(new BinaryReader(old), d);
            Assert.That(v1.Holds(Friend, "manager"), Is.True);
            Assert.That(v1.TerritoryOf(Friend, "manager"), Is.EqualTo(0));
            Assert.That(v1.AllowsAt(Friend, Permissions.PropsPlace, 1), Is.False);
            Assert.That(v1.AllowsAt(Friend, Permissions.PoliticsVote, GovernedPlace.CityWide), Is.True);
        }
    }
}
