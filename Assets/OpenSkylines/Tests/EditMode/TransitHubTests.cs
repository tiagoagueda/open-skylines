using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Multimodal hubs (issue #195): grouping stops, stations, ranks and docks into one named place, saved, with short cheap changes inside it.</summary>
    public class TransitHubTests
    {
        static HubMember Stop(long key, HubPart part, float x, float z) => new HubMember(HubMemberKind.Stop, key, part, x, z);

        static HubMember[] Candidates() => new[]
        {
            Stop(10, HubPart.Rail, 0, 0),
            Stop(11, HubPart.Bus, 80, 20),
            Stop(12, HubPart.Tram, -60, 40),
            new HubMember(HubMemberKind.TaxiRank, 10, HubPart.Taxi, 30, -30), // the same key as the station, another kind
            new HubMember(HubMemberKind.BikeShare, 5, HubPart.BikeShare, 50, 50),
            Stop(20, HubPart.CarPark, 120, 0),
            Stop(30, HubPart.Bus, 900, 0), // too far
        };

        [Test]
        public void GroupingTakesWhatIsNearAndNotInAHub()
        {
            var hubs = new TransitHubs();
            TransitHub h = hubs.Group("  Oriente ", 0, 0, TransitHubs.GroupMetres, Candidates(), out string reason);
            Assert.That(reason, Is.Null);
            Assert.That(h.Name, Is.EqualTo("Oriente"));
            Assert.That(h.Members.Count, Is.EqualTo(6));
            Assert.That(h.Stops, Is.EqualTo(3), "the car park is no stop");
            Assert.That(h.Has(HubPart.Taxi) && h.Has(HubPart.BikeShare) && h.Has(HubPart.CarPark));
            Assert.That(hubs.HubOf(HubMemberKind.TaxiRank, 10), Is.SameAs(h));
            Assert.That(hubs.HubOf(HubMemberKind.Stop, 30), Is.Null);
            for (int i = 1; i < h.Members.Count; i++)
            {
                Assert.That(HubMember.Compare(h.Members[i - 1], h.Members[i]), Is.LessThan(0), "members by kind, then key");
            }

            // Everything there is taken: a second hub on the same spot has nothing left to group.
            Assert.That(hubs.Group("Again", 0, 0, 200f, Candidates(), out reason), Is.Null);
            Assert.That(reason, Is.Not.Null);
            Assert.That(hubs.Create("Twice", new[] { Stop(10, HubPart.Rail, 0, 0), Stop(30, HubPart.Bus, 900, 0) }, out reason), Is.Null, "a member of another hub");

            // No stop, or nothing to group with: no hub.
            var empty = new TransitHubs();
            Assert.That(empty.Group("Rank", 30, -30, 10f, Candidates(), out reason), Is.Null);
            Assert.That(empty.Group("Lonely", 900, 0, 100f, Candidates(), out reason), Is.Null);
            Assert.That(empty.Count, Is.EqualTo(0));

            // Joining, leaving, renaming.
            Assert.That(hubs.Join(h.Id, Stop(30, HubPart.Bus, 900, 0)), Is.Not.Null, "too far");
            Assert.That(hubs.Join(h.Id, Stop(31, HubPart.Bus, 100, 100)), Is.Null);
            Assert.That(hubs.Leave(HubMemberKind.Stop, 31));
            Assert.That(hubs.Rename(h.Id, ""));
            Assert.That(h.DisplayName, Is.EqualTo("Hub 1"));
        }

        [Test]
        public void DemolishedMembersDropOutAndAnEmptyHubGoes()
        {
            var hubs = new TransitHubs();
            TransitHub h = hubs.Create("Cais", new[] { Stop(1, HubPart.Bus, 0, 0), Stop(2, HubPart.Tram, 50, 0), new HubMember(HubMemberKind.TaxiRank, 9, HubPart.Taxi, 20, 0) }, out _);
            Assert.That(hubs.Prune(m => m.Key != 2), Is.EqualTo(1));
            Assert.That(hubs.Get(h.Id), Is.Not.Null, "a stop and a rank are still a hub");
            Assert.That(hubs.Prune(m => m.Kind != HubMemberKind.Stop), Is.EqualTo(1));
            Assert.That(hubs.Get(h.Id), Is.Null, "a rank alone is no hub");
        }

        [Test]
        public void HubsSurviveWritingAndReading()
        {
            var hubs = new TransitHubs();
            hubs.Group("Oriente", 0, 0, 250f, Candidates(), out _);
            hubs.Create("", new[] { Stop(30, HubPart.Bus, 900, 0), Stop(31, HubPart.Coach, 950, 0) }, out _);
            hubs.Remove(1);
            var ms = new MemoryStream();
            hubs.Write(new BinaryWriter(ms));
            ms.Position = 0;
            var back = new TransitHubs();
            back.Read(new BinaryReader(ms), TransitHubs.SaveVersion);
            Assert.That(back.Count, Is.EqualTo(1));
            Assert.That(back.NextId, Is.EqualTo(3), "ids are not reused");
            TransitHub h = back.Get(2);
            Assert.That(h.Members.Select(m => (m.Kind, m.Key, m.Part, m.X)), Is.EqualTo(hubs.Get(2).Members.Select(m => (m.Kind, m.Key, m.Part, m.X))));
            Assert.That(h.X, Is.EqualTo(925f).Within(1e-3f));
        }

        static TransitGraph.Line OneWayPair(int id, long a, long b)
        {
            var def = new TransitLine { Id = id, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            def.Outbound.Add(a);
            def.Outbound.Add(b);
            return TransitGraph.Line.Of(def, new[] { 120f, 120f }, new[] { 1000f, 1000f }, 600);
        }

        // Line 1 from A (0, 0) east to B (1000, 0); line 2 from C (1000, gap) north to D (1000, gap + 1000).
        static TransitGraph Corner(float gap, bool hub)
        {
            var g = new TransitGraph();
            g.AddStop(1, 0, 0);
            g.AddStop(2, 1000, 0);
            g.AddStop(3, 1000, gap);
            g.AddStop(4, 1000, gap + 1000);
            g.AddLine(OneWayPair(1, 1, 2));
            g.AddLine(OneWayPair(2, 3, 4));
            if (hub)
            {
                var hubs = new TransitHubs();
                hubs.Create("Corner", new[] { Stop(2, HubPart.Rail, 1000, 0), Stop(3, HubPart.Bus, 1000, gap) }, out _);
                Assert.That(hubs.ApplyTo(g));
            }

            return g;
        }

        static RouteResult Ride(TransitGraph lines, float tx, float tz) =>
            new RouteSearch(RouteGraphBuilder.Build(null, null, null, lines)).Find(new RouteQuery(0, 0, tx, tz, RouteModes.Walk | RouteModes.Transit), new RouteCosts());

        [Test]
        public void ChangesInsideAHubAreShorterAndCheaper()
        {
            RouteResult apart = Ride(Corner(200f, false), 1000, 1200);
            RouteResult hub = Ride(Corner(200f, true), 1000, 1200);
            Assert.That(apart.Transfers, Is.EqualTo(1));
            Assert.That(hub.Transfers, Is.EqualTo(1));
            Journey j = hub.ToJourney();
            Assert.That(j.BoardStops, Is.EqualTo(new long[] { 1, 3 }));
            Assert.That(j.AlightStops, Is.EqualTo(new long[] { 2, 4 }));

            var costs = new RouteCosts();
            float streetWalk = 200f * TravelSearch.WalkDetour / TravelSearch.WalkSpeed, hubWalk = 200f / TravelSearch.WalkSpeed;
            Assert.That(j.TransferWalkSeconds, Is.EqualTo(hubWalk).Within(1e-2f));
            Assert.That(apart.ToJourney().TransferWalkSeconds, Is.EqualTo(streetWalk).Within(1e-2f));
            float saved = costs.TransferPenaltySeconds - costs.HubTransferPenaltySeconds + costs.WalkWeight * (streetWalk - hubWalk);
            Assert.That(apart.GeneralisedSeconds - hub.GeneralisedSeconds, Is.EqualTo(saved).Within(1e-2f));

            // A hub's stops are linked however far apart (a big station): 400 m is beyond the walk between ordinary stops.
            Assert.That(Ride(Corner(400f, false), 1000, 1400)?.Rides ?? 0, Is.LessThan(2));
            Assert.That(Ride(Corner(400f, true), 1000, 1400).Rides, Is.EqualTo(2));
        }

        [Test]
        public void SettingOffFromAHubIsNoChange()
        {
            RouteResult plain = Ride(Corner(200f, false), 1000, 0);
            RouteResult hub = Ride(Corner(200f, true), 1000, 0);
            Assert.That(hub.Rides, Is.EqualTo(1));
            Assert.That(hub.GeneralisedSeconds, Is.EqualTo(plain.GeneralisedSeconds).Within(1e-3f), "getting off in a hub costs nothing more");
            Assert.That(RouteGraphBuilder.ShapeFingerprint(Corner(200f, true)), Is.Not.EqualTo(RouteGraphBuilder.ShapeFingerprint(Corner(200f, false))), "joining a hub rebuilds the graph");
        }
    }
}
