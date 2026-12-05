using System.Collections.Generic;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Roads
{
    public static partial class RoadNetworkEditor
    {
        /// <summary>A click this close to a junction turns that junction into the roundabout.</summary>
        public const float RoundaboutJunctionSnap = 12f;

        /// <summary>A road that comes within the ring is cut where its centre line meets the ring's centre line.</summary>
        sealed class RoundaboutCut
        {
            public Entity Segment;
            public RoadSegment Data;
            public CrossSection Section;

            /// <summary>Curve parameters where the centre line crosses the ring, in order.</summary>
            public readonly List<float> Crossings = new List<float>();

            /// <summary>Whether the curve's start is inside the ring.</summary>
            public bool StartInside;

            /// <summary>Index into the plan's arms of each crossing.</summary>
            public readonly List<int> Arms = new List<int>();
        }

        /// <summary>
        /// Works out what <see cref="BuildRoundabout"/> would do at p, changing nothing.
        /// The centre snaps to a junction within <see cref="RoundaboutJunctionSnap"/>, or
        /// to the nearest point of a road within <see cref="RoadSpec.SnapRadius"/>.
        /// </summary>
        public static RoundaboutPlan PlanRoundabout(EntityManager em, float3 p, RoundaboutSize size) =>
            AnalyseRoundabout(em, p, size, out _);

        static RoundaboutPlan AnalyseRoundabout(EntityManager em, float3 p, RoundaboutSize size, out List<RoundaboutCut> cuts)
        {
            RoundaboutSpec spec = RoundaboutDesign.Spec(size);
            var plan = new RoundaboutPlan { Size = size, Spec = spec };
            cuts = new List<RoundaboutCut>();

            Entity junction = FindNode(em, p, RoundaboutJunctionSnap);
            if (junction != Entity.Null)
            {
                plan.Junction = junction;
                plan.Centre = Position(em, junction);
            }
            else
            {
                Entity road = FindSegment(em, p, RoadSpec.SnapRadius, out float t);
                if (road != Entity.Null)
                {
                    plan.Road = road;
                    plan.Centre = em.GetComponentData<RoadSegment>(road).Curve.Position(t);
                }
                else
                {
                    plan.Centre = OnGround(p);
                }
            }

            float3 c = plan.Centre;
            float rc = spec.CentreRadius;
            float outer = spec.OuterRadius;

            // The ring must be on the map and out of the water: check its outer edge.
            for (int q = 0; q < 4; q++)
            {
                Bezier3 arc = RoundaboutDesign.Arc(new float3(c.x, 0f, c.z), outer, q * math.PI * 0.5f, (q + 1) * math.PI * 0.5f);
                if (!InsideMap(arc))
                {
                    plan.Issue = RoundaboutPlan.Problem.OutsideMap;
                    return plan;
                }

                if (!IsBuildable(arc))
                {
                    plan.Issue = RoundaboutPlan.Problem.Water;
                    return plan;
                }
            }

            // A side road at a junction just outside the ring is also too close to it. The
            // junction is the thing to tell the player about, so that check goes first.
            bool roadTooClose = false;

            using (var query = em.CreateEntityQuery(typeof(RoadSegment)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp))
            {
                for (int i = 0; i < segments.Length; i++)
                {
                    RoadSegment data = segments[i];
                    float half = SegmentCrossSection.HalfWidth(em, entities[i]);
                    RoadClass roadClass = em.HasComponent<RoadCrossSectionInfo>(entities[i])
                        ? em.GetComponentData<RoadCrossSectionInfo>(entities[i]).Class
                        : RoadClass.Local;
                    float reach = outer + half + 1f;
                    float4 bounds = data.Curve.BoundsXZ();
                    if (c.x < bounds.x - reach || c.x > bounds.z + reach || c.z < bounds.y - reach || c.z > bounds.w + reach)
                    {
                        continue;
                    }

                    // Sample the centre line's distance from the ring's centre line, then find the crossings exactly.
                    int steps = math.clamp((int)math.ceil(data.Length / 0.5f), 16, 2048);
                    float previous = Radial(data.Curve, 0f, c, rc);
                    float nearest = previous;
                    var cut = new RoundaboutCut { Segment = entities[i], Data = data, StartInside = previous < 0f };
                    for (int k = 1; k <= steps; k++)
                    {
                        float t = k / (float)steps;
                        float f = Radial(data.Curve, t, c, rc);
                        nearest = math.min(nearest, f);
                        if ((previous < 0f) != (f < 0f))
                        {
                            cut.Crossings.Add(Bisect(data.Curve, (k - 1) / (float)steps, t, c, rc));
                        }

                        if (f < 0f && data.Vertical.Elevates() && MapSession.HasMap)
                        {
                            // The ring is on the ground: it can't cut a road on a bridge over it or in a tunnel under it.
                            float ground = MapSession.Current.HeightAt(data.Curve.Position(t).xz);
                            if (data.OnStructureAt(t, ground) || data.InTunnelAt(t, ground, roadClass))
                            {
                                plan.Issue = RoundaboutPlan.Problem.OnStructure;
                                return plan;
                            }
                        }

                        previous = f;
                    }

                    if (nearest >= 0f)
                    {
                        // Never reaches the ring's centre line: it must stay clear of the ring altogether.
                        if (nearest + rc < outer + half)
                        {
                            roadTooClose = true;
                        }

                        continue;
                    }

                    cut.Section = SegmentCrossSection.Read(em, entities[i]);
                    if (cut.Section.Has(LaneType.LightRail))
                    {
                        plan.Issue = RoundaboutPlan.Problem.TramTrack;
                        return plan;
                    }

                    cuts.Add(cut);
                }
            }

            // Deterministic order whatever the query returned.
            cuts.Sort((a, b) => a.Segment.Index.CompareTo(b.Segment.Index));

            var halfWidths = new List<float>();
            foreach (RoundaboutCut cut in cuts)
            {
                plan.RoadsTaken++;
                float half = cut.Section.HalfWidth;
                foreach (float t in cut.Crossings)
                {
                    cut.Arms.Add(plan.ArmAngles.Count);
                    plan.ArmAngles.Add(RoundaboutDesign.AngleOf(c, cut.Data.Curve.Position(t)));
                    halfWidths.Add(half);
                }

                // The pieces kept outside the ring must be long enough to be roads of their own.
                foreach ((float t0, float t1) in OutsidePieces(cut))
                {
                    if (cut.Data.Curve.Sub(t0, t1).Length() < RoadSpec.MinSegmentLength)
                    {
                        plan.Issue = RoundaboutPlan.Problem.JunctionTooClose;
                        return plan;
                    }
                }
            }

            if (roadTooClose)
            {
                plan.Issue = RoundaboutPlan.Problem.RoadTooClose;
                return plan;
            }

            // Roads must meet the ring with room between their kerbs.
            int n = plan.ArmAngles.Count;
            if (n > 1)
            {
                var order = new List<int>();
                for (int a = 0; a < n; a++)
                {
                    order.Add(a);
                }

                order.Sort((x, y) => plan.ArmAngles[x].CompareTo(plan.ArmAngles[y]));
                for (int a = 0; a < n; a++)
                {
                    int i = order[a], j = order[(a + 1) % n];
                    float gap = plan.ArmAngles[j] - plan.ArmAngles[i];
                    if (gap <= 0f)
                    {
                        gap += 2f * math.PI;
                    }

                    if (gap * rc - halfWidths[i] - halfWidths[j] < RoundaboutDesign.MinGapBetweenArms)
                    {
                        plan.Issue = RoundaboutPlan.Problem.ArmsTooClose;
                        return plan;
                    }
                }
            }

            // The ring takes the class of the biggest road that joins it (but is never a motorway) and carries their utility lines.
            RoadClass ringClass = RoadClass.Local;
            var modules = new List<UndergroundModule>();
            var overhead = OverheadWires.None;
            foreach (RoundaboutCut cut in cuts)
            {
                plan.StateRoad |= RoadCosts.IsState(cut.Section);
                if (cut.Crossings.Count == 0)
                {
                    continue;
                }

                ringClass = Bigger(ringClass, cut.Section.Class);
                modules.AddRange(cut.Section.Modules);
                overhead |= cut.Section.Overhead & OverheadWires.Trolleybus;
            }

            CrossSection ring = RoundaboutDesign.RingSection(size, GameSetup.Current.TrafficSides.Road, ringClass, modules);
            ring.Overhead = overhead; // trolleybuses follow the wire round the ring

            plan.Ring = ring;
            plan.StateRoad |= RoadCosts.IsState(ring);
            foreach (RoundaboutCut cut in cuts)
            {
                // Another level's line under a road taken in must go on under the ring (issue #818); a road wholly inside carries nothing on.
                var lost = new CrossSection();
                foreach (UndergroundModule m in cut.Section.Modules)
                {
                    bool carried = false;
                    foreach (UndergroundModule r in ring.Modules)
                    {
                        carried |= cut.Crossings.Count > 0 && r.Kind == m.Kind && r.Rating == m.Rating;
                    }

                    if (!carried) lost.Modules.Add(m);
                }

                plan.StateLineRefusal ??= OpenSquare.Simulation.Utilities.UtilityEditor.RoadRemovalRefusal(lost);
            }
            float round = 2f * math.PI * rc;
            plan.Construction = RoadCosts.Build(ring, round);
            plan.UpkeepPerYearCents = RoadCosts.UpkeepPerYear(ring, round).Total;
            return plan;
        }

        /// <summary>
        /// Builds a roundabout at p: a ring of one-way road round a central island,
        /// real size (<see cref="RoundaboutDesign.Spec"/>). Placed on a junction it
        /// replaces the junction; on a road it splits the road; on open ground it
        /// stands alone until roads are drawn to it. Every road that reaches the ring
        /// is cut where it meets it and joins it there; road inside the ring goes.
        /// Traffic circulates anticlockwise where it drives on the right. The ring is
        /// graded through layer 1 like any road. Returns false (changing nothing) if
        /// the plan is not valid.
        /// </summary>
        public static bool BuildRoundabout(EntityManager em, float3 p, RoundaboutSize size, TerraformContext context,
            out RoundaboutPlan plan, out TerraformResult grading)
        {
            grading = default;
            plan = AnalyseRoundabout(em, p, size, out List<RoundaboutCut> cuts);
            if (!plan.Valid)
            {
                return false;
            }

            GetOrCreateNetwork(em);
            TrafficSide side = GameSetup.Current.TrafficSides.Road;
            bool anticlockwise = RoundaboutDesign.Anticlockwise(side);
            RoundaboutSpec spec = plan.Spec;
            float3 c = plan.Centre;
            var touched = new HashSet<Entity>();

            CrossSection ring = plan.Ring;

            // One node per arm, plus bends so no ring segment is more than a quarter turn.
            List<float> angles = RoundaboutDesign.RingNodeAngles(plan.ArmAngles, anticlockwise);
            var ringNodes = new Entity[angles.Count];
            for (int i = 0; i < angles.Count; i++)
            {
                ringNodes[i] = CreateNode(em, OnGround(RoundaboutDesign.OnCircle(c, spec.CentreRadius, angles[i])));
                touched.Add(ringNodes[i]);
            }

            var armNode = new Entity[plan.ArmAngles.Count];
            for (int a = 0; a < armNode.Length; a++)
            {
                float best = float.MaxValue;
                for (int i = 0; i < angles.Count; i++)
                {
                    float d = math.abs(RoundaboutDesign.Sweep(angles[i], plan.ArmAngles[a], true));
                    d = math.min(d, 2f * math.PI - d);
                    if (d < best)
                    {
                        best = d;
                        armNode[a] = ringNodes[i];
                    }
                }
            }

            // The roads, cut back to the ring. New pieces first, so their outer nodes are kept.
            foreach (RoundaboutCut cut in cuts)
            {
                List<RoadBridgeSpan> bridges = ReadBridgeSpans(em, cut.Segment);
                bool dated = em.HasComponent<RoadBuilt>(cut.Segment);
                RoadBuilt built = dated ? em.GetComponentData<RoadBuilt>(cut.Segment) : default;
                bool tunnelled = em.HasComponent<RoadTunnel>(cut.Segment);
                RoadTunnel tunnel = tunnelled ? em.GetComponentData<RoadTunnel>(cut.Segment) : default;
                bool underWorks = em.HasComponent<RoadWorks>(cut.Segment);
                RoadWorks works = underWorks ? em.GetComponentData<RoadWorks>(cut.Segment) : default;
                string name = StreetNameEditor.Get(em, cut.Segment); // #566: the pieces outside the ring keep the street's name
                uint street = StreetEditor.StreetOf(em, cut.Segment); // #627: and its street

                // None of the tunnel is inside the ring, so the pieces kept share all its upkeep and load.
                float keptRange = 0f, sharedRange = 0f;
                long upkeepShared = 0;
                foreach ((float t0, float t1) in OutsidePieces(cut))
                {
                    keptRange += t1 - t0;
                }

                foreach ((float t0, float t1) in OutsidePieces(cut))
                {
                    Entity start = t0 <= 0f ? cut.Data.Start : armNode[cut.Arms[cut.Crossings.IndexOf(t0)]];
                    Entity end = t1 >= 1f ? cut.Data.End : armNode[cut.Arms[cut.Crossings.IndexOf(t1)]];
                    if (start == end)
                    {
                        continue;
                    }

                    Bezier3 piece = cut.Data.Curve.Sub(t0, t1).WithEnds(Position(em, start), Position(em, end));
                    Entity kept = CreateSegment(em, start, end, piece, cut.Section, cut.Data.Vertical);
                    CopyBridges(em, bridges, t0, t1, kept);
                    StreetNameEditor.Carry(em, name, street, kept);

                    // As old as the road it came from, or cutting a road would renew its demolition refund.
                    if (dated) em.SetComponentData(kept, built);
                    else if (em.HasComponent<RoadBuilt>(kept)) em.RemoveComponent<RoadBuilt>(kept);
                    if (underWorks) em.AddComponentData(kept, works);   // still being built or worked on (RoadWorksSystem)
                    if (tunnelled)
                    {
                        sharedRange += t1 - t0;
                        long upkeepSoFar = (long)math.round(tunnel.UpkeepPerYearCents * (double)(sharedRange / keptRange));
                        RoadTunnel share = tunnel;
                        share.UpkeepPerYearCents = upkeepSoFar - upkeepShared;
                        share.LoadKw = tunnel.LoadKw * ((t1 - t0) / keptRange);
                        upkeepShared = upkeepSoFar;
                        em.AddComponentData(kept, share);
                    }

                    touched.Add(start);
                    touched.Add(end);
                }
            }

            foreach (RoundaboutCut cut in cuts)
            {
                if (em.Exists(cut.Segment))
                {
                    RemoveSegment(em, cut.Segment, touched, removeOrphanNodes: true);
                }
            }

            // The ring, one-way in the direction of travel.
            var structures = default(RoadGrading.StructureResult);
            for (int i = 0; i < angles.Count; i++)
            {
                Entity from = ringNodes[i];
                Entity to = ringNodes[(i + 1) % angles.Count];
                float sweep = RoundaboutDesign.Sweep(angles[i], angles[(i + 1) % angles.Count], anticlockwise);
                Bezier3 arc = RoundaboutDesign.Arc(c, spec.CentreRadius, angles[i], angles[i] + sweep)
                    .WithEnds(Position(em, from), Position(em, to));
                Entity segment = CreateSegment(em, from, to, arc, ring, RoadVerticalMode.FollowTerrain);
                plan.RingSegments.Add(segment);
                GradeSegment(em, segment, ring.HalfWidth, ring.HalfWidth * 2f, context, ref grading, ref structures);
            }

            Commit(em, touched);
            return true;
        }

        /// <summary>The parameter ranges of a cut road that lie outside the ring.</summary>
        static IEnumerable<(float t0, float t1)> OutsidePieces(RoundaboutCut cut)
        {
            var bounds = new List<float> { 0f };
            bounds.AddRange(cut.Crossings);
            bounds.Add(1f);
            bool inside = cut.StartInside;
            for (int i = 0; i + 1 < bounds.Count; i++)
            {
                if (!inside)
                {
                    yield return (bounds[i], bounds[i + 1]);
                }

                inside = !inside;
            }
        }

        /// <summary>Gives the piece of a cut road between t0 and t1 the parts of its bridges that fall on it.</summary>
        static void CopyBridges(EntityManager em, List<RoadBridgeSpan> spans, float t0, float t1, Entity piece)
        {
            if (spans == null)
            {
                return;
            }

            DynamicBuffer<RoadBridgeSpan> kept = em.AddBuffer<RoadBridgeSpan>(piece);
            foreach (RoadBridgeSpan s in spans)
            {
                float from = math.max(s.T0, t0), to = math.min(s.T1, t1);
                if (to > from + 1e-5f)
                {
                    kept.Add(new RoadBridgeSpan { T0 = (from - t0) / (t1 - t0), T1 = (to - t0) / (t1 - t0), Type = s.Type, Above = s.Above });
                }
            }
        }

        /// <summary>Distance of the curve at t from the ring's centre line on XZ (negative inside).</summary>
        static float Radial(in Bezier3 curve, float t, float3 centre, float radius) =>
            math.sqrt(Bezier3.DistanceSqXZ(curve.Position(t), centre)) - radius;

        static float Bisect(in Bezier3 curve, float t0, float t1, float3 centre, float radius)
        {
            bool inside0 = Radial(curve, t0, centre, radius) < 0f;
            for (int i = 0; i < 30; i++)
            {
                float mid = (t0 + t1) * 0.5f;
                if ((Radial(curve, mid, centre, radius) < 0f) == inside0)
                {
                    t0 = mid;
                }
                else
                {
                    t1 = mid;
                }
            }

            return (t0 + t1) * 0.5f;
        }

        static RoadClass Bigger(RoadClass a, RoadClass b)
        {
            static int Rank(RoadClass r) => r switch
            {
                RoadClass.Trunk => 4,
                RoadClass.Motorway => 3,
                RoadClass.Arterial => 3,
                RoadClass.Collector => 2,
                RoadClass.Rural => 2,
                RoadClass.Local => 1,
                _ => 0,
            };

            RoadClass rb = b == RoadClass.Motorway ? RoadClass.Arterial : b;
            return Rank(rb) > Rank(a) ? rb : a;
        }
    }
}
