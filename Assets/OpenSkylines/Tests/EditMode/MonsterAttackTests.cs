using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// God mode's giant-monster attack (issue #356): the kind is registered
    /// and god mode only, the Lodomar rises offshore of the nearest coast (or
    /// at the nearest edge), walks to the place, roams, goes back and is gone,
    /// deterministically and across a save; what it treads on; and its
    /// generated model (core.creatures, Tools/assets/creatures.py).
    /// </summary>
    public class MonsterAttackTests
    {
        const long Start = 1_800_000_000_000L;
        const long StepMs = DisasterTime.Minute;

        Core.Setup.GameSetup m_Setup;

        // The walk is timed by the game's pace: a day an hour here, so a minute's step is a few seconds of walking.
        [SetUp]
        public void PinThePace()
        {
            m_Setup = Core.Setup.GameSetup.Current;
            Core.Setup.GameSetup.Current = new Core.Setup.GameSetup { Pace = CalendarPace.DayPerHour };
        }

        [TearDown]
        public void RestoreTheSetup() => Core.Setup.GameSetup.Current = m_Setup;

        static DisasterSite Site(bool coast)
        {
            var site = new DisasterSite(-3000f, -3000f, 3000f, 3000f);
            if (coast)
            {
                // A shore along the south, the sea below it.
                for (int i = -5; i <= 5; i++) site.Add(DisasterFeatures.Coast, i * 500f, -2000f);
            }

            site.Add(DisasterFeatures.People, 100f, 200f);
            return site;
        }

        static DisasterScheduler Scheduler(bool coast = true, uint seed = 7)
        {
            var registry = new DisasterRegistry();
            registry.Register(new MonsterKind());
            return new DisasterScheduler(registry, seed)
            {
                Site = Site(coast),
                Settings = new DisasterSettings { Natural = true, Frequency = 5, GodMode = true },
            };
        }

        static Disaster Trigger(DisasterScheduler s, float x, float z, double severity = 0.5)
        {
            Disaster d = s.Start(DisasterIds.Monster, severity, new DisasterPlace(x, z), DisasterOrigin.ByHand, Start, out string reason);
            Assert.That(d, Is.Not.Null, reason);
            return d;
        }

        /// <summary>Steps the scheduler a minute at a time until the attack's impact ends (or a bound); the steps taken.</summary>
        static int RunImpact(DisasterScheduler s, Disaster d, ref long now, Action<MonsterWalk> each = null, int maxSteps = 100_000)
        {
            int steps = 0;
            while (d.Phase == DisasterPhase.Impact && steps < maxSteps)
            {
                now += StepMs;
                s.Step(now);
                steps++;
                if (d.Data is MonsterWalk w) each?.Invoke(w);
            }

            return steps;
        }

        [Test]
        public void TheMonsterIsAGodModeOnlyKindTheGameFindsByItself()
        {
            DisasterKind kind = DisasterRegistry.Default.Get(DisasterIds.Monster);
            Assert.That(kind, Is.InstanceOf<MonsterKind>());
            Assert.That(kind.GodModeOnly, Is.True);
            Assert.That(kind.Hazards & DisasterHazard.Impact, Is.EqualTo(DisasterHazard.Impact));

            // Never by itself, whatever the frequency.
            DisasterScheduler s = Scheduler();
            Assert.That(s.YearlyRate(s.Registry.Get(DisasterIds.Monster)), Is.Zero);
            long now = Start;
            s.Step(now);
            for (int i = 0; i < 24 * 365; i++) s.Step(now += DisasterTime.Hour);
            Assert.That(s.Active, Is.Empty);
            Assert.That(s.History, Is.Empty);

            // By hand only in god mode.
            Assert.That(s.CannotTrigger(DisasterIds.Monster), Is.Null);
            s.Settings = new DisasterSettings { Natural = true, Frequency = 1, GodMode = false };
            Assert.That(s.CannotTrigger(DisasterIds.Monster), Is.Not.Null);
        }

        [Test]
        public void ItRisesOffshoreOfTheNearestCoastOrAtTheNearestEdge()
        {
            DisasterScheduler s = Scheduler(coast: true);
            Disaster d = Trigger(s, 400f, 300f);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact), "no warning: it strikes at once");
            var w = (MonsterWalk)d.Data;
            Assert.That(w.Stage, Is.EqualTo(MonsterStage.Arriving));
            Assert.That(w.EntryX, Is.EqualTo(500f).Within(40f), "off the coast spot nearest the target, straight out from it");
            Assert.That(w.EntryZ, Is.LessThan(-2000f - 400f), "out at sea, beyond the shore");

            DisasterScheduler inland = Scheduler(coast: false);
            var w2 = (MonsterWalk)Trigger(inland, 2500f, 100f).Data;
            Assert.That(w2.EntryX, Is.EqualTo(3000f), "the east edge is nearest");
            Assert.That(w2.EntryZ, Is.EqualTo(100f));
        }

        [Test]
        public void WithNoPlaceItComesForWherePeopleLive()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(DisasterIds.Monster, 0.5, null, DisasterOrigin.ByHand, Start, out string reason);
            Assert.That(d, Is.Not.Null, reason);
            Assert.That(d.Place.X, Is.EqualTo(100f));
            Assert.That(d.Place.Z, Is.EqualTo(200f));
            Assert.That(d.RadiusM, Is.GreaterThan(MonsterSpecies.Lodomar.RoamM * 0.5f));
        }

        [Test]
        public void ItWalksInRoamsGoesBackAndTheAttackEnds()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = Trigger(s, 0f, 0f);
            long now = Start;
            s.Step(now);
            var stages = new HashSet<MonsterStage>();
            float closest = float.MaxValue;
            int steps = RunImpact(s, d, ref now, w =>
            {
                stages.Add(w.Stage);
                closest = Math.Min(closest, (float)Math.Sqrt(w.X * w.X + w.Z * w.Z));
            });

            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Aftermath), $"still striking after {steps} steps");
            Assert.That(stages, Has.Member(MonsterStage.Rampaging).And.Member(MonsterStage.Leaving).And.Member(MonsterStage.Gone));
            Assert.That(closest, Is.LessThan(MonsterWalk.ArriveM + 1f), "it reached the place it came for");
            var walk = (MonsterWalk)d.Data;
            Assert.That(Math.Abs(walk.X - walk.EntryX) + Math.Abs(walk.Z - walk.EntryZ), Is.LessThan(2 * MonsterWalk.ArriveM), "back where it rose");
            Assert.That(walk.Footfalls, Is.GreaterThan(100));
            Assert.That(walk.AgeS, Is.LessThan(MonsterWalk.MaxAgeS), "ended by its walk, not the bound");

            // It strikes for as long as it walks on the movement clock: some minutes of play, many game hours at a day an hour.
            double movementS = MonsterKind.MovementSeconds(d.AftermathMs - d.ImpactMs, CalendarPace.DayPerHour);
            Assert.That(movementS, Is.EqualTo(walk.AgeS).Within(MonsterKind.MovementSeconds(StepMs, CalendarPace.DayPerHour) * 2));

            // Then the aftermath runs out and it is history.
            for (int i = 0; i < 5 * 24 * 60 && d.Active; i++) s.Step(now += StepMs);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Over));
            Assert.That(s.History, Has.Member(d));
            Assert.That(d.IntensityAt(walk.X, walk.Z, now), Is.Zero);
        }

        [Test]
        public void ItTreadsDownWhatIsUnderItAndNothingFarAway()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = Trigger(s, 0f, 0f);
            long now = Start;
            s.Step(now);
            for (int i = 0; i < 20; i++) s.Step(now += StepMs);
            var w = (MonsterWalk)d.Data;
            Assert.That(w.Stage, Is.Not.EqualTo(MonsterStage.Gone));
            Assert.That(d.IntensityAt(w.X, w.Z, now), Is.EqualTo(1f), "under its body");
            Assert.That(d.IntensityAt(w.X + 2000f, w.Z + 2000f, now), Is.Zero, "far away");

            // Swept along its last step: the ground between where it was and where it is.
            float midX = (w.X + w.PrevX) * 0.5f, midZ = (w.Z + w.PrevZ) * 0.5f;
            Assert.That(d.IntensityAt(midX, midZ, now), Is.EqualTo(1f));

            // Beside it, off to its flank by more than its width and a half: untouched.
            float sideX = (float)Math.Cos(w.Yaw), sideZ = -(float)Math.Sin(w.Yaw);
            float off = MonsterSpecies.Lodomar.WidthM * 1.5f;
            Assert.That(w.IntensityAt(w.PrevX + sideX * off, w.PrevZ + sideZ * off), Is.Zero);
        }

        [Test]
        public void ADamagePassCoversAllTheGroundWalkedSinceTheLast()
        {
            MonsterWalk w = MonsterWalk.Begin(MonsterSpecies.Lodomar, Site(false), 0f, 0f);
            var random = new DisasterRandom(3);
            float startX = w.X, startZ = w.Z;
            for (int i = 0; i < 10; i++) w.Step(2, ref random);
            Assert.That(w.SweptM, Is.GreaterThan(100f));
            Assert.That(w.IntensityAt(startX, startZ), Is.Zero, "the last step alone is far from where it started");
            Assert.That(w.SweptIntensityAt(startX, startZ), Is.EqualTo(1f), "the pass covers it");
            (float minX, float minZ, float maxX, float maxZ) = w.SweptBounds();
            Assert.That(startX, Is.InRange(minX, maxX));
            Assert.That(startZ, Is.InRange(minZ, maxZ));
            w.MarkSwept();
            Assert.That(w.SweptM, Is.Zero);
            Assert.That(w.SweptIntensityAt(startX, startZ), Is.Zero, "then the next pass starts afresh");
        }

        [Test]
        public void FeetComeDownFourTimesAStride()
        {
            MonsterWalk w = MonsterWalk.Begin(MonsterSpecies.Lodomar, Site(false), 0f, 0f);
            var random = new DisasterRandom(1);
            var feet = new List<MonsterFootfall>();
            w.Step(60, ref random, feet);
            double strides = w.Travelled / MonsterSpecies.Lodomar.StrideM;
            Assert.That(feet.Count, Is.EqualTo(w.Footfalls));
            Assert.That(feet.Count, Is.EqualTo((int)Math.Floor(strides * 4)).Within(1));
            Assert.That(feet.Select(f => f.Foot).Distinct().Count(), Is.EqualTo(4), "all four feet");
            foreach (MonsterFootfall f in feet)
            {
                Assert.That(Math.Sqrt((f.X - w.X) * (f.X - w.X) + (f.Z - w.Z) * (f.Z - w.Z)), Is.LessThan(MonsterSpecies.Lodomar.LengthM * 0.5f + w.Travelled));
            }
        }

        [Test]
        public void TheSameSeedWalksTheSameWayAndASaveCarriesOn()
        {
            DisasterScheduler a = Scheduler(seed: 11), b = Scheduler(seed: 11);
            Disaster da = Trigger(a, 300f, -200f), db = Trigger(b, 300f, -200f);
            long now = Start;
            a.Step(now);
            b.Step(now);
            for (int i = 0; i < 200; i++)
            {
                now += StepMs;
                a.Step(now);
                b.Step(now);
            }

            var wa = (MonsterWalk)da.Data;
            var wb = (MonsterWalk)db.Data;
            Assert.That(wa.Stage, Is.EqualTo(MonsterStage.Rampaging), "the test reaches the roaming");
            Assert.That((wa.X, wa.Z, wa.Yaw, wa.GoalX, wa.GoalZ), Is.EqualTo((wb.X, wb.Z, wb.Yaw, wb.GoalX, wb.GoalZ)));

            // Save a mid-attack, read it into a fresh scheduler, and both walk on alike.
            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) a.Write(bw);
                bytes = ms.ToArray();
            }

            DisasterScheduler c = Scheduler(seed: 11);
            using (var br = new BinaryReader(new MemoryStream(bytes))) c.Read(br);
            Disaster dc = c.Get(da.Id);
            Assert.That(dc, Is.Not.Null);
            var wc = (MonsterWalk)dc.Data;
            Assert.That((wc.X, wc.Z, wc.Stage, wc.RampageLeftS, wc.Footfalls), Is.EqualTo((wa.X, wa.Z, wa.Stage, wa.RampageLeftS, wa.Footfalls)));
            for (int i = 0; i < 200; i++)
            {
                now += StepMs;
                a.Step(now);
                c.Step(now);
            }

            wa = (MonsterWalk)da.Data;
            wc = (MonsterWalk)dc.Data;
            Assert.That((wc.X, wc.Z, wc.Yaw, wc.Stage), Is.EqualTo((wa.X, wa.Z, wa.Yaw, wa.Stage)));
        }

        [Test]
        public void EndingItEarlySendsTheMonsterAway()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = Trigger(s, 0f, 0f);
            long now = Start;
            s.Step(now);
            s.Step(now += StepMs);
            Assert.That(s.End(d.Id, now), Is.True);
            Assert.That(((MonsterWalk)d.Data).Gone, Is.True);
            Assert.That(d.Active, Is.False);
        }

        [Test]
        public void AWorseAttackRoamsLongerAndWider()
        {
            MonsterWalk mild = MonsterWalk.Begin(MonsterSpecies.Lodomar, Site(true), 0f, 0f, 0);
            MonsterWalk worst = MonsterWalk.Begin(MonsterSpecies.Lodomar, Site(true), 0f, 0f, 1);
            Assert.That(worst.RampageLeftS, Is.EqualTo(mild.RampageLeftS * 3).Within(0.01f));
            Assert.That(worst.RoamM, Is.EqualTo(mild.RoamM * 3).Within(0.01f));
        }

        // ------------------------------------------------------------------ the model

        const string Pack = "core.creatures";

        static string PackageFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string dir = Path.GetFullPath(start); dir != null; dir = Path.GetDirectoryName(dir))
                {
                    string candidate = Path.Combine(dir, "Assets", "StreamingAssets", "Packages", Pack);
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            Assert.Fail($"{Pack} not found; run python3 Tools/assets/creatures.py");
            return null;
        }

        [Test]
        public void TheLodomarsModelPassesTheChecksAndWalksOnFourLegs()
        {
            using ModPackage package = ModPackage.Open(PackageFolder());
            var errors = new List<string>();
            List<AssetDefinition> assets = AssetDefinition.ReadAll(package, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            string[] id = MonsterSpecies.Lodomar.Asset.Split('/');
            Assert.That(package.Id, Is.EqualTo(id[0]));
            AssetDefinition lodomar = assets.Single(a => a.Id == id[1]);
            Assert.That(lodomar.Id, Does.StartWith(MonsterSpecies.AssetPrefix), "kept out of the props menu");
            Assert.That(lodomar.Type, Is.EqualTo(BuildingType.Prop));

            GltfInfo model = GltfInfo.Read(package.ReadBytes($"{AssetDefinition.Folder}/{lodomar.Id}/{lodomar.Model}"));
            List<string> problems = AssetChecks.Run(lodomar, model).Where(c => c.Severity == CheckSeverity.Error).Select(c => c.ToString()).ToList();
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
            Assert.That(lodomar.HeightMetres, Is.InRange(30, 60), "the height of a tower block");
            Assert.That(lodomar.DepthMetres, Is.EqualTo(MonsterSpecies.Lodomar.LengthM).Within(2), "the species' length is the model's");
            Assert.That(lodomar.WidthMetres, Is.EqualTo(MonsterSpecies.Lodomar.WidthM).Within(1), "and its width");

            var parts = model.NodeNames.Select(ModelMotion.FromNodeName).ToList();
            foreach (PartMotion leg in new[] { PartMotion.LegLeft, PartMotion.LegRight, PartMotion.ArmLeft, PartMotion.ArmRight })
            {
                Assert.That(parts.Count(p => p == leg), Is.EqualTo(1), $"one {leg}");
            }
        }
    }
}
