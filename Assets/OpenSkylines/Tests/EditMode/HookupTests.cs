using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>A building never connected to a network is told from one with an outage, and warned of once.</summary>
    public class HookupTests
    {
        static readonly long Start = GameCalendar.ToMilliseconds(2026, 1, 1);

        [Test]
        public void AnyServiceButNotConnectedMeansReached()
        {
            Assert.That(Hookup.Reached(PowerService.NotConnected, WaterService.NotConnected, DrainService.NotConnected), Is.EqualTo(HookupNetworks.None));
            Assert.That(Hookup.Reached(PowerService.On, WaterService.Ok, DrainService.Ok), Is.EqualTo(HookupNetworks.All));
            Assert.That(Hookup.Reached(PowerService.Tripped, WaterService.Dry, DrainService.NoOutlet), Is.EqualTo(HookupNetworks.All),
                "a trip, a dry main or a sewer leading nowhere is an outage, not a missing connection");
            Assert.That(Hookup.Reached(PowerService.Shed, WaterService.NotConnected, DrainService.BackedUp),
                Is.EqualTo(HookupNetworks.Power | HookupNetworks.Sewage));
        }

        [Test]
        public void NeverConnectedOnlyAfterTheGracePeriod()
        {
            var s = new HookupState();
            Assert.That(s.NeverConnected(HookupNetworks.All, Start), Is.EqualTo(HookupNetworks.None), "not looked at yet");

            s.Observe(HookupNetworks.None, Start);
            Assert.That(s.NeverConnected(HookupNetworks.All, Start + Hookup.GraceMs - 1), Is.EqualTo(HookupNetworks.None), "still new");
            Assert.That(s.NeverConnected(HookupNetworks.All, Start + Hookup.GraceMs), Is.EqualTo(HookupNetworks.All));

            s.Observe(HookupNetworks.None, Start + Hookup.GraceMs);
            Assert.That(s.SinceMs, Is.EqualTo(Start), "the grace runs from when it was first seen");
        }

        [Test]
        public void OnlyTheNetworksTheCityHasAreExpected()
        {
            var s = new HookupState();
            s.Observe(HookupNetworks.Power, Start);
            long later = Start + Hookup.GraceMs;
            Assert.That(s.NeverConnected(HookupNetworks.Power, later), Is.EqualTo(HookupNetworks.None), "no water mains or sewers in the city");
            Assert.That(s.NeverConnected(HookupNetworks.Power | HookupNetworks.Water, later), Is.EqualTo(HookupNetworks.Water));
        }

        [Test]
        public void AnOutageLaterIsNotANeverConnectedBuilding()
        {
            var s = new HookupState();
            s.Observe(HookupNetworks.All, Start);

            // The line is removed: nothing reaches it any more.
            s.Observe(HookupNetworks.None, Start + GameCalendar.MsPerDay);
            Assert.That(s.NeverConnected(HookupNetworks.All, Start + 2 * GameCalendar.MsPerDay), Is.EqualTo(HookupNetworks.None));
        }

        [Test]
        public void EachBuildingIsReportedOnceAndWarningsADayApart()
        {
            var s = new HookupState();
            s.Observe(HookupNetworks.Power, Start);
            long later = Start + Hookup.GraceMs;
            Assert.That(s.Unreported(HookupNetworks.All, later), Is.EqualTo(HookupNetworks.Water | HookupNetworks.Sewage));

            s.Warned |= s.Unreported(HookupNetworks.All, later);
            Assert.That(s.Unreported(HookupNetworks.All, later + GameCalendar.MsPerDay), Is.EqualTo(HookupNetworks.None));
            Assert.That(s.NeverConnected(HookupNetworks.All, later), Is.EqualTo(HookupNetworks.Water | HookupNetworks.Sewage), "still shown on the map");

            Assert.That(Hookup.MayWarn(0, null, later), Is.False, "nothing new");
            Assert.That(Hookup.MayWarn(3, null, later), Is.True);
            Assert.That(Hookup.MayWarn(3, later, later + Hookup.WarnIntervalMs - 1), Is.False, "too soon after the last");
            Assert.That(Hookup.MayWarn(3, later, later + Hookup.WarnIntervalMs), Is.True);
        }
    }
}
