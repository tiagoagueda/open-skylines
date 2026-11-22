using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Networks.Parallel;

namespace OpenSkylines.Tests
{
    /// <summary>Strands laid in parallel along one drawn path: exact offsets on straights and bends, props along curves, overlaps, templates.</summary>
    public class ParallelLayoutTests
    {
        /// <summary>A catalog with fixed widths: roads 12 m (cycle track 3 m), rail 7.5 m with 1.75 m cess, trees 1 m, cables underground.</summary>
        sealed class FakeCatalog : IStrandCatalog
        {
            public bool TryFootprint(ParallelStrand s, out StrandFootprint f, out string problem)
            {
                problem = null;
                switch (s.Kind)
                {
                    case StrandKind.Road:
                        f = new StrandFootprint(s.Preset == "core.cycle-track" ? 3.0 : s.Preset == "core.one-way-street" ? 10.7 : 12.0, s.Preset);
                        return true;
                    case StrandKind.Rail:
                        f = new StrandFootprint(7.5, s.Preset, sharedEdge: 1.75);
                        return true;
                    case StrandKind.Utility:
                        f = new StrandFootprint(s.Preset.Contains("overhead") ? 0.6 : 0.3, s.Preset, underground: !s.Preset.Contains("overhead"));
                        return true;
                    default:
                        if (s.Preset == "missing")
                        {
                            f = default;
                            problem = "no such prop";
                            return false;
                        }

                        f = new StrandFootprint(1.0, s.Preset);
                        return true;
                }
            }
        }

        static readonly FakeCatalog Catalog = new FakeCatalog();

        static PlanarPoint P(double x, double z) => new PlanarPoint(x, z);

        static List<PlanarCubic> Straight(double length) => new List<PlanarCubic> { PlanarCubic.Line(P(0, 0), P(0, length)) };

        /// <summary>A quarter circle of the given radius turning right, from the origin heading north.</summary>
        static List<PlanarCubic> QuarterRight(double radius) =>
            new List<PlanarCubic> { PlanarCubic.Arc(P(0, 0), P(0, 1), radius, Math.PI / 2) };

        [Test]
        public void ArcHelperIsACircle()
        {
            PlanarCubic arc = QuarterRight(100)[0];
            Assert.That(arc.D.X, Is.EqualTo(100).Within(1e-9));
            Assert.That(arc.D.Z, Is.EqualTo(100).Within(1e-9));
            for (int i = 0; i <= 20; i++)
            {
                double r = PlanarPoint.Distance(arc.Position(i / 20.0), P(100, 0));
                Assert.That(r, Is.EqualTo(100).Within(0.03), "a cubic arc is within 0.03 % of the circle");
            }

            Assert.That(arc.Curvature(0.5), Is.EqualTo(0.01).Within(1e-4), "bending right is positive curvature");
            Assert.That(arc.Length(), Is.EqualTo(Math.PI * 50).Within(0.05));
        }

        [Test]
        public void StraightOffsetsAreExact()
        {
            List<PlanarCubic> right = ParallelOffset.Offset(Straight(200), 4.5);
            Assert.That(right.Count, Is.EqualTo(1), "a straight parallel is one piece");
            Assert.That(right[0].A.X, Is.EqualTo(4.5).Within(1e-12), "right of north is east");
            Assert.That(right[0].D.X, Is.EqualTo(4.5).Within(1e-12));
            Assert.That(right[0].D.Z, Is.EqualTo(200).Within(1e-12));

            List<PlanarCubic> left = ParallelOffset.Offset(Straight(200), -2.25);
            Assert.That(left[0].A.X, Is.EqualTo(-2.25).Within(1e-12));
        }

