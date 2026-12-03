using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// A bus stop's road, its height and its two rules (issue #824,
    /// <see cref="BusStopRules"/>): the road is picked by place and height, the
    /// stop stands at that road's level (on a bridge's, a viaduct's or a
    /// landmark's deck, or in a tunnel), and it may go there when stopping is
    /// permitted on the road and pedestrians can reach its side of it.
    /// </summary>
    public static partial class TransportEditor
    {
        /// <summary>How far beside a road's edge a separate footway may run and still serve a stop on it, metres.</summary>
        public const float FootwayAlongside = 8f;

        /// <summary>How much higher or lower such a footway may be, metres.</summary>
        const float FootwayLevel = 1.5f;

        static float TerrainAt(float2 xz) => MapSession.HasMap ? MapSession.GroundHeight(xz.x, xz.y) : 0f;

        static bool WaterAt(float2 xz) => MapSession.HasMap && MapSession.Current.IsWater(xz);

        /// <summary>Whether a road is off the ground at a point of it: on a deck or in a tunnel.</summary>
        static bool OffGroundAt(float3 road) => BusStopRules.OffGround(road.y, TerrainAt(road.xz), WaterAt(road.xz));

        /// <summary>Where a stop beside (or in) a road stands: at the road's height on a deck or in a tunnel, else on the ground.</summary>
        static float3 StopPoint(float3 road, float2 xz)
        {
            float y = OffGroundAt(road) || !MapSession.HasMap ? road.y : TerrainAt(xz);
            return new float3(xz.x, y, xz.y);
        }

        /// <summary>
        /// The road a bus stop at (or a cursor on) <paramref name="p"/> belongs to,
        /// by place and height (<see cref="BusStopRules.PickScore"/>), within
        /// <paramref name="radius"/> metres across: a road buses run on before any
        /// footway or cycle track, never a railway. t is the nearest point on it.
        /// </summary>
        public static Entity FindStopRoad(EntityManager em, float3 p, float radius, out float t)
        {
            Entity best = Entity.Null;
            float bestScore = float.MaxValue;
            bool bestCarries = false;
            t = 0f;
            using var query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                Bezier3 curve = segments[i].Curve;
                float4 bounds = curve.BoundsXZ();
                if (p.x < bounds.x - radius || p.x > bounds.z + radius || p.z < bounds.y - radius || p.z > bounds.w + radius)
                {
                    continue;
                }

                float at = curve.ClosestT(p);
                float3 on = curve.Position(at);
                float across = math.distance(on.xz, p.xz);
                if (across > radius)
                {
                    continue;
                }

                CrossSection section = SegmentCrossSection.Read(em, entities[i]);
                if (section.Network == TrackNetwork.Rail)
                {
                    continue;
                }

                bool carries = BusStopRules.CarriesBuses(section);
                float score = BusStopRules.PickScore(across, section.HalfWidth, p.y - on.y);
                if (best == Entity.Null || (carries && !bestCarries) ||
                    (carries == bestCarries && (score < bestScore || (score == bestScore && entities[i].Index < best.Index))))
                {
                    best = entities[i];
                    bestScore = score;
                    bestCarries = carries;
                    t = at;
                }
            }

            return best;
        }

        /// <summary>The road a stop standing at <paramref name="position"/> and facing <paramref name="yaw"/> serves: the one in front of it at its height.</summary>
        public static Entity StopRoadOf(EntityManager em, TransportFacilityType type, float3 position, float yaw, out float t)
        {
            float reach = type != null && type.OffStreet ? LayByWidth + type.Depth * 0.5f : StopSetback;
            float2 forward = new float2(math.sin(yaw), math.cos(yaw));
            float2 kerb = position.xz + forward * reach;
            return FindStopRoad(em, new float3(kerb.x, position.y, kerb.y), StopSnapRadius, out t);
        }

        static Entity StopRoadOf(EntityManager em, Entity stop, out float t)
        {
            TransportFacility f = em.GetComponentData<TransportFacility>(stop);
            return StopRoadOf(em, TransportCatalog.Type(f.Type.ToString()), f.Position, f.Yaw, out t);
        }

        /// <summary>Whether a bus stop standing here is off the ground: on a deck or in a tunnel.</summary>
        public static bool StopOffGround(float3 position) =>
            MapSession.HasMap && math.abs(position.y - TerrainAt(position.xz)) > 0.1f;

        /// <summary>Which of the two rules a stop at <paramref name="position"/> beside <paramref name="segment"/> fails.</summary>
        public static StopRefusal StopRefusalAt(EntityManager em, Entity segment, float t, float3 position)
        {
            CrossSection section = SegmentCrossSection.Read(em, segment);
            StopRefusal refusal = StopRefusal.None;
            BusStoppingRule stopping = em.HasComponent<LandmarkDeck>(segment)
                ? em.GetComponentData<LandmarkDeck>(segment).Stopping : BusStoppingRule.ByClass;
            if (stopping == BusStoppingRule.ByClass) stopping = RoadPresets.StoppingOf(section.Id);
            if (!BusStopRules.StoppingAllowed(section, stopping))
            {
                refusal |= StopRefusal.NoStopping;
            }

            if (!PedestriansReach(em, segment, section, t, position))
            {
                refusal |= StopRefusal.NoPedestrians;
            }

            return refusal;
        }

        /// <summary>
        /// Rule 2: the stop's side of the road has a pavement or footway (its own,
        /// or a separate one running alongside at its level) that joins walkways
        /// reaching the ground. Tram track on its own right of way needs none at
        /// ground level: its platform opens onto the ground.
        /// </summary>
        static bool PedestriansReach(EntityManager em, Entity segment, CrossSection section, float t, float3 position)
        {
            RoadSegment s = em.GetComponentData<RoadSegment>(segment);
            float3 on = s.Curve.Position(t);
            float2 along = math.normalizesafe(s.Curve.Direction(t).xz, new float2(1f, 0f));
            float2 right = new float2(along.y, -along.x);
            float across = math.dot(position.xz - on.xz, right);
            // An island in the street is reached from either side.
            int side = math.abs(across) < section.HalfWidth - 0.05f ? 0 : across >= 0f ? 1 : -1;
            if (section.Network == TrackNetwork.Tram && !OffGroundAt(on))
            {
                return true;
            }

            List<Entity> lifts = null;
            if (BusStopRules.HasWalkway(section, side) && WalkReachesGround(em, segment, ref lifts))
            {
                return true;
            }

            using var query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            float widest = section.HalfWidth + FootwayAlongside + 6f;
            for (int i = 0; i < segments.Length; i++)
            {
                if (entities[i] == segment) continue;
                float4 b = segments[i].Curve.BoundsXZ();
                if (on.x < b.x - widest || on.x > b.z + widest || on.z < b.y - widest || on.z > b.w + widest) continue;
                float3 q = segments[i].Curve.Position(segments[i].Curve.ClosestT(on));
                float lateral = math.dot(q.xz - on.xz, right);
                if (side != 0 ? lateral * side <= 0f : lateral == 0f) continue;
                if (math.abs(q.y - on.y) > FootwayLevel) continue;
                CrossSection other = SegmentCrossSection.Read(em, entities[i]);
                if (BusStopRules.CarriesBuses(other) || !BusStopRules.Walkable(other)) continue;
                if (math.distance(q.xz, on.xz) > section.HalfWidth + other.HalfWidth + FootwayAlongside) continue;
                if (WalkReachesGround(em, entities[i], ref lifts))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether the walkways from a segment, followed from junction to junction,
        /// reach the ground: a pavement at ground level, a bridge's pavement at its
        /// ends, a tunnel's at its portals, or the corner a street lift lands at.
        /// </summary>
        static bool WalkReachesGround(EntityManager em, Entity start, ref List<Entity> lifts)
        {
            if (lifts == null)
            {
                lifts = new List<Entity>();
                using var query = em.CreateEntityQuery(typeof(StreetLift));
                using NativeArray<Entity> found = query.ToEntityArray(Allocator.Temp);
                foreach (Entity e in found) lifts.Add(e);
            }

            List<Entity> streetLifts = lifts;

            bool MeetsGround(Entity segment)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(segment);
                int samples = math.max(2, (int)math.ceil(s.Length / 8f));
                for (int i = 0; i <= samples; i++)
                {
                    float3 p = s.Curve.Position(i / (float)samples);
                    if (!WaterAt(p.xz) && math.abs(p.y - TerrainAt(p.xz)) <= BusStopRules.GroundContact)
                    {
                        return true;
                    }
                }

                foreach (Entity e in streetLifts)
                {
                    StreetLift lift = em.GetComponentData<StreetLift>(e);
                    if (LandsAt(lift.Top, s.Curve.A) || LandsAt(lift.Top, s.Curve.D) || LandsAt(lift.Bottom, s.Curve.A) || LandsAt(lift.Bottom, s.Curve.D))
                    {
                        return true;
                    }
                }

                return false;
            }

            IEnumerable<Entity> Joined(Entity segment)
            {
                var joined = new List<Entity>();
                RoadSegment s = em.GetComponentData<RoadSegment>(segment);
                foreach (Entity node in new[] { s.Start, s.End })
                {
                    if (!em.Exists(node) || !em.HasBuffer<NodeSegment>(node)) continue;
                    DynamicBuffer<NodeSegment> at = em.GetBuffer<NodeSegment>(node, isReadOnly: true);
                    for (int i = 0; i < at.Length; i++)
                    {
                        Entity other = at[i].Segment;
                        if (other != segment && em.Exists(other) && em.HasComponent<RoadSegment>(other)) joined.Add(other);
                    }
                }

                joined.RemoveAll(e => !BusStopRules.Walkable(SegmentCrossSection.Read(em, e)));
                return joined;
            }

            return BusStopRules.ReachesGround(start, MeetsGround, Joined);
        }

        static bool LandsAt(float3 landing, float3 corner) =>
            math.distance(landing.xz, corner.xz) <= StreetLifts.AnchorReach && math.abs(landing.y - corner.y) <= StreetLifts.AnchorRise;

        /// <summary>
        /// The road on a deck the pointer's ray meets before <paramref name="within"/>
        /// metres along it (where it meets the ground), so a stop can be placed on a
        /// bridge by pointing at it: the point of the ray at the deck's height.
        /// </summary>
        public static bool DeckUnderRay(EntityManager em, float3 origin, float3 direction, float within, out float3 point)
        {
            point = default;
            if (direction.y > -1e-4f)
            {
                return false;
            }

            float nearest = within;
            using var query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            float3 end = origin + direction * within;
            float2 low = math.min(origin.xz, end.xz) - 30f, high = math.max(origin.xz, end.xz) + 30f;
            for (int i = 0; i < segments.Length; i++)
            {
                RoadSegment s = segments[i];
                float4 box = s.Curve.BoundsXZ();
                if (box.z < low.x || box.x > high.x || box.w < low.y || box.y > high.y) continue;
                float half = -1f;
                int samples = math.max(2, (int)math.ceil(s.Length / 4f));
                for (int k = 0; k <= samples; k++)
                {
                    float3 road = s.Curve.Position(k / (float)samples);
                    float along = (road.y - origin.y) / direction.y;
                    if (along <= 0f || along >= nearest) continue;
                    float3 hit = origin + direction * along;
                    float reach = (half < 0f ? half = SegmentCrossSection.HalfWidth(em, entities[i]) : half) + StopSetback + 2f;
                    if (math.distancesq(hit.xz, road.xz) > reach * reach) continue;
                    if (!OffGroundAt(road) || road.y < TerrainAt(road.xz)) continue;
                    if (SegmentCrossSection.Read(em, entities[i]).Network == TrackNetwork.Rail) continue;
                    nearest = along;
                    point = new float3(hit.x, road.y, hit.z);
                }
            }

            return nearest < within;
        }

        /// <summary>
        /// For a game saved before stops stood on decks (issue #824): a kerb stop
        /// left on the ground below a deck (or above a tunnel) is moved to that
        /// road's level when both rules pass there. Returns how many moved;
        /// <paramref name="refused"/> gets, for each one left where it was, why
        /// (English, marked for translation).
        /// </summary>
        public static int MoveStopsToTheirDecks(EntityManager em, List<string> refused)
        {
            int moved = 0;
            using var roads = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = roads.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = roads.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            foreach ((Entity stop, TransportFacility facility) in Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(facility.Type.ToString());
                if (type == null || type.Kind != TransportFacilityKind.BusStop || type.OffStreet)
                {
                    continue;
                }

                float3 at = facility.Position;
                float2 forward = new float2(math.sin(facility.Yaw), math.cos(facility.Yaw));
                bool onItsRoad = false;
                int deck = -1;
                float deckOff = float.MaxValue, deckT = 0f;
                for (int i = 0; i < segments.Length && !onItsRoad; i++)
                {
                    Bezier3 curve = segments[i].Curve;
                    float4 b = curve.BoundsXZ();
                    if (at.x < b.x - StopSnapRadius || at.x > b.z + StopSnapRadius || at.z < b.y - StopSnapRadius || at.z > b.w + StopSnapRadius) continue;
                    float t = curve.ClosestT(at);
                    float3 on = curve.Position(t);
                    float2 towards = on.xz - at.xz;
                    CrossSection section = SegmentCrossSection.Read(em, entities[i]);
                    if (section.Network == TrackNetwork.Rail || !BusStopRules.CarriesBuses(section)) continue;
                    float off = math.abs(math.length(towards) - (section.HalfWidth + StopSetback));
                    bool atKerb = off <= 0.75f && math.dot(towards, forward) > 0f;
                    bool inStreet = math.length(towards) < section.HalfWidth && section.Has(LaneType.LightRail);
                    if (!atKerb && !inStreet) continue;
                    if (math.abs(StopPoint(on, at.xz).y - at.y) <= BusStopRules.HeightSlack)
                    {
                        onItsRoad = true;
                    }
                    else if (OffGroundAt(on) && atKerb && off < deckOff)
                    {
                        deck = i;
                        deckOff = off;
                        deckT = t;
                    }
                }

                if (onItsRoad || deck < 0)
                {
                    continue;
                }

                float3 up = new float3(at.x, segments[deck].Curve.Position(deckT).y, at.z);
                StopRefusal refusal = StopRefusalAt(em, entities[deck], deckT, up);
                if (refusal != StopRefusal.None)
                {
                    refused.Add(BusStopRules.Message(refusal));
                    continue;
                }

                TransportFacility changed = facility;
                changed.Position = up;
                em.SetComponentData(stop, changed);
                moved++;
            }

            if (moved > 0)
            {
                Bump(em);
            }

            return moved;
        }
    }
}
