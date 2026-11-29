using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>The history behind the accident blackspots map mode (issue #683).</summary>
    public sealed class AccidentBlackspotTests
    {
        static AccidentRecord Crash(float x, float z, RoadIncidentSeverity severity = RoadIncidentSeverity.DamageOnly) =>
            new AccidentRecord(x, z, RoadIncidentKind.Crash, severity, 1);

        [Test]
        public void IncidentsCloseTogetherMakeOneSpotAndTheWorstComesFirst()
        {
            var history = new AccidentHistory();
            history.Add(Crash(500f, 500f));
            history.Add(Crash(-10f, 0f, RoadIncidentSeverity.Injury));
            history.Add(Crash(10f, 0f, RoadIncidentSeverity.Fatal));
            history.Add(new AccidentRecord(0f, 12f, RoadIncidentKind.FloodStall, RoadIncidentSeverity.DamageOnly, 2));
            history.Add(Crash(-10f, 30f));
            history.Add(Crash(-10f - AccidentHistory.SpotRadius - 1f, 0f));

            List<AccidentSpot> spots = history.Spots();
            Assert.That(spots.Count, Is.EqualTo(3));
            AccidentSpot worst = spots[0];
            Assert.That((worst.Count, worst.Crashes, worst.FloodStalls, worst.WithInjuries, worst.Fatal), Is.EqualTo((4, 3, 1, 2, 1)));
            Assert.That(worst.X, Is.EqualTo(-2.5f).Within(0.01f), "the mean of its incidents");
            Assert.That(worst.Z, Is.EqualTo(10.5f).Within(0.01f));
            Assert.That(spots[1].X, Is.EqualTo(500f), "ties keep the order the spots began");
            Assert.That(AccidentHistory.LevelOf(worst.Count), Is.EqualTo(AccidentSpotLevel.Blackspot));
            Assert.That(AccidentHistory.LevelOf(3), Is.EqualTo(AccidentSpotLevel.Repeated));
            Assert.That(AccidentHistory.LevelOf(1), Is.EqualTo(AccidentSpotLevel.Once));
        }

        [Test]
        public void OnlyTheLatestIncidentsAreKept()
        {
            var history = new AccidentHistory();
            history.Add(Crash(-5000f, -5000f));
            for (int i = 0; i < AccidentHistory.Capacity; i++) history.Add(Crash(0f, 0f));
            Assert.That(history.Count, Is.EqualTo(AccidentHistory.Capacity));
            Assert.That(history.Spots().Count, Is.EqualTo(1), "the oldest made way");
        }

        [Test]
        public void TheLogRemembersWhereIncidentsHappenedAfterTheyAreClearedAndAcrossASave()
        {
            var log = new RoadIncidentLog();
            log.Begin(1, RoadIncidentKind.Crash, RoadIncidentSeverity.Serious, 100, 200, 30f, 40f);
            log.Begin(1, RoadIncidentKind.Crash, RoadIncidentSeverity.Fatal, 101, 200, 900f, 900f); // refused: already stopped
            log.Begin(2, RoadIncidentKind.FloodStall, RoadIncidentSeverity.DamageOnly, 110, ulong.MaxValue, 35f, 40f, 400);
            log.End(1);
            log.Clear();

            Assert.That(log.History.Count, Is.EqualTo(2));
            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true)) log.Write(w);
            bytes.Position = 0;
            RoadIncidentLog back;
            using (var r = new BinaryReader(bytes, System.Text.Encoding.UTF8, true)) back = RoadIncidentLog.Read(r);

            AccidentRecord[] records = back.History.Records.ToArray();
            Assert.That(records.Length, Is.EqualTo(2));
            Assert.That((records[0].X, records[0].Z, records[0].Kind, records[0].Severity, records[0].Tick),
                Is.EqualTo((30f, 40f, RoadIncidentKind.Crash, RoadIncidentSeverity.Serious, 100UL)));
            Assert.That(records[1].Kind, Is.EqualTo(RoadIncidentKind.FloodStall));
            Assert.That(back.History.Spots().Single().Count, Is.EqualTo(2));
        }

        [Test]
        public void ALogSavedBeforeTheHistoryReadsWithNone()
        {
            // Format 2: the totals, no incidents, no notices, and nothing after them.
            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
            {
                w.Write((byte)2);
                w.Write(5);
                w.Write(4);
                w.Write(0);
                w.Write(1);
                w.Write(0);
                w.Write(0);
            }

            bytes.Position = 0;
            using var r = new BinaryReader(bytes);
            RoadIncidentLog log = RoadIncidentLog.Read(r);
            Assert.That(log.Crashes, Is.EqualTo(4));
            Assert.That(log.History.Count, Is.EqualTo(0));
            Assert.That(log.NextId, Is.EqualTo(5));
        }
    }
}
