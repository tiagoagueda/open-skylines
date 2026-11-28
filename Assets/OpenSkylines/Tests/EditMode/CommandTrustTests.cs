using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Commands.Net;
using OpenSkylines.Core;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// What a peer, or a player without the right, cannot do with a command
    /// (issues #499, #500, #501, #546, and the bounded history of #560), on the
    /// game's real commands. CommandWireTrustTests checks the codec's rules in .NET.
    /// </summary>
    public class CommandTrustTests
    {
        // ---- issue #499: flags only the rules may set do not travel ----

        static readonly string[] s_RulesFlags = { "Approved", "Editor", "InScenarioEditor", "Scripted", "Context", "Authority", "CapacityOverride", "Instant", "ByPolitics" };

        static readonly Type[] s_FlagTypes = { typeof(bool), typeof(TerraformContext), typeof(PlanAuthority), typeof(long) };

        [Test]
        public void NoCommandSendsAFlagOnlyTheRulesMaySet()
        {
            WireSchema schema = CommandCodec.Schema;
            var sent = new List<string>();
            int flags = 0;
            foreach (Type t in schema.CommandTypes)
            {
                WireShape shape = schema.ShapeOf(t);
                foreach (WireField f in shape.Fields)
                {
                    if (!s_RulesFlags.Contains(f.Name) || !s_FlagTypes.Contains(f.Field.FieldType))
                    {
                        continue;
                    }

                    flags++;
                    if (f.Sent)
                    {
                        sent.Add(t.Name + "." + f.Name);
                    }
                }
            }

            Assert.That(flags, Is.GreaterThan(60), "the commands' flags were found");
            Assert.That(sent, Is.Empty, "flags a peer could claim: mark them [Net.RulesOnly]");
        }

        [Test]
        public void APeersCopyHasNoneOfTheSendersPrivileges()
        {
            var facility = new PlaceUtilityFacilityCommand("power.transformer", new float3(10, 0, 20), 0f, editor: true, capacityOverride: 9_000_000, approved: true);
            var back = (PlaceUtilityFacilityCommand)CommandCodec.Decode(CommandCodec.Encode(facility));
            Assert.That(back.Type, Is.EqualTo("power.transformer"));
            Assert.That(back.Editor, Is.False);
            Assert.That(back.Approved, Is.False);
            Assert.That(back.CapacityOverride, Is.EqualTo(0L));

            var plan = new ChangeLandUsePlanCommand(new float2(100, 100), 50f, LandUse.Residential, PlanAuthority.ScenarioEditor, true);
            var planBack = (ChangeLandUsePlanCommand)CommandCodec.Decode(CommandCodec.Encode(plan));
            Assert.That(planBack.Authority, Is.EqualTo(PlanAuthority.Player), "the enum's default is the editor's: a peer's copy is a player's request");
            Assert.That(planBack.InScenarioEditor, Is.False);

            var disaster = new TriggerDisasterCommand("meteor") { Scripted = true };
            var disasterBack = (TriggerDisasterCommand)CommandCodec.Decode(CommandCodec.Encode(disaster));
            Assert.That(disasterBack.Scripted, Is.False, "a peer cannot skip the god mode check");
            Assert.That(double.IsNaN(disasterBack.Severity), Is.True, "NaN still means drawn");
        }

        [Test]
        public void TaxBoundsComeFromTheRulesNotTheCommand()
        {
            var command = new SetTaxRateCommand("no_such_tax", 50_000, 0, 100_000);
            Assert.That(command.Bounds(), Is.EqualTo((0, 100_000)), "with no rules knowing the tax, the command's");
            if (Core.Economy.EconomySession.Current?.Budget?.Rules?.Taxes is IReadOnlyList<Core.Economy.TaxRate> taxes && taxes.Count > 0)
            {
                Core.Economy.TaxRate tax = taxes[0];
                Assert.That(new SetTaxRateCommand(tax.Id, 1, -1_000_000, 1_000_000).Bounds(), Is.EqualTo((tax.MinRateBp, tax.MaxRateBp)));
            }
        }

        // ---- issue #500: a peer's values ----

        static T Blank<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

        static T With<T>(T command, string field, object value)
        {
            typeof(T).GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(command, value);
            return command;
        }

        /// <summary>The bytes a hostile peer sends: encoded with no checks of the game's own.</summary>
        static byte[] Raw(object command) => new WireCodec(CommandCodec.Schema).Encode(command);

        static IEnumerable<(string what, object command)> OutOfBounds()
        {
            yield return ("a million trips", With(Blank<AddRandomTripsCommand>(), "Trips", int.MaxValue));
            yield return ("a demo of a million trips", With(With(Blank<StartTrafficDemoCommand>(), "Trips", int.MaxValue), "Size", 4));
            yield return ("a grid of two billion blocks", With(With(Blank<BuildRoadGridCommand>(), "Blocks", int.MaxValue), "BlockSize", 100f));
            yield return ("more yaws than positions", With(With(With(Blank<PlaceAssetsCommand>(), "AssetId", "tree"),
                "Positions", new[] { new float2(1, 1) }), "Yaws", new float[0]));
            yield return ("a negative service level", With(With(Blank<SetServiceLevelCommand>(), "Category", "police"), "LevelBp", -5));
            yield return ("an annexation the size of a country", With(Blank<AnnexTerritoryCommand>(), "Radius", 1e9f));
            yield return ("a zone brush of NaN", With(With(Blank<PaintZoneCommand>(), "ZoneId", "residential_low"), "Radius", float.NaN));
            yield return ("props at NaN", With(With(With(Blank<PlaceAssetsCommand>(), "AssetId", "tree"),
                "Positions", new[] { new float2(float.NaN, 1) }), "Yaws", new[] { 0f }));
            yield return ("a tax with no id", With(Blank<SetTaxRateCommand>(), "RateBp", 100));
            yield return ("a mall kept dry in a way nobody knows", With(With(Blank<PlaceUndergroundMallCommand>(), "Type", "mall.arcade"),
                "Mitigation", (Core.Underground.GroundMitigation)200));
            yield return ("a car park kept dry in a way nobody knows", With(With(Blank<PlaceTransportFacilityCommand>(), "Type", "parking.underground"),
                "Mitigation", (Core.Underground.GroundMitigation)9));
        }

        [Test]
        public void OutOfBoundsCommandsAreRefusedWhenDecoded()
        {
            int refused = 0;
            foreach ((string what, object command) in OutOfBounds())
            {
                byte[] bytes = Raw(command);
                Assert.That(() => CommandCodec.Decode(bytes), Throws.TypeOf<CommandCodecException>(), what);
                Assert.That(() => CommandCodec.Encode((ISimCommand)command), Throws.TypeOf<CommandCodecException>(), what + ": not sent either");
                refused++;
            }

            Assert.That(refused, Is.EqualTo(11));
        }

        static object Extreme(Type t, int pass)
        {
            if (t == typeof(int)) return pass == 0 ? int.MaxValue : int.MinValue;
            if (t == typeof(long)) return pass == 0 ? long.MaxValue : long.MinValue;
            if (t == typeof(short)) return pass == 0 ? short.MaxValue : short.MinValue;
            if (t == typeof(byte)) return byte.MaxValue;
            if (t == typeof(uint)) return uint.MaxValue;
            if (t == typeof(ulong)) return ulong.MaxValue;
            if (t == typeof(float)) return pass == 0 ? float.NaN : 1e30f;
            if (t == typeof(double)) return pass == 0 ? double.NaN : -1e300;
            if (t == typeof(bool)) return true;
            if (t == typeof(string)) return "x";
            if (t == typeof(float2)) return pass == 0 ? new float2(float.NaN, 0) : new float2(1e30f, -1e30f);
            if (t == typeof(float3)) return pass == 0 ? new float3(0, float.PositiveInfinity, 0) : new float3(1e30f);
            if (t == typeof(int[])) return new[] { int.MaxValue, -1 };
            if (t == typeof(float[])) return new[] { pass == 0 ? float.NaN : 1e30f };
            if (t == typeof(float2[])) return new[] { new float2(pass == 0 ? float.NaN : 1e30f, 0) };
            if (t == typeof(float3[])) return new[] { new float3(pass == 0 ? float.NaN : 1e30f) };
            if (t.IsEnum) return Enum.ToObject(t, pass == 0 ? 255 : -1);
            return null;
        }

        [Test]
        public void EveryCommandWithExtremeValuesIsRefusedOrDecodedWithoutThrowing()
        {
            WireSchema schema = CommandCodec.Schema;
            var lax = new WireCodec(schema);
            var failures = new List<string>();
            int tried = 0, refused = 0, decoded = 0;
            foreach (Type t in schema.CommandTypes)
            {
                WireShape shape = schema.ShapeOf(t);
                if (shape.Kind != WireKind.Class)
                {
                    continue;
                }

                for (int pass = 0; pass < 2; pass++)
                {
                    object command = RuntimeHelpers.GetUninitializedObject(t);
                    foreach (WireField f in shape.Fields.Where(f => f.Sent))
                    {
                        try
                        {
                            object value = Extreme(f.Field.FieldType, pass);
                            if (value != null) f.Field.SetValue(command, value);
                        }
                        catch (ArgumentException)
                        {
                            // An enum of another size: left at its default.
                        }
                    }

                    tried++;
                    if (command is IValidatedCommand validated)
                    {
                        try
                        {
                            validated.Validate();
                        }
                        catch (Exception e)
                        {
                            failures.Add($"{t.Name}.Validate threw {e.GetType().Name}");
                        }
                    }

                    byte[] bytes;
                    try
                    {
                        bytes = lax.Encode(command);
                    }
                    catch (CommandCodecException)
                    {
                        refused++;
                        continue;
                    }
                    catch (Exception e)
                    {
                        failures.Add($"{t.Name}: encoding threw {e.GetType().Name}");
                        continue;
                    }

                    try
                    {
                        CommandCodec.Decode(bytes);
                        decoded++;
                    }
                    catch (CommandCodecException)
                    {
                        refused++;
                    }
                    catch (Exception e)
                    {
                        failures.Add($"{t.Name}: decoding threw {e.GetType().Name}: {e.Message}");
                    }
                }
            }

            Assert.That(tried, Is.GreaterThan(200), "every command type was tried, twice");
            Assert.That(refused, Is.GreaterThan(0), "NaN and out-of-bounds values were refused");
            Assert.That(failures, Is.Empty);
        }

        // ---- issue #500: ApplyCommandsSystem goes on past a command that throws or is out of bounds ----

        sealed class ThrowingTestCommand : ISimCommand
        {
            public void Apply(EntityManager entityManager, ulong tick) => throw new InvalidOperationException("boom");
        }

        sealed class NoteTestCommand : ISimCommand
        {
            public bool Applied;

            public void Apply(EntityManager entityManager, ulong tick) => Applied = true;
        }

        World m_World;

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            GovernanceSession.EndGame();
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            GovernanceSession.EndGame();
            m_World?.Dispose();
            m_World = null;
        }

        ApplyCommandsSystem NewWorld()
        {
            m_World = new World("command trust");
            SystemHandle clock = m_World.CreateSystem<SimClockSystem>();
            clock.Update(m_World.Unmanaged);
            return m_World.CreateSystemManaged<ApplyCommandsSystem>();
        }

        [Test]
        public void ACommandThatThrowsOrIsOutOfBoundsDoesNotStopTheTick()
        {
            ApplyCommandsSystem apply = NewWorld();
            var note = new NoteTestCommand();
            CommandQueue.Enqueue(new ThrowingTestCommand());
            CommandQueue.Enqueue(With(Blank<AddRandomTripsCommand>(), "Trips", int.MaxValue));
            CommandQueue.Enqueue(note);

            LogAssert.Expect(LogType.Error, new Regex("ThrowingTestCommand.*failed"));
            LogAssert.Expect(LogType.Exception, new Regex("boom"));
            LogAssert.Expect(LogType.Warning, new Regex("AddRandomTripsCommand.*refused"));
            apply.Update();

            Assert.That(note.Applied, Is.True, "the commands after it still applied");
            Assert.That(CommandQueue.PendingCount, Is.EqualTo(0));
            Assert.That(CommandQueue.History.Count, Is.EqualTo(1), "only what applied is in the history");
            Assert.That(CommandQueue.History[0].Command, Is.SameAs(note));
        }

        // ---- issue #560: the history keeps the latest commands ----

        [Test]
        public void TheHistoryKeepsTheLatestCommandsNumberedFromTheStart()
        {
            ApplyCommandsSystem apply = NewWorld();
            int total = CommandQueue.HistoryCapacity + 10;
            var last = new NoteTestCommand();
            for (int i = 0; i < total - 1; i++)
            {
                CommandQueue.Enqueue(new NoteTestCommand());
            }

            CommandQueue.Enqueue(last);
            apply.Update();

            IReadOnlyList<CommandQueue.Entry> history = CommandQueue.History;
            Assert.That(history.Count, Is.EqualTo(total), "Count is every command applied: readers' cursors keep working");
            Assert.That(CommandQueue.HistoryStart, Is.EqualTo(10));
            Assert.That(history[total - 1].Command, Is.SameAs(last));
            Assert.That(() => history[9], Throws.TypeOf<ArgumentOutOfRangeException>(), "older ones are not kept");
            Assert.That(history.Count(), Is.EqualTo(CommandQueue.HistoryCapacity), "enumerating gives the kept ones");
            Assert.That(history.Last().Command, Is.SameAs(last));

            CommandQueue.Clear();
            Assert.That(CommandQueue.History.Count, Is.EqualTo(0));
            Assert.That(CommandQueue.HistoryStart, Is.EqualTo(0));
        }

        // ---- issue #501: cheats, demos and the scenario's events ----

        static IReadOnlyDictionary<string, object> Map(params (string key, object value)[] entries) => entries.ToDictionary(e => e.key, e => e.value);

        static IReadOnlyList<object> List(params object[] items) => items;

        static IReadOnlyDictionary<string, object> Office(string id, params (string key, object value)[] extra)
        {
            var d = new Dictionary<string, object> { ["id"] = id, ["level"] = "town" };
            foreach ((string key, object value) in extra) d[key] = value;
            return d;
        }

        /// <summary>A mayor, a treasurer and councillors.</summary>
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
                    Office("councillor", ("body", "council"), ("elected_by", "council"), ("playable", true), ("max_holders", 21.0),
                        ("permissions", List("politics.vote", "politics.petition", "politics.motion"))))),
                ("opposition_office", "councillor")), "test"), "test");

        const int Host = 0, Friend = 1;

        [Test]
        public void EveryCommandThatChangesTheRulesIsAnUngovernedOne()
        {
            Assert.That(CommandPermissions.ChangesRules.Keys.Where(k => !CommandPermissions.Ungoverned.Contains(k)), Is.Empty,
                "a command needing an office's permission is not a cheat");
            Assert.That(CommandPermissions.ChangesRules.Keys, Has.Member("AdvanceCalendarCommand"));
            Assert.That(CommandPermissions.ChangesRules.Keys, Has.No.Member("AppointCommand"), "offices are bookkeeping any player may do");
        }

        [Test]
        public void APlayersCheatsAndScenarioCommandsAreRefusedInASession()
        {
            Cheats before = GameSetup.Current.Cheats;
            bool editor = GameSession.IsScenarioEditor;
            try
            {
                GameSession.IsScenarioEditor = false;
                GameSetup.Current.Cheats = Cheats.None;
                GovernanceState s = GovernanceSession.Start(Town(), VacancyPolicy.Ai);
                s.SyncElection(Host, true);
                Assert.That(s.Appoint(Host, "treasurer", Friend).IsDone, Is.True);

                var calendar = new AdvanceCalendarCommand(1_000_000_000_000L);
                var unlock = new UnlockFeatureCommand("services.police");
                Assert.That(CommandPermissions.MayChangeRules(calendar, Friend), Is.False, "a co-op player cannot jump the shared calendar");
                Assert.That(CommandPermissions.MayChangeRules(unlock, Friend), Is.False, "nor unlock what the scenario locked");
                Assert.That(CommandPermissions.MayChangeRules(calendar, Host), Is.True, "the host holds game.*");
                Assert.That(CommandPermissions.MayChangeRules(unlock, GovernanceActors.Rules), Is.True, "the scenario's own");
                Assert.That(CommandPermissions.MayChangeRules(new SetTaxRateCommand("income", 300, 0, 800), Friend), Is.True, "playing the game is not a cheat");

                var disaster = new TriggerDisasterCommand("meteor");
                Assert.That(CommandPermissions.MayChangeRules(disaster, Friend), Is.False);
                GameSetup.Current.Cheats = Cheats.GodModeDisasters;
                Assert.That(CommandPermissions.MayChangeRules(disaster, Friend), Is.True, "with the cheat on, anyone may");
                Assert.That(CommandPermissions.MayChangeRules(calendar, Friend), Is.False, "the cheat is the disasters' only");

                GameSession.IsScenarioEditor = true;
                Assert.That(CommandPermissions.MayChangeRules(calendar, Friend), Is.True, "the scenario editor's own tools");
            }
            finally
            {
                GameSetup.Current.Cheats = before;
                GameSession.IsScenarioEditor = editor;
                GovernanceSession.EndGame();
            }
        }

        [Test]
        public void ARefusedCheatDoesNotApply()
        {
            Cheats before = GameSetup.Current.Cheats;
            bool editor = GameSession.IsScenarioEditor;
            try
            {
                GameSession.IsScenarioEditor = false;
                GameSetup.Current.Cheats = Cheats.None;
                GovernanceState s = GovernanceSession.Start(Town(), VacancyPolicy.Ai);
                s.SyncElection(Host, true);
                ApplyCommandsSystem apply = NewWorld();
                using EntityQuery q = m_World.EntityManager.CreateEntityQuery(typeof(SimClock));
                long now = q.GetSingleton<SimClock>().CalendarMs;

                CommandQueue.Enqueue(new AdvanceCalendarCommand(now + 365L * 86_400_000L), Friend);
                apply.Update();
                Assert.That(q.GetSingleton<SimClock>().CalendarMs, Is.EqualTo(now), "a player's calendar jump is refused");
                Assert.That(CommandQueue.History.Count, Is.EqualTo(0));
            }
            finally
            {
                GameSetup.Current.Cheats = before;
                GameSession.IsScenarioEditor = editor;
                GovernanceSession.EndGame();
            }
        }

        // ---- issue #546: politics acts for the issuer's party ----

        [Test]
        public void PoliticsCommandsActForTheIssuersParty()
        {
            long start = Core.Calendar.GameCalendar.ToMilliseconds(2026, 1, 1);
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 } };
            var w = new PoliticsWorld(new SimpleRules(), services, 3, start, new PoliticsSetup());
            try
            {
                GovernanceState s = GovernanceSession.Start(Town(), VacancyPolicy.Ai);
                s.SyncElection(Host, true);
                Assert.That(s.Appoint(Host, "treasurer", Friend).IsDone, Is.True);

                Assert.That(new NoConfidenceCommand { Issuer = Friend }.PartyIn(w), Is.EqualTo(w.PlayerPartyId), "players start in the player's party");
                Assert.That(s.ChangeParty(Friend, 2, w.PlayerPartyId).IsDone, Is.True);
                Assert.That(new NoConfidenceCommand { Issuer = Friend }.PartyIn(w), Is.EqualTo(2), "a motion is tabled by the party they joined");
                Assert.That(new SetPartyVoteCommand(1, Vote.For) { Issuer = Friend }.PartyIn(w), Is.EqualTo(2));
                Assert.That(new SetPartyVoteCommand(1, Vote.For) { Issuer = Host }.PartyIn(w), Is.EqualTo(w.PlayerPartyId));
                Assert.That(new DecideProposalCommand(1, true) { Issuer = GovernanceActors.Ai }.PartyIn(w), Is.EqualTo(w.PlayerPartyId), "the game's AI acts for the player's party");
            }
            finally
            {
                GovernanceSession.EndGame();
            }
        }

        sealed class City : ICityReadings
        {
            public long MoneyCents => 0;
            public long DebtCents => 0;
            public int UnemploymentRateBp => 700;
            public int TaxRateBp(string taxId) => 0;
        }

        /// <summary>The commands that go to politics as a proposal of the player's side.</summary>
        static readonly Type[] s_VoteGated =
        {
            typeof(NegotiateAgreementCommand), typeof(BuildDamCommand), typeof(SetFeeCommand), typeof(TakeLoanCommand), typeof(SetBudgetSharesCommand),
            typeof(ExpropriateBuildingCommand), typeof(DemolishBuildingCommand), typeof(RequestExtractionPermitCommand), typeof(SetTransitFaresCommand),
            typeof(SetHeritageListingCommand), typeof(EnactPolicyCommand), typeof(RepealPolicyCommand), typeof(SetTaxRateCommand),
            typeof(PlaceServiceBuildingCommand), typeof(AnnexTerritoryCommand), typeof(MergeNeighbourCommand), typeof(AddBusLineCommand),
            typeof(PlaceUtilityFacilityCommand), typeof(ChangeLandUsePlanCommand), typeof(RestoreLandUsePlanCommand),
        };

        [Test]
        public void EveryVoteGatedCommandKnowsItsIssuerWhichNeverTravels()
        {
            Assert.That(s_VoteGated.Where(t => !typeof(IIssuedCommand).IsAssignableFrom(t)).Select(t => t.Name), Is.Empty);

            // The frame's issuer is what counts, and a sent command and its applied copy must encode alike (SentCommands).
            var sent = new List<string>();
            int issued = 0;
            foreach (Type t in CommandCodec.Schema.CommandTypes.Where(t => typeof(IIssuedCommand).IsAssignableFrom(t)))
            {
                issued++;
                if (CommandCodec.Schema.ShapeOf(t).Fields.Any(f => f.Name == nameof(IIssuedCommand.Issuer) && f.Sent)) sent.Add(t.Name);
            }

            Assert.That(issued, Is.GreaterThanOrEqualTo(s_VoteGated.Length));
            Assert.That(sent, Is.Empty);
        }

        [Test]
        public void ProposalsAreSponsoredByTheIssuersParty()
        {
            long start = Core.Calendar.GameCalendar.ToMilliseconds(2026, 1, 1);
            var services = new PoliticsServices { Voters = new StubVoters { Count = () => 600, Seed = 3 }, City = new City() };
            var w = new PoliticsWorld(new SimpleRules(), services, 3, start, new PoliticsSetup());
            w.StepDay(start);
            PoliticsSession.Use(w);
            try
            {
                GovernanceState s = GovernanceSession.Start(Town(), VacancyPolicy.Ai);
                s.SyncElection(Host, true);
                Assert.That(s.Appoint(Host, "treasurer", Friend).IsDone, Is.True);

                Assert.That(CommandSponsor.Of(new TakeLoanCommand(1_000_00, 10) { Issuer = Friend }), Is.EqualTo(w.PlayerPartyId), "in the player's party: as before");
                Assert.That(s.ChangeParty(Friend, 2, w.PlayerPartyId).IsDone, Is.True);
                Assert.That(CommandSponsor.Of(new TakeLoanCommand(1_000_00, 10) { Issuer = Friend }), Is.EqualTo(2), "a defector proposes for their new party");
                Assert.That(CommandSponsor.Of(new TakeLoanCommand(1_000_00, 10) { Issuer = Host }), Is.EqualTo(w.PlayerPartyId));
                Assert.That(CommandSponsor.Of(new TakeLoanCommand(1_000_00, 10) { Issuer = GovernanceActors.Rules }), Is.EqualTo(w.PlayerPartyId), "the rules: unchanged");
                Assert.That(CommandSponsor.Of(new TakeLoanCommand(1_000_00, 10) { Issuer = GovernanceActors.Ai }), Is.EqualTo(w.PlayerPartyId), "the game's AI: unchanged");
                Assert.That(CommandSponsor.Of(new AdvanceCalendarCommand(0)), Is.EqualTo(PoliticsSession.PlayerSponsor), "a command with no issuer: the player's party");

                // Through the gate: the proposal carries the defector's party.
                Assert.That(w.Proposals.Any(p => p.Kind == Decisions.Loan), Is.False, "no loan proposed before");
                PoliticalGate.Loan(new TakeLoanCommand(50_000_000_00, 20) { Issuer = Friend });
                Proposal loan = w.Proposals.SingleOrDefault(p => p.Kind == Decisions.Loan);
                Assert.That(loan, Is.Not.Null, "the loan went to politics");
                Assert.That(loan.SponsorParty, Is.EqualTo(2));
            }
            finally
            {
                PoliticsSession.Use(null);
                GovernanceSession.EndGame();
            }
        }
    }
}
