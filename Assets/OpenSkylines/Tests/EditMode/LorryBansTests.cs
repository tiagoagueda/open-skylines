using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Politics.Policies;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Heavy-traffic and lorry bans (issue #167, <see cref="LorryBans"/>): the store, its save and the policies' part.</summary>
    public class LorryBansTests
    {
        [Test]
        public void ARoadsBanIsSetChangedAndLifted()
        {
            var bans = new LorryBans();
            uint before = bans.Revision;
            Assert.That(bans.IsEmpty, Is.True);
            Assert.That(bans.OfRoad(7), Is.EqualTo(LorryBan.None));

            Assert.That(bans.SetRoad(7, LorryBan.ExceptAccess), Is.True);
            Assert.That(bans.OfRoad(7), Is.EqualTo(LorryBan.ExceptAccess));
            Assert.That(bans.Revision, Is.Not.EqualTo(before));

            uint set = bans.Revision;
            Assert.That(bans.SetRoad(7, LorryBan.ExceptAccess), Is.False, "the same ban again changes nothing");
            Assert.That(bans.Revision, Is.EqualTo(set));

            Assert.That(bans.SetRoad(7, LorryBan.All), Is.True);
            Assert.That(bans.OfRoad(7), Is.EqualTo(LorryBan.All));
            Assert.That(bans.SetRoad(7, LorryBan.None), Is.True);
            Assert.That(bans.IsEmpty, Is.True);
            Assert.That(bans.SetRoad(8, LorryBan.None), Is.False);
        }

        [Test]
        public void ARoadTakesTheStricterOfItsOwnBanAndItsDistricts()
        {
            var bans = new LorryBans();
            bans.SetRoad(1, LorryBan.ExceptAccess);
            Assert.That(bans.For(1, LorryBan.None), Is.EqualTo(LorryBan.ExceptAccess));
            Assert.That(bans.For(1, LorryBan.All), Is.EqualTo(LorryBan.All));
            Assert.That(bans.For(2, LorryBan.ExceptAccess), Is.EqualTo(LorryBan.ExceptAccess));
            Assert.That(bans.For(2, LorryBan.None), Is.EqualTo(LorryBan.None));
            Assert.That(LorryBans.Clean((LorryBan)9), Is.EqualTo(LorryBan.All), "an unknown ban counts as the strictest");
        }

        [Test]
        public void ABanSetsWhoMayUseALane()
        {
            VehicleMask road = VehicleMask.Car | VehicleMask.Taxi | VehicleMask.Lorry | VehicleMask.Bus;
            Assert.That(LorryBans.AllowedOn(road, LorryBan.None), Is.EqualTo(road));
            Assert.That(LorryBans.AllowedOn(road, LorryBan.ExceptAccess), Is.EqualTo(road), "lorries may still drive in");
            Assert.That(LorryBans.AllowedOn(road, LorryBan.All), Is.EqualTo(road & ~VehicleMask.Lorry));

            Assert.That(LorryBans.AccessOnlyOn(road, LorryBan.ExceptAccess), Is.EqualTo(VehicleMask.Lorry));
            Assert.That(LorryBans.AccessOnlyOn(road, LorryBan.All), Is.EqualTo(VehicleMask.None), "kept out, not let in for access");
            Assert.That(LorryBans.AccessOnlyOn(road, LorryBan.None), Is.EqualTo(VehicleMask.None));
            Assert.That(LorryBans.AccessOnlyOn(VehicleMask.Bus | VehicleMask.Taxi, LorryBan.ExceptAccess), Is.EqualTo(VehicleMask.None),
                "a bus lane carries no lorries to let in");
            Assert.That(LorryBans.AccessOnlyOn(VehicleMask.Pedestrian, LorryBan.ExceptAccess), Is.EqualTo(VehicleMask.None));
        }

        [Test]
        public void OnlyDrivingIntoAnAccessOnlyRoadCosts()
        {
            Assert.That(LorryBans.EntryPenalty(false, true), Is.EqualTo(LorryBans.AccessPenaltySeconds), "entering the area");
            Assert.That(LorryBans.EntryPenalty(true, true), Is.EqualTo(0f), "driving on inside it");
            Assert.That(LorryBans.EntryPenalty(true, false), Is.EqualTo(0f), "leaving it");
            Assert.That(LorryBans.EntryPenalty(false, false), Is.EqualTo(0f));
            Assert.That(LorryBans.AccessPenaltySeconds, Is.GreaterThanOrEqualTo(300f), "through lorries take real detours round it");
        }

        [Test]
        public void TheBansSaveToTheSameBytesAndReadBack()
        {
            var a = new LorryBans();
            a.SetRoad(900, LorryBan.All);
            a.SetRoad(5, LorryBan.ExceptAccess);
            var b = new LorryBans();
            b.SetRoad(5, LorryBan.ExceptAccess);
            b.SetRoad(900, LorryBan.All);
            byte[] bytesA = Bytes(a), bytesB = Bytes(b);
            Assert.That(bytesA, Is.EqualTo(bytesB), "key order, whatever order they were set in");

            var read = new LorryBans();
            read.SetRoad(77, LorryBan.All);
            uint revision = read.Revision;
            using (var r = new BinaryReader(new MemoryStream(bytesA)))
            {
                read.Read(r, LorryBans.Version);
            }

            Assert.That(read.RoadCount, Is.EqualTo(2));
            Assert.That(read.OfRoad(5), Is.EqualTo(LorryBan.ExceptAccess));
            Assert.That(read.OfRoad(900), Is.EqualTo(LorryBan.All));
            Assert.That(read.OfRoad(77), Is.EqualTo(LorryBan.None), "replaced, not merged");
            Assert.That(read.Revision, Is.Not.EqualTo(revision));
            Assert.That(Bytes(read), Is.EqualTo(bytesA));
        }

        [Test]
        public void ABrokenSaveIsRefused()
        {
            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
            {
                w.Write(-3);
            }

            bytes.Position = 0;
            Assert.Throws<InvalidDataException>(() => new LorryBans().Read(new BinaryReader(bytes)));
        }

        [Test]
        public void BansOfRoadsThatAreGoneAreLifted()
        {
            var bans = new LorryBans();
            bans.SetRoad(1, LorryBan.All);
            bans.SetRoad(2, LorryBan.ExceptAccess);
            uint revision = bans.Revision;
            Assert.That(bans.Prune(k => k == 2), Is.EqualTo(1));
            Assert.That(bans.OfRoad(1), Is.EqualTo(LorryBan.None));
            Assert.That(bans.OfRoad(2), Is.EqualTo(LorryBan.ExceptAccess));
            Assert.That(bans.Revision, Is.Not.EqualTo(revision));
            revision = bans.Revision;
            Assert.That(bans.Prune(k => true), Is.EqualTo(0));
            Assert.That(bans.Revision, Is.EqualTo(revision), "nothing gone, nothing changed");
        }

        [Test]
        public void ADistrictsBanIsTheHeavyTrafficPolicyInForceThere()
        {
            PolicyCatalog catalog = PolicyCatalog.WithDefaults();
            PolicyDefinition policy = catalog.Find(PolicyDefaults.LorryBan);
            Assert.That(policy, Is.Not.Null, "the built-in heavy-traffic policy");
            Assert.That(policy.Mechanism, Is.EqualTo(PolicyMechanism.LorryBan));

            var book = new PolicyBook();
            Assert.That(LorryBans.DistrictBan(book, catalog, 3), Is.EqualTo(LorryBan.None));
            Assert.That(LorryBans.AnyPolicy(book, catalog), Is.False);

            book.Enact(PolicyDefaults.LorryBan, 3, 1, 0);
            book.Enact(PolicyDefaults.LorryBan, 4, 2, 0);
            Assert.That(LorryBans.AnyPolicy(book, catalog), Is.True);
            Assert.That(LorryBans.DistrictBan(book, catalog, 3), Is.EqualTo(LorryBan.ExceptAccess), "1: no through lorries");
            Assert.That(LorryBans.DistrictBan(book, catalog, 4), Is.EqualTo(LorryBan.All), "2: no lorries");
            Assert.That(LorryBans.DistrictBan(book, catalog, 5), Is.EqualTo(LorryBan.None), "another district");
            Assert.That(LorryBans.DistrictBan(book, catalog, 0), Is.EqualTo(LorryBan.None), "land in no district");
            Assert.That(LorryBans.DistrictBan(null, catalog, 3), Is.EqualTo(LorryBan.None));

            Assert.That(LorryBans.FromPolicyValue(0), Is.EqualTo(LorryBan.None));
            Assert.That(LorryBans.FromPolicyValue(1), Is.EqualTo(LorryBan.ExceptAccess));
            Assert.That(LorryBans.FromPolicyValue(2), Is.EqualTo(LorryBan.All));
        }

        [Test]
        public void TheStampFollowsEverythingTheLanesBansDependOn()
        {
            PolicyCatalog catalog = PolicyCatalog.WithDefaults();
            var book = new PolicyBook();
            var roads = new LorryBans();

            ulong empty = LorryBans.Stamp(roads, book, catalog, 1);
            Assert.That(LorryBans.Stamp(roads, book, catalog, 1), Is.EqualTo(empty), "a function of the state");
            Assert.That(LorryBans.Stamp(roads, book, catalog, 2), Is.EqualTo(empty), "repainting districts matters only while a district has a ban");

            roads.SetRoad(10, LorryBan.All);
            ulong road = LorryBans.Stamp(roads, book, catalog, 1);
            Assert.That(road, Is.Not.EqualTo(empty));

            book.Enact(PolicyDefaults.LorryBan, 3, 1, 0);
            ulong policy = LorryBans.Stamp(roads, book, catalog, 1);
            Assert.That(policy, Is.Not.EqualTo(road));
            Assert.That(LorryBans.Stamp(roads, book, catalog, 2), Is.Not.EqualTo(policy), "repainting moves roads in or out of the district");

            book.Enact(PolicyDefaults.LorryBan, 3, 2, 0);
            Assert.That(LorryBans.Stamp(roads, book, catalog, 1), Is.Not.EqualTo(policy), "a stricter ban");

            book.Repeal(PolicyDefaults.LorryBan, 3);
            Assert.That(LorryBans.Stamp(roads, book, catalog, 1), Is.EqualTo(road), "repealed: as before");
        }

        [Test]
        public void WhereLorriesMayNotGoTheGoodsGoInVans()
        {
            long van = Core.Transport.Deliveries.PayloadKg(Core.Transport.DeliveryVehicle.Van);
            var loads = Core.Transport.Deliveries.SplitInVans(van * 2 + 100);
            Assert.That(loads.Count, Is.EqualTo(3));
            Assert.That(loads.All(l => l.Vehicle == Core.Transport.DeliveryVehicle.Van), Is.True);
            Assert.That(loads.Sum(l => l.MassKg), Is.EqualTo(van * 2 + 100), "every kilogram goes");
            Assert.That(loads[2].MassKg, Is.EqualTo(100));
            Assert.That(Core.Transport.Deliveries.SplitInVans(0).Count, Is.EqualTo(1), "anything goes in at least one van");
            Assert.That(Core.Transport.Deliveries.SplitInVans(25_000).Count, Is.GreaterThan(Core.Transport.Deliveries.Split(25_000).Count),
                "a lorry's load takes several vans");
        }

        static byte[] Bytes(LorryBans bans)
        {
            var bytes = new MemoryStream();
            using (var w = new BinaryWriter(bytes))
            {
                bans.Write(w);
            }

            return bytes.ToArray();
        }
    }
}
