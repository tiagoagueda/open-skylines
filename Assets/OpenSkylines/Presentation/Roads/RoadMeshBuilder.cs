using System;
using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// Builds road meshes from road data, one sub-mesh per material: 0 asphalt,
    /// 1 pavement and kerbs, 2 road markings, then ballast, rails, grass and the
    /// other carriageway surfaces (concrete, setts, gravel, dirt).
    ///
    /// Shapes are built at ground level with heights as offsets; every vertex is
    /// then lifted onto the open map's terrain, so roads drape over hills. Until
    /// roads grade the ground under them, the offsets are generous enough that
    /// the terrain does not poke through on gentle slopes.
    /// </summary>
    public sealed partial class RoadMeshBuilder
    {
        public const int AsphaltSubMesh = 0;
        public const int PavementSubMesh = 1;
        public const int MarkingSubMesh = 2;

        /// <summary>Railway ballast, rails and sleepers, and grass under tram track of its own.</summary>
        public const int BallastSubMesh = 3, RailSubMesh = 4, GrassSubMesh = 5;

        /// <summary>Carriageways and other low strips not laid in asphalt (submesh 0): concrete, setts, gravel, dirt.</summary>
        public const int ConcreteSubMesh = 6, SettsSubMesh = 7, GravelSubMesh = 8, DirtSubMesh = 9;

        /// <summary>Top of the rails above the strip they lie on, and how wide a rail head is drawn, metres.</summary>
        const float RailHeight = 0.16f, RailHalfWidth = 0.05f;

        /// <summary>Sleepers: every this many metres, this long across the track.</summary>
        const float SleeperSpacing = 0.65f, SleeperLength = 2.6f, SleeperHalfDepth = 0.13f;

        public const float AsphaltY = 0.25f;
        public const float PavementY = 0.4f;
        const float MarkingY = AsphaltY + 0.01f;
        const float MarkingHalfWidth = 0.08f;
        const float DashLength = 3f;
        const float DashGap = 6f;

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles =
        {
            new List<int>(), new List<int>(), new List<int>(), new List<int>(), new List<int>(),
            new List<int>(), new List<int>(), new List<int>(), new List<int>(), new List<int>(),
        };

        /// <summary>While true, points carry their own heights (a viaduct deck) instead of being laid on the ground.</summary>
        bool m_OnDeck;

        /// <summary>Where the outer edge of a road stops: the ground, or the underside of a deck.</summary>
        float EdgeBottom => m_OnDeck ? -RoadEngineering.DeckDepth : 0f;

        public void Clear()
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            foreach (List<int> list in m_Triangles)
            {
                list.Clear();
            }
        }

        public void ToMesh(Mesh mesh)
        {
            mesh.Clear();
            mesh.indexFormat = m_Vertices.Count > 65000
                ? UnityEngine.Rendering.IndexFormat.UInt32
                : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(m_Vertices);
            mesh.SetNormals(m_Normals);
            mesh.subMeshCount = m_Triangles.Length;
            for (int i = 0; i < m_Triangles.Length; i++)
            {
                mesh.SetTriangles(m_Triangles[i], i, calculateBounds: false);
            }

            mesh.RecalculateBounds();
        }

        // ------------------------------------------------------------------ segments

        /// <summary>A road strip of the original 12 m road along a centre line, between its junction trims.</summary>
        public void AddSegment(in Bezier3 centre, float length) =>
            AddSegment(centre, length, RoadPresets.Get(RoadPresets.LocalStreet));

        /// <summary>
        /// A road along a centre line, between its junction trims, strip by strip
        /// from its cross-section: carriageway strips at asphalt height, sidewalks,
        /// verges and medians raised behind kerbs, dashed lines between traffic lanes.
        /// </summary>
        public void AddSegment(in Bezier3 centre, float length, CrossSection section) => AddSegment(centre, length, section, deck: false);

        /// <summary>
        /// As <see cref="AddSegment(in Bezier3, float, CrossSection)"/>; with <paramref name="deck"/>
        /// the road is laid at the curve's own heights instead of on the ground, on
        /// a deck <see cref="RoadEngineering.DeckDepth"/> deep, with piers down to the
        /// ground wherever there is room under it (unless <paramref name="piers"/> is
        /// false: the bridge's own supports are drawn by <see cref="AddBridges"/>).
        /// </summary>
        public void AddSegment(in Bezier3 centre, float length, CrossSection section, bool deck, bool piers = true)
        {
            m_OnDeck = deck;
            try
            {
                AddSegmentStrips(centre, length, section);
                if (deck)
                {
                    AddDeckUnderside(centre, length, section.HalfWidth);
                    if (piers)
                    {
                        AddPiers(centre, length, section.HalfWidth);
                    }
                }
            }
            finally
            {
                m_OnDeck = false;
            }
        }

        void AddSegmentStrips(in Bezier3 centre, float length, CrossSection section)
        {
            int lanes = section.Lanes.Count;
            var edges = new float2[lanes];
            var raised = new bool[lanes];
            var subMesh = new int[lanes];
            for (int k = 0; k < lanes; k++)
            {
                LaneSpec lane = section.Lanes[k];
                edges[k] = section.LaneEdges(k);
                // Ballast lies low, like the carriageway: no kerbs between a railway's strips.
                raised[k] = IsRaised(lane.Type) && lane.Surface != Surface.Ballast;
                // Raised strips are pavement behind kerbs; low ones (carriageway, shoulders, track) show their surface.
                subMesh[k] = raised[k] ? PavementSubMesh : SurfaceSubMesh(lane.Surface);
            }

            int steps = math.max(1, (int)math.ceil(length / 3f));
            float3 previousP = default, previousR = default;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float3 p = centre.Position(t);
                p.y = m_OnDeck ? p.y : 0f;
                float3 r = centre.Right(t);
                // An open movable span leaves its stretch of the deck to the moving leaves (#564, RoadMeshBuilder.Pockets.cs).
                if (i > 0 && !InDeckGap((i - 1) / (float)steps, t))
                {
                    for (int k = 0; k < lanes; k++)
                    {
                        // A turn pocket cut into a median (#563, RoadMeshBuilder.Pockets.cs).
                        if (raised[k] && Pockets.Count > 0 && PocketOf(k, out PocketCut cut) &&
                            AddPocketSlice(cut, (i - 1) / (float)steps, t, previousP, previousR, p, r, edges[k],
                                k > 0 && raised[k - 1], k < lanes - 1 && raised[k + 1], k == 0, k == lanes - 1, subMesh[k]))
                        {
                            continue;
                        }

                        AddLaneSlice(previousP, previousR, p, r, edges[k], raised[k],
                            k > 0 && raised[k - 1], k < lanes - 1 && raised[k + 1], k == 0, k == lanes - 1, subMesh[k]);
                    }
                }

                previousP = p;
                previousR = r;
            }

            if (Pockets.Count > 0) AddPocketMarkings(centre, length, edges);

            // Dashed lines between neighbouring traffic lanes, measured along the curve
            // (t is close enough to arc length for road curves).
            for (int k = 1; k < lanes; k++)
            {
                if (!section.Lanes[k - 1].Type.IsForMovingVehicles() || !section.Lanes[k].Type.IsForMovingVehicles() ||
                    section.Lanes[k - 1].Type.IsTrack() || section.Lanes[k].Type.IsTrack())
                {
                    continue;
                }

                if (AddSpiralLine(centre, length, section, edges, k))
                {
                    continue;
                }

                float offset = edges[k].x;
                for (float d = DashGap * 0.5f; d + DashLength <= length; d += DashLength + DashGap)
                {
                    if (InDeckGap(d / length, (d + DashLength) / length)) continue;
                    AddMarking(centre, d / length, (d + DashLength) / length, offset);
                }
            }

            // Track: two rails on every track, on sleepers where it is a railway.
            float gauge = (section.TrackGaugeMm > 0 ? section.TrackGaugeMm : 1435) / 1000f;
            OpenSkylines.Core.Rail.TrackLook look = TrackLookOf(section);
            for (int k = 0; k < lanes; k++)
            {
                LaneType type = section.Lanes[k].Type;
                if (!type.IsTrack())
                {
                    continue;
                }

                float middle = (edges[k].x + edges[k].y) * 0.5f;
                if (type == LaneType.Rail && look != OpenSkylines.Core.Rail.TrackLook.Ballasted)
                {
                    // A maglev's guideway beam or a vacuum tube (#420), not rails on sleepers.
                    AddGuidewayTrack(centre, length, middle, look);
                    continue;
                }
                if (type == LaneType.Rail)
                {
                    for (float d = SleeperSpacing * 0.5f; d < length; d += SleeperSpacing)
                    {
                        AddOffsetStrip(centre, (d - SleeperHalfDepth) / length, (d + SleeperHalfDepth) / length, middle, SleeperLength * 0.5f,
                            AsphaltY + 0.06f, PavementSubMesh);
                    }
                }

                // In the street the rails lie flush with the paving; on ballast or grass they stand on their sleepers.
                float railTop = AsphaltY + (section.Lanes[k].Surface == Surface.Asphalt || section.Lanes[k].Surface == Surface.Setts ? 0.01f : RailHeight);
                foreach (float side in new[] { -0.5f, 0.5f })
                {
                    AddOffsetStrip(centre, 0f, 1f, middle + side * gauge, RailHalfWidth, railTop, RailSubMesh, length);
                }
            }
        }

        /// <summary>
        /// Track through a junction along a turn's own curve, so it follows the
        /// track's direction however the roads meet it: two rails, on sleepers
        /// where the junction is all railway (<paramref name="onBallast"/>), flush
        /// with crossing panels a little wider than the track where it crosses a
        /// road (<paramref name="crossing"/>).
        /// </summary>
        const float CrossingPanelLift = 0.06f;

        public void AddTrackThrough(in Bezier3 curve, float gaugeMetres, bool onBallast, bool crossing)
        {
            float length = math.max(0.1f, curve.Length());
            if (onBallast)
            {
                for (float d = SleeperSpacing * 0.5f; d < length; d += SleeperSpacing)
                {
                    AddOffsetStrip(curve, (d - SleeperHalfDepth) / length, (d + SleeperHalfDepth) / length, 0f, SleeperLength * 0.5f, AsphaltY + 0.06f, PavementSubMesh);
                }
            }
            else if (crossing)
            {
                // A little proud of the junction's plate: it is draped at its corners only, so it can rise between them.
                AddOffsetStrip(curve, 0f, 1f, 0f, gaugeMetres * 0.5f + 0.6f, AsphaltY + CrossingPanelLift, PavementSubMesh, length);
            }

            float railTop = AsphaltY + (onBallast ? RailHeight : CrossingPanelLift + 0.02f);
            foreach (float side in new[] { -0.5f, 0.5f })
            {
                AddOffsetStrip(curve, 0f, 1f, side * gaugeMetres, RailHalfWidth, railTop, RailSubMesh, length);
            }
        }

        /// <summary>A flat strip along part of a curve (t0 to t1), offset sideways, at a height above the road's base.</summary>
        void AddOffsetStrip(in Bezier3 centre, float t0, float t1, float offset, float halfWidth, float y, int subMesh, float length = 0f)
        {
            int steps = length > 0f ? math.max(1, (int)math.ceil(length * (t1 - t0) / 3f)) : 1;
            for (int i = 0; i < steps; i++)
            {
                float a = math.lerp(t0, t1, i / (float)steps), b = math.lerp(t0, t1, (i + 1) / (float)steps);
                float3 pa = centre.Position(a), pb = centre.Position(b);
                float3 ra = centre.Right(a), rb = centre.Right(b);
                pa.y = m_OnDeck ? pa.y : 0f;
                pb.y = m_OnDeck ? pb.y : 0f;
                AddQuadUp(subMesh,
                    pa + ra * (offset - halfWidth) + Up(y), pa + ra * (offset + halfWidth) + Up(y),
                    pb + rb * (offset + halfWidth) + Up(y), pb + rb * (offset - halfWidth) + Up(y));
            }
        }

        /// <summary>
        /// The submesh a low strip of this surface is drawn in. Pavers count as
        /// concrete and calçada as setts: a small palette, close enough from above.
        /// </summary>
        public static int SurfaceSubMesh(Surface surface) => surface switch
        {
            Surface.Concrete or Surface.Pavers => ConcreteSubMesh,
            Surface.Setts or Surface.Calcada => SettsSubMesh,
            Surface.Gravel => GravelSubMesh,
            Surface.Dirt => DirtSubMesh,
            Surface.Grass => GrassSubMesh,
            Surface.Ballast => BallastSubMesh,
            _ => AsphaltSubMesh,
        };

        /// <summary>
        /// What a road's carriageway is mostly laid in: the surface covering the
        /// most width of its traffic lanes (not track). Asphalt when it has none.
        /// </summary>
        public static Surface CarriagewaySurface(CrossSection section)
        {
            Surface best = Surface.Asphalt;
            float bestWidth = 0f;
            for (int k = 0; k < section.Lanes.Count; k++)
            {
                LaneSpec lane = section.Lanes[k];
                if (!lane.Type.IsForMovingVehicles() || lane.Type.IsTrack())
                {
                    continue;
                }

                float width = 0f;
                for (int m = 0; m < section.Lanes.Count; m++)
                {
                    if (section.Lanes[m].Surface == lane.Surface && section.Lanes[m].Type.IsForMovingVehicles() && !section.Lanes[m].Type.IsTrack())
                    {
                        float2 edge = section.LaneEdges(m);
                        width += edge.y - edge.x;
                    }
                }

                if (width > bestWidth)
                {
                    best = lane.Surface;
                    bestWidth = width;
                }
            }

            return best;
        }

        /// <summary>
        /// The surface of a junction's plate where roads of different surfaces meet:
        /// the best-made of them (asphalt, then concrete, setts, gravel, dirt), as
        /// the bigger road is paved through the junction. Track arms do not count.
        /// </summary>
        public static Surface JunctionSurface(List<JunctionArm> arms)
        {
            Surface best = Surface.Asphalt;
            int bestRank = int.MaxValue;
            foreach (JunctionArm arm in arms)
            {
                int rank = PavedRank(arm.Surface);
                if (!arm.Track && rank < bestRank)
                {
                    best = arm.Surface;
                    bestRank = rank;
                }
            }

            return best;
        }

        static int PavedRank(Surface surface) => SurfaceSubMesh(surface) switch
        {
            AsphaltSubMesh => 0,
            ConcreteSubMesh => 1,
            SettsSubMesh => 2,
            GravelSubMesh => 3,
            DirtSubMesh => 4,
            _ => 5,
        };

        /// <summary>Strips that sit on a kerb above the carriageway.</summary>
        static bool IsRaised(LaneType type) =>
            type == LaneType.Sidewalk || type == LaneType.Planting || type == LaneType.Median || type == LaneType.Buffer;

        /// <summary>One slice of one strip between two cross sections, with kerbs where it meets lower strips.</summary>
        void AddLaneSlice(float3 p0, float3 r0, float3 p1, float3 r1, float2 edge, bool raised,
            bool leftRaised, bool rightRaised, bool outerLeft, bool outerRight, int subMesh)
        {
            float y = raised ? PavementY : AsphaltY;
            AddQuadUp(subMesh,
                p0 + r0 * edge.x + Up(y), p0 + r0 * edge.y + Up(y),
                p1 + r1 * edge.y + Up(y), p1 + r1 * edge.x + Up(y));

            float3 right = (r0 + r1) * 0.5f;
            if (raised)
            {
                // Kerbs facing a lower strip beside it, and the outer edges down to the ground (or the deck's underside).
                if (!leftRaised)
                {
                    AddWall(p0 + r0 * edge.x, p1 + r1 * edge.x, -right, outerLeft ? EdgeBottom : AsphaltY);
                }

                if (!rightRaised)
                {
                    AddWall(p0 + r0 * edge.y, p1 + r1 * edge.y, right, outerRight ? EdgeBottom : AsphaltY);
                }
            }
            else
            {
                // A road with no sidewalk: the edge of the asphalt down to the ground.
                if (outerLeft)
                {
                    AddWall(p0 + r0 * edge.x, p1 + r1 * edge.x, -right, EdgeBottom, AsphaltY);
                }

                if (outerRight)
                {
                    AddWall(p0 + r0 * edge.y, p1 + r1 * edge.y, right, EdgeBottom, AsphaltY);
                }
            }
        }

        void AddMarking(in Bezier3 centre, float t0, float t1, float offset = 0f)
        {
            float3 p0 = centre.Position(t0) + centre.Right(t0) * offset;
            float3 p1 = centre.Position(t1) + centre.Right(t1) * offset;
            float3 r0 = centre.Right(t0) * MarkingHalfWidth;
            float3 r1 = centre.Right(t1) * MarkingHalfWidth;
            p0.y = m_OnDeck ? p0.y + MarkingY : MarkingY;
            p1.y = m_OnDeck ? p1.y + MarkingY : MarkingY;
            AddQuadUp(MarkingSubMesh, p0 - r0, p0 + r0, p1 + r1, p1 - r1);
        }

        // ------------------------------------------------------------------ junctions

        /// <summary>One road arriving at a junction, as the junction mesh needs it.</summary>
        public struct JunctionArm
        {
            /// <summary>Point on the centre line where the segment's own mesh stops.</summary>
            public float3 End;

            /// <summary>Unit direction from the junction out along the segment.</summary>
            public float3 Direction;

            /// <summary>
            /// Edges of the carriageway and of the whole road, as offsets to the right of
            /// <see cref="Direction"/>; zero for the original 12 m road.
            /// </summary>
            public float2 Carriageway;
            public float2 Outer;

            /// <summary>A railway or tram track of its own: where only such arms meet, the junction is ballast, not asphalt.</summary>
            public bool Track;

            /// <summary>What the arm's carriageway is laid in (<see cref="CarriagewaySurface"/>); the plate takes the best-made of them.</summary>
            public Surface Surface;
        }

        /// <summary>
        /// Fills the space between trimmed segment ends: an asphalt polygon in the
        /// middle and pavement corners between neighbouring arms.
        /// </summary>
        public void AddJunction(float3 centre, List<JunctionArm> arms) => AddJunction(centre, arms, deck: false);

        /// <summary>
        /// As <see cref="AddJunction(float3, List{JunctionArm})"/>; with <paramref name="deck"/>
        /// the junction stands in the air at <paramref name="centre"/>'s height
        /// (where elevated roads meet), with a deck under it.
        /// </summary>
        public void AddJunction(float3 centre, List<JunctionArm> arms, bool deck)
        {
            if (arms.Count < 2)
            {
                return;
            }

            float baseY = deck ? centre.y : 0f;
            float3 Level(float3 p) => deck ? p : new float3(p.x, 0f, p.z);
            bool onDeck = m_OnDeck;
            m_OnDeck = deck;
            try
            {
                AddJunctionShape(centre, arms, baseY, Level);
                if (deck)
                {
                    var ring = new List<float3>(arms.Count * 2);
                    foreach (JunctionArm arm in arms)
                    {
                        float3 r = Bezier3.RightOf(arm.Direction);
                        ring.Add(Level(arm.End) + r * arm.Outer.y);
                        ring.Add(Level(arm.End) + r * arm.Outer.x);
                    }

                    float3 under = new float3(centre.x, baseY - RoadEngineering.DeckDepth, centre.z);
                    for (int i = 0; i < ring.Count; i++)
                    {
                        AddTriangleDown(PavementSubMesh, under, ring[i] + Up(-RoadEngineering.DeckDepth), ring[(i + 1) % ring.Count] + Up(-RoadEngineering.DeckDepth));
                        AddWall(ring[i], ring[(i + 1) % ring.Count], ring[i] - under, -RoadEngineering.DeckDepth, AsphaltY);
                    }
                }
            }
            finally
            {
                m_OnDeck = onDeck;
            }
        }

        void AddJunctionShape(float3 centre, List<JunctionArm> arms, float baseY, System.Func<float3, float3> level)
        {
            arms.Sort((x, y) => math.atan2(x.Direction.z, x.Direction.x).CompareTo(math.atan2(y.Direction.z, y.Direction.x)));

            centre.y = baseY;
            for (int i = 0; i < arms.Count; i++)
            {
                JunctionArm arm = arms[i];
                if (math.all(arm.Outer == float2.zero))
                {
                    arm.Carriageway = new float2(-RoadSpec.AsphaltHalfWidth, RoadSpec.AsphaltHalfWidth);
                    arm.Outer = new float2(-RoadSpec.HalfWidth, RoadSpec.HalfWidth);
                    arms[i] = arm;
                }
            }

            bool allTrack = arms.Count > 0 && arms.TrueForAll(a => a.Track);
            // Corners in counter-clockwise order: for an arm pointing away from the
            // junction, its right side comes first going counter-clockwise.
            var ring = new List<float3>(arms.Count * 2);
            foreach (JunctionArm arm in arms)
            {
                float3 r = Bezier3.RightOf(arm.Direction);
                // The ballast shoulders continue through a track joint as well as the rails.
                float2 edges = allTrack ? arm.Outer : arm.Carriageway;
                ring.Add(level(arm.End) + r * edges.y);
                ring.Add(level(arm.End) + r * edges.x);
            }
            int plate = allTrack ? BallastSubMesh : SurfaceSubMesh(JunctionSurface(arms));
            for (int i = 0; i < ring.Count; i++)
            {
                AddTriangleUp(plate,
                    centre + Up(AsphaltY), ring[i] + Up(AsphaltY), ring[(i + 1) % ring.Count] + Up(AsphaltY));
            }

            // Pavement corners: from the left side of one arm to the right side of the next.
            // Where only track meets, the ballast is all there is: no kerbed corners.
            for (int i = 0; i < arms.Count && !allTrack; i++)
            {
                JunctionArm arm = arms[i];
                JunctionArm next = arms[(i + 1) % arms.Count];
                float3 r = Bezier3.RightOf(arm.Direction);
                float3 rn = Bezier3.RightOf(next.Direction);

                float3 innerA = level(arm.End) + r * arm.Carriageway.x;
                float3 outerA = level(arm.End) + r * arm.Outer.x;
                float3 innerB = level(next.End) + rn * next.Carriageway.y;
                float3 outerB = level(next.End) + rn * next.Outer.y;

                if (math.distancesq(innerA, outerA) < 0.01f && math.distancesq(innerB, outerB) < 0.01f)
                {
                    continue; // No sidewalks on either side: the asphalt fills the corner.
                }

                if (math.distancesq(innerA, innerB) < 0.01f && math.distancesq(outerA, outerB) < 0.01f)
                {
                    continue; // Straight continuation: nothing to fill.
                }

                AddQuadUp(PavementSubMesh,
                    innerA + Up(PavementY), outerA + Up(PavementY), outerB + Up(PavementY), innerB + Up(PavementY));

                float3 towardsRoad = centre - (innerA + innerB) * 0.5f;
                AddWall(innerA, innerB, towardsRoad);
            }
        }

        // ------------------------------------------------------------------ viaducts

        /// <summary>The underside of a deck, facing down, so the road is solid seen from below.</summary>
        void AddDeckUnderside(in Bezier3 centre, float length, float halfWidth)
        {
            int steps = math.max(1, (int)math.ceil(length / 3f));
            float3 down = new float3(0f, -RoadEngineering.DeckDepth, 0f);
            for (int i = 0; i < steps; i++)
            {
                float t0 = i / (float)steps, t1 = (i + 1) / (float)steps;
                if (InDeckGap(t0, t1)) continue;
                float3 p0 = centre.Position(t0) + down, p1 = centre.Position(t1) + down;
                float3 r0 = centre.Right(t0) * halfWidth, r1 = centre.Right(t1) * halfWidth;
                AddQuadDown(PavementSubMesh, p0 - r0, p0 + r0, p1 + r1, p1 - r1);
            }
        }

        /// <summary>
        /// Piers every <see cref="RoadEngineering.PierSpacing"/> metres where the
        /// deck stands clear of the ground: concrete walls across the road, from a
        /// little below the ground to the deck's underside.
        /// </summary>
        void AddPiers(in Bezier3 centre, float length, float halfWidth)
        {
            int count = (int)math.floor(length / RoadEngineering.PierSpacing);
            float start = (length - count * RoadEngineering.PierSpacing) * 0.5f;
            for (int i = 0; i <= count; i++)
            {
                float t = math.saturate((start + i * RoadEngineering.PierSpacing) / math.max(length, 0.01f));
                float3 p = centre.Position(t);
                float top = p.y - RoadEngineering.DeckDepth;
                float ground = MapSession.GroundHeight(p.x, p.z);
                if (top - ground < 1f)
                {
                    continue;
                }

                float3 along = centre.Direction(t) * (RoadEngineering.PierThickness * 0.5f);
                float3 across = centre.Right(t) * (halfWidth * 0.6f);
                AddBox(PavementSubMesh, new float3(p.x, 0f, p.z), along, across, ground - 0.5f, top);
            }
        }

        /// <summary>
        /// The road as planned, for the road tool: a strip at the profile's own
        /// heights, submesh 0 on the ground or graded, submesh 2 where it is on a
        /// viaduct (with its piers). Each piece starts at a <paramref name="pieceStarts"/> index.
        /// </summary>
        public void AddProfileStrip(IReadOnlyList<float3> profile, IReadOnlyList<bool> onStructure, IReadOnlyList<int> pieceStarts,
            float halfWidth, float lift, bool piers = true)
        {
            m_OnDeck = true;
            try
            {
                float sinceLastPier = RoadEngineering.PierSpacing;
                for (int k = 1; k < profile.Count; k++)
                {
                    if (Contains(pieceStarts, k))
                    {
                        continue;
                    }

                    float3 a = profile[k - 1], b = profile[k];
                    float3 dir = math.normalizesafe(new float3(b.x - a.x, 0f, b.z - a.z));
                    float3 r = Bezier3.RightOf(dir) * halfWidth;
                    bool structure = onStructure[k - 1] || onStructure[k];
                    int subMesh = structure ? MarkingSubMesh : AsphaltSubMesh;
                    AddQuadUp(subMesh, a - r + Up(lift), a + r + Up(lift), b + r + Up(lift), b - r + Up(lift));

                    sinceLastPier += math.distance(a.xz, b.xz);
                    if (piers && structure && sinceLastPier >= RoadEngineering.PierSpacing)
                    {
                        sinceLastPier = 0f;
                        float ground = MapSession.GroundHeight(b.x, b.z);
                        AddBox(MarkingSubMesh, new float3(b.x, 0f, b.z), dir * 0.5f, r * 0.15f, ground, b.y);
                    }
                }
            }
            finally
            {
                m_OnDeck = false;
            }
        }

        static bool Contains(IReadOnlyList<int> list, int value)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == value)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>An upright box centred on <paramref name="centre"/> (XZ), half-extents along two horizontal axes, from bottom to top.</summary>
        void AddBox(int subMesh, float3 centre, float3 halfAlong, float3 halfAcross, float bottom, float top)
        {
            bool onDeck = m_OnDeck;
            m_OnDeck = true;
            float3 c0 = new float3(centre.x, bottom, centre.z), c1 = new float3(centre.x, top, centre.z);
            float3[] corners = { -halfAlong - halfAcross, halfAlong - halfAcross, halfAlong + halfAcross, -halfAlong + halfAcross };
            for (int i = 0; i < 4; i++)
            {
                float3 a = corners[i], b = corners[(i + 1) % 4];
                float3 normal = math.normalizesafe(a + b);
                float3 a0 = c0 + a, b0 = c0 + b, a1 = c1 + a, b1 = c1 + b;
                if (math.dot(math.cross(b0 - a0, a1 - a0), normal) < 0f)
                {
                    (a0, b0) = (b0, a0);
                    (a1, b1) = (b1, a1);
                }

                AddTriangle(subMesh, a0, b0, a1, normal);
                AddTriangle(subMesh, a1, b0, b1, normal);
            }

            m_OnDeck = onDeck;
        }

        /// <summary>Adds a quad facing down, whatever order the points come in.</summary>
        void AddQuadDown(int subMesh, float3 p0, float3 p1, float3 p2, float3 p3)
        {
            AddTriangleDown(subMesh, p0, p1, p2);
            AddTriangleDown(subMesh, p0, p2, p3);
        }

        void AddTriangleDown(int subMesh, float3 p0, float3 p1, float3 p2)
        {
            if (math.cross(p1 - p0, p2 - p0).y > 0f)
            {
                (p1, p2) = (p2, p1);
            }

            AddTriangle(subMesh, p0, p1, p2, new float3(0f, -1f, 0f));
        }

        // ------------------------------------------------------------------ previews

        /// <summary>A flat strip the width of the road, for tool previews and highlights.</summary>
        public void AddFlatStrip(in Bezier3 centre, float length, float y, float halfWidth, int subMesh = AsphaltSubMesh)
        {
            int steps = math.max(1, (int)math.ceil(length / 3f));
            for (int i = 0; i < steps; i++)
            {
                float t0 = i / (float)steps;
                float t1 = (i + 1) / (float)steps;
                float3 p0 = Flat(centre.Position(t0));
                float3 p1 = Flat(centre.Position(t1));
                float3 r0 = centre.Right(t0) * halfWidth;
                float3 r1 = centre.Right(t1) * halfWidth;
                AddQuadUp(subMesh, p0 - r0 + Up(y), p0 + r0 + Up(y), p1 + r1 + Up(y), p1 - r1 + Up(y));
            }
        }

        /// <summary>A flat disc, for snap markers.</summary>
        public void AddDisc(float3 centre, float radius, float y, int subMesh = AsphaltSubMesh)
        {
            const int sides = 24;
            centre = Flat(centre) + Up(y);
            for (int i = 0; i < sides; i++)
            {
                math.sincos(2f * math.PI * i / sides, out float s0, out float c0);
                math.sincos(2f * math.PI * (i + 1) / sides, out float s1, out float c1);
                AddTriangleUp(subMesh, centre, centre + new float3(c0, 0f, s0) * radius, centre + new float3(c1, 0f, s1) * radius);
            }
        }

        /// <summary>A flat ring at the centre's own height, not laid on the ground: a mark in the air (a sight line's).</summary>
        public void AddAloftRing(float3 centre, float radius, float width, int subMesh = AsphaltSubMesh)
        {
            bool was = m_OnDeck;
            m_OnDeck = true;
            try
            {
                AddRingAt(centre, radius, width, 0f, subMesh);
            }
            finally
            {
                m_OnDeck = was;
            }
        }

        /// <summary>
        /// A ring draped on the ground, <paramref name="y"/> above it (the centre's
        /// own height is not used), for brush outlines. Only its corners follow
        /// the ground: a very wide one cuts through hills between them.
        /// </summary>
        public void AddRing(float3 centre, float radius, float width, float y, int subMesh = AsphaltSubMesh) =>
            AddRingAt(Flat(centre), radius, width, y, subMesh);

        void AddRingAt(float3 centre, float radius, float width, float y, int subMesh)
        {
            int sides = math.clamp((int)(radius * 0.5f), 32, 128);
            float inner = math.max(0f, radius - width * 0.5f), outer = radius + width * 0.5f;
            for (int i = 0; i < sides; i++)
            {
                math.sincos(2f * math.PI * i / sides, out float s0, out float c0);
                math.sincos(2f * math.PI * (i + 1) / sides, out float s1, out float c1);
                float3 d0 = new float3(c0, 0f, s0), d1 = new float3(c1, 0f, s1);
                AddQuadUp(subMesh, centre + d0 * inner + Up(y), centre + d0 * outer + Up(y),
                    centre + d1 * outer + Up(y), centre + d1 * inner + Up(y));
            }
        }

        // ------------------------------------------------------------------ primitives

        static float3 Up(float y) => new float3(0f, y, 0f);
        static float3 Flat(float3 p) => new float3(p.x, 0f, p.z);

        /// <summary>Adds a triangle facing up, whatever order the points come in.</summary>
        void AddTriangleUp(int subMesh, float3 p0, float3 p1, float3 p2)
        {
            if (math.cross(p1 - p0, p2 - p0).y < 0f)
            {
                (p1, p2) = (p2, p1);
            }

            AddTriangle(subMesh, p0, p1, p2, new float3(0f, 1f, 0f));
        }

        void AddQuadUp(int subMesh, float3 p0, float3 p1, float3 p2, float3 p3)
        {
            AddTriangleUp(subMesh, p0, p1, p2);
            AddTriangleUp(subMesh, p0, p2, p3);
        }

        /// <summary>
        /// A vertical face between two ground points, from asphalt (or ground)
        /// height up to pavement height, facing <paramref name="facing"/>.
        /// </summary>
        void AddWall(float3 a, float3 b, float3 facing, float bottom = AsphaltY, float top = PavementY)
        {
            float3 normal = math.normalizesafe(new float3(facing.x, 0f, facing.z));
            if (!m_OnDeck)
            {
                a = Flat(a);
                b = Flat(b);
            }

            float3 a0 = a + Up(bottom), a1 = a + Up(top);
            float3 b0 = b + Up(bottom), b1 = b + Up(top);

            // Unity's front faces wind clockwise, which makes cross(p1-p0, p2-p0) the outward normal.
            if (math.dot(math.cross(b0 - a0, a1 - a0), normal) < 0f)
            {
                (a0, b0) = (b0, a0);
                (a1, b1) = (b1, a1);
            }

            AddTriangle(PavementSubMesh, a0, b0, a1, normal);
            AddTriangle(PavementSubMesh, a1, b0, b1, normal);
        }

        void AddTriangle(int subMesh, float3 p0, float3 p1, float3 p2, float3 normal)
        {
            if (!m_OnDeck)
            {
                p0.y += MapSession.GroundHeight(p0.x, p0.z);
                p1.y += MapSession.GroundHeight(p1.x, p1.z);
                p2.y += MapSession.GroundHeight(p2.x, p2.z);
            }

            int index = m_Vertices.Count;
            m_Vertices.Add(p0);
            m_Vertices.Add(p1);
            m_Vertices.Add(p2);
            m_Normals.Add(normal);
            m_Normals.Add(normal);
            m_Normals.Add(normal);
            List<int> triangles = m_Triangles[subMesh];
            triangles.Add(index);
            triangles.Add(index + 1);
            triangles.Add(index + 2);
        }
    }
}
