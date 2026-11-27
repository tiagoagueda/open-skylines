using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Accessibility (issue #117): travel graphs, the time-limited search, transit over walking, the layers and their sweep.</summary>
    public class AccessibilityTests
    {
        // A 2000 m square map centred on the origin, 8 m terrain cells.
        static NumberLayerSet Layers() => new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);

        const float WalkSecondsPer100 = 100f / TravelSearch.WalkSpeed;

        /// <summary>A street along z = 0 from x0 to x1 with a corner every 100 m, walked at walking pace.</summary>
        static TravelGraph Street(float x0 = -1000f, float x1 = 1000f, TravelGraph g = null)
        {
            g ??= new TravelGraph();
            int previous = -1;
            for (float x = x0; x <= x1 + 0.5f; x += 100f)
            {
                int n = g.AddNode(x, 0f);
                if (previous >= 0) g.AddBothWays(previous, n, WalkSecondsPer100);
                previous = n;
            }

            return g;
        }

        static List<Opportunity> Places() => new List<Opportunity>
        {
            new Opportunity { X = -500f, Z = 0f, Needs = NeedKinds.School },
            new Opportunity { X = 500f, Z = 0f, Jobs = 10, Needs = NeedKinds.Work },
            new Opportunity { X = 1000f, Z = 0f, Jobs = 5, Needs = NeedKinds.Work | NeedKinds.Shops },
        };

        [Test]
        public void SearchSettlesSoonestFirstAndStopsAtTheLimit()
        {
            TravelGraph g = Street();
            var search = new TravelSearch(g);
            search.AddStart(0, 0f);
            int settled = search.Run(WalkSecondsPer100 * 5.5f);
            Assert.That(settled, Is.EqualTo(6), "the start and five corners are within five and a half blocks");
            Assert.That(search.Settled, Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5 }));
            Assert.That(search.SecondsTo(5), Is.EqualTo(WalkSecondsPer100 * 5f).Within(1e-3f));
            Assert.That(float.IsPositiveInfinity(search.SecondsTo(6)), "past the limit");

            // A second search from another start forgets the first.
            search.Clear();
            search.AddStart(20, 0f);
            search.Run(WalkSecondsPer100 * 1.5f);
            Assert.That(search.Settled, Is.EqualTo(new[] { 20, 19 }));
            Assert.That(float.IsPositiveInfinity(search.SecondsTo(0)));
        }

        [Test]
        public void EqualTimesSettleByLowerNode()
        {
            var g = new TravelGraph();
            int a = g.AddNode(0, 0), b = g.AddNode(10, 0), c = g.AddNode(-10, 0);
            g.AddEdge(a, c, 5f);
            g.AddEdge(a, b, 5f);
            var search = new TravelSearch(g);
            search.AddStart(a, 0f);
            search.Run(100f);
            Assert.That(search.Settled, Is.EqualTo(new[] { a, b, c }));
        }

        [Test]
        public void NearestFindsAccessNodesInReachNearestFirst()
        {
            var g = new TravelGraph();
            g.AddNode(0, 0);
            g.AddNode(30, 0);
            g.AddNode(10, 0, access: false);
            g.AddNode(-20, 0);
            g.AddNode(500, 0);
            var near = new List<NodeDistance>();
            Assert.That(g.Nearest(0, 0, 100f, 10, near), Is.EqualTo(3));
            Assert.That(near.Select(n => n.Node), Is.EqualTo(new[] { 0, 3, 1 }));
            Assert.That(g.Nearest(0, 0, 100f, 2, near), Is.EqualTo(2));
            Assert.That(g.Nearest(250, 0, 100f, 2, near), Is.EqualTo(0));
        }

        [Test]
        public void JobsAndNeedsCountWhatIsInReach()
        {
            var model = new AccessibilityModel();
            model.SetGraph(AccessMode.Walk, Street());
            model.SetOpportunities(Places());

            Assert.That(model.Measure(AccessMode.Walk, -1000f, 0f, AccessibilityLayers.LimitSeconds, AccessibilityLayers.WalkabilitySeconds, out float jobs, out NeedKinds needs));
            // 1500 m to the jobs at 500 (1154 s), 2000 m to those at 1000 (1538 s): both within 30 minutes.
            Assert.That(jobs, Is.EqualTo(15f));
            Assert.That(needs, Is.EqualTo(NeedKinds.School), "only the school is within a quarter of an hour");

            model.Measure(AccessMode.Walk, -1000f, 0f, 1200f, 0f, out jobs, out needs);
            Assert.That(jobs, Is.EqualTo(10f), "the far end is beyond 20 minutes");
            Assert.That(needs, Is.EqualTo(NeedKinds.None));

            model.Measure(AccessMode.Walk, 600f, 0f, AccessibilityLayers.LimitSeconds, AccessibilityLayers.WalkabilitySeconds, out jobs, out needs);
            Assert.That(jobs, Is.EqualTo(15f));
            Assert.That(needs, Is.EqualTo(NeedKinds.Work | NeedKinds.Shops | NeedKinds.School));
            Assert.That(AccessibilityLayers.WalkabilityOf(needs), Is.EqualTo(0.6f).Within(1e-6f));

            Assert.That(model.Measure(AccessMode.Walk, 0f, 900f, AccessibilityLayers.LimitSeconds, 0f, out jobs, out _), Is.False, "no street within reach");
            Assert.That(model.Measure(AccessMode.Car, 0f, 0f, AccessibilityLayers.LimitSeconds, 0f, out _, out _), Is.False, "no road network");
        }

        [Test]
        public void TransitLinksWhatWalkingCannot()
        {
            // Two neighbourhoods 1400 m apart with no street between them.
            TravelGraph walk = Street(-900f, -700f);
            Street(700f, 900f, walk);
            var lines = new TransitGraph();
            lines.AddStop(1, -800f, 0f);
            lines.AddStop(2, 800f, 0f);
            var def = new TransitLine { Id = 1, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            def.Outbound.AddRange(new long[] { 1, 2 });
            int n = def.RoundStops().Count;
            lines.AddLine(TransitGraph.Line.Of(def, Enumerable.Repeat(180f, n).ToList(), Enumerable.Repeat(1600f, n).ToList(), 600));

            var model = new AccessibilityModel();
            model.SetGraph(AccessMode.Walk, walk);
            model.SetGraph(AccessMode.Transit, TransitAccess.Build(walk, lines));
            model.SetOpportunities(new[] { new Opportunity { X = 900f, Z = 0f, Jobs = 100, Needs = NeedKinds.Work } });

            model.Measure(AccessMode.Walk, -900f, 0f, AccessibilityLayers.LimitSeconds, 0f, out float byFoot, out _);
            model.Measure(AccessMode.Transit, -900f, 0f, AccessibilityLayers.LimitSeconds, 0f, out float byTransit, out _);
            Assert.That(byFoot, Is.EqualTo(0f));
            Assert.That(byTransit, Is.EqualTo(100f), "walk to the stop, wait five minutes, ride three, walk on");

            // A line that does not run carries nobody.
            lines.Lines[0].HeadwaySeconds = 0;
            model.SetGraph(AccessMode.Transit, TransitAccess.Build(walk, lines));
            model.Measure(AccessMode.Transit, -900f, 0f, AccessibilityLayers.LimitSeconds, 0f, out byTransit, out _);
            Assert.That(byTransit, Is.EqualTo(0f));
        }

        [Test]
        public void SweepFillsTheLayersAndEmptiesThemWithoutANetwork()
        {
            NumberLayerSet layers = Layers();
            var model = new AccessibilityModel();
            model.SetGraph(AccessMode.Walk, Street());
            model.SetOpportunities(Places());
            model.SweepAll(layers);

            NumberLayer walk = AccessibilityLayers.Jobs(layers, AccessMode.Walk);
            NumberLayer walkability = AccessibilityLayers.WalkabilityLayer(layers);
            Assert.That(walk.Kind, Is.EqualTo(NumberLayerKind.Saved));
            Assert.That(walk.CellSize, Is.EqualTo(32f));
            Assert.That(walk.Nearest(600f, 0f), Is.EqualTo(15f));
            Assert.That(walk.Nearest(0f, 800f), Is.EqualTo(0f), "far from the street");
            Assert.That(walkability.Nearest(600f, 0f), Is.EqualTo(0.6f).Within(1e-6f));
            Assert.That(AccessibilityLayers.Jobs(layers, AccessMode.Car).IsEmpty, "no road for cars");

            model.SetGraph(AccessMode.Walk, null);
            model.Step(layers, 0);
            Assert.That(walk.IsEmpty && walkability.IsEmpty);
        }

        [Test]
        public void StepsSweepTheWholeMapAndReplayAfterALoad()
        {
            NumberLayerSet full = Layers();
            var whole = new AccessibilityModel();
            whole.SetGraph(AccessMode.Walk, Street());
            whole.SetOpportunities(Places());
            whole.SweepAll(full);

            NumberLayerSet stepped = Layers();
            var model = new AccessibilityModel();
            model.SetGraph(AccessMode.Walk, Street());
            model.SetOpportunities(Places());
            NumberLayer walk = AccessibilityLayers.Jobs(stepped, AccessMode.Walk);
            int cells = walk.CellsX * walk.CellsZ;
            int per = AccessibilityLayers.Settings(AccessMode.Walk).CellsPerStep;
            int steps = (cells + per - 1) / per;
            int half = steps / 2;
            for (long s = 0; s < half; s++) model.Step(stepped, s);

            // Save halfway, load into a new set and model, and carry on in both.
            var bytes = new MemoryStream();
            stepped.Write(new BinaryWriter(bytes));
            NumberLayerSet loaded = Layers();
            bytes.Position = 0;
            loaded.Read(new BinaryReader(bytes));
            var again = new AccessibilityModel();
            again.SetGraph(AccessMode.Walk, Street());
            again.SetOpportunities(Places());
            for (long s = half; s < steps; s++)
            {
                model.Step(stepped, s);
                again.Step(loaded, s);
            }

            Assert.That(Bytes(loaded), Is.EqualTo(Bytes(stepped)), "a loaded game carries on the same");
            NumberLayer expected = AccessibilityLayers.Jobs(full, AccessMode.Walk);
            for (int j = 0; j < walk.CellsZ; j++)
            {
                for (int i = 0; i < walk.CellsX; i++)
                {
                    Assert.That(walk.Get(i, j), Is.EqualTo(expected.Get(i, j)), $"cell {i}, {j}");
                }
            }
        }

        static byte[] Bytes(NumberLayerSet set)
        {
            var bytes = new MemoryStream();
            set.Write(new BinaryWriter(bytes));
            return bytes.ToArray();
        }

        [Test]
        public void ClonesAndFingerprintsFollowTheGraph()
        {
            TravelGraph g = Street();
            TravelGraph copy = g.Clone();
            Assert.That(copy.Fingerprint(), Is.EqualTo(g.Fingerprint()));
            copy.AddEdge(0, 20, 1f);
            Assert.That(copy.Fingerprint(), Is.Not.EqualTo(g.Fingerprint()));
            Assert.That(g.EdgeCount, Is.EqualTo(40));
        }
    }
}