        [TestCase(4.5)]
        [TestCase(-4.5)]
        [TestCase(30.0)]
        [TestCase(-60.0)]
        public void CurvedOffsetsKeepTheirDistanceAllTheWayRound(double offset)
        {
            List<PlanarCubic> guide = QuarterRight(80);
            List<PlanarCubic> parallel = ParallelOffset.Offset(guide, offset);
            Assert.That(parallel, Is.Not.Null);
            for (int p = 0; p < parallel.Count; p++)
            {
                for (int i = 0; i <= 40; i++)
                {
                    PlanarPoint q = parallel[p].Position(i / 40.0);
                    double d = guide[0].DistanceTo(q);
                    Assert.That(d, Is.EqualTo(Math.Abs(offset)).Within(ParallelOffset.DefaultTolerance + 1e-3),
                        $"piece {p} sample {i} is {d:0.###} m from the path");
                }
            }

            // The parallel of a quarter circle is a quarter circle of radius r − offset.
            Assert.That(PlanarPath.Length(parallel), Is.EqualTo(Math.PI / 2 * (80 - offset)).Within(0.05));
        }

        [Test]
        public void ParallelPiecesJoinWithoutGaps()
        {
            var guide = new List<PlanarCubic>
            {
                PlanarCubic.Line(P(0, 0), P(0, 50)),
                PlanarCubic.Arc(P(0, 50), P(0, 1), 40, Math.PI / 2),
                PlanarCubic.Line(P(40, 90), P(140, 90)),
            };
            List<PlanarCubic> parallel = ParallelOffset.Offset(guide, -7.0);
            for (int i = 1; i < parallel.Count; i++)
            {
                Assert.That(PlanarPoint.Distance(parallel[i - 1].D, parallel[i].A), Is.LessThan(1e-9));
            }

            Assert.That(PlanarPath.Length(parallel), Is.EqualTo(50 + Math.PI / 2 * 47 + 100).Within(0.1), "outside of the bend is longer");
        }

        [Test]
        public void OffsetBeyondTheRadiusFolds()
        {
            Assert.That(ParallelOffset.Offset(QuarterRight(20), 25.0), Is.Null, "inside the bend, past its centre");
            Assert.That(ParallelOffset.Offset(QuarterRight(20), -25.0), Is.Not.Null, "outside the bend is fine");

            var template = new ParallelTemplate("t", "t", new[] { ParallelStrand.Road("core.local-street", 16.0) });
            List<StrandPlan> plan = ParallelLayout.Plan(QuarterRight(20), template, Catalog);
            Assert.That(plan[0].Problem, Does.Contain("too tight"), "the inner edge at 22 m passes the 20 m radius");
        }

        [Test]
        public void PropsAreSpacedAlongTheCurveNotInAStraightLine()
        {
            List<PlanarCubic> guide = QuarterRight(100);
            var template = new ParallelTemplate("t", "t", new[] { ParallelStrand.Props("tree", -10.0, 8.0, 4.0) });
            StrandPlan row = ParallelLayout.Plan(guide, template, Catalog)[0];
            Assert.That(row.Ok, Is.True, row.Problem);

            // Outside of the bend: radius 110 m, a quarter is 172.8 m; trees at 4, 12, … 164 m (and 172 m).
            double length = Math.PI / 2 * 110;
            Assert.That(row.Props.Count, Is.EqualTo((int)Math.Floor((length - 4.0) / 8.0) + 1));
            for (int i = 0; i < row.Props.Count; i++)
            {
                double r = PlanarPoint.Distance(row.Props[i].point, P(100, 0));
                Assert.That(r, Is.EqualTo(110).Within(0.05));
                double angle = (4.0 + 8.0 * i) / 110.0;   // along the arc
                double heading = angle * 180.0 / Math.PI;  // turning right from north
                Assert.That(row.Props[i].heading, Is.EqualTo(heading).Within(0.1));
            }
        }

        [Test]
        public void TwoSingleTracksMayShareTheirCess()
        {
            var template = new ParallelTemplate("t", "t", new[]
            {
                ParallelStrand.Rail("heavy single overhead", -2.0),
                ParallelStrand.Rail("heavy single none", 2.0),
            });
            List<StrandPlan> plan = ParallelLayout.Plan(Straight(100), template, Catalog);
            Assert.That(ParallelLayout.AllOk(plan), Is.True, string.Join("; ", plan.Select(p => p.Problem)));
            Assert.That(plan[0].GapRight, Is.EqualTo(-3.5).Within(1e-9), "the two cesses merge");
            Assert.That(plan[0].SnapRadius, Is.EqualTo(1.8).Within(1e-9), "the tracks cannot join each other at their ends");

            template.Strands[1].Offset = 1.5;
            plan = ParallelLayout.Plan(Straight(100), template, Catalog);
            Assert.That(plan[1].Problem, Does.Contain("overlaps strand 1"));
        }

