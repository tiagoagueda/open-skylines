using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Transit priority at signals (#430): when a tram or a bus asks for green, and how long a junction serves it.</summary>
    public class TransitPriorityTests
    {
        const int Second = SimConstants.TicksPerSecond;
        const int Amber = 3 * Second;
        const int AllRed = 2 * Second;

        [Test]
        public void TramsGoBeforeBusesOnTheirLanesAndBusesBeforeTraffic()
        {
            Assert.That(TransitPriority.LevelOf(tram: true, bus: false, onBusLane: false), Is.EqualTo(TransitLevel.Tram));
            Assert.That(TransitPriority.LevelOf(tram: false, bus: true, onBusLane: true), Is.EqualTo(TransitLevel.Bus));
            Assert.That(TransitPriority.LevelOf(tram: false, bus: true, onBusLane: false), Is.EqualTo(TransitLevel.None), "a bus in mixed traffic has none");
            Assert.That(TransitPriority.LevelOf(tram: false, bus: false, onBusLane: true), Is.EqualTo(TransitLevel.None));
            Assert.That(TransitLevel.Tram, Is.GreaterThan(TransitLevel.Bus));
        }

        [Test]
        public void TheModesAreATable()
        {
            Assert.That(TransitPriority.LevelOf("tram", onOwnLane: true), Is.EqualTo(TransitLevel.Tram));
            Assert.That(TransitPriority.LevelOf("tram", onOwnLane: false), Is.EqualTo(TransitLevel.Tram));
            Assert.That(TransitPriority.LevelOf("bus", onOwnLane: true), Is.EqualTo(TransitLevel.Bus));
            Assert.That(TransitPriority.LevelOf("bus", onOwnLane: false), Is.EqualTo(TransitLevel.None));
            Assert.That(TransitPriority.LevelOf("car", onOwnLane: true), Is.EqualTo(TransitLevel.None), "a mode not listed has none");
            Assert.That(TransitPriority.For("tram").RightOfWay, Is.True);
            Assert.That(TransitPriority.For("bus").QueueJumps, Is.True);
            Assert.That(TransitPriority.For("car").Mode, Is.Null);
        }

        [Test]
        public void EachJunctionServesWhatItsSettingSays()
        {
            // As the rules say.
            Assert.That(TransitPriority.Serves(TransitPrioritySetting.Auto, TransitLevel.Bus, rulesetOn: true), Is.True);
            Assert.That(TransitPriority.Serves(TransitPrioritySetting.Auto, TransitLevel.Tram, rulesetOn: false), Is.False);

            // Whatever the rules say.
            Assert.That(TransitPriority.Serves(TransitPrioritySetting.Off, TransitLevel.Tram, rulesetOn: true), Is.False);
            Assert.That(TransitPriority.Serves(TransitPrioritySetting.Trams, TransitLevel.Tram, rulesetOn: false), Is.True);
            Assert.That(TransitPriority.Serves(TransitPrioritySetting.Trams, TransitLevel.Bus, rulesetOn: true), Is.False, "trams only");
            Assert.That(TransitPriority.Serves(TransitPrioritySetting.TramsAndBuses, TransitLevel.Bus, rulesetOn: false), Is.True);
            Assert.That(TransitPriority.Serves(TransitPrioritySetting.TramsAndBuses, TransitLevel.None, rulesetOn: true), Is.False, "never general traffic");

            Assert.That(TransitPriority.RightOfWay(TransitPrioritySetting.Auto, rulesetOn: false), Is.False);
            Assert.That(TransitPriority.RightOfWay(TransitPrioritySetting.Trams, rulesetOn: false), Is.True);
            Assert.That(TransitPriority.RightOfWay(TransitPrioritySetting.Off, rulesetOn: true), Is.False);

            Assert.That(TransitPriority.HasQueueJumps(TransitPrioritySetting.TramsAndBuses), Is.True);
            Assert.That(TransitPriority.HasQueueJumps(TransitPrioritySetting.Auto), Is.False, "a queue jump is something the player builds");
        }

        [Test]
        public void DelaysAreCountedPerJunctionAndGroup()
        {
            var delays = new JunctionDelays(3);
            delays.Record(1, DelayGroup.Tram, 2 * Second);
            delays.Record(1, DelayGroup.Tram, 4 * Second);
            delays.Record(1, DelayGroup.General, 30 * Second);
            delays.Record(2, DelayGroup.Bus, 10 * Second);
            delays.Record(7, DelayGroup.Bus, 10 * Second); // no such junction: ignored
            delays.Record(-1, DelayGroup.Bus, 10 * Second);

            Assert.That(delays.At(1, DelayGroup.Tram), Is.EqualTo((2, 3f)));
            Assert.That(delays.At(1, DelayGroup.General), Is.EqualTo((1, 30f)));
            Assert.That(delays.At(0, DelayGroup.Tram), Is.EqualTo((0, 0f)));
            Assert.That(delays.At(9, DelayGroup.Tram), Is.EqualTo((0, 0f)));
            Assert.That(delays.All(DelayGroup.Bus), Is.EqualTo((1, 10f)));
        }

        [Test]
        public void ItsOwnGreenIsHeldOnlyWhenItWouldEndFirst()
        {
            // Green for its stage, 20 s left, the tram 5 s away: nothing to do.
            Assert.That(TransitPriority.ShouldCall(1, 5 * Second, 1, SignalPhase.Green, 20 * Second, 10 * Second, 7 * Second, Amber, AllRed), Is.False);

            // 3 s left, the tram 5 s away: the green is held for it.
            Assert.That(TransitPriority.ShouldCall(1, 5 * Second, 1, SignalPhase.Green, 3 * Second, 20 * Second, 7 * Second, Amber, AllRed), Is.True);
        }

        [Test]
        public void AnotherGreenEndsEarlyOnlyAfterItsShortestGreen()
        {
            // Stage 0 green for 3 s of its shortest 7: it keeps it.
            Assert.That(TransitPriority.ShouldCall(1, 4 * Second, 0, SignalPhase.Green, 20 * Second, 3 * Second, 7 * Second, Amber, AllRed), Is.False);

            // Shown 10 s: cut short for the tram.
            Assert.That(TransitPriority.ShouldCall(1, 4 * Second, 0, SignalPhase.Green, 20 * Second, 10 * Second, 7 * Second, Amber, AllRed), Is.True);

            // Not so early that the green would stand waiting for it.
            Assert.That(TransitPriority.ShouldCall(1, 60 * Second, 0, SignalPhase.Green, 20 * Second, 10 * Second, 7 * Second, Amber, AllRed), Is.False);
        }

        [Test]
        public void AServedJunctionHoldsAtMostItsLimitThenRunsItsPlanAWhile()
        {
            SignalPreemption served = TransitPriority.NewServed();
            Assert.That(served.Call(4, 1, 0, 1, SignalPhase.Green, 2 * Second, Amber, AllRed), Is.True, "an extension of the green showing");
            Assert.That(served.TryState(4, 0, out int stage, out SignalPhase phase, out _), Is.True);
            Assert.That((stage, phase), Is.EqualTo((1, SignalPhase.Green)));

            // The tram keeps calling for longer than the limit: the green ends all the same.
            ulong t = 0;
            for (; t < (ulong)(TransitPriority.MaxGreenTicks + Amber + AllRed + 2); t++)
            {
                served.Call(4, 1, t, 1, SignalPhase.Green, 0, Amber, AllRed);
                served.Update(t);
            }

            Assert.That(served.IsPreempted(4, t), Is.False, "back on its plan");
            Assert.That(served.IsCoolingDown(4), Is.True);
            Assert.That(served.Call(4, 1, t, 1, SignalPhase.Green, 0, Amber, AllRed), Is.False, "no transit green while it cools down");

            // A quiet release cools down too (unlike an emergency pre-emption): general traffic keeps most of its time.
            SignalPreemption quiet = TransitPriority.NewServed();
            quiet.Call(5, 0, 0, 0, SignalPhase.Green, Second, Amber, AllRed);
            for (t = 0; t < (ulong)(TransitPriority.HoldTicks + Amber + AllRed + 4); t++)
            {
                quiet.Update(t);
            }

            Assert.That(quiet.IsCoolingDown(5), Is.True);
            for (; t < (ulong)(TransitPriority.HoldTicks + Amber + AllRed + 6 + TransitPriority.CooldownTicks); t++)
            {
                quiet.Update(t);
            }

            Assert.That(quiet.Has(5), Is.False, "the cooldown is over");
            Assert.That(quiet.Call(5, 0, t, 0, SignalPhase.Green, Second, Amber, AllRed), Is.True);
        }

        [Test]
        public void EmergencyPreemptionStillCoolsDownOnlyAfterAGreenCutShort()
        {
            var p = new SignalPreemption();
            p.Call(1, 0, 0, 0, SignalPhase.Green, Second, Amber, AllRed);
            ulong t = 0;
            for (; t < (ulong)(SignalPreemption.HoldTicks + Amber + AllRed + 4); t++)
            {
                p.Update(t);
            }

            Assert.That(p.Has(1), Is.False, "a quiet release hands the junction straight back");
        }

        [Test]
        public void ServedJunctionsSaveAndLoad()
        {
            SignalPreemption served = TransitPriority.NewServed();
            served.Call(9, 2, 100, 0, SignalPhase.Green, 30 * Second, Amber, AllRed);
            served.Update(100);
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                served.Write(w);
            }

            stream.Position = 0;
            SignalPreemption back = TransitPriority.NewServed();
            using (var r = new BinaryReader(stream))
            {
                back.Read(r, SignalPreemption.SaveVersion);
            }

            for (ulong t = 101; t < 101 + (ulong)(Amber + AllRed + 5 * Second); t++)
            {
                served.Update(t);
                back.Update(t);
                Assert.That(back.TryState(9, t, out int s1, out SignalPhase p1, out int l1), Is.EqualTo(served.TryState(9, t, out int s0, out SignalPhase p0, out int l0)));
                Assert.That((s1, p1, l1), Is.EqualTo((s0, p0, l0)), $"the same at tick {t}");
            }
        }
    }
}
