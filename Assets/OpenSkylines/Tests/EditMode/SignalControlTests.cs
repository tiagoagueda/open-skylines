using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Actuated and adaptive signals (issue #162): the junctions' running state alone.</summary>
    public class SignalControlTests
    {
        const int Second = SimConstants.TicksPerSecond;
        const int Amber = 3 * Second;
        const int AllRed = 2 * Second;

        /// <summary>Three stages: 20 s green each, at least 7 s, at most 40 s, one lane each.</summary>
        static SignalTiming Timing(SignalMode mode)
        {
            SignalTiming t = SignalTiming.Of(mode, 3, Amber, AllRed);
            for (int i = 0; i < 3; i++)
            {
                t.Green[i] = 20 * Second;
                t.Min[i] = 7 * Second;
                t.Max[i] = 40 * Second;
                t.Lanes[i] = 1;
            }

            return t;
        }

        static (int stage, SignalPhase phase, int left) At(SignalControl c, int junction, ulong tick)
        {
            Assert.That(c.TryState(junction, tick, out int stage, out SignalPhase phase, out int left), Is.True);
            return (stage, phase, left);
        }

        /// <summary>Steps the junction every tick in [from, to) with the same demand.</summary>
        static void Run(SignalControl c, SignalTiming timing, ulong from, ulong to, int[] demand, int junction = 4)
        {
            for (ulong t = from; t < to; t++)
            {
                c.Step(junction, t, timing, demand);
            }
        }

        [Test]
        public void ActuatedRestsOnGreenWhileNobodyElseWaits()
        {
            var c = new SignalControl();
            SignalTiming timing = Timing(SignalMode.Actuated);
            c.Start(4, 0, timing, 0, SignalPhase.Green, 7 * Second);
            Run(c, timing, 0, 600 * (ulong)Second, new[] { 0, 0, 0 });
            (int stage, SignalPhase phase, int left) = At(c, 4, 600 * (ulong)Second - 1);
            Assert.That((stage, phase), Is.EqualTo((0, SignalPhase.Green)), "nobody wants another stage: it stays green");
            Assert.That(left, Is.GreaterThanOrEqualTo(7 * Second - 1), "and promises its minimum ahead, so people may start across");
        }

        [Test]
        public void ActuatedSkipsStagesNobodyWants()
        {
            var c = new SignalControl();
            SignalTiming timing = Timing(SignalMode.Actuated);
            c.Start(4, 0, timing, 0, SignalPhase.Green, 7 * Second);
            var demand = new[] { 0, 0, 3 }; // only the third stage is wanted
            Run(c, timing, 0, 7 * Second, demand);
            Assert.That(At(c, 4, 7 * Second - 1).phase, Is.EqualTo(SignalPhase.Green), "the minimum green is kept");
            Run(c, timing, 7 * Second, 7 * Second + 1, demand);
            Assert.That(At(c, 4, 7 * Second).phase, Is.EqualTo(SignalPhase.Amber), "no traffic of its own: it ends at the minimum");
            ulong green = 7 * Second + Amber + AllRed;
            Run(c, timing, 7 * Second + 1, green + 1, demand);
            Assert.That(At(c, 4, green).stage, Is.EqualTo(2), "the second stage, wanted by nobody, is skipped");
            Assert.That(At(c, 4, green).phase, Is.EqualTo(SignalPhase.Green));
        }

        [Test]
        public void ActuatedExtendsWhileTrafficComesUpToTheMaximum()
        {
            var c = new SignalControl();
            SignalTiming timing = Timing(SignalMode.Actuated);
            c.Start(4, 0, timing, 0, SignalPhase.Green, 7 * Second);
            var demand = new[] { 2, 1, 0 }; // its own traffic keeps coming; the next stage waits
            Run(c, timing, 0, 39 * Second, demand);
            Assert.That(At(c, 4, 39 * Second - 1).phase, Is.EqualTo(SignalPhase.Green), "extended past the minimum");
            Run(c, timing, 39 * Second, 41 * Second, demand);
            Assert.That(At(c, 4, 41 * Second - 1).phase, Is.EqualTo(SignalPhase.Amber), "cut at the 40 s maximum");

            // Traffic stops coming: the extension runs out a few seconds later.
            var d = new SignalControl();
            d.Start(4, 0, timing, 0, SignalPhase.Green, 7 * Second);
            Run(d, timing, 0, 10 * Second, demand);
            Run(d, timing, 10 * Second, (ulong)(10 * Second + SignalControl.ExtensionTicks + 1), new[] { 0, 1, 0 });
            Assert.That(At(d, 4, 10 * Second + (ulong)SignalControl.ExtensionTicks).phase, Is.EqualTo(SignalPhase.Amber));
        }

        [Test]
        public void AdaptiveGivesTheBusyStageMoreGreen()
        {
            var c = new SignalControl();
            SignalTiming timing = Timing(SignalMode.Adaptive);
            c.Start(4, 0, timing, 0, SignalPhase.Green, 20 * Second);
            ulong t = 0;
            int lastStage = 0;
            for (; t < 1200 * (ulong)Second; t++)
            {
                c.Step(4, t, timing, null);
                (int stage, SignalPhase phase, _) = At(c, 4, t);
                // Stage 0 carries a vehicle every 2.5 s of its green, the others one every 10 s.
                if (phase == SignalPhase.Green && t % (ulong)(stage == 0 ? 5 * Second / 2 : 10 * Second) == 0)
                {
                    c.Served(4, stage);
                }

                lastStage = stage;
            }

            Assert.That(c.Recomputed, Is.GreaterThan(5), "the cycle was worked out again many times");
            Assert.That(c.TrySplit(4, 0, out int busy), Is.True);
            Assert.That(c.TrySplit(4, 1, out int quiet), Is.True);
            Assert.That(busy, Is.GreaterThan(quiet), "the busy stage has the longer green");
            Assert.That(busy, Is.InRange(7 * Second, 40 * Second));
            Assert.That(quiet, Is.InRange(7 * Second, 40 * Second));
            Assert.That(lastStage, Is.InRange(0, 2));
        }

        [Test]
        public void AnEmptyAdaptiveJunctionCyclesAtItsMinimums()
        {
            var c = new SignalControl();
            SignalTiming timing = Timing(SignalMode.Adaptive);
            c.Start(4, 0, timing, 0, SignalPhase.Green, 20 * Second);
            Run(c, timing, 0, 1200 * (ulong)Second, null);
            for (int i = 0; i < 3; i++)
            {
                Assert.That(c.TrySplit(4, i, out int split), Is.True);
                Assert.That(split, Is.LessThan(9 * Second), "no traffic: short greens");
            }
        }

        [Test]
        public void ASavedJunctionGoesOnAsIfNeverSaved()
        {
            SignalTiming timing = Timing(SignalMode.Actuated);
            var demand = new[] { 1, 0, 2 };
            var a = new SignalControl();
            a.Start(4, 0, timing, 0, SignalPhase.Green, 7 * Second);
            Run(a, timing, 0, 23 * Second, demand);

            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                a.Write(w);
            }

            stream.Position = 0;
            var b = new SignalControl();
            using (var r = new BinaryReader(stream))
            {
                b.Read(r, SignalControl.SaveVersion);
            }

            for (ulong t = 23 * (ulong)Second; t < 200 * (ulong)Second; t++)
            {
                demand[1] = t % 700 < 300 ? 1 : 0;
                a.Step(4, t, timing, demand);
                b.Step(4, t, timing, demand);
                Assert.That(At(b, 4, t), Is.EqualTo(At(a, 4, t)), $"tick {t}");
            }
        }

        [Test]
        public void JunctionsNoLongerControlledAreDropped()
        {
            var c = new SignalControl();
            SignalTiming timing = Timing(SignalMode.Adaptive);
            c.Start(1, 0, timing, 0, SignalPhase.Green, 10);
            c.Start(2, 0, timing, 0, SignalPhase.Green, 10);
            c.RemoveWhere((junction, stages) => junction == 2 || stages != 3);
            Assert.That(c.Has(1), Is.True);
            Assert.That(c.Has(2), Is.False);
            Assert.That(c.Count, Is.EqualTo(1));
        }
    }
}
