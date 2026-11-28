using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Kerbside loading and delivery windows (issue #182), the Unity-free parts: which
    /// deliveries stand in the traffic lane, the hours a window keeps lorries to, and the
    /// districts' windows in saved games.
    /// </summary>
    public class DeliveryWindowTests
    {
        [TearDown]
        public void Reset() => DeliveryWindows.RulesetDefault = null;

        [Test]
        public void OnlyKerbsideDeliveriesWithNoFreeLoadingBayStandInTheLane()
        {
            Assert.That(Deliveries.StandsInLane(BayKind.Kerbside, atLoadingZone: false, doubleParked: false), Is.True, "at the frontage, with no loading bay near");
            Assert.That(Deliveries.StandsInLane(BayKind.Kerbside, atLoadingZone: false, doubleParked: true), Is.True);
            Assert.That(Deliveries.StandsInLane(BayKind.Kerbside, atLoadingZone: true, doubleParked: true), Is.True, "the loading zone was full");
            Assert.That(Deliveries.StandsInLane(BayKind.Kerbside, atLoadingZone: true, doubleParked: false), Is.False, "in a loading bay");
            Assert.That(Deliveries.StandsInLane(BayKind.Yard, false, false), Is.False);
            Assert.That(Deliveries.StandsInLane(BayKind.Dock, false, false), Is.False);
        }

        [Test]
        public void AWindowIsOpenFromItsStartUntilItsEnd()
        {
            var w = new DeliveryWindow(7 * 60, 11 * 60);
            Assert.That(w.Limited, Is.True);
            Assert.That(w.IsOpen(6 * 60 + 59), Is.False);
            Assert.That(w.IsOpen(7 * 60), Is.True);
            Assert.That(w.IsOpen(10 * 60 + 59), Is.True);
            Assert.That(w.IsOpen(11 * 60), Is.False);
            Assert.That(w.MinutesUntilOpen(6 * 60), Is.EqualTo(60));
            Assert.That(w.MinutesUntilOpen(12 * 60), Is.EqualTo(19 * 60), "tomorrow morning");
            Assert.That(w.ToString(), Is.EqualTo("07:00-11:00"));
        }

        [Test]
        public void ANightWindowRunsPastMidnight()
        {
            var w = new DeliveryWindow(22 * 60, 6 * 60);
            Assert.That(w.IsOpen(23 * 60), Is.True);
            Assert.That(w.IsOpen(3 * 60), Is.True);
            Assert.That(w.IsOpen(6 * 60), Is.False);
            Assert.That(w.IsOpen(12 * 60), Is.False);
            Assert.That(w.MinutesUntilOpen(21 * 60 + 30), Is.EqualTo(30));
        }

        [Test]
        public void NoWindowAndVansNeverWait()
        {
            Assert.That(DeliveryWindow.AnyTime.Limited, Is.False);
            Assert.That(DeliveryWindow.AnyTime.IsOpen(3 * 60), Is.True);
            Assert.That(new DeliveryWindow(8 * 60, 8 * 60).Limited, Is.False, "from and to the same: all day");

            var w = new DeliveryWindow(7 * 60, 11 * 60);
            long midday = 12 * 3_600_000L;
            Assert.That(w.WaitMs(DeliveryVehicle.Van, midday), Is.EqualTo(0));
            Assert.That(w.WaitMs(DeliveryVehicle.RigidLorry, midday), Is.EqualTo(19 * 3_600_000L));
            Assert.That(w.WaitMs(DeliveryVehicle.ArticulatedLorry, 3 * 86_400_000L + 8 * 3_600_000L), Is.EqualTo(0), "open, any day");
            Assert.That(w.WaitMs(DeliveryVehicle.RigidLorry, 6 * 3_600_000L + 59 * 60_000L + 30_000L), Is.EqualTo(30_000L), "to the second");
        }

        [Test]
        public void TheRulesetGivesTheHoursOfANewWindow()
        {
            Assert.That(DeliveryWindows.Default, Is.EqualTo(DeliveryWindow.Typical));
            DeliveryWindows.RulesetDefault = new DeliveryWindow(6 * 60, 10 * 60 + 30);
            Assert.That(DeliveryWindows.Default.ToString(), Is.EqualTo("06:00-10:30"));
        }

        [Test]
        public void DistrictWindowsAreSavedAndOldSavesHaveNone()
        {
            var set = new DistrictSet();
            set.Create("Baixa", null, out byte baixa);
            set.Create("Alfama", null, out byte alfama);
            Assert.That(set.SetLorryWindow(baixa, new DeliveryWindow(7 * 60, 10 * 60)), Is.EqualTo(DistrictEdit.Ok));
            Assert.That(set.SetLorryWindow(99, DeliveryWindow.Typical), Is.EqualTo(DistrictEdit.Unknown));
            Assert.That(set.LorryWindowOf(DistrictSet.None).Limited, Is.False);

            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true)) set.Write(w);
            var back = new DistrictSet();
            bytes.Position = 0;
            using (var r = new BinaryReader(bytes)) back.Read(r);
            Assert.That(back.LorryWindowOf(baixa), Is.EqualTo(new DeliveryWindow(7 * 60, 10 * 60)));
            Assert.That(back.LorryWindowOf(alfama).Limited, Is.False);

            // Version 1 of core.districts: the districts alone.
            var old = new MemoryStream();
            using (var w = new BinaryWriter(old, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(1);
                w.Write((byte)1);
                w.Write("Baixa");
                w.Write(0x112233u);
            }

            var fromOld = new DistrictSet();
            old.Position = 0;
            using (var r = new BinaryReader(old)) fromOld.Read(r, 1);
            Assert.That(fromOld.Find(1).Name, Is.EqualTo("Baixa"));
            Assert.That(fromOld.LorryWindowOf(1).Limited, Is.False);
        }
    }
}
