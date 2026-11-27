using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Signal pre-emption for emergency vehicles (issue #157): the junctions' state machine alone.</summary>
    public class SignalPreemptionTests
    {
        const int Amber = 3 * SimConstants.TicksPerSecond;
        const int AllRed = 2 * SimConstants.TicksPerSecond;

        static (int stage, SignalPhase phase) At(SignalPreemption p, int junction, ulong tick)
        {
            Assert.That(p.TryState(junction, tick, out int stage, out SignalPhase phase, out _), Is.True, $"pre-empted at {tick}");
            return (stage, phase);
        }

        /// <summary>Calls every tick from <paramref name="from"/> to <paramref name="to"/>, moving the pre-emptions on as the traffic does.</summary>
        static void Run(SignalPreemption p, ulong from, ulong to, int junction = -1, int stage = 1)
        {
            for (ulong t = from; t < to; t++)
            {
                if (junction >= 0) p.Call(junction, stage, t, 0, SignalPhase.Green, 1000, Amber, AllRed);
                p.Update(t);
            }
        }

        [Test]
        public void TheGreenStageIsClearedBeforeTheCalledOneGoesGreen()
        {
            var p = new SignalPreemption();
            Assert.That(p.Call(7, 1, 100, 0, SignalPhase.Green, 900, Amber, AllRed), Is.True);
            Assert.That(At(p, 7, 100), Is.EqualTo((0, SignalPhase.Amber)), "the other stage's amber at once");
            Assert.That(At(p, 7, 100 + Amber), Is.EqualTo((0, SignalPhase.AllRed)));
            Assert.That(At(p, 7, 100 + Amber + AllRed), Is.EqualTo((1, SignalPhase.Green)));
            Assert.That(p.Preemptions, Is.EqualTo(1));
            Assert.That(p.CalledStage(7), Is.EqualTo(1));
            Assert.That(p.TryState(8, 100, out _, out _, out _), Is.False, "other junctions run their plans");
        }

        [Test]
        public void AnAmberOrAllRedUnderWayIsFinishedNotRestarted()
        {
            var p = new SignalPreemption();
            p.Call(1, 1, 100, 0, SignalPhase.Amber, 10, Amber, AllRed);
            Assert.That(At(p, 1, 109), Is.EqualTo((0, SignalPhase.Amber)));
            Assert.That(At(p, 1, 110), Is.EqualTo((0, SignalPhase.AllRed)));
            Assert.That(At(p, 1, 110 + AllRed), Is.EqualTo((1, SignalPhase.Green)));

            var q = new SignalPreemption();
            q.Call(1, 1, 100, 0, SignalPhase.AllRed, 4, Amber, AllRed);
            Assert.That(At(q, 1, 100), Is.EqualTo((0, SignalPhase.AllRed)));
            Assert.That(At(q, 1, 104), Is.EqualTo((1, SignalPhase.Green)));

            var r = new SignalPreemption();
            r.Call(1, 1, 100, 1, SignalPhase.Green, 4, Amber, AllRed);
            Assert.That(At(r, 1, 100), Is.EqualTo((1, SignalPhase.Green)), "already green: held, no clearance");
            Assert.That(r.TryState(1, 100, out _, out _, out int left) && left == 1, Is.True, "nobody starts across on a held green");
        }

        [Test]
        public void GreenIsHeldWhileCalledThenReleasedThroughAmberAndAllRed()
        {
            var p = new SignalPreemption();
            ulong green = (ulong)(Amber + AllRed);
            Run(p, 0, green + 300, junction: 3);
            Assert.That(At(p, 3, green + 299), Is.EqualTo((1, SignalPhase.Green)), "held while the vehicle calls");

            ulong last = green + 299;
            ulong release = last + (ulong)SignalPreemption.HoldTicks + 1;
            Run(p, green + 300, release + 1);
            Assert.That(At(p, 3, release), Is.EqualTo((1, SignalPhase.Amber)), "its own amber once nobody calls");
            Assert.That(p.CalledStage(3), Is.EqualTo(-1));
            Assert.That(p.Call(3, 1, release, 0, SignalPhase.Green, 10, Amber, AllRed), Is.False, "no going back to green mid-release");
            Run(p, release + 1, release + (ulong)(Amber + AllRed) + 1);
            Assert.That(p.TryState(3, release + (ulong)(Amber + AllRed), out _, out _, out _), Is.False, "back to its plan");
            Assert.That(p.Count, Is.Zero);
        }

        [Test]
        public void OneCallAtATimeAndAStuckVehicleCannotHoldGreenForEver()
        {
            var p = new SignalPreemption();
            Assert.That(p.Call(2, 1, 0, 0, SignalPhase.Green, 900, Amber, AllRed), Is.True);
            Assert.That(p.Call(2, 0, 1, 0, SignalPhase.Green, 900, Amber, AllRed), Is.False, "another stage waits its turn");

            ulong green = (ulong)(Amber + AllRed);
            ulong cut = green + (ulong)SignalPreemption.MaxGreenTicks;
            Run(p, 0, cut + 1, junction: 2);
            Assert.That(At(p, 2, cut), Is.EqualTo((1, SignalPhase.Amber)), "cut after the longest green");

            ulong over = cut + (ulong)(Amber + AllRed);
            Run(p, cut + 1, over + 1, junction: 2);
            Assert.That(p.TryState(2, over + 1, out _, out _, out _), Is.False, "the plan runs again");
            Assert.That(p.Call(2, 1, over + 1, 0, SignalPhase.Green, 900, Amber, AllRed), Is.False, "and is left alone a while");
            Run(p, over + 1, over + 2 + (ulong)SignalPreemption.CooldownTicks);
            Assert.That(p.Call(2, 1, over + 2 + (ulong)SignalPreemption.CooldownTicks, 0, SignalPhase.Green, 900, Amber, AllRed), Is.True);
        }

        [Test]
        public void SavedAndReadBackItCarriesOnTheSame()
        {
            var a = new SignalPreemption();
            a.Call(4, 1, 10, 0, SignalPhase.Green, 900, Amber, AllRed);
            a.Call(9, 0, 12, 1, SignalPhase.Amber, 20, Amber, AllRed);
            Run(a, 10, 40);

            var stream = new MemoryStream();
            a.Write(new BinaryWriter(stream));
            stream.Position = 0;
            var b = new SignalPreemption();
            b.Read(new BinaryReader(stream), SignalPreemption.SaveVersion);

            Assert.That(b.Count, Is.EqualTo(a.Count));
            Assert.That(b.Preemptions, Is.EqualTo(a.Preemptions));
            for (ulong t = 40; t < 40 + (ulong)(4 * SimConstants.TicksPerSecond * 10); t++)
            {
                a.Update(t);
                b.Update(t);
                foreach (int j in new[] { 4, 9 })
                {
                    bool sa = a.TryState(j, t, out int stA, out SignalPhase phA, out int lA);
                    bool sb = b.TryState(j, t, out int stB, out SignalPhase phB, out int lB);
                    Assert.That((sb, stB, phB, lB), Is.EqualTo((sa, stA, phA, lA)), $"junction {j} at {t}");
                }
            }

            Assert.That(b.Count, Is.Zero, "both released");
        }
    }
}
