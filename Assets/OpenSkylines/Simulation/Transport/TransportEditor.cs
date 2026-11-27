using System;
using System.Collections.Generic;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Every change to car parks, bus depots, stops and lines. Called by the
    /// commands (never by tools directly), so edits replay the same; the
    /// checks and the stop snapping are shared with the tool so its preview
    /// shows exactly what will be built.
    /// </summary>
    public static class TransportEditor
    {
        /// <summary>A stop stands this far from the road's edge, on the pavement.</summary>
        public const float StopSetback = 1.0f;

        /// <summary>How far from a road the cursor may be for a stop to snap to it, metres.</summary>
        public const float StopSnapRadius = 30f;

        /// <summary>Car parks and depots must have their entrance this close to a road, metres.</summary>
        public const float EntranceReach = 40f;

        public static Entity GetOrCreateNetworks(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(TransportNetworks));
            if (query.TryGetSingletonEntity<TransportNetworks>(out Entity e))
            {
                return e;
            }

            e = em.CreateEntity(typeof(TransportNetworks));
            em.SetComponentData(e, new TransportNetworks { NextLineNumber = 1 });
            em.SetName(e, "TransportNetworks");
            return e;
        }

        public static TransportNetworks GetNetworks(EntityManager em) => em.GetComponentData<TransportNetworks>(GetOrCreateNetworks(em));

        /// <summary>The version of car parks, stops and lines; 0 before any exist.</summary>
        public static uint Version(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(TransportNetworks));
            return query.TryGetSingleton(out TransportNetworks n) ? n.Version : 0u;
        }

        static void Bump(EntityManager em)
        {
            Entity e = GetOrCreateNetworks(em);
            TransportNetworks n = em.GetComponentData<TransportNetworks>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        // ------------------------------------------------------------ queries

        /// <summary>Every facility, in persistent-id order (the order saves, lines and the parking supply see them in).</summary>
        public static List<(Entity entity, TransportFacility facility)> Facilities(EntityManager em)
        {
            var list = new List<(Entity, TransportFacility, ulong)>();
            using (var query = em.CreateEntityQuery(typeof(TransportFacility)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    list.Add((e, em.GetComponentData<TransportFacility>(e), PersistentIds.Of(em, e)));
                }
            }

            list.Sort((a, b) => a.Item3.CompareTo(b.Item3));
            var result = new List<(Entity, TransportFacility)>(list.Count);
            foreach ((Entity e, TransportFacility f, ulong _) in list)
            {
                result.Add((e, f));
            }

            return result;
        }

        /// <summary>Every bus line, by number.</summary>
        public static List<(Entity entity, BusLine line)> Lines(EntityManager em)
        {
            var list = new List<(Entity, BusLine)>();
            using (var query = em.CreateEntityQuery(typeof(BusLine)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    list.Add((e, em.GetComponentData<BusLine>(e)));
                }
            }

            list.Sort((a, b) => a.Item2.Number.CompareTo(b.Item2.Number));
            return list;
        }

        /// <summary>The facility under or nearest a point within <paramref name="radius"/> of its footprint, or Entity.Null.</summary>
        public static Entity FindFacility(EntityManager em, float3 p, float radius, Func<TransportFacilityType, bool> accept = null)
        {
            Entity best = Entity.Null;
            float bestDistance = radius;
            foreach ((Entity e, TransportFacility f) in Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || (accept != null && !accept(type)))
                {
                    continue;
                }

                float d = DistanceToRect(f.Footprint(type), p.xz);
                if (d < bestDistance || (d == 0f && bestDistance == 0f && best == Entity.Null))
                {
                    bestDistance = d;
                    best = e;
                }
            }

            return best;
        }

        /// <summary>Metres from a point to a rectangle, 0 inside it.</summary>
        public static float DistanceToRect(in Rect2 r, float2 p)
        {
            float2 d = p - r.Centre;
            float2 local = new float2(math.abs(math.dot(d, r.Right)), math.abs(math.dot(d, r.Forward)));
            return math.length(math.max(local - r.HalfSize, 0f));
        }

        /// <summary>Spare bus bays of a depot: its bays less the buses its lines run.</summary>
        /// <summary>What a depot's lines run, for messages: "buses", "trams" or "trains".</summary>
        static string VehiclesOf(EntityManager em, Entity depot)
        {
            TransportFacilityKind? kind = em.Exists(depot) && em.HasComponent<TransportFacility>(depot)
                ? TransportCatalog.Type(em.GetComponentData<TransportFacility>(depot).Type.ToString())?.Kind : null;
            return kind == TransportFacilityKind.RailDepot ? Translations.T("trains") : kind == TransportFacilityKind.TramDepot ? Translations.T("trams") : Translations.T("buses");
        }

        /// <summary>Why the depot cannot take that many vehicles, naming them.</summary>
        static string NoRoom(EntityManager em, Entity depot) => Translations.T("The depot has no room for that many {0}.", VehiclesOf(em, depot));

        /// <summary>Null when every station of a train line has a platform as long as its trains, else which is too short.</summary>
        static string PlatformsTooShort(EntityManager em, IReadOnlyList<Entity> stops, string vehicleTypeId)
        {
            TransitVehicleType type = TransitVehicleCatalog.Type(vehicleTypeId);
            if (type == null || TrainRoutes.KindOf(type.Mode) == null)
            {
                return null;
            }

            for (int i = 0; i < stops.Count; i++)
            {
                TransportFacilityType station = em.HasComponent<TransportFacility>(stops[i])
                    ? TransportCatalog.Type(em.GetComponentData<TransportFacility>(stops[i]).Type.ToString()) : null;
                if (station != null && station.PlatformMetres > 0f && type.LengthMetres > station.PlatformMetres + 0.5f)
                {
                    return Translations.T("The trains are {0} long; the platform at stop {1} is {2}.",
                        DisplayUnits.Length(type.LengthMetres), i + 1, DisplayUnits.Length(station.PlatformMetres));
                }
            }

            return null;
        }

        /// <summary>
        /// Null when the depot's vehicles of <paramref name="vehicleTypeId"/> can
        /// serve every stop in turn and get back (<see cref="BusService.Reachable"/>),
        /// else which leg is cut. Checked on the traffic's lanes; while those lag
        /// a road change it passes, and the running line is suspended later if cut.
        /// </summary>
        static string CannotReach(EntityManager em, Entity depot, IReadOnlyList<Entity> stops, string vehicleTypeId, LineShape shape)
        {
            Traffic.TrafficSystem traffic = em.World?.GetExistingSystemManaged<Traffic.TrafficSystem>();
            if (traffic == null || !traffic.FollowsRoads || !em.Exists(depot) || !em.HasComponent<TransportFacility>(depot))
            {
                return null;
            }

            TransportFacility facility = em.GetComponentData<TransportFacility>(depot);
            TransportFacilityType depotType = TransportCatalog.Type(facility.Type.ToString());
            if (depotType == null)
            {
                return null;
            }

            // Keys for the check alone: 0 the depot, then each stop by its place in the line, from 1.
            var input = new BusLineInput { Number = 0, Shape = shape, VehicleType = vehicleTypeId, Depot = (0, facility.Entrance(depotType)), Buses = 1 };
            for (int i = 0; i < stops.Count; i++)
            {
                input.Stops.Add((i + 1, em.GetComponentData<TransportFacility>(stops[i]).Position.xz));
            }

            if (BusService.Reachable(traffic.Sim, input, out long from, out long to))
            {
                return null;
            }

            string Name(long key) => key == 0 ? Translations.T("the depot") : Translations.T("stop {0}", key);
            return Translations.T("The line's {0} cannot get from {1} to {2}.", VehiclesOf(em, depot), Name(from), Name(to));
        }

        public static int FreeBays(EntityManager em, Entity depot, Entity exceptLine = default)
        {
            if (depot == Entity.Null || !em.Exists(depot) || !em.HasComponent<TransportFacility>(depot))
            {
                return 0;
            }

            TransportFacilityType type = TransportCatalog.Type(em.GetComponentData<TransportFacility>(depot).Type.ToString());
            int free = type?.LineBays ?? 0;
            foreach ((Entity e, BusLine line) in Lines(em))
            {
                if (line.Depot == depot && e != exceptLine)
                {
                    free -= line.Buses;
                }
            }

            return math.max(0, free);
        }

        /// <summary>
        /// Where a stop goes for a cursor at <paramref name="p"/>: beside the
        /// nearest road within <see cref="StopSnapRadius"/>, on the cursor's
        /// side, on the pavement, facing the road. False when no road is near.
        /// </summary>
        public static bool SnapStop(EntityManager em, float3 p, out float3 position, out float yaw)
        {
            position = p;
            yaw = 0f;
            Entity segment = RoadNetworkEditor.FindSegment(em, p, StopSnapRadius, out float t);
            if (segment == Entity.Null)
            {
                return false;
            }

            RoadSegment s = em.GetComponentData<RoadSegment>(segment);
            float3 at = s.Curve.Position(t);
            float3 tangent = s.Curve.Direction(t);
            float2 along = math.normalizesafe(tangent.xz, new float2(1f, 0f));
            float2 right = new float2(along.y, -along.x);
            float side = math.dot(p.xz - at.xz, right) >= 0f ? 1f : -1f;
            float half = SegmentCrossSection.HalfWidth(em, segment);
            float2 xz = at.xz + right * side * (half + StopSetback);
            position = new float3(xz.x, GroundAt(new float3(xz.x, 0f, xz.y)), xz.y);

            // The model's front (+Z) faces the road.
            float2 facing = -right * side;
            yaw = math.atan2(facing.x, facing.y);
            return true;
        }

        /// <summary>
        /// Where a car park or depot goes for a point: moved straight back from
        /// the nearest road within <paramref name="reach"/> so its entrance meets
        /// the pavement, facing the road. False when no road is near.
        /// </summary>
        public static bool BesideNearestRoad(EntityManager em, TransportFacilityType type, float3 p, float reach, out float3 position, out float yaw)
        {
            position = p;
            yaw = 0f;
            Entity segment = RoadNetworkEditor.FindSegment(em, p, reach, out float t, GateNetwork(type));
            if (segment == Entity.Null)
            {
                return false;
            }

            float3 at = em.GetComponentData<RoadSegment>(segment).Curve.Position(t);
            float2 away = math.normalizesafe(p.xz - at.xz, new float2(0f, 1f));
            // A station stands behind its platform, which runs along the track 1.7 m beyond the outer rails.
            float setBack = type.PlatformMetres > 0f
                ? RailSections.PlatformEdge(SegmentCrossSection.Read(em, segment)) + type.PlatformSetBack
                : SegmentCrossSection.HalfWidth(em, segment) + 1f;
            float2 xz = at.xz + away * (setBack + type.Depth * 0.5f);
            position = new float3(xz.x, GroundAt(new float3(xz.x, 0f, xz.y)), xz.y);
            yaw = math.atan2(-away.x, -away.y);
            return true;
        }

        /// <summary>The yaw that turns a facility at <paramref name="p"/> to face the nearest road, or <paramref name="fallback"/> with no road near.</summary>
        public static float FaceNearestRoad(EntityManager em, float3 p, float reach, float fallback)
        {
            Entity segment = RoadNetworkEditor.FindSegment(em, p, reach, out float t);
            if (segment == Entity.Null)
            {
                return fallback;
            }

            float3 at = em.GetComponentData<RoadSegment>(segment).Curve.Position(t);
            float2 facing = at.xz - p.xz;
            return math.lengthsq(facing) < 1e-6f ? fallback : math.atan2(facing.x, facing.y);
        }

        // ------------------------------------------------------------ checks

        /// <summary>Whether a scenario lets the player build this yet (always, in a sandbox).</summary>
        public static bool Unlocked(EntityManager em, TransportFacilityType type) =>
            RulesStateAccess.IsUnlocked(em, type.IsParking ? Features.Parking : type.IsRail ? Features.Rail : type.Kind == TransportFacilityKind.TramDepot ? Features.Tram : Features.Bus);

        /// <summary>The network a facility's gate or platform faces: the railway for stations and train depots, else any road.</summary>
        static TrackNetwork? GateNetwork(TransportFacilityType type) => type.IsRail ? TrackNetwork.Rail : (TrackNetwork?)null;

        /// <summary>Whether a segment is railway track.</summary>
        public static bool IsRailway(EntityManager em, Entity segment) =>
            segment != Entity.Null && SegmentCrossSection.Read(em, segment).Network == TrackNetwork.Rail;

        /// <summary>Why the municipality may not build what another level owns (English, marked for translation), or null.</summary>
        public static string OwnerReason(TransportOwner owner) => owner switch
        {
            TransportOwner.Municipal => null,
            TransportOwner.Regional => Translations.Mark("The metropolitan transport authority builds and runs this, not the municipality."),
            TransportOwner.State => Translations.Mark("The state builds and runs this, not the municipality."),
            _ => Translations.Mark("Private operators build and run this, not the municipality."),
        };

        /// <summary>
        /// The cost of the ground under an underground car park, in basis points
        /// of the ordinary price: what the soil and rock down to its raft cost to
        /// dig, and sealing and pumping where it goes below the water table (see
        /// <see cref="Excavation.GroundFactorBp"/>). About 30 % more in wet sand,
        /// more than twice the price in granite.
        /// </summary>
        public static int GroundFactorBp(TransportFacilityType type, float3 position, int levels)
        {
            if (!type.IsUnderground || MapGeology.Current == null)
            {
                return 10_000;
            }

            GroundColumn column = MapGeology.Current.ColumnAt(position.x, position.z);
            return Excavation.GroundFactorBp(column, 0f, type.DepthBelowGround(levels));
        }

        /// <summary>What it costs to build here, cents.</summary>
        public static long CostCents(TransportFacilityType type, float3 position, int levels) =>
            TransportRules.Current.BuildCostCents(type, levels, GroundFactorBp(type, position, levels));

        /// <summary>What it costs to build here, cents, with moving the utility lines in an underground car park's way.</summary>
        public static long CostCents(EntityManager em, TransportFacilityType type, float3 position, float yaw, int levels)
        {
            long cents = CostCents(type, position, levels);
            if (type.IsUnderground && UndergroundClash(em, type, position, yaw, levels, out long relocateCents) == null)
            {
                cents += relocateCents;
            }

            return cents;
        }

        /// <summary>
        /// Why a facility cannot go here, or null if it can. Stops are checked where <see cref="SnapStop"/> puts them.
        /// An underground car park of <paramref name="levels"/> (0: the type's default) is checked against
        /// what is already below ground (<see cref="OpenSkylines.Simulation.Underground.UndergroundIndex.CheckCarPark"/>).
        /// </summary>
        public static string Check(EntityManager em, TransportFacilityType type, float3 position, float yaw, bool editor, int levels = 0)
        {
            if (type == null)
            {
                return Translations.Mark("Unknown facility type.");
            }

            if (!editor && !Unlocked(em, type))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            if (!editor && OwnerReason(TransportRules.Current.OwnerOf(type.Kind)) is string owner)
            {
                return owner;
            }

            var facility = new TransportFacility { Position = position, Yaw = yaw };
            Rect2 footprint = facility.Footprint(type);
            if (MapSession.HasMap)
            {
                Span<float2> corners = stackalloc float2[4];
                footprint.Corners(corners);
                foreach (float2 c in corners)
                {
                    if (!MapSession.Current.Definition.Contains(c))
                    {
                        return Translations.Mark("Outside the map.");
                    }
                }

                if (MapSession.Current.IsWater(position.xz))
                {
                    return Translations.Mark("Cannot stand in the water.");
                }
            }

            bool stop = type.Kind == TransportFacilityKind.BusStop;
            foreach ((Entity _, TransportFacility other) in Facilities(em))
            {
                TransportFacilityType otherType = TransportCatalog.Type(other.Type.ToString());
                if (otherType != null && Rect2.Overlap(footprint, other.Footprint(otherType)))
                {
                    return stop ? Translations.Mark("There is a stop here already.") : Translations.Mark("Too close to another car park, depot or stop.");
                }
            }

            if (!stop)
            {
                if (OverlapsRoad(em, footprint))
                {
                    return Translations.Mark("A road runs through it.");
                }

                if (OverlapsUtility(em, footprint) || OverlapsBuilding(em, footprint))
                {
                    return Translations.Mark("Something else stands here.");
                }

                Entity gate = RoadNetworkEditor.FindSegment(em, new float3(facility.Entrance(type).x, position.y, facility.Entrance(type).y), EntranceReach, out _, GateNetwork(type));
                if (gate == Entity.Null)
                {
                    return type.IsRail ? Translations.Mark("Its platform side must face a railway.") : Translations.Mark("The entrance must face a road.");
                }

                if (type.Kind == TransportFacilityKind.TramDepot && !HasTramTrack(em, gate))
                {
                    return Translations.Mark("A tram depot's gate must face a street with tram track.");
                }

                if (type.IsUnderground)
                {
                    return UndergroundClash(em, type, position, yaw, levels, out _);
                }
            }

            return null;
        }

        /// <summary>
        /// What is in the way of an underground car park dug here (null when nothing that cannot be
        /// moved), and the price of moving the utility lines through it (<paramref name="relocateCents"/>).
        /// </summary>
        public static string UndergroundClash(EntityManager em, TransportFacilityType type, float3 position, float yaw, int levels, out long relocateCents)
        {
            var facility = new TransportFacility { Position = new float3(position.x, GroundAt(position), position.z), Yaw = yaw };
            return OpenSkylines.Simulation.Underground.UndergroundIndex.CheckCarPark(em, type, facility.Position, facility.Forward, type.ClampLevels(levels), out relocateCents);
        }

        /// <summary>Whether a stop stands beside a street with tram track, so trams can call there.</summary>
        public static bool BesideTramTrack(EntityManager em, Entity stop)
        {
            float3 at = em.GetComponentData<TransportFacility>(stop).Position;
            Entity segment = RoadNetworkEditor.FindSegment(em, at, StopSnapRadius, out _);
            return segment != Entity.Null && HasTramTrack(em, segment);
        }

        /// <summary>Whether a road segment has tram track.</summary>
        public static bool HasTramTrack(EntityManager em, Entity segment)
        {
            if (!em.HasBuffer<SegmentLane>(segment))
            {
                return false;
            }

            foreach (SegmentLane lane in em.GetBuffer<SegmentLane>(segment, isReadOnly: true))
            {
                if (lane.Lane.Type == Core.Roads.Lanes.LaneType.LightRail)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether a road, tram track or railway runs through a footprint (the service building tool asks too).</summary>
        public static bool OverlapsRoad(EntityManager em, in Rect2 footprint)
        {
            float4 bounds = footprint.Bounds();
            using var query = em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                float half = SegmentCrossSection.HalfWidth(em, e);
                float4 b = s.Curve.BoundsXZ();
                if (b.z + half < bounds.x || b.x - half > bounds.z || b.w + half < bounds.y || b.y - half > bounds.w)
                {
                    continue;
                }

                int samples = math.max(2, (int)math.ceil(s.Length / 2f));
                for (int i = 0; i <= samples; i++)
                {
                    if (DistanceToRect(footprint, s.Curve.Position(i / (float)samples).xz) < half)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Whether a utility facility stands on a footprint.</summary>
        public static bool OverlapsUtility(EntityManager em, in Rect2 footprint)
        {
            using var query = em.CreateEntityQuery(typeof(UtilityFacility));
            using NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            foreach (UtilityFacility f in facilities)
            {
                FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                float size = type?.Size ?? 0f;
                var r = new Rect2(f.Position.xz, new float2(math.sin(f.Yaw), math.cos(f.Yaw)), new float2(size, size) * 0.5f);
                if (size > 0f && Rect2.Overlap(footprint, r))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Whether a zoned building's plot overlaps a footprint.</summary>
        public static bool OverlapsBuilding(EntityManager em, in Rect2 footprint)
        {
            using var query = em.CreateEntityQuery(typeof(Building));
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            foreach (Building b in buildings)
            {
                if (Rect2.Overlap(footprint, b.Plot))
                {
                    return true;
                }
            }

            return false;
        }

        // ------------------------------------------------------------ edits

        static float GroundAt(float3 p) => MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;

        /// <summary>
        /// Places a facility; returns it, or Entity.Null with the reason. Stops
        /// snap to the nearest road first. <paramref name="levels"/> 0 means the
        /// type's default.
        /// </summary>
        public static Entity Place(EntityManager em, TransportFacilityType type, float3 position, float yaw, int levels, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            if (type != null && type.Kind == TransportFacilityKind.BusStop)
            {
                if (!SnapStop(em, position, out position, out yaw))
                {
                    reason = Translations.Mark("A stop stands beside a road.");
                    return Entity.Null;
                }
            }

            reason = Check(em, type, position, yaw, editor, levels);
            if (reason != null)
            {
                return Entity.Null;
            }

            int n = type.ClampLevels(levels);
            position.y = GroundAt(position);
            // Utility lines through an underground car park's dig are diverted round it at the city's expense.
            costCents = editor ? 0 : CostCents(em, type, position, yaw, n);
            Entity e = em.CreateEntity(typeof(TransportFacility));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new TransportFacility
            {
                Type = new FixedString64Bytes(type.Id),
                Position = position,
                Yaw = yaw,
                Levels = (byte)n,
                CostCents = costCents,
            });
            Bump(em);
            return e;
        }

        /// <summary>
        /// Removes the facility at a point. Lines lose a removed stop (a line
        /// left with fewer than two stops closes); lines of a removed depot go with it.
        /// Returns the type id removed, or null.
        /// </summary>
        public static string Remove(EntityManager em, float3 p, float radius)
        {
            Entity e = FindFacility(em, p, radius);
            if (e == Entity.Null)
            {
                return null;
            }

            string type = em.GetComponentData<TransportFacility>(e).Type.ToString();
            foreach ((Entity lineEntity, BusLine line) in Lines(em))
            {
                if (line.Depot == e)
                {
                    em.DestroyEntity(lineEntity);
                    continue;
                }

                DynamicBuffer<BusLineStop> stops = em.GetBuffer<BusLineStop>(lineEntity);
                for (int i = stops.Length - 1; i >= 0; i--)
                {
                    if (stops[i].Stop == e)
                    {
                        stops.RemoveAt(i);
                    }
                }

                if (stops.Length < 2)
                {
                    em.DestroyEntity(lineEntity);
                }
            }

            em.DestroyEntity(e);
            Bump(em);
            return type;
        }

        /// <summary>
        /// Opens a line from a depot through stops (each found within
        /// <paramref name="radius"/> of its point), with some vehicles: a bus
        /// line from a bus depot, a tram line from a tram depot. Returns the
        /// line, or Entity.Null with the reason.
        /// </summary>
        public static Entity AddLine(EntityManager em, float3 depotPoint, IReadOnlyList<float3> stopPoints, int buses, float radius, bool editor, out string reason)
        {
            Entity depot = FindFacility(em, depotPoint, radius, t => t.IsDepot);
            if (depot == Entity.Null)
            {
                reason = Translations.Mark("A line starts from a bus or tram depot.");
                return Entity.Null;
            }

            TransportFacilityType depotType = TransportCatalog.Type(em.GetComponentData<TransportFacility>(depot).Type.ToString());
            bool tram = depotType.Kind == TransportFacilityKind.TramDepot;
            bool rail = depotType.Kind == TransportFacilityKind.RailDepot;
            if (!editor && OwnerReason(TransportRules.Current.OwnerOf(depotType.Kind)) is string owner)
            {
                reason = owner;
                return Entity.Null;
            }

            if (!editor && !RulesStateAccess.IsUnlocked(em, rail ? Features.Rail : tram ? Features.Tram : Features.Bus))
            {
                reason = Translations.Mark("Not unlocked yet in this scenario.");
                return Entity.Null;
            }

            var stops = new List<Entity>();
            foreach (float3 p in stopPoints)
            {
                Entity stop = FindFacility(em, p, radius, t => t.Kind == (rail ? TransportFacilityKind.RailStation : TransportFacilityKind.BusStop));
                if (stop == Entity.Null)
                {
                    reason = rail ? Translations.Mark("Every point of a train line must be a rail station.") : Translations.Mark("Every point of a line must be a bus stop.");
                    return Entity.Null;
                }

                if (tram && !BesideTramTrack(em, stop))
                {
                    reason = Translations.Mark("A tram stops only beside tram track.");
                    return Entity.Null;
                }

                if (stops.Count == 0 || stops[stops.Count - 1] != stop)
                {
                    stops.Add(stop);
                }
            }

            if (stops.Count < 2)
            {
                reason = Translations.Mark("A line needs at least two stops.");
                return Entity.Null;
            }

            int free = FreeBays(em, depot);
            if (buses < 1 || buses > free)
            {
                reason = NoRoom(em, depot);
                return Entity.Null;
            }

            TransitMode mode = rail ? TransitMode.CommuterRail : tram ? TransitMode.Tram : TransitMode.Bus;
            // A new line gets the first vehicle of its mode the calendar offers today.
            TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
            TransitVehicleType first = TryNow(em, out long now) ? TransitVehicleCatalog.DefaultFor(mode, now) : TransitVehicleCatalog.DefaultFor(mode);
            if (first == null)
            {
                reason = Translations.Mark("No vehicle for this kind of line is made yet.");
                return Entity.Null;
            }

            reason = PlatformsTooShort(em, stops, first.Id) ??
                     CannotReach(em, depot, stops, first.Id, LineShape.Loop);
            if (reason != null)
            {
                return Entity.Null;
            }

            Entity networks = GetOrCreateNetworks(em);
            TransportNetworks n = em.GetComponentData<TransportNetworks>(networks);
            Entity line = em.CreateEntity(typeof(BusLine));
            PersistentIds.Assign(em, line);
            em.SetComponentData(line, new BusLine
            {
                Number = n.NextLineNumber, Depot = depot, Buses = buses, Shape = (byte)LineShape.Loop,
                VehicleType = new FixedString32Bytes(first.Id),
                Operator = new FixedString32Bytes(TransitRules.Current.DefaultOperatorFor(mode).Id),
            });
            DynamicBuffer<BusLineStop> buffer = em.AddBuffer<BusLineStop>(line);
            foreach (Entity stop in stops)
            {
                buffer.Add(new BusLineStop { Stop = stop });
            }

            n.NextLineNumber++;
            em.SetComponentData(networks, n);
            Bump(em);
            reason = null;
            return line;
        }

        public static Entity FindLine(EntityManager em, int number)
        {
            foreach ((Entity e, BusLine line) in Lines(em))
            {
                if (line.Number == number)
                {
                    return e;
                }
            }

            return Entity.Null;
        }

        /// <summary>The calendar millisecond of the simulation, false when it has no clock yet (the calendar then gates nothing).</summary>
        static bool TryNow(EntityManager em, out long calendarMs)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<Core.SimClock>());
            bool has = q.TryGetSingleton(out Core.SimClock clock);
            calendarMs = has ? clock.CalendarMs : 0;
            return has;
        }

        /// <summary>Sets how many buses a line runs; null, or why not.</summary>
        public static string SetLineBuses(EntityManager em, int number, int buses)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return Translations.Mark("There is no such line.");
            }

            BusLine line = em.GetComponentData<BusLine>(e);
            if (buses < 1 || buses > FreeBays(em, line.Depot, e))
            {
                return NoRoom(em, line.Depot);
            }

            // More vehicles are new ones ordered: only of a model still made. Those running stay.
            if (buses > line.Buses && TryNow(em, out long now))
            {
                TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
                TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleType.ToString());
                if (type != null && !TransitVehicleCatalog.Offered(type, now))
                {
                    return Translations.Mark("This line's vehicle is no longer made: choose another before ordering more.");
                }
            }

            line.Buses = buses;
            em.SetComponentData(e, line);
            Bump(em);
            return null;
        }

        /// <summary>
        /// Changes how a line runs; null leaves a setting as it is. Returns
        /// null, or why not. <paramref name="peakMinutes"/> and
        /// <paramref name="offPeakMinutes"/> both 0 restore the standard timetable.
        /// <paramref name="colour"/> is 0xRRGGBB, or 0 for the number's colour.
        /// </summary>
        public static string SetLineService(EntityManager em, int number, LineShape? shape, string vehicleType, string operatorId, int? peakMinutes, int? offPeakMinutes,
            int? colour = null)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return Translations.Mark("There is no such line.");
            }

            BusLine line = em.GetComponentData<BusLine>(e);
            if (colour.HasValue)
            {
                if (colour.Value < 0 || colour.Value > 0xFFFFFF)
                {
                    return Translations.Mark("A line colour is red, green and blue, from 000000 to FFFFFF.");
                }

                line.Colour = colour.Value;
            }

            if (shape.HasValue)
            {
                line.Shape = (byte)shape.Value;
            }

            if (vehicleType != null)
            {
                TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
                TransitVehicleType type = TransitVehicleCatalog.Type(vehicleType);
                if (type == null)
                {
                    return Translations.Mark("There is no such vehicle.");
                }

                // A new choice must be on the market today; keeping the one the line runs is always fine.
                if (type.Id != line.VehicleType.ToString() && TryNow(em, out long now) && !TransitVehicleCatalog.Offered(type, now))
                {
                    return Translations.Mark("That vehicle cannot be ordered on this date: it is not made yet or no longer made.");
                }

                TransportFacilityKind? depotKind = em.Exists(line.Depot) && em.HasComponent<TransportFacility>(line.Depot)
                    ? TransportCatalog.Type(em.GetComponentData<TransportFacility>(line.Depot).Type.ToString())?.Kind : null;
                bool tramDepot = depotKind == TransportFacilityKind.TramDepot;
                bool trainDepot = depotKind == TransportFacilityKind.RailDepot;
                if (tramDepot && type.Mode != TransitMode.Tram)
                {
                    return Translations.Mark("A tram depot's lines run trams.");
                }

                if (trainDepot != (TrainRoutes.KindOf(type.Mode) != null))
                {
                    return trainDepot ? Translations.Mark("A train depot's lines run trains.") : Translations.Mark("Trains run only from a train depot.");
                }

                if (!tramDepot && !trainDepot && TransitModes.GuidewayOf(type.Mode) != Guideway.Road)
                {
                    return Translations.Mark("Buses only: that vehicle cannot run on a bus line.");
                }

                line.VehicleType = new FixedString32Bytes(vehicleType);
            }

            if (operatorId != null)
            {
                TransitOperator op = TransitRules.Current.Operator(operatorId);
                if (op == null || op.Kind == OperatorKind.Authority)
                {
                    return Translations.Mark("There is no such operator for municipal lines.");
                }

                line.Operator = new FixedString32Bytes(operatorId);
            }

            if (peakMinutes.HasValue || offPeakMinutes.HasValue)
            {
                int peak = peakMinutes ?? line.PeakMinutes;
                int off = offPeakMinutes ?? line.OffPeakMinutes;
                if (peak < 0 || off < 0 || peak > 240 || off > 240)
                {
                    return Translations.Mark("Headways run from 1 to 240 minutes.");
                }

                line.PeakMinutes = (ushort)peak;
                line.OffPeakMinutes = (ushort)off;

                // Peak and off-peak minutes replace a timetable set period by period.
                if (em.HasBuffer<BusLinePeriod>(e))
                {
                    em.GetBuffer<BusLinePeriod>(e).Clear();
                }
            }

            if (shape.HasValue || vehicleType != null)
            {
                var current = new List<Entity>();
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) current.Add(s.Stop);
                string cut = PlatformsTooShort(em, current, line.VehicleType.ToString()) ??
                             CannotReach(em, line.Depot, current, line.VehicleType.ToString(), (LineShape)line.Shape);
                if (cut != null)
                {
                    return cut;
                }
            }

            em.SetComponentData(e, line);
            Bump(em);
            return null;
        }

        /// <summary>A line's timetable: its own periods, else the peak and off-peak minutes, else the standard one.</summary>
        public static Timetable TimetableOf(EntityManager em, Entity e, BusLine line)
        {
            if (em.HasBuffer<BusLinePeriod>(e))
            {
                Timetable own = BusLinePeriod.ToTimetable(em.GetBuffer<BusLinePeriod>(e, true));
                if (own != null)
                {
                    return own;
                }
            }

            return line.MakeTimetable();
        }

        /// <summary>
        /// Gives a line its own timetable, period by period (null: back to the
        /// standard one). Returns null, or why not.
        /// </summary>
        public static string SetLineTimetable(EntityManager em, int number, Timetable timetable)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return Translations.Mark("There is no such line.");
            }

            if (timetable != null)
            {
                for (int d = 0; d < 3; d++)
                {
                    foreach (ServicePeriod p in timetable.Periods((ServiceDay)d))
                    {
                        if (p.HeadwaySeconds != 0 && (p.HeadwaySeconds < 60 || p.HeadwaySeconds > 240 * 60))
                        {
                            return Translations.Mark("Headways run from 1 to 240 minutes.");
                        }

                        if (p.EndMinute > 24 * 60)
                        {
                            return Translations.Mark("A day's service ends by midnight.");
                        }
                    }
                }
            }

            DynamicBuffer<BusLinePeriod> periods = em.HasBuffer<BusLinePeriod>(e) ? em.GetBuffer<BusLinePeriod>(e) : em.AddBuffer<BusLinePeriod>(e);
            BusLinePeriod.Write(periods, timetable);
            BusLine line = em.GetComponentData<BusLine>(e);
            line.PeakMinutes = 0;
            line.OffPeakMinutes = 0;
            em.SetComponentData(e, line);
            Bump(em);
            return null;
        }

        /// <summary>
        /// Gives a line a new list of stops (each found within
        /// <paramref name="radius"/> of its point), in order: to add, drop or
        /// reorder stops. Returns null, or why not.
        /// </summary>
        public static string SetLineStops(EntityManager em, int number, IReadOnlyList<float3> stopPoints, float radius)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return Translations.Mark("There is no such line.");
            }

            bool rail = TrainRoutes.KindOf(TransitVehicleCatalog.Type(em.GetComponentData<BusLine>(e).VehicleType.ToString())?.Mode ?? TransitMode.Bus) != null;
            var stops = new List<Entity>();
            foreach (float3 p in stopPoints)
            {
                Entity stop = FindFacility(em, p, radius, t => t.Kind == (rail ? TransportFacilityKind.RailStation : TransportFacilityKind.BusStop));
                if (stop == Entity.Null)
                {
                    return rail ? Translations.Mark("Every point of a train line must be a rail station.") : Translations.Mark("Every point of a line must be a bus stop.");
                }

                if (stops.Count == 0 || stops[stops.Count - 1] != stop)
                {
                    stops.Add(stop);
                }
            }

            if (stops.Count < 2)
            {
                return Translations.Mark("A line needs at least two stops.");
            }

            BusLine current = em.GetComponentData<BusLine>(e);
            string cut = PlatformsTooShort(em, stops, current.VehicleType.ToString()) ??
                         CannotReach(em, current.Depot, stops, current.VehicleType.ToString(), (LineShape)current.Shape);
            if (cut != null)
            {
                return cut;
            }

            DynamicBuffer<BusLineStop> buffer = em.GetBuffer<BusLineStop>(e);
            buffer.Clear();
            foreach (Entity stop in stops)
            {
                buffer.Add(new BusLineStop { Stop = stop });
            }

            Bump(em);
            return null;
        }

        public static bool RemoveLine(EntityManager em, int number)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return false;
            }

            em.DestroyEntity(e);
            Bump(em);
            return true;
        }

        /// <summary>Running cost of every facility a month, cents: what the municipality pays for what it owns.</summary>
        public static long MonthlyUpkeepCents(EntityManager em)
        {
            long total = 0;
            foreach ((Entity _, TransportFacility f) in Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type != null)
                {
                    total += TransportRules.Current.MonthlyUpkeepCents(type, f.Levels);
                }
            }

            return total;
        }
    }
}
