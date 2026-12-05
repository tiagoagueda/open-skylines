using System;
using System.Collections.Generic;
using OpenSquare.Core.Geology;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Rules;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using OpenSquare.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Transport
{
    /// <summary>
    /// Every change to car parks, bus depots, stops and lines. Called by the
    /// commands (never by tools directly), so edits replay the same; the
    /// checks and the stop snapping are shared with the tool so its preview
    /// shows exactly what will be built.
    /// </summary>
    public static partial class TransportEditor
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

        /// <summary>Marks the lines as changed, for the views (a line's new name).</summary>
        public static void Touch(EntityManager em) => Bump(em);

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
            float bestHeight = float.MaxValue;
            foreach ((Entity e, TransportFacility f) in Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || (accept != null && !accept(type)))
                {
                    continue;
                }

                float d = DistanceToRect(f.Footprint(type), p.xz);
                // Stacked ones (a stop on a deck over one below, #824): the one nearer in height.
                float height = math.abs(f.Position.y - p.y);
                if (d < bestDistance || (d == 0f && bestDistance == 0f && best == Entity.Null) || (d == bestDistance && best != Entity.Null && height < bestHeight))
                {
                    bestDistance = d;
                    bestHeight = height;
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
            return kind == TransportFacilityKind.RailDepot ? Translations.T("trains") : kind == TransportFacilityKind.TramDepot ? Translations.T("trams") :
                kind == TransportFacilityKind.CoachTerminal ? Translations.T("coaches") : Translations.T("buses");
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
                if (!RailStations.Fits(station, type.LengthMetres))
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
        static string CannotReach(EntityManager em, Entity depot, IReadOnlyList<Entity> stops, string vehicleTypeId, LineShape shape, float2? outside = null)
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
            if (outside.HasValue)
            {
                // A coach line that leaves the map: out to the road's end at the edge too (#185).
                input.Outside = (CoachLinks.EdgeKey(0), outside.Value);
                input.OutsideKm = CoachLinks.DefaultDistanceKm;
            }

            for (int i = 0; i < stops.Count; i++)
            {
                TransportFacility at = em.GetComponentData<TransportFacility>(stops[i]);
                input.Stops.Add((i + 1, at.Position.xz));
                if (TransportCatalog.Type(at.Type.ToString())?.Kind == TransportFacilityKind.BusStop)
                {
                    input.Levels[i + 1] = (at.Position.y, StopOffGround(at.Position)); // issue #824
                }
            }

            if (BusService.Reachable(traffic.Sim, input, out long from, out long to))
            {
                return null;
            }

            string Name(long key) => key == 0 ? Translations.T("the depot") : CoachLinks.IsEdgeKey(key) ? Translations.T("the edge of the map") : Translations.T("stop {0}", key);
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
        /// Trains of a kind of line a depot with yards (#433) still has room
        /// for in that kind's yard (<see cref="DepotYards.BaysFor"/>), less
        /// what the lines of that kind from it run; never more than the depot's free bays.
        /// </summary>
        public static int FreeYardBays(EntityManager em, Entity depot, TransportFacilityType type, TransitMode mode, Entity exceptLine = default)
        {
            int free = DepotYards.BaysFor(type, mode);
            foreach ((Entity e, BusLine line) in Lines(em))
            {
                if (line.Depot == depot && e != exceptLine && TransitVehicleCatalog.Type(line.VehicleType.ToString())?.Mode == mode)
                {
                    free -= line.Buses;
                }
            }

            return math.max(0, math.min(free, FreeBays(em, depot, exceptLine)));
        }

        /// <summary>Null when every station of the line takes its trains' doors (#420: a vacuum tube's pods need airlocks), else which does not.</summary>
        static string AirlocksMissing(EntityManager em, IReadOnlyList<Entity> stops, TransitMode mode)
        {
            for (int i = 0; i < stops.Count; i++)
            {
                TransportFacilityType station = em.HasComponent<TransportFacility>(stops[i])
                    ? TransportCatalog.Type(em.GetComponentData<TransportFacility>(stops[i]).Type.ToString()) : null;
                if (!RailStations.CallsAt(station, mode))
                {
                    return Translations.T("A vacuum tube line calls only at stations with airlocks; stop {0} has none.", i + 1);
                }
            }

            return null;
        }

        /// <summary>
        /// Where a stop goes for a cursor at <paramref name="p"/>: beside the
        /// road within <see cref="StopSnapRadius"/> that the cursor is on by place
        /// and height (<see cref="FindStopRoad"/>), on the cursor's side, on the
        /// pavement, facing the road, at the road's level on a deck or in a tunnel
        /// (issue #824). A cursor below the ground (a command that gives no height)
        /// counts as on it. False when no road is near.
        /// Over a street's tram track (or a platform's width beside it) the stop
        /// goes on an island in the street instead, facing the track
        /// (<see cref="TramStops.Island"/>, #193).
        /// </summary>
        public static bool SnapStop(EntityManager em, float3 p, out float3 position, out float yaw)
        {
            position = p;
            yaw = 0f;
            float3 cursor = p;
            if (MapSession.HasMap) cursor.y = math.max(cursor.y, MapSession.GroundHeight(p.x, p.z));
            Entity segment = FindStopRoad(em, cursor, StopSnapRadius, out float t);
            if (segment == Entity.Null)
            {
                return false;
            }

            RoadSegment s = em.GetComponentData<RoadSegment>(segment);
            float3 at = s.Curve.Position(t);
            float3 tangent = s.Curve.Direction(t);
            float2 along = math.normalizesafe(tangent.xz, new float2(1f, 0f));
            float2 right = new float2(along.y, -along.x);
            float across = math.dot(p.xz - at.xz, right);
            if (IslandAcross(em, segment, across, out float islandOffset, out float faces))
            {
                float2 island = at.xz + right * islandOffset;
                position = StopPoint(at, island);
                float2 towards = right * faces;
                yaw = math.atan2(towards.x, towards.y);
                return true;
            }

            float side = across >= 0f ? 1f : -1f;
            float half = SegmentCrossSection.HalfWidth(em, segment);
            float2 xz = at.xz + right * side * (half + StopSetback);
            position = StopPoint(at, xz);

            // The model's front (+Z) faces the road.
            float2 facing = -right * side;
            yaw = math.atan2(facing.x, facing.y);
            return true;
        }

        /// <summary>A lay-by or interchange's bays: a bus's width and a little, between the carriageway and the kerb the stop stands on (#194).</summary>
        public const float LayByWidth = 3.25f;

        /// <summary>
        /// Where a stop of <paramref name="type"/> goes for a cursor at <paramref name="p"/>:
        /// as <see cref="SnapStop(EntityManager, float3, out float3, out float)"/>, a stop whose
        /// bays are off the carriageway (<see cref="TransportFacilityType.OffStreet"/>) set back
        /// behind them, its front a lay-by's width from the road (#194).
        /// </summary>
        public static bool SnapStop(EntityManager em, TransportFacilityType type, float3 p, out float3 position, out float yaw)
        {
            if (!SnapStop(em, p, out position, out yaw))
            {
                return false;
            }

            if (type != null && type.OffStreet)
            {
                float back = LayByWidth + type.Depth * 0.5f - StopSetback;
                float2 xz = position.xz - new float2(math.sin(yaw), math.cos(yaw)) * back;
                // Off a deck or in a tunnel it keeps the road's level, for the check to refuse: a lay-by needs ground.
                position = new float3(xz.x, StopOffGround(position) ? position.y : GroundAt(new float3(xz.x, position.y, xz.y)), xz.y);
            }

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

        /// <summary>Why the municipality may not build what another level owns (English, marked for translation), or null. In god mode the state's is the player's.</summary>
        public static string OwnerReason(TransportOwner owner) => owner switch
        {
            TransportOwner.Municipal => null,
            TransportOwner.State when TransportRules.GodMode => null,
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

        /// <summary>
        /// Like <see cref="CostCents(EntityManager, TransportFacilityType, float3, float, int)"/>,
        /// with the premium of how an underground car park or station is kept dry
        /// below the water table (issue #572, <see cref="Core.Underground.GroundMitigations.PremiumBp"/>).
        /// </summary>
        public static long CostCents(EntityManager em, TransportFacilityType type, float3 position, float yaw, int levels, Core.Underground.GroundMitigation mitigation)
        {
            long cents = CostCents(em, type, position, yaw, levels);
            float bottom = Underground.UndergroundMitigation.BottomOf(em, type, new float3(position.x, GroundAt(position), position.z), levels);
            return float.IsNaN(bottom) ? cents : Underground.UndergroundMitigation.WithPremium(cents, mitigation, position.x, position.z, bottom);
        }

        /// <summary>What it costs to build here, cents, with moving the utility lines in an underground car park's way.</summary>
        public static long CostCents(EntityManager em, TransportFacilityType type, float3 position, float yaw, int levels)
        {
            if (type.IsUndergroundStation)
            {
                // The box, its stair heads and the lines in its way, for the tunnel under the cursor; the fit-out alone where none fits.
                return OpenSquare.Simulation.Underground.UndergroundStationEditor.Check(em, type, position, out var plan) == null
                    ? plan.BuildCents + plan.RelocateCents
                    : CostCents(type, position, levels);
            }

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
        /// what is already below ground (<see cref="OpenSquare.Simulation.Underground.UndergroundIndex.CheckCarPark"/>).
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

            if (!editor && OwnerReason(TransportRules.Current.OwnerOf(type)) is string owner)
            {
                return owner;
            }

            if (type.IsUndergroundStation)
            {
                // On tunnelled track under the cursor, whatever the yaw (issue #203).
                return OpenSquare.Simulation.Underground.UndergroundStationEditor.Check(em, type, position, out _);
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

                // A stop on a bridge or in a tunnel does not stand in the water below or above it (#824).
                if (MapSession.Current.IsWater(position.xz) && !(type.Kind == TransportFacilityKind.BusStop && StopOffGround(position)))
                {
                    return Translations.Mark("Cannot stand in the water.");
                }
            }

            bool stop = type.Kind == TransportFacilityKind.BusStop;
            if (stop)
            {
                // The two rules of a bus stop, and nothing else about the place (issue #824).
                Entity road = StopRoadOf(em, type, position, yaw, out float along);
                if (road == Entity.Null)
                {
                    return Translations.Mark("A stop stands beside a road.");
                }

                if (BusStopRules.Message(StopRefusalAt(em, road, along, position)) is string rules)
                {
                    return rules;
                }
            }

            foreach ((Entity _, TransportFacility other) in Facilities(em))
            {
                TransportFacilityType otherType = TransportCatalog.Type(other.Type.ToString());
                if (otherType != null && Rect2.Overlap(footprint, other.Footprint(otherType)))
                {
                    // One on a deck and one below it are apart.
                    bool stacked = math.abs(other.Position.y - position.y) > 4f &&
                        ((stop && StopOffGround(position)) || (otherType.Kind == TransportFacilityKind.BusStop && StopOffGround(other.Position)));
                    if (stacked) continue;
                    return stop ? Translations.Mark("There is a stop here already.") : Translations.Mark("Too close to another car park, depot or stop.");
                }
            }

            if (stop && type.OffStreet)
            {
                if (StopOffGround(position))
                {
                    return Translations.Mark("A lay-by or interchange needs ground to stand on.");
                }


                // A lay-by or interchange stands back behind its bays, clear of the road and what is built (#194).
                if (OverlapsRoad(em, footprint, underDecks: true))
                {
                    return Translations.Mark("A road runs through it.");
                }

                // Under a bridge or viaduct it fits below the deck, clear of the piers (issue #35).
                if (OverheadStructures.BuildingRefusal(em, footprint, GroundAt(position), StandingHeight(type, levels)) is string overhead)
                {
                    return overhead;
                }

                if (OverlapsUtility(em, footprint) || OverlapsBuilding(em, footprint))
                {
                    return Translations.Mark("Something else stands here.");
                }
            }

            if (!stop)
            {
                if (OverlapsRoad(em, footprint, underDecks: true))
                {
                    return Translations.Mark("A road runs through it.");
                }

                // Under a bridge or viaduct it fits below the deck, clear of the piers (issue #35).
                if (OverheadStructures.BuildingRefusal(em, footprint, GroundAt(position), StandingHeight(type, levels)) is string overhead)
                {
                    return overhead;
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

                if (type.IsFreightYard)
                {
                    // Its lorry gates are on the back, the side away from the railway (#208).
                    float2 back = facility.LorryGate(type);
                    if (RoadNetworkEditor.FindSegment(em, new float3(back.x, position.y, back.y), EntranceReach, out _, TrackNetwork.Road) == Entity.Null)
                    {
                        return Translations.Mark("Its lorry gates, on the side away from the railway, must face a road.");
                    }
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
            return OpenSquare.Simulation.Underground.UndergroundIndex.CheckCarPark(em, type, facility.Position, facility.Forward, type.ClampLevels(levels), out relocateCents);
        }

        /// <summary>Whether a stop stands beside a street with tram track, so trams can call there.</summary>
        public static bool BesideTramTrack(EntityManager em, Entity stop)
        {
            Entity segment = StopRoadOf(em, stop, out _);
            return segment != Entity.Null && HasTramTrack(em, segment);
        }

        /// <summary>
        /// Where an island stop goes across a segment for a point
        /// <paramref name="across"/> metres right of its centre line (the
        /// island's offset, and +1 or -1 for the side the stop faces); false
        /// when the segment has no tram track there (see <see cref="TramStops.Island"/>).
        /// </summary>
        static bool IslandAcross(EntityManager em, Entity segment, float across, out float offset, out float faces)
        {
            offset = 0f;
            faces = -1f;
            if (!HasTramTrack(em, segment))
            {
                return false;
            }

            Core.Roads.Lanes.CrossSection section = SegmentCrossSection.Read(em, segment);
            var types = new List<Core.Roads.Lanes.LaneType>(section.Lanes.Count);
            var widths = new List<float>(section.Lanes.Count);
            foreach (Core.Roads.Lanes.LaneSpec lane in section.Lanes)
            {
                types.Add(lane.Type);
                widths.Add(lane.Width);
            }

            return TramStops.Island(types, widths, across, out offset, out faces);
        }

        /// <summary>Whether a stop stands on an island in the street (between or beside its tram track), not on the pavement: only trams call there.</summary>
        public static bool OnIsland(EntityManager em, Entity stop)
        {
            float3 at = em.GetComponentData<TransportFacility>(stop).Position;
            Entity segment = StopRoadOf(em, stop, out _);
            if (segment == Entity.Null || !HasTramTrack(em, segment))
            {
                return false;
            }

            RoadSegment s = em.GetComponentData<RoadSegment>(segment);
            float t = s.Curve.ClosestT(at);
            float3 on = s.Curve.Position(t);
            float2 along = math.normalizesafe(s.Curve.Direction(t).xz, new float2(1f, 0f));
            float across = math.dot(at.xz - on.xz, new float2(along.y, -along.x));
            return TramStops.InTheStreet(across, SegmentCrossSection.HalfWidth(em, segment));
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

        /// <summary>
        /// Whether a road, tram track or railway runs through a footprint (the
        /// service building tool asks too). With <paramref name="underDecks"/>
        /// the parts carried on a bridge or viaduct do not count: the caller
        /// checks the room under them instead (<see cref="OverheadStructures"/>, issue #35).
        /// </summary>
        public static bool OverlapsRoad(EntityManager em, in Rect2 footprint, bool underDecks = false)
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
                    float t = i / (float)samples;
                    if (DistanceToRect(footprint, s.Curve.Position(t).xz) < half && !(underDecks && OverheadStructures.OnDeck(em, e, t)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// How tall a facility stands above the ground, for the room it needs
        /// under a bridge (issue #35): its model's height, or a fair guess by
        /// kind when it has none (cars on a surface car park, a storey a level).
        /// </summary>
        public static float StandingHeight(TransportFacilityType type, int levels)
        {
            if (type == null) return 0f;
            double model = Core.Assets.AssetCatalog.Current?.Find(type.AssetId)?.Definition?.HeightMetres ?? 0.0;
            if (model > 0.0) return (float)model;
            return type.Kind switch
            {
                TransportFacilityKind.SurfaceParking => 2.5f,
                TransportFacilityKind.UndergroundParking => 3f,
                TransportFacilityKind.BusStop => 3f,
                TransportFacilityKind.ParkingGarage => type.ClampLevels(levels) * 3f + 1f,
                _ => 8f,
            };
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
        public static Entity Place(EntityManager em, TransportFacilityType type, float3 position, float yaw, int levels, bool editor, out string reason, out long costCents,
            Core.Underground.GroundMitigation mitigation = Core.Underground.GroundMitigation.Auto)
        {
            costCents = 0;
            if (type != null && type.Kind == TransportFacilityKind.BusStop)
            {
                if (!SnapStop(em, type, position, out position, out yaw))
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

            if (type.IsUndergroundStation)
            {
                // Its place, box and stair heads follow from the tunnel under the cursor (issue #203).
                reason = OpenSquare.Simulation.Underground.UndergroundStationEditor.Check(em, type, position, out var plan);
                if (reason != null)
                {
                    return Entity.Null;
                }

                costCents = editor ? 0 : plan.BuildCents + plan.RelocateCents;
                if (!editor)
                {
                    // How its box is kept dry below the water table (issue #572).
                    List<Core.Underground.UndergroundVolume> box = OpenSquare.Simulation.Underground.UndergroundStationEditor.Volumes(-1, plan);
                    if (box.Count > 0) costCents = Underground.UndergroundMitigation.WithPremium(costCents, mitigation, plan.Position.x, plan.Position.z, box[0].Bottom);
                }

                Entity station = OpenSquare.Simulation.Underground.UndergroundStationEditor.Create(em, type, plan, costCents);
                Underground.UndergroundMitigation.Set(em, station, mitigation);
                Bump(em);
                return station;
            }

            int n = type.ClampLevels(levels);
            if (type.Kind != TransportFacilityKind.BusStop) position.y = GroundAt(position); // a stop stands where it snapped, on its road's level (#824)
            // Utility lines through an underground car park's dig are diverted round it at the city's expense.
            costCents = editor ? 0 : type.IsUnderground ? CostCents(em, type, position, yaw, n, mitigation) : CostCents(em, type, position, yaw, n);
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
            if (type.IsUnderground)
            {
                Underground.UndergroundMitigation.Set(em, e, mitigation); // issue #572
            }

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
        /// line from a bus depot, a tram line from a tram depot, a train line
        /// from a train depot. <paramref name="kind"/> is the kind of line the
        /// player chose (metro, commuter rail, intercity, high-speed...); null
        /// is automatic (<see cref="LineKinds.AutomaticFor"/>). The kind gives
        /// the line its first vehicle and starting timetable
        /// (<see cref="LineKinds.DefaultTimetable"/>). Returns the line, or
        /// Entity.Null with the reason.
        /// </summary>
        public static Entity AddLine(EntityManager em, float3 depotPoint, IReadOnlyList<float3> stopPoints, int buses, float radius, bool editor, out string reason,
            TransitMode? kind = null)
        {
            Entity depot = FindFacility(em, depotPoint, radius, t => t.IsDepot);
            if (depot == Entity.Null)
            {
                reason = Translations.Mark("A line starts from a bus or tram depot.");
                return Entity.Null;
            }

            TransportFacilityType depotType = TransportCatalog.Type(em.GetComponentData<TransportFacility>(depot).Type.ToString());
            // A combined site's tram yard (#433) runs trams on street track: a tram line when chosen,
            // or made automatic through stops that are not rail stations.
            bool tramYard = DepotYards.IndexOf(depotType, TransitMode.Tram) >= 0;
            bool tram = depotType.Kind == TransportFacilityKind.TramDepot || (tramYard && (kind == TransitMode.Tram ||
                (!kind.HasValue && stopPoints.Count > 0 && FindFacility(em, stopPoints[0], radius, t => t.Kind == TransportFacilityKind.RailStation) == Entity.Null)));
            bool rail = depotType.Kind == TransportFacilityKind.RailDepot && !tram;
            if (!editor && OwnerReason(TransportRules.Current.OwnerOf(depotType)) is string owner)
            {
                reason = owner;
                return Entity.Null;
            }

            if (kind.HasValue && LineKinds.DepotReason(kind.Value, depotType) is string wrongDepot)
            {
                reason = wrongDepot;
                return Entity.Null;
            }

            if (!editor && (!RulesStateAccess.IsUnlocked(em, rail ? Features.Rail : tram ? Features.Tram : Features.Bus) ||
                            (kind == TransitMode.Metro && !RulesStateAccess.IsUnlocked(em, Features.Metro))))
            {
                reason = Translations.Mark("Not unlocked yet in this scenario.");
                return Entity.Null;
            }

            var stops = new List<Entity>();
            foreach (float3 p in stopPoints)
            {
                Entity stop = FindFacility(em, p, radius, t => rail ? t.Kind == TransportFacilityKind.RailStation : t.Kind == TransportFacilityKind.BusStop || t.Kind == TransportFacilityKind.CoachTerminal);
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

                if (!tram && !rail && OnIsland(em, stop))
                {
                    reason = Translations.Mark("Only trams call at a stop on an island in the street.");
                    return Entity.Null;
                }

                if (stops.Count == 0 || stops[stops.Count - 1] != stop)
                {
                    stops.Add(stop);
                }
            }

            StartAtTerminal(em, depot, stops);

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

            // A new line gets the first vehicle of its kind the calendar offers today. An automatic
            // line tries its depot's kinds in order and takes the first whose vehicle fits every
            // platform and reaches every stop; when none does, the first kind's reason is given.
            TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
            bool dated = TryNow(em, out long now);
            IReadOnlyList<TransitMode> tries = kind.HasValue ? new[] { kind.Value } : LineKinds.AutomaticFor(depotType);
            TransitMode mode = tries[0];
            TransitVehicleType first = null;
            reason = null;
            foreach (TransitMode m in tries)
            {
                if (!kind.HasValue && !editor && m == TransitMode.Metro && !RulesStateAccess.IsUnlocked(em, Features.Metro))
                {
                    continue;
                }

                // Every vehicle on order today, the default first: a model built to one gauge runs only on that
                // gauge's track, so another may suit the line (#619).
                List<TransitVehicleType> candidates = TransitVehicleCatalog.ChoicesFor(m);
                if (dated) candidates.RemoveAll(t => !TransitVehicleCatalog.Offered(t, now));
                if (candidates.Count == 0)
                {
                    reason ??= Translations.Mark("No vehicle for this kind of line is made yet.");
                    continue;
                }

                foreach (TransitVehicleType candidate in candidates)
                {
                    // A train with no gauge of its own is built to the track's (#619): Iberian-gauge commuter trains for Iberian track.
                    foreach (TransitVehicleType built in TransitVehicleCatalog.AtEveryGauge(candidate))
                    {
                        string why = PlatformsTooShort(em, stops, built.Id) ?? AirlocksMissing(em, stops, m) ?? CannotReach(em, depot, stops, built.Id, LineShape.Loop);
                        if (why == null)
                        {
                            first = built;
                            break;
                        }

                        reason ??= why;
                    }

                    if (first != null) break;
                }

                if (first != null)
                {
                    mode = m;
                    break;
                }
            }

            if (first == null)
            {
                reason ??= Translations.Mark("No vehicle for this kind of line is made yet.");
                return Entity.Null;
            }

            // A depot with yards (#433) holds each system's trains in its own yard.
            if (depotType.Yards != null && buses > FreeYardBays(em, depot, depotType, mode))
            {
                reason = NoRoom(em, depot);
                return Entity.Null;
            }

            // Coaches call only at coach terminals, interchanges and station hubs (#431); the editor (real lines imported) places them anywhere.
            if (mode == TransitMode.Coach && !editor && CoachStopsReason(em, stops) is string coachStops)
            {
                reason = coachStops;
                return Entity.Null;
            }

            Entity networks = GetOrCreateNetworks(em);
            TransportNetworks n = em.GetComponentData<TransportNetworks>(networks);
            Entity line = em.CreateEntity(typeof(BusLine));
            PersistentIds.Assign(em, line);
            em.SetComponentData(line, new BusLine
            {
                Number = n.NextLineNumber, Depot = depot, Buses = buses, Shape = (byte)(mode == TransitMode.Coach ? LineShape.TwoWay : LineShape.Loop),
                VehicleType = new FixedString32Bytes(first.Id),
                Operator = new FixedString32Bytes(TransitRules.Current.DefaultOperatorFor(mode).Id),
            });
            DynamicBuffer<BusLineStop> buffer = em.AddBuffer<BusLineStop>(line);
            foreach (Entity stop in stops)
            {
                buffer.Add(new BusLineStop { Stop = stop });
            }

            // The kind's starting timetable (none: the standard urban one).
            if (LineKinds.DefaultTimetable(mode) is Timetable timetable)
            {
                BusLinePeriod.Write(em.AddBuffer<BusLinePeriod>(line), timetable);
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

        /// <summary>
        /// Why a vehicle type the calendar does not offer cannot be ordered: what
        /// unlocks it when only an achievement keeps it back (#828), else that it
        /// is not made on this date.
        /// </summary>
        static string NotOffered(TransitVehicleType type, long now)
        {
            string hint = Core.Achievements.UnlockHints.ForAsset(TransitVehicleCatalog.LockedAsset(type, now));
            return hint != null
                ? Translations.T("That vehicle is locked: {0}.", hint)
                : Translations.Mark("That vehicle cannot be ordered on this date: it is not made yet or no longer made.");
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

            // A depot with yards (#433): the line's trains in its own system's yard.
            TransportFacilityType depotType = em.Exists(line.Depot) && em.HasComponent<TransportFacility>(line.Depot)
                ? TransportCatalog.Type(em.GetComponentData<TransportFacility>(line.Depot).Type.ToString()) : null;
            if (depotType?.Yards != null && TransitVehicleCatalog.Type(line.VehicleType.ToString()) is TransitVehicleType lineType &&
                DepotYards.IndexOf(depotType, lineType.Mode) >= 0 && buses > FreeYardBays(em, line.Depot, depotType, lineType.Mode, e))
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
                    return NotOffered(type, now);
                }

                TransportFacilityKind? depotKind = em.Exists(line.Depot) && em.HasComponent<TransportFacility>(line.Depot)
                    ? TransportCatalog.Type(em.GetComponentData<TransportFacility>(line.Depot).Type.ToString())?.Kind : null;
                bool tramDepot = depotKind == TransportFacilityKind.TramDepot;
                bool trainDepot = depotKind == TransportFacilityKind.RailDepot;
                if (tramDepot && type.Mode != TransitMode.Tram)
                {
                    return Translations.Mark("A tram depot's lines run trams.");
                }

                if (depotKind == TransportFacilityKind.CoachTerminal && type.Mode != TransitMode.Coach)
                {
                    return Translations.Mark("A coach terminal's lines run coaches.");
                }

                // A bus line turned into a coach line: coaches call only where coaches may (#431).
                if (type.Mode == TransitMode.Coach && TransitVehicleCatalog.Type(line.VehicleType.ToString())?.Mode != TransitMode.Coach)
                {
                    var stops = new List<Entity>();
                    foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e)) stops.Add(s.Stop);
                    if (CoachStopsReason(em, stops) is string coachStops)
                    {
                        return coachStops;
                    }
                }

                // A line that leaves the map keeps to vehicles that may, on the same kind of way out (#185, #211).
                if (line.LeavesMap && (!OutsideLinks.CanLeaveMap(type.Mode) || OutsideLinks.ByRail(type.Mode) != OutsideLinks.ByRail(line.Mode)))
                {
                    return OutsideLinks.ByRail(line.Mode)
                        ? Translations.Mark("A line that leaves the map by railway runs commuter, intercity or high-speed trains.")
                        : Translations.Mark("A line that leaves the map runs coaches.");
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
                             CannotReach(em, line.Depot, current, line.VehicleType.ToString(), (LineShape)line.Shape, OutsidePoint(em, line));
                if (cut != null)
                {
                    return cut;
                }
            }

            if (vehicleType != null)
            {
                // Mixed fleets (#190): the other types that no longer fit the line's own leave its mix.
                PruneMix(em, e, line.VehicleTypeId);
            }

            em.SetComponentData(e, line);
            Bump(em);
            return null;
        }

        /// <summary>
        /// Whether <paramref name="other"/> can run in one fleet with a line's own
        /// type <paramref name="own"/> (issue #190): the same mode, and the same
        /// track gauge, wires and ends, so every vehicle keeps to the line's route.
        /// </summary>
        public static bool MixFits(TransitVehicleType own, TransitVehicleType other) =>
            own != null && other != null && own.Mode == other.Mode && own.UsesWire == other.UsesWire &&
            own.GaugeMm == other.GaugeMm && own.DoubleEnded == other.DoubleEnded;

        /// <summary>A line's mixed fleet (<see cref="BusLineVehicleMix"/>): the other types it runs and how many of each; empty for none.</summary>
        public static List<(string type, int count)> MixOf(EntityManager em, Entity e)
        {
            var mix = new List<(string, int)>();
            if (em.HasBuffer<BusLineVehicleMix>(e))
            {
                foreach (BusLineVehicleMix m in em.GetBuffer<BusLineVehicleMix>(e, true)) mix.Add((m.VehicleType.ToString(), m.Count));
            }

            return mix;
        }

        /// <summary>
        /// Gives a line a mixed fleet (issue #190): besides its own type, these
        /// types and how many of each (empty or null: all of its own type). Its
        /// own type runs the rest of its vehicles. Each must fit the line's own
        /// (<see cref="MixFits"/>) and its stations' platforms, together they
        /// may not take more than the line runs, and a type the line does not
        /// run yet, or more of one, must be on sale today. Returns null, or why not.
        /// </summary>
        public static string SetLineMix(EntityManager em, int number, IReadOnlyList<(string type, int count)> mix)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return Translations.Mark("There is no such line.");
            }

            BusLine line = em.GetComponentData<BusLine>(e);
            mix ??= new List<(string, int)>();
            if (mix.Count > FleetMix.MaxTypes - 1)
            {
                return Translations.T("A line runs at most {0} kinds of vehicle.", FleetMix.MaxTypes);
            }

            TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
            TransitVehicleType own = TransitVehicleCatalog.Type(line.VehicleTypeId);
            List<(string type, int count)> before = MixOf(em, e);
            var stops = new List<Entity>();
            foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) stops.Add(s.Stop);
            bool hasNow = TryNow(em, out long now);
            int total = 0;
            var seen = new HashSet<string>();
            foreach ((string typeId, int count) in mix)
            {
                TransitVehicleType type = TransitVehicleCatalog.Type(typeId);
                if (type == null)
                {
                    return Translations.Mark("There is no such vehicle.");
                }

                if (type.Id == line.VehicleTypeId || !seen.Add(type.Id))
                {
                    return Translations.Mark("Name each other kind of vehicle once, not the line's own.");
                }

                if (!MixFits(own, type))
                {
                    return Translations.Mark("That vehicle cannot share a line with the line's own: it needs the same kind of vehicle, track and wires.");
                }

                if (count < 1)
                {
                    return Translations.Mark("Each kind of vehicle runs at least one.");
                }

                int had = before.Find(m => m.type == type.Id).count;
                if (count > had && hasNow && !Core.GameSession.IsScenarioEditor && !TransitVehicleCatalog.Offered(type, now))
                {
                    return NotOffered(type, now);
                }

                if (PlatformsTooShort(em, stops, type.Id) is string tooShort)
                {
                    return tooShort;
                }

                total += count;
            }

            if (total > line.Buses)
            {
                return Translations.Mark("The other kinds of vehicle cannot take more than the line runs: add vehicles to the line first.");
            }

            DynamicBuffer<BusLineVehicleMix> buffer = em.HasBuffer<BusLineVehicleMix>(e) ? em.GetBuffer<BusLineVehicleMix>(e) : em.AddBuffer<BusLineVehicleMix>(e);
            buffer.Clear();
            foreach ((string typeId, int count) in mix)
            {
                buffer.Add(new BusLineVehicleMix { VehicleType = new FixedString32Bytes(TransitVehicleCatalog.Type(typeId).Id), Count = count });
            }

            Bump(em);
            return null;
        }

        /// <summary>Whether line <paramref name="number"/>, running <paramref name="ownType"/>, can take <paramref name="model"/> in place of a worn vehicle (issue #719): it fits the line's own and its platforms.</summary>
        public static bool RenewalFits(EntityManager em, int number, string ownType, TransitVehicleType model)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null || !MixFits(TransitVehicleCatalog.Type(ownType), model))
            {
                return false;
            }

            var stops = new List<Entity>();
            foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) stops.Add(s.Stop);
            return PlatformsTooShort(em, stops, model.Id) == null;
        }

        /// <summary>A line's own type and mix after auto-replace moved a vehicle from one type to another (issue #719, <see cref="FleetRenewal.TryMoveOne"/>).</summary>
        public static void SetLineTypes(EntityManager em, int number, string ownType, FleetShare[] others)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return;
            }

            BusLine line = em.GetComponentData<BusLine>(e);
            line.VehicleType = new FixedString32Bytes(ownType);
            em.SetComponentData(e, line);
            DynamicBuffer<BusLineVehicleMix> buffer = em.HasBuffer<BusLineVehicleMix>(e) ? em.GetBuffer<BusLineVehicleMix>(e) : em.AddBuffer<BusLineVehicleMix>(e);
            buffer.Clear();
            foreach (FleetShare share in others ?? System.Array.Empty<FleetShare>())
            {
                buffer.Add(new BusLineVehicleMix { VehicleType = new FixedString32Bytes(share.TypeId), Count = share.Count });
            }

            Bump(em);
        }

        /// <summary>A line's own type changed: the types of its mix that no longer fit it (or are now its own) leave the mix.</summary>
        static void PruneMix(EntityManager em, Entity e, string ownTypeId)
        {
            if (!em.HasBuffer<BusLineVehicleMix>(e))
            {
                return;
            }

            TransitVehicleType own = TransitVehicleCatalog.Type(ownTypeId);
            DynamicBuffer<BusLineVehicleMix> mix = em.GetBuffer<BusLineVehicleMix>(e);
            for (int i = mix.Length - 1; i >= 0; i--)
            {
                string id = mix[i].VehicleType.ToString();
                if (id == ownTypeId || !MixFits(own, TransitVehicleCatalog.Type(id)))
                {
                    mix.RemoveAt(i);
                }
            }
        }

        /// <summary>Null when the platforms fit every other type of a line's mix too, else which is too short.</summary>
        static string MixPlatformsTooShort(EntityManager em, Entity e, IReadOnlyList<Entity> stops)
        {
            foreach ((string type, int _) in MixOf(em, e))
            {
                if (PlatformsTooShort(em, stops, type) is string tooShort)
                {
                    return tooShort;
                }
            }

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
                Entity stop = FindFacility(em, p, radius, t => rail ? t.Kind == TransportFacilityKind.RailStation : t.Kind == TransportFacilityKind.BusStop || t.Kind == TransportFacilityKind.CoachTerminal);
                if (stop == Entity.Null)
                {
                    return rail ? Translations.Mark("Every point of a train line must be a rail station.") : Translations.Mark("Every point of a line must be a bus stop.");
                }

                if (stops.Count == 0 || stops[stops.Count - 1] != stop)
                {
                    stops.Add(stop);
                }
            }

            BusLine current = em.GetComponentData<BusLine>(e);
            StartAtTerminal(em, current.Depot, stops);
            if (stops.Count < 2)
            {
                return Translations.Mark("A line needs at least two stops.");
            }

            // Coaches call only where coaches may (#431); the stops the line had stay, as an imported line's.
            if (TransitVehicleCatalog.Type(current.VehicleType.ToString())?.Mode == TransitMode.Coach)
            {
                var had = new HashSet<Entity>();
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e)) had.Add(s.Stop);
                if (CoachStopsReason(em, stops, had) is string coachStops)
                {
                    return coachStops;
                }
            }

            string cut = PlatformsTooShort(em, stops, current.VehicleType.ToString()) ?? MixPlatformsTooShort(em, e, stops) ??
                         CannotReach(em, current.Depot, stops, current.VehicleType.ToString(), (LineShape)current.Shape, OutsidePoint(em, current));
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

        // ------------------------------------------------------------ coaches (#185)

        /// <summary>
        /// A line from a coach terminal starts there: the terminal is its first
        /// stop (added when the player did not name it first), so its coaches
        /// take on passengers where they lay over.
        /// </summary>
        /// <summary>
        /// Why coaches cannot call at one of <paramref name="stops"/> (#431), or null: they call
        /// only at coach terminals, stops with coach bays (a bus interchange) and stops in a hub
        /// with a railway station or coach terminal (<see cref="CoachLinks.MayCall"/>). Stops in
        /// <paramref name="already"/> (on the line before) are not judged again.
        /// </summary>
        static string CoachStopsReason(EntityManager em, IReadOnlyList<Entity> stops, ICollection<Entity> already = null)
        {
            TransitHubs hubs = TransitHubSystem.Of(em.World)?.Hubs;
            foreach (Entity stop in stops)
            {
                if (already != null && already.Contains(stop)) continue;
                TransportFacilityType type = TransportCatalog.Type(em.GetComponentData<TransportFacility>(stop).Type.ToString());
                TransitHub hub = hubs?.HubOf(HubMemberKind.Stop, (long)PersistentIds.Of(em, stop));
                if (!CoachLinks.MayCall(type, CoachLinks.HubServesCoaches(hub)))
                {
                    return Translations.Mark("Coaches call only at coach terminals, bus interchanges and stops in a hub with a railway station.");
                }
            }

            return null;
        }

        static void StartAtTerminal(EntityManager em, Entity depot, List<Entity> stops)
        {
            if (!em.Exists(depot) || !em.HasComponent<TransportFacility>(depot) ||
                TransportCatalog.Type(em.GetComponentData<TransportFacility>(depot).Type.ToString())?.Kind != TransportFacilityKind.CoachTerminal)
            {
                return;
            }

            stops.Remove(depot);
            stops.Insert(0, depot);
        }

        /// <summary>
        /// The road ends that leave the map: every node within
        /// <see cref="Economy.RoadEdgeConnections.EdgeMargin"/> of the map edge
        /// that a road meets (the economy's road links, #210), by persistent id, in id order.
        /// </summary>
        public static List<(long id, float x, float z)> MapEdgeRoadEnds(EntityManager em) => MapEdgeEnds(em, TrackNetwork.Road);

        /// <summary>The ends at the map edge a line of this kind leaves by: railways for trains (#211), roads for coaches (#185).</summary>
        public static List<(long id, float x, float z)> MapEdgeEndsFor(EntityManager em, TransitMode mode) =>
            MapEdgeEnds(em, OutsideLinks.ByRail(mode) ? TrackNetwork.Rail : TrackNetwork.Road);

        /// <summary>
        /// The ends of a network that leave the map: every node within
        /// <see cref="Economy.RoadEdgeConnections.EdgeMargin"/> of the map edge
        /// that a segment of <paramref name="network"/> meets, by persistent id, in id order.
        /// </summary>
        public static List<(long id, float x, float z)> MapEdgeEnds(EntityManager em, TrackNetwork network)
        {
            var ends = new List<(long id, float x, float z)>();
            TerrainMap map = MapSession.Current;
            if (map == null)
            {
                return ends;
            }

            float halfW = map.Definition.Width * 0.5f, halfL = map.Definition.Length * 0.5f;
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNode>());
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadNode> nodes = q.ToComponentDataArray<RoadNode>(Allocator.Temp);
            for (int i = 0; i < nodes.Length; i++)
            {
                float3 p = nodes[i].Position;
                if (halfW - math.abs(p.x) > Economy.RoadEdgeConnections.EdgeMargin && halfL - math.abs(p.z) > Economy.RoadEdgeConnections.EdgeMargin)
                {
                    continue;
                }

                if (!Meets(em, entities[i], network))
                {
                    continue;
                }

                ulong id = PersistentIds.Of(em, entities[i]);
                ends.Add((id != 0 ? (long)id : entities[i].Index, p.x, p.z));
            }

            ends.Sort((a, b) => a.id.CompareTo(b.id));
            return ends;
        }

        /// <summary>Whether a segment of <paramref name="network"/> meets a node.</summary>
        static bool Meets(EntityManager em, Entity node, TrackNetwork network)
        {
            if (!em.HasBuffer<NodeSegment>(node))
            {
                return false;
            }

            using NativeArray<NodeSegment> segments = em.GetBuffer<NodeSegment>(node, true).ToNativeArray(Allocator.Temp);
            foreach (NodeSegment s in segments)
            {
                if (em.Exists(s.Segment) && em.HasComponent<RoadSegment>(s.Segment) && SegmentCrossSection.Read(em, s.Segment).Network == network)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Where a line leaves the map now: the road or railway end at the edge nearest its chosen point, or null (it stays in town, or that way out is gone).</summary>
        public static float2? OutsidePoint(EntityManager em, BusLine line) => line.LeavesMap ? NearestMapEdge(MapEdgeEndsFor(em, line.Mode), line.OutsideAt) : null;

        /// <summary>The road end leaving the map nearest a point (within <see cref="CoachLinks.SnapMetres"/>), or null.</summary>
        public static float2? NearestMapEdge(List<(long id, float x, float z)> ends, float2 at)
        {
            int i = CoachLinks.Nearest(ends, at.x, at.y);
            return i < 0 ? (float2?)null : new float2(ends[i].x, ends[i].z);
        }

        /// <summary>
        /// Sends a coach line out of the map by the road end at the map edge
        /// nearest <paramref name="at"/> (within <see cref="CoachLinks.SnapMetres"/>),
        /// or a commuter, intercity or high-speed train line by the railway end (#211),
        /// to a town <paramref name="distanceKm"/> beyond (0 keeps the line's, or
        /// the default); null <paramref name="at"/> keeps it in town. The line
        /// then runs there and back: its stops, the edge, its stops back. Returns
        /// null, or why not.
        /// </summary>
        public static string SetLineOutside(EntityManager em, int number, float3? at, int distanceKm = 0)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return Translations.Mark("There is no such line.");
            }

            BusLine line = em.GetComponentData<BusLine>(e);
            if (!at.HasValue)
            {
                line.OutsideKm = 0;
                line.OutsideAt = float2.zero;
                em.SetComponentData(e, line);
                Bump(em);
                return null;
            }

            TransitMode mode = line.Mode;
            if (!OutsideLinks.CanLeaveMap(mode))
            {
                return Translations.Mark("Only coach lines and commuter, intercity or high-speed train lines leave the map.");
            }

            float2? edge = NearestMapEdge(MapEdgeEndsFor(em, mode), at.Value.xz);
            if (!edge.HasValue)
            {
                return OutsideLinks.ByRail(mode) ? Translations.Mark("No railway leaves the map near there.") : Translations.Mark("No road leaves the map near there.");
            }

            var stops = new List<Entity>();
            foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) stops.Add(s.Stop);
            if (CannotReach(em, line.Depot, stops, line.VehicleTypeId, LineShape.TwoWay, edge) is string cut)
            {
                return cut;
            }

            int km = distanceKm > 0 ? distanceKm : line.OutsideKm > 0 ? line.OutsideKm : OutsideLinks.DefaultDistanceKm(mode);
            line.OutsideAt = edge.Value;
            line.OutsideKm = (ushort)OutsideLinks.ClampKm(mode, km);
            line.Shape = (byte)LineShape.TwoWay;
            em.SetComponentData(e, line);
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
