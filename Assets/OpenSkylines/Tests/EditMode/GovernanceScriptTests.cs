using System.IO;
using System.Linq;
using Lua;
using Lua.Standard;
using NUnit.Framework;
using OpenSkylines.Core.Politics;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The shipped governance scripts (generic, Portugal, France) load and
    /// say what their laws say. Needs only the interpreter, so it runs in
    /// Unity and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class GovernanceScriptTests
    {
        const int Me = 0, Friend = 1;

        static string PackagesFolder
        {
            get
            {
                // Tests run from the project root in Unity and from the test binary folder in .NET.
                string dir = Directory.GetCurrentDirectory();
                for (int i = 0; i < 8 && dir != null; i++, dir = Path.GetDirectoryName(dir))
                {
                    string candidate = Path.Combine(dir, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }

                Assert.Fail("Assets/StreamingAssets/Packages not found");
                return null;
            }
        }

        static LuaTable Run(string package, string file)
        {
            string source = File.ReadAllText(Path.Combine(PackagesFolder, package, file));
            LuaState state = LuaState.Create();
            state.OpenBasicLibrary();
            state.OpenStringLibrary();
            state.OpenTableLibrary();
            state.OpenMathLibrary();
            LuaValue[] returned = state.DoStringAsync(source, file).AsTask().GetAwaiter().GetResult();
            Assert.That(returned.Length, Is.GreaterThan(0), $"{package}/{file} returns nothing");
            Assert.That(returned[0].TryRead(out LuaTable table), Is.True, $"{package}/{file} must return a table");
            return table;
        }

        static GovernanceDefinition Load(string package, string file) =>
            GovernanceReader.Read(LuaData.ToTable(Run(package, file), $"{package}: {file}"), package);

        [Test]
        public void TheGenericHierarchyLoads()
        {
            GovernanceDefinition d = Load("core.rules", "governance/generic.lua");
            Assert.That(d.Id, Is.EqualTo(GovernanceDefaults.GenericId));
            Assert.That(d.HeadOffice, Is.EqualTo("mayor"));
            Assert.That(d.StateOffice, Is.EqualTo("head_of_government"));
            Assert.That(d.OppositionOffice, Is.EqualTo("councillor"));
            Assert.That(d.Offices.Where(o => o.Playable == Playability.Yes && o.Filling == OfficeFilling.Appointment).Select(o => o.Id),
                Is.EquivalentTo(new[] { "deputy_mayor", "treasurer", "planning", "public_works", "transport", "utilities", "services", "district_manager" }));
            Assert.That(d.Office("district_manager").Territorial, Is.True, "a sub_municipal office serves one district");
            Assert.That(d.Office("mayor").Territorial, Is.False);

            // Alone, the mayor has every tool of the town and none of the state's.
            var s = new GovernanceState(d);
            s.SyncElection(Me, true);
            foreach (string p in Permissions.Builtin.Where(p => !p.StartsWith("state.")))
            {
                Assert.That(s.Allows(Me, p), Is.True, p);
            }

            Assert.That(s.Allows(Me, Permissions.StateRoads), Is.False);

            // The public transport manager has the transport tools and nothing else of the town's.
            var coop = new GovernanceState(d, VacancyPolicy.Ai);
            coop.SyncElection(Me, true);
            Assert.That(coop.Appoint(Me, "transport", Friend).IsDone, Is.True);
            Assert.That(coop.Allows(Friend, Permissions.TransportLines), Is.True);
            Assert.That(coop.Allows(Friend, Permissions.RoadsBuild), Is.False);
            Assert.That(coop.Allows(Friend, Permissions.FinanceTaxes), Is.False);
        }

        [Test]
        public void PortugalGivesPelourosToVereadores()
        {
            GovernanceDefinition d = Load("core.rules-portugal", "governance/portugal.lua");
            Assert.That(d.Id, Is.EqualTo("core.rules-portugal/portugal"));
            Assert.That(d.Country, Is.EqualTo("PT"));
            Assert.That(d.PathTo("freguesia").Select(l => l.Kind),
                Is.EqualTo(new[] { LevelKind.State, LevelKind.Region, LevelKind.Intermunicipal, LevelKind.Municipality, LevelKind.SubMunicipal }));
            Assert.That(d.HeadOffice, Is.EqualTo("presidente_camara"));
            Assert.That(d.OppositionOffice, Is.EqualTo("vereador"));
            Assert.That(d.Body("camara").Elections, Is.EqualTo("camara"));

            var s = new GovernanceState(d, VacancyPolicy.Ai);
            s.SyncElection(Me, true);

            // A vereador with the urbanismo pelouro.
            Assert.That(s.Appoint(Me, "vereador_pelouro", Friend, new[] { "planning.*", "buildings.*" }).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.PlanningZone), Is.True);
            Assert.That(s.Allows(Friend, Permissions.FinanceTaxes), Is.False);

            // The presidente takes the pelouro back at any time, without a vote.
            Assert.That(s.Dismiss(Me, "vereador_pelouro", Friend).IsDone, Is.True);

            // The presidente sits ex officio on the CIM's council.
            Assert.That(s.Holds(Me, "membro_conselho_cim"), Is.True);
            Assert.That(d.Office("primeiro_ministro").Playable, Is.EqualTo(Playability.GodMode));
            Assert.That(d.Office("presidente_ccdr").Playable, Is.EqualTo(Playability.No));
        }

        [Test]
        public void FranceVotesOnAdjoints()
        {
            GovernanceDefinition d = Load("core.rules-france", "governance/france.lua");
            Assert.That(d.Id, Is.EqualTo("core.rules-france/france"));
            Assert.That(d.Country, Is.EqualTo("FR"));
            Assert.That(d.Levels.Select(l => l.Id), Is.EqualTo(new[] { "etat", "region", "departement", "epci", "commune", "commune_deleguee" }));
            Assert.That(d.HeadOffice, Is.EqualTo("maire"));

            var s = new GovernanceState(d, VacancyPolicy.Ai);
            s.SyncElection(Me, true);

            // The council elects adjoints; the maire alone names conseillers délégués.
            Assert.That(s.Appoint(Me, "adjoint", Friend, new[] { "transport.*" }).Outcome, Is.EqualTo(GovernanceOutcome.NeedsVote));
            Assert.That(s.Appoint(Me, "conseiller_delegue", Friend, new[] { "transport.*" }).IsDone, Is.True);
            Assert.That(s.Allows(Friend, Permissions.TransportLines), Is.True);

            // The préfet is the État's: nobody plays it outside god mode.
            Assert.That(s.Appoint(GovernanceActors.Rules, "prefet", Friend).Reason, Is.EqualTo("This office is run by the game"));
            Assert.That(d.Office("prefet").Grants, Is.EqualTo(new[] { Permissions.StateOversight }));
        }

        [Test]
        public void ShippedRulesetsNameTheirHierarchy()
        {
            Assert.That(Run("core.rules", "rulesets/default.lua")["governance"].Read<string>(), Is.EqualTo("generic"));
            Assert.That(Run("core.rules-portugal", "rulesets/portugal.lua")["governance"].Read<string>(), Is.EqualTo("portugal"));

            LuaTable fr = Run("core.rules-france", "rulesets/france.lua");
            Assert.That(fr["governance"].Read<string>(), Is.EqualTo("france"));
            Assert.That(fr["elections"].Read<LuaTable>()["mayor_from"].Read<string>(), Is.EqualTo("conseil_municipal"));
            LuaTable approvals = fr["approvals"].Read<LuaTable>();
            Assert.That(approvals[GovernanceDecisions.Appointment].Read<LuaTable>()["by"].Read<string>(), Is.EqualTo("conseil_municipal"));
            Assert.That(approvals[GovernanceDecisions.Dismissal].Read<LuaTable>()["by"].Read<string>(), Is.EqualTo("conseil_municipal"));
        }

        [Test]
        public void FunctionsAreNotData()
        {
            LuaState state = LuaState.Create();
            state.OpenBasicLibrary();
            LuaValue[] r = state.DoStringAsync("return { id = 'x', f = function() end }", "bad").AsTask().GetAwaiter().GetResult();
            Assert.Throws<GovernanceException>(() => LuaData.ToTable(r[0].Read<LuaTable>(), "bad"));

            r = state.DoStringAsync("return { 'a', b = 1 }", "mixed").AsTask().GetAwaiter().GetResult();
            Assert.Throws<GovernanceException>(() => LuaData.ToTable(r[0].Read<LuaTable>(), "mixed"));
        }
    }
}
