using System.Collections.Generic;
using System.IO;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Shipping;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The water network and boats as agents (issue #214): the open-water grid
    /// and rivers, routes by draught, beam and air draught, bridges and the
    /// gates of movable bridges, spawning, arrival, docking and saving.
    /// </summary>
    public class ShippingTests
    {
        // A 4 km square map centred on the origin: land west of x = -1000, the sea
        // east of it, 3.5 m deep at the shore and deepening 1 m every 50 m; a harbour
        // basin (3 m deep) cut into the land at -1600 < x < -1000, -200 < z < 200.
        static float Depth(float x, float z)
        {
            if (x >= -1000f) return 3.5f + (x + 1000f) / 50f;
            if (x > -1600f && z > -200f && z < 200f) return 3f;
            return 0f;
        }

        static readonly Vector2 Min = new Vector2(-2000f, -2000f);
        static readonly Vector2 Max = new Vector2(2000f, 2000f);

        static WaterwayNetwork Sea(IEnumerable<WaterwayCentreline> rivers = null) => WaterwayBuilder.Build(Min, Max, Depth, rivers);

        static BoatType Type(string id)
        {
            BoatType t = BoatTypes.Get(id);
            Assert.That(t, Is.Not.Null, id);
            return t;
        }

        sealed class Gate : IBoatGate
        {
            public float Open = float.PositiveInfinity;
            public bool IsOpen;
            public int Requests;
            public int Passes;

            public float OpenClearance => Open;

            public bool RequestPassage(long key, Boat boat)
            {
                Requests++;
                return IsOpen;
            }

            public void Passed(long key, Boat boat) => Passes++;
        }

        sealed class Owner : IBoatOwner
        {
            public readonly List<int> Arrivals = new List<int>();
            public bool DockThem;

            public void Arrived(BoatTraffic traffic, Boat boat)
            {
                Arrivals.Add(boat.Id);
                if (DockThem) traffic.Dock(boat);
            }
        }

        static void Run(BoatTraffic traffic, float seconds, float step = 1f / 30f)
        {
            for (float t = 0f; t < seconds; t += step) traffic.Step(step);
        }

        [SetUp]
        public void SetUp() => BoatTypes.Reset();

        [Test]
        public void TheGridCoversTheOpenWaterAndMarksTheMapEdge()
        {
            WaterwayNetwork net = Sea();
            Assert.That(net.Grid, Is.Not.Null);
            Assert.That(net.Grid.Spacing, Is.EqualTo(100f));
            Assert.That(net.Nodes.Count, Is.GreaterThan(100));
            foreach (WaterwayNode n in net.Nodes)
            {
                Assert.That(Depth(n.Position.X, n.Position.Y), Is.GreaterThanOrEqualTo(net.Rules.MinDepth), "nodes only on water");
                Assert.That(n.Added, Is.False);
            }

            List<int> edge = net.EdgeNodes();
            Assert.That(edge.Count, Is.GreaterThan(10));
            foreach (int id in edge)
            {
                Vector2 p = net.Nodes[id].Position;
                Assert.That(p.X > 1800f || p.Y > 1800f || p.Y < -1800f, Is.True, "the edge is the grid's outer ring");
            }
        }

        [Test]
        public void TheSameMapBuildsTheSameNetworkAndRoutes()
        {
            WaterwayNetwork a = Sea(), b = Sea();
            Assert.That(b.Nodes.Count, Is.EqualTo(a.Nodes.Count));
            Assert.That(b.Lanes.Count, Is.EqualTo(a.Lanes.Count));
            BoatFit fit = Type("container-feeder").Fit;
            WaterwayRoute ra = a.FindRoute(new Vector2(-900f, -1500f), new Vector2(1500f, 1500f), fit);
            WaterwayRoute rb = b.FindRoute(new Vector2(-900f, -1500f), new Vector2(1500f, 1500f), fit);
            Assert.That(ra, Is.Not.Null);
            Assert.That(rb.Points, Is.EqualTo(ra.Points));
        }

        [Test]
        public void DeepDraughtShipsKeepToDeepWaterAndSmallBoatsGoInshore()
        {
            WaterwayNetwork net = Sea();
            Vector2 basin = new Vector2(-1300f, 0f);
            Vector2 offshore = new Vector2(1500f, 0f);

            // A launch (0.9 m) reaches the 3 m harbour basin.
            WaterwayRoute small = net.FindRoute(basin, offshore, Type("motor-launch").Fit);
            Assert.That(small, Is.Not.Null);
            Assert.That(Vector2.Distance(small.Points[0], basin), Is.LessThan(1f));

            // A feeder (8.5 m) needs over 9 m: the nearest node it floats at is well out to sea.
            BoatFit feeder = Type("container-feeder").Fit;
            int from = net.NearestNode(basin, feeder.Draught);
            Assert.That(from, Is.GreaterThanOrEqualTo(0));
            Assert.That(Depth(net.Nodes[from].Position.X, net.Nodes[from].Position.Y), Is.GreaterThanOrEqualTo(net.Rules.DepthFor(feeder.Draught)));
            Assert.That(net.Nodes[from].Position.X, Is.GreaterThan(-700f));
        }

        [Test]
        public void OpenWaterCoursesAreStraightened()
        {
            WaterwayNetwork net = Sea();
            WaterwayRoute route = net.FindRoute(new Vector2(-500f, -1500f), new Vector2(1500f, 1500f), Type("motor-launch").Fit);
            Assert.That(route, Is.Not.Null);
            float straight = Vector2.Distance(route.Points[0], route.Points[route.Points.Count - 1]);
            Assert.That(route.Length, Is.LessThan(straight * 1.02f), "nearly a straight line across open water");
            Assert.That(route.Points.Count, Is.LessThan(6));

            // Places along it, for views: its ends, and half way facing on.
            Assert.That(Vector2.Distance(route.PointAt(0f, out _), route.Points[0]), Is.LessThan(0.01f));
            Assert.That(Vector2.Distance(route.PointAt(route.Length + 50f, out _), route.Points[route.Points.Count - 1]), Is.LessThan(0.01f));
            route.PointAt(route.Length * 0.5f, out Vector2 heading);
            Assert.That(heading.X, Is.GreaterThan(0f));
            Assert.That(heading.Y, Is.GreaterThan(0f));
        }

        [Test]
        public void RiversJoinTheSeaAndLimitSpeedAndSize()
        {
            // A river on the land from the far west to the shore: 40 m wide, 4 m deep.
            var river = new WaterwayCentreline(new[] { new Vector2(-1950f, 900f), new Vector2(-1500f, 950f), new Vector2(-1010f, 900f) }, 40f, 4f);
            WaterwayNetwork net = Sea(new[] { river });
            WaterwayLane lane = null;
            foreach (WaterwayLane l in net.Lanes) if (l.Kind == WaterwayKind.River) lane = l;
            Assert.That(lane, Is.Not.Null);
            Assert.That(lane.SpeedLimit, Is.EqualTo(net.Rules.RiverSpeed));

            Vector2 upstream = new Vector2(-1950f, 900f);
            WaterwayRoute route = net.FindRoute(upstream, new Vector2(1000f, 900f), Type("river-barge").Fit);
            Assert.That(route, Is.Not.Null, "the river reaches the sea");
            Assert.That(route.Limits[0], Is.EqualTo(net.Rules.RiverSpeed));

            // A feeder does not fit the river (4 m deep).
            int start = net.NearestNode(upstream, 0f);
            int end = net.NearestNode(new Vector2(1000f, 900f), 0f);
            Assert.That(net.FindRoute(start, end, Type("container-feeder").Fit), Is.Null);

            // A narrow ditch gets no lane.
            var ditch = new WaterwayCentreline(new[] { new Vector2(-1900f, -900f), new Vector2(-1100f, -900f) }, 3f, 1f);
            int before = Sea().Lanes.Count;
            Assert.That(Sea(new[] { ditch }).Lanes.Count, Is.EqualTo(before));
        }

        [Test]
        public void LowBridgesStopTallBoatsAndMovableOnesOpenForThem()
        {
            // A river of its own (no sea) with a bridge 6 m over the water half way.
            var net = new WaterwayNetwork();
            int a = net.AddNode(new Vector2(0f, 0f), 4f);
            int b = net.AddNode(new Vector2(1000f, 0f), 4f);
            net.AddLane(a, b, WaterwayKind.River, 60f, 4f, 5f);
            net.AddCrossing(new WaterwayCrossing(77, new Vector2(500f, -40f), new Vector2(500f, 40f), 6f));

            BoatFit launch = Type("motor-launch").Fit;  // 3 m tall
            BoatFit yacht = Type("sailing-yacht").Fit;  // a 17 m mast
            Assert.That(net.FindRoute(a, b, launch), Is.Not.Null);
            Assert.That(net.FindRoute(a, b, launch).Gates, Is.Empty);
            Assert.That(net.FindRoute(a, b, yacht), Is.Null, "the mast does not go under");

            var traffic = new BoatTraffic(net);
            var gate = new Gate();
            traffic.SetGate(77, gate);
            WaterwayRoute route = net.FindRoute(a, b, yacht, traffic);
            Assert.That(route, Is.Not.Null, "a movable bridge opens for it");
            Assert.That(route.Gates.Count, Is.EqualTo(1));
            Assert.That(route.Gates[0].Key, Is.EqualTo(77));
            Assert.That(route.Gates[0].Along, Is.EqualTo(500f).Within(0.5f));

            // A lift bridge that opens only to 15 m is still too low.
            gate.Open = 15f;
            Assert.That(net.FindRoute(a, b, yacht, traffic), Is.Null);
        }

        [Test]
        public void ABoatWaitsAtAClosedBridgeUntilItOpens()
        {
            var net = new WaterwayNetwork();
            int a = net.AddNode(new Vector2(0f, 0f), 4f);
            int b = net.AddNode(new Vector2(600f, 0f), 4f);
            net.AddLane(a, b, WaterwayKind.River, 60f, 4f);
            net.AddCrossing(new WaterwayCrossing(5, new Vector2(300f, -40f), new Vector2(300f, 40f), 4f));
            var traffic = new BoatTraffic(net);
            var gate = new Gate();
            traffic.SetGate(5, gate);

            Boat yacht = traffic.Spawn(Type("sailing-yacht"), a, b, "test");
            Assert.That(yacht, Is.Not.Null, traffic.LastRefusal);
            Run(traffic, 300f);
            Assert.That(yacht.State, Is.EqualTo(BoatState.Waiting));
            Assert.That(yacht.Position.X, Is.LessThan(300f - yacht.Type.LengthM * 0.5f).And.GreaterThan(200f), "stopped short of the bridge");
            Assert.That(gate.Requests, Is.GreaterThan(0));
            Assert.That(traffic.WaitingAt(5), Has.Member(yacht));

            gate.IsOpen = true;
            Run(traffic, 400f);
            Assert.That(gate.Passes, Is.EqualTo(1), "it said when it was through");
            Assert.That(traffic.Get(yacht.Id), Is.Null, "with no owner to keep it, it left at the end");
            Assert.That(yacht.WaitedSeconds, Is.GreaterThan(10f));
        }

        [Test]
        public void OwnersHearOfArrivalsAndCanDockAndSendOn()
        {
            WaterwayNetwork net = Sea();
            var traffic = new BoatTraffic(net);
            var owner = new Owner { DockThem = true };
            traffic.SetOwner("ferries", owner);
            int arrivals = 0;
            traffic.AnyArrived += _ => arrivals++;

            Boat ferry = traffic.Spawn(Type("ro-pax-ferry"), new Vector2(0f, -1500f), new Vector2(0f, 1500f), "ferries", tag: 42);
            Assert.That(ferry, Is.Not.Null, traffic.LastRefusal);
            Assert.That(ferry.Tag, Is.EqualTo(42));
            Assert.That(traffic.CountOf("ferries"), Is.EqualTo(1));
            float length = ferry.Length;
            Run(traffic, length / ferry.Type.SpeedMs + 300f, 0.5f);
            Assert.That(owner.Arrivals, Is.EqualTo(new[] { ferry.Id }));
            Assert.That(arrivals, Is.EqualTo(1));
            Assert.That(ferry.State, Is.EqualTo(BoatState.Docked));
            Assert.That(Vector2.Distance(ferry.Position, new Vector2(0f, 1500f)), Is.LessThan(1f));

            Assert.That(traffic.SendTo(ferry, new Vector2(0f, -1500f)), Is.True);
            Assert.That(ferry.State, Is.EqualTo(BoatState.Sailing));
            Run(traffic, 30f, 0.5f);
            Assert.That(ferry.Position.Y, Is.LessThan(1500f));
            Assert.That(ferry.Speed, Is.GreaterThan(0f));
            Assert.That(ferry.Speed, Is.LessThanOrEqualTo(ferry.Type.SpeedMs));

            Assert.That(traffic.Despawn(ferry.Id), Is.True);
            Assert.That(traffic.Count, Is.Zero);
        }

        [Test]
        public void SpawningFailsWithAReasonWhereNoWayExists()
        {
            WaterwayNetwork net = Sea();
            var traffic = new BoatTraffic(net) { MaxBoats = 1 };
            // Both ends on dry land far from any water the boat floats at.
            Assert.That(traffic.Spawn(Type("motor-launch"), new Vector2(-1900f, -1900f), new Vector2(1500f, 0f), "x", reach: 100f), Is.Null);
            Assert.That(traffic.LastRefusal, Is.Not.Null);
            Assert.That(traffic.Spawn(Type("motor-launch"), new Vector2(0f, 0f), new Vector2(1500f, 0f), "x"), Is.Not.Null);
            Assert.That(traffic.Spawn(Type("motor-launch"), new Vector2(0f, 0f), new Vector2(1500f, 0f), "x"), Is.Null, "too many boats");
        }

        [Test]
        public void BerthsAttachToTheNetworkAndAreSavedByKey()
        {
            WaterwayNetwork net = Sea();
            int mapNodes = net.Nodes.Count;
            // A quay in the harbour basin, and a canal lane (as issue #38 would dig) between two map nodes.
            int berth = net.Attach(new Vector2(-1450f, 10f), 3f, key: 9001, reach: 300f);
            Assert.That(berth, Is.GreaterThanOrEqualTo(0));
            Assert.That(net.Nodes[berth].Added, Is.True);
            Assert.That(net.FindNode(9001), Is.EqualTo(berth));
            int canal = net.AddLane(0, 1, WaterwayKind.Canal, 20f, 3f, 2f, new[] { new Vector2(5f, 5f) }, key: 12);

            var buffer = new MemoryStream();
            using (var w = new BinaryWriter(buffer, System.Text.Encoding.UTF8, true)) net.WriteAdded(w);

            WaterwayNetwork again = Sea();
            buffer.Position = 0;
            using (var r = new BinaryReader(buffer)) again.ReadAdded(r);
            int berth2 = again.FindNode(9001);
            Assert.That(berth2, Is.GreaterThanOrEqualTo(mapNodes));
            Assert.That(again.Nodes[berth2].Position, Is.EqualTo(net.Nodes[berth].Position));
            Assert.That(again.Nodes[berth2].Lanes.Count, Is.EqualTo(net.Nodes[berth].Lanes.Count));
            WaterwayLane c = again.Lanes[again.Lanes.Count - 1];
            Assert.That(c.Kind, Is.EqualTo(WaterwayKind.Canal));
            Assert.That(c.Points.Length, Is.EqualTo(net.Lanes[canal].Points.Length));
            Assert.That(c.Key, Is.EqualTo(12));

            // A launch can now sail from the berth out to sea; taking the berth away takes its links.
            var traffic = new BoatTraffic(again);
            Assert.That(traffic.Spawn(Type("motor-launch"), berth2, again.NearestNode(new Vector2(1500f, 0f)), "x"), Is.Not.Null, traffic.LastRefusal);
            Assert.That(again.RemoveAdded(9001), Is.GreaterThan(0));
            Assert.That(again.FindNode(9001), Is.EqualTo(-1));
        }

        [Test]
        public void BoatsSurviveSaveAndLoadAndMoveOnTheSame()
        {
            WaterwayNetwork net = Sea();
            var gate = new Gate();
            net.AddCrossing(new WaterwayCrossing(3, new Vector2(-2000f, 0f), new Vector2(2000f, 0f), 5f));
            var traffic = new BoatTraffic(net);
            traffic.SetGate(3, gate);
            Boat yacht = traffic.Spawn(Type("sailing-yacht"), new Vector2(500f, -1500f), new Vector2(500f, 1500f), "pleasure", 7);
            Boat feeder = traffic.Spawn(Type("container-feeder"), new Vector2(1500f, 1500f), new Vector2(1500f, -1500f), "cargo", 8);
            Assert.That(yacht, Is.Not.Null, traffic.LastRefusal);
            Assert.That(feeder, Is.Not.Null, traffic.LastRefusal);
            Assert.That(yacht.Gates.Count, Is.EqualTo(1));
            Run(traffic, 600f, 0.5f);
            Assert.That(yacht.State, Is.EqualTo(BoatState.Waiting));

            byte[] bytes = Save(traffic);
            var loaded = new BoatTraffic(net);
            loaded.SetGate(3, gate);
            using (var r = new BinaryReader(new MemoryStream(bytes))) loaded.Read(r, out int dropped);
            Assert.That(loaded.Count, Is.EqualTo(2));
            Assert.That(Save(loaded), Is.EqualTo(bytes), "saving a loaded game gives the same bytes");

            gate.IsOpen = true;
            Run(traffic, 200f, 0.5f);
            Run(loaded, 200f, 0.5f);
            Assert.That(Save(loaded), Is.EqualTo(Save(traffic)), "the loaded boats move on exactly as the saved ones");

            // A type that no longer exists is left out.
            BoatTypes.Register(new BoatType { Id = "gone", Name = "Gone", LengthM = 10f, BeamM = 3f, DraughtM = 1f, AirDraughtM = 3f, SpeedMs = 5f });
            loaded.Spawn(BoatTypes.Get("gone"), new Vector2(500f, -1500f), new Vector2(500f, -1000f), "x");
            byte[] withGone = Save(loaded);
            BoatTypes.Reset();
            var third = new BoatTraffic(net);
            using (var r = new BinaryReader(new MemoryStream(withGone))) third.Read(r, out int lost);
            Assert.That(third.Count, Is.EqualTo(loaded.Count - 1));
        }

        static byte[] Save(BoatTraffic traffic)
        {
            var buffer = new MemoryStream();
            using (var w = new BinaryWriter(buffer)) traffic.Write(w);
            return buffer.ToArray();
        }
    }
}
