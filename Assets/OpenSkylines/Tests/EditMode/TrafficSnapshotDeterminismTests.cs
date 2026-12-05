using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Commands.Net;
using OpenSkylines.Core;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Multiplayer;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Sky;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The multiplayer desync found on a player build (#373, #372):
    /// <c>traffic.agents</c> now and then differs between the machine that ran
    /// on and the one that loaded its snapshot. A city with real traffic is
    /// captured with <see cref="MultiplayerSnapshots"/>; the original (A) runs
    /// on alone and is recorded, then a load (B) runs and is compared with A
    /// tick by tick, then a second load of the same bytes (C) against B (one
    /// world at a time, as on a machine: the game's static sessions belong to
    /// the world that runs). Each tick compares the <c>traffic.agents</c> bytes and a field-by-field
    /// dump of the traffic's objects (the saved ones and those that are not).
    /// B against C says whether the traffic is deterministic from a load; A
    /// against B whether the load is the state A goes on from. The report (in
    /// the failure message and the log) names the first tick, byte offset and
    /// field that differ.
    /// </summary>
    public class TrafficSnapshotDeterminismTests
    {
        const ulong SnapshotTick = 290;   // not on a congestion measure (every 300 ticks), so two measures follow
        const ulong End = 610;
        const int Player = 0;

        readonly List<World> m_Worlds = new List<World>();

        [SetUp]
        public void SetUp()
        {
            MultiplayerSnapshots.CaptureFile = null;
            MultiplayerSnapshots.OpenFile = null;
            MultiplayerSnapshots.PendingCommands = null;
            CommandQueue.Clear();
            GameSetup.Current = new GameSetup();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            OpenSkylines.Core.People.CityMarkets.Reset();
            MapDefinition definition = MapDefinition.Create(2048f, 2048f, 8f);
            MapSession.Open(new TerrainMap(definition, new ProceduralHeightSource(ProceduralSettings.Default(3))), "Test hills");
            PlotService.Clear();
            PoliticsSession.Reset();
            GovernanceSession.EndGame();
            TransportRules.Current = null;
        }

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            MapSession.Close();
            foreach (World w in m_Worlds) w.Dispose();
            m_Worlds.Clear();
            GameSetup.Current = new GameSetup();
            PlotService.Clear();
            PoliticsSession.Reset();
            GovernanceSession.EndGame();
            TransportRules.Current = null;
        }

        sealed class Sim
        {
            public string Name;
            public World World;
            public SystemHandle Clock;
            public ApplyCommandsSystem Apply;
            public LaneNetworkSystem Lanes;
            public TrafficSystem Traffic;
            public TransportSystem Transport;
            public WeatherSystem Weather;
            public EntityManager Em => World.EntityManager;

            public void Tick()
            {
                Apply.Update();
                RoadWorksSystem.FinishAll(Em);
                Lanes.Update();
                Traffic.Update();
                Transport.Update();
                Weather.Update();
                Clock.Update(World.Unmanaged);
            }

            public ulong CurrentTick
            {
                get
                {
                    using EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
                    return q.GetSingleton<SimClock>().Tick;
                }
            }
        }

        Sim NewSim(string name)
        {
            var world = new World("Traffic determinism " + name);
            m_Worlds.Add(world);
            return new Sim
            {
                Name = name,
                World = world,
                Clock = world.CreateSystem<SimClockSystem>(),
                Apply = world.CreateSystemManaged<ApplyCommandsSystem>(),
                Lanes = world.CreateSystemManaged<LaneNetworkSystem>(),
                Traffic = world.CreateSystemManaged<TrafficSystem>(),
                Transport = world.CreateSystemManaged<TransportSystem>(),
                Weather = world.CreateSystemManaged<WeatherSystem>(),
            };
        }

        static void FromTurn(ISimCommand command) => CommandQueue.Enqueue(CommandCodec.Decode(CommandCodec.Encode(command)), Player);

        /// <summary>The commands of each tick, the same for every world. After the snapshot only trips (no road or terrain change: the map is shared).</summary>
        static void Turns(ulong tick, bool roads)
        {
            if (!roads)
            {
                return;
            }

            switch (tick)
            {
                case 2:
                    // A grid of four streets with signals at one crossroads, so there are junctions, turns and ways round.
                    FromTurn(BuildRoadCommand.Straight(new float3(-400, 0, 0), new float3(400, 0, 0)));
                    FromTurn(BuildRoadCommand.Straight(new float3(-400, 0, 200), new float3(400, 0, 200)));
                    break;
                case 3:
                    FromTurn(BuildRoadCommand.Straight(new float3(-200, 0, -100), new float3(-200, 0, 300)));
                    FromTurn(BuildRoadCommand.Straight(new float3(200, 0, -100), new float3(200, 0, 300)));
                    break;
                case 4:
                    FromTurn(new SetJunctionCommand(new float3(-200, 0, 0), new OpenSkylines.Core.Roads.Lanes.JunctionSettings
                    {
                        Override = true, Control = OpenSkylines.Core.Roads.Lanes.IntersectionControl.Signal, GreenMs = 15_000, OffsetMs = -1,
                    }));
                    FromTurn(new AddStubHomesAndJobsCommand(120, 60));
                    break;
                case 5:
                    FromTurn(new SettleHouseholdsCommand(20));
                    break;
            }

            // Trips all along, before and after the snapshot, so cars set off, queue, turn and arrive in every tick compared.
            if (tick >= 8 && tick % 40 == 8)
            {
                FromTurn(new AddRandomTripsCommand(60));
            }
        }

        static void Step(Sim sim, bool roads)
        {
            Turns(sim.CurrentTick, roads);
            sim.Tick();
            Assert.That(CommandQueue.PendingCount, Is.EqualTo(0), "nothing queued is left for another world");
        }

        static SaveSection TrafficSection => SaveRegistry.Sections.First(s => s.Id == "traffic.agents");

        static byte[] TrafficBytes(Sim sim)
        {
            List<SaveChunk> chunks = WorldSaver.Capture(sim.Em, new[] { TrafficSection }, new List<string>());
            return chunks.First(c => c.Id == "traffic.agents").Data;
        }

        /// <summary>Hash of every section, by id, to name the others that differ too.</summary>
        static Dictionary<string, ulong> SectionHashes(Sim sim)
        {
            var result = new Dictionary<string, ulong>();
            foreach (SaveChunk c in WorldSaver.Capture(sim.Em, SaveRegistry.Sections, new List<string>()))
            {
                result[c.Id] = Fnv.Hash(c.Data);
            }

            return result;
        }

        /// <summary>The traffic's objects: the system (its own fields), the simulation, the freight and the parking.</summary>
        static List<(string label, string value)> Dump(Sim sim) => new StateDump().Of(
            ("system", sim.Traffic),
            ("parking", sim.Transport.Parking));

        [TestCase(true, TestName = "TrafficAfterASnapshot_CityWithTraffic")]
        [TestCase(false, TestName = "TrafficAfterASnapshot_EmptyMap")]
        [Timeout(TestTimeouts.Slow)]
        public void TrafficGoesOnAlikeAfterASnapshot(bool roads)
        {
            // One world runs at a time, as on a machine: the game's static sessions (street water,
            // snow, wear, lifts...) belong to the world that runs, and a load in another world
            // would otherwise touch the one running on. A runs on alone and is recorded; then
            // B is loaded and runs, compared tick by tick with A; then C, compared with B.
            var report = new StringBuilder();
            Sim a = NewSim("A (ran on)");
            while (a.CurrentTick < SnapshotTick)
            {
                Step(a, roads);
            }

            Assert.That(MultiplayerSnapshots.TryCapture(a.Em, out byte[] snapshot, out string notReady), Is.True, notReady);
            report.AppendLine($"Snapshot at tick {SnapshotTick}: {snapshot.Length} bytes; agents kept {Kept(a)}, on their way {OnTheirWay(a)}.");

            var interned = new Interner();
            Recording ranOn = Follow(a, roads, null, "", interned, report);
            report.AppendLine($"A at the end (tick {End}): kept {Kept(a)} agents, {Arrived(a)} arrived.");

            Sim b = Load("B (loaded)", snapshot, report);
            Recording loaded = Follow(b, roads, ranOn, "fidelity: A (ran on) against B (loaded)", interned, report);
            report.AppendLine($"B at the end: kept {Kept(b)} agents, {Arrived(b)} arrived.");

            Sim c = Load("C (loaded again)", snapshot, report);
            Recording again = Follow(c, roads, loaded, "determinism: B against C, two loads of the same snapshot", interned, report);

            string text = report.ToString();
            UnityEngine.Debug.Log("Traffic snapshot determinism (" + (roads ? "city" : "empty map") + "):\n" + text);
            Assert.That(loaded.BytesDiffered || again.BytesDiffered, Is.False, text);
        }

        Sim Load(string name, byte[] snapshot, StringBuilder report)
        {
            Sim s = NewSim(name);
            var errors = new List<string>();
            var warnings = new List<string>();
            Assert.That(MultiplayerSnapshots.RestoreInto(s.Em, snapshot, Player, errors, warnings), Is.True, string.Join(" ", errors));
            if (warnings.Count > 0) report.AppendLine($"{name} load warnings: {string.Join(" | ", warnings)}");
            return s;
        }

        /// <summary>Ticks whose objects are dumped: the first dozen after the snapshot, then every tenth.</summary>
        static bool DumpAt(ulong tick) => tick < SnapshotTick + 12 || tick % 10 == 0;

        sealed class Recording
        {
            public readonly Dictionary<ulong, byte[]> Bytes = new Dictionary<ulong, byte[]>();
            public readonly Dictionary<ulong, Dictionary<string, ulong>> Sections = new Dictionary<ulong, Dictionary<string, ulong>>();
            public readonly Dictionary<ulong, (int[] labels, int[] values)> Dumps = new Dictionary<ulong, (int[], int[])>();
            public bool BytesDiffered, DumpDiffered, OrderReported, AwaitingDump;
            public HashSet<string> FirstDiffLabels;
        }

        /// <summary>Strings kept once, so recorded dumps take little memory.</summary>
        sealed class Interner
        {
            readonly Dictionary<string, int> m_Ids = new Dictionary<string, int>();
            public readonly List<string> Strings = new List<string>();

            public int Id(string s)
            {
                if (!m_Ids.TryGetValue(s, out int id))
                {
                    id = Strings.Count;
                    m_Ids[s] = id;
                    Strings.Add(s);
                }

                return id;
            }
        }

        /// <summary>
        /// Runs <paramref name="sim"/> from the snapshot to <see cref="End"/> alone, recording the
        /// traffic's bytes and sections every tick and its objects at <see cref="DumpAt"/> ticks,
        /// and compares each with <paramref name="reference"/> (when given) as it goes.
        /// </summary>
        static Recording Follow(Sim sim, bool roads, Recording reference, string what, Interner interned, StringBuilder report)
        {
            var rec = new Recording();
            while (true)
            {
                ulong tick = sim.CurrentTick;
                byte[] bytes = TrafficBytes(sim);
                Dictionary<string, ulong> sections = SectionHashes(sim);
                rec.Bytes[tick] = bytes;
                rec.Sections[tick] = sections;
                List<(string label, string value)> dump = null;
                if (DumpAt(tick))
                {
                    dump = Dump(sim);
                    rec.Dumps[tick] = (dump.Select(l => interned.Id(l.label)).ToArray(), dump.Select(l => interned.Id(l.value)).ToArray());
                }

                if (reference != null)
                {
                    Compare(reference, rec, tick, bytes, sections, dump, what, interned, report);
                }

                if (tick >= End)
                {
                    break;
                }

                Step(sim, roads);
            }

            if (reference != null)
            {
                if (!rec.BytesDiffered) report.AppendLine($"{what}: traffic.agents bytes equal at every tick from {SnapshotTick} to {End}.");
                if (!rec.DumpDiffered) report.AppendLine($"{what}: the objects equal at every dumped tick.");
            }

            return rec;
        }

        static void Compare(Recording reference, Recording rec, ulong tick, byte[] bytes, Dictionary<string, ulong> sections,
            List<(string label, string value)> dump, string what, Interner interned, StringBuilder report)
        {
            List<(string label, string value)> referenceDump = null;
            if (dump != null && reference.Dumps.TryGetValue(tick, out (int[] labels, int[] values) stored))
            {
                referenceDump = new List<(string, string)>(stored.labels.Length);
                for (int i = 0; i < stored.labels.Length; i++)
                {
                    referenceDump.Add((interned.Strings[stored.labels[i]], interned.Strings[stored.values[i]]));
                }
            }

            if (referenceDump != null && !rec.DumpDiffered)
            {
                List<string> diffs = Differences(referenceDump, dump, out List<string> orderOnly);
                if (orderOnly.Count > 0 && !rec.OrderReported)
                {
                    rec.OrderReported = true;
                    report.AppendLine($"-- {what}: unordered collections enumerate in another order at tick {tick} (same contents): {string.Join("; ", orderOnly.Take(6))}");
                }

                if (diffs.Count > 0)
                {
                    rec.DumpDiffered = true;
                    rec.FirstDiffLabels = new HashSet<string>(diffs.Select(Label));
                    report.AppendLine($"== {what}: the traffic's objects first differ at clock tick {tick} ({diffs.Count} fields; first value is the reference's):");
                    foreach (string d in diffs.Take(25)) report.AppendLine("   " + d);
                }
            }

            if (!rec.BytesDiffered && reference.Bytes.TryGetValue(tick, out byte[] x))
            {
                int at = FirstDifference(x, bytes);
                if (at >= 0)
                {
                    rec.BytesDiffered = true;
                    report.AppendLine($"== {what}: traffic.agents bytes first differ at clock tick {tick} (after tick {tick - 1} ran): " +
                                      $"{x.Length} against {bytes.Length} bytes, first at byte {at} ({Region(x, at)}).");
                    report.AppendLine("   bytes there: " + Hex(x, at) + " | " + Hex(bytes, at));
                    if (reference.Sections.TryGetValue(tick, out Dictionary<string, ulong> hx))
                    {
                        string others = string.Join(", ", hx.Keys.Union(sections.Keys).Where(k => !hx.TryGetValue(k, out ulong v) || !sections.TryGetValue(k, out ulong w) || v != w));
                        report.AppendLine("   sections that differ: " + others);
                    }

                    if (referenceDump != null)
                    {
                        List<string> now = Differences(referenceDump, dump, out _);
                        List<string> fresh = now.Where(d => rec.FirstDiffLabels == null || !rec.FirstDiffLabels.Contains(Label(d))).ToList();
                        report.AppendLine($"   the objects differ there in {now.Count} fields, {fresh.Count} of them new since they first differed:");
                        foreach (string d in fresh.Take(30)) report.AppendLine("     " + d);
                    }
                    else
                    {
                        rec.AwaitingDump = true; // reported at the next dumped tick
                    }

                    return;
                }
            }

            // The bytes differed at a tick with no dump: the next dumped tick says which objects moved apart.
            if (rec.AwaitingDump && referenceDump != null)
            {
                rec.AwaitingDump = false;
                List<string> now = Differences(referenceDump, dump, out _);
                List<string> fresh = now.Where(d => rec.FirstDiffLabels == null || !rec.FirstDiffLabels.Contains(Label(d))).ToList();
                report.AppendLine($"   at the next dumped tick, {tick}, the objects differ in {now.Count} fields, {fresh.Count} of them new since they first differed:");
                foreach (string d in fresh.Take(30)) report.AppendLine("     " + d);
            }
        }


        static List<string> Differences(List<(string label, string value)> x, List<(string label, string value)> y, out List<string> orderOnly)
        {
            orderOnly = new List<string>();
            var ys = new Dictionary<string, string>();
            foreach ((string label, string value) in y) ys[label] = value;
            var xs = new HashSet<string>();
            var diffs = new List<string>();
            foreach ((string label, string value) in x)
            {
                xs.Add(label);
                if (!ys.TryGetValue(label, out string other))
                {
                    diffs.Add($"{label} = {value} | (missing)");
                }
                else if (other != value)
                {
                    if (label.EndsWith(".order", StringComparison.Ordinal)) orderOnly.Add(label);
                    else diffs.Add($"{label} = {value} | {other}");
                }
            }

            foreach ((string label, string value) in y)
            {
                if (!xs.Contains(label)) diffs.Add($"{label} = (missing) | {value}");
            }

            return diffs;
        }

        /// <summary>The field path of a difference line ("path = x | y").</summary>
        static string Label(string difference)
        {
            int at = difference.IndexOf(" = ", StringComparison.Ordinal);
            return at < 0 ? difference : difference.Substring(0, at);
        }

        static int FirstDifference(byte[] x, byte[] y)
        {
            int n = Math.Min(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                if (x[i] != y[i]) return i;
            }

            return x.Length == y.Length ? -1 : n;
        }

        /// <summary>
        /// Where a byte of the section is: TrafficSaveSection writes whether there is a traffic
        /// system (1), then TrafficSystem.WriteState the tick (8), live (1), the simulation's
        /// block (length 4, bytes), then the freight, then whether there is parking and the parking.
        /// </summary>
        static string Region(byte[] data, int at)
        {
            if (at < 1) return "whether there is a traffic system";
            if (at < 9) return "the traffic system's tick";
            if (at < 10) return "whether the traffic is live";
            if (data.Length < 10 || data[9] == 0) return $"the freight and parking (no live traffic), {at - 10} bytes in";
            if (at < 14) return "the simulation block's length";
            int length = BitConverter.ToInt32(data, 10);
            if (at < 14 + length) return $"the simulation block, at {at - 14} of {length} (TrafficSim.WriteState: signature 8, tick 8, detail 17, then views, weather, stats...)";
            return $"after the simulation block, {at - 14 - length} bytes in: the freight (TrafficFreightCarrier.WriteState), then the parking";
        }

        static string Hex(byte[] data, int at)
        {
            int from = Math.Max(0, at - 4), to = Math.Min(data.Length, at + 12);
            var sb = new StringBuilder();
            for (int i = from; i < to; i++) sb.Append(i == at ? "[" : "").Append(data[i].ToString("x2")).Append(i == at ? "]" : " ");
            return sb.ToString();
        }

        static int Kept(Sim s) => TrafficSystem.Of(s.World)?.KeptCount ?? -1;

        static int OnTheirWay(Sim s)
        {
            TrafficSim sim = TrafficSystem.Of(s.World);
            return sim == null ? -1 : sim.Agents.Count(x => !x.Finished);
        }

        static int Arrived(Sim s)
        {
            TrafficSim sim = TrafficSystem.Of(s.World);
            return sim == null ? -1 : sim.Agents.Count(x => x.Arrived);
        }
    }
}