        [Test]
        public void RoadsMayNotOverlapButCablesPassUnder()
        {
            var template = new ParallelTemplate("t", "t", new[]
            {
                ParallelStrand.Road("core.local-street", 0.0),
                ParallelStrand.Utility("power.mv_cable", 3.0),
                ParallelStrand.Road("core.cycle-track", 7.0),
            });
            List<StrandPlan> plan = ParallelLayout.Plan(Straight(100), template, Catalog);
            Assert.That(plan[1].Ok, Is.True, "a cable under the street is fine");
            Assert.That(plan[2].Problem, Does.Contain("overlaps strand 1").And.Contain("0.5"));

            template.Strands[2].Offset = 8.0;
            plan = ParallelLayout.Plan(Straight(100), template, Catalog);
            Assert.That(ParallelLayout.AllOk(plan), Is.True);
            Assert.That(plan[0].GapRight, Is.EqualTo(0.5).Within(1e-9), "the gap read-out skips what is underground");
            Assert.That(plan[0].SnapRadius, Is.EqualTo(3.6).Within(1e-9));
        }

        [Test]
        public void ReversedStrandsRunTheOtherWay()
        {
            var template = new ParallelTemplate("t", "t", new[] { ParallelStrand.Road("core.one-way-street", -6.85, reversed: true) });
            StrandPlan p = ParallelLayout.Plan(Straight(100), template, Catalog)[0];
            Assert.That(p.Path[0].A.Z, Is.EqualTo(100).Within(1e-9));
            Assert.That(p.Path[0].A.X, Is.EqualTo(-6.85).Within(1e-9));
        }

        [Test]
        public void LeftTrafficMirrorsTheLayout()
        {
            ParallelTemplate t = ParallelTemplates.Get(ParallelTemplates.DualCarriageway);
            List<StrandPlan> plan = ParallelLayout.Plan(Straight(100), t, Catalog, leftTraffic: true);
            Assert.That(plan[0].Strand.Offset, Is.EqualTo(6.85).Within(1e-9), "the reversed carriageway moves to the right");
            Assert.That(ParallelLayout.AllOk(plan), Is.True);
            t.MirrorForLeftTraffic = false;
            plan = ParallelLayout.Plan(Straight(100), t, Catalog, leftTraffic: true);
            Assert.That(plan[0].Strand.Offset, Is.EqualTo(-6.85).Within(1e-9));
        }

        [Test]
        public void LinesFollowBendsInShortSpans()
        {
            var template = new ParallelTemplate("t", "t", new[] { ParallelStrand.Utility("power.mv_overhead", 9.0, 60.0) });
            List<PlanarCubic> guide = QuarterRight(150);
            StrandPlan p = ParallelLayout.Plan(guide, template, Catalog)[0];
            Assert.That(p.Joints.Count, Is.GreaterThan(3));
            for (int i = 1; i < p.Joints.Count; i++)
            {
                Assert.That(PlanarPoint.Distance(p.Joints[i - 1], p.Joints[i]), Is.LessThanOrEqualTo(60.0 + 1e-6));
                Assert.That(PlanarPath.DistanceTo(guide, p.Joints[i]), Is.EqualTo(9.0).Within(ParallelOffset.DefaultTolerance), "poles stand on the parallel");
            }
        }

        [Test]
        public void UnknownPresetsAreReported()
        {
            var template = new ParallelTemplate("t", "t", new[] { ParallelStrand.Props("missing", 2.0, 8.0) });
            Assert.That(ParallelLayout.Plan(Straight(50), template, Catalog)[0].Problem, Is.EqualTo("no such prop"));
        }

        [Test]
        public void BuiltInTemplatesFitTogether()
        {
            foreach (string id in ParallelTemplates.Ids)
            {
                ParallelTemplate t = ParallelTemplates.Get(id);
                List<StrandPlan> plan = ParallelLayout.Plan(Straight(100), t, Catalog);
                Assert.That(ParallelLayout.AllOk(plan), Is.True, id + ": " + string.Join("; ", plan.Where(p => !p.Ok).Select(p => p.Problem)));
            }
        }

        [Test]
        public void TemplatesRoundTripThroughJson()
        {
            ParallelTemplate t = ParallelTemplates.Get(ParallelTemplates.StreetCycleTrackTrees);
            t.Id = ParallelTemplate.UserIdFor("My \"street\", with trees!");
            t.Name = "My \"street\", with trees!";
            t.Strands[1].Turn = 12.5;
            t.Strands[2].Reversed = true;
            t.MirrorForLeftTraffic = false;
            string json = t.ToJson();
            ParallelTemplate back = ParallelTemplate.FromJson(json);
            Assert.That(back.Id, Is.EqualTo("user.my-street-with-trees"));
            Assert.That(back.Name, Is.EqualTo(t.Name));
            Assert.That(back.MirrorForLeftTraffic, Is.False);
            Assert.That(back.Strands.Count, Is.EqualTo(3));
            for (int i = 0; i < 3; i++)
            {
                Assert.That(back.Strands[i].ToString(), Is.EqualTo(t.Strands[i].ToString()));
                Assert.That(back.Strands[i].Spacing, Is.EqualTo(t.Strands[i].Spacing));
                Assert.That(back.Strands[i].Phase, Is.EqualTo(t.Strands[i].Phase));
                Assert.That(back.Strands[i].Turn, Is.EqualTo(t.Strands[i].Turn));
            }

            Assert.Throws<FormatException>(() => ParallelTemplate.FromJson("{\"id\":\"x\",\"strands\":[{\"kind\":\"boat\",\"preset\":\"y\"}]}"));
            Assert.Throws<FormatException>(() => ParallelTemplate.FromJson("not json"));
        }

        [Test]
        public void PlayersSaveAndRemoveTemplatesButNotBuiltInOnes()
        {
            try
            {
                var t = new ParallelTemplate("user.mine", "Mine", new[] { ParallelStrand.Road("core.cycle-track", 0.0) });
                Assert.That(ParallelTemplates.Register(t), Is.Null);
                Assert.That(ParallelTemplates.Ids, Does.Contain("user.mine"));
                Assert.That(ParallelTemplates.Remove(ParallelTemplates.TwoTracks), Is.False);
                Assert.That(ParallelTemplates.Remove("user.mine"), Is.True);
                Assert.That(ParallelTemplates.Register(new ParallelTemplate("user.empty", "Empty", new ParallelStrand[0])), Is.Not.Null);
            }
            finally
            {
                ParallelTemplates.ResetToBuiltIn();
            }
        }

        [Test]
        public void PackedOffsetsCentreTheLayout()
        {
            double[] offsets = ParallelLayout.Packed(new[] { 3.0, 1.0, 12.0 }, new[] { 1.0, 0.5 });
            // 3 + 1 + 1 + 0.5 + 12 = 17.5 m across, centred.
            Assert.That(offsets[0], Is.EqualTo(-7.25).Within(1e-9));
            Assert.That(offsets[1], Is.EqualTo(-4.25).Within(1e-9));
            Assert.That(offsets[2], Is.EqualTo(2.75).Within(1e-9));
        }

        [Test]
        public void PlansAreTheSameEveryTime()
        {
            ParallelTemplate t = ParallelTemplates.Get(ParallelTemplates.StreetCycleTrackTrees);
            var guide = new List<PlanarCubic> { PlanarCubic.FromQuadratic(P(3.1, -7.7), P(120.4, 33.3), P(80.2, 190.9)) };
            List<StrandPlan> a = ParallelLayout.Plan(guide, t, Catalog);
            List<StrandPlan> b = ParallelLayout.Plan(guide, t, Catalog);
            for (int i = 0; i < a.Count; i++)
            {
                Assert.That(a[i].Path.Select(c => c.ToString()), Is.EqualTo(b[i].Path.Select(c => c.ToString())));
                Assert.That(a[i].Props.Count, Is.EqualTo(b[i].Props.Count));
            }
        }
    }
}
