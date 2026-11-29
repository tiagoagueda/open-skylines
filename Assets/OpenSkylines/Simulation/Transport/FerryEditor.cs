using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Shipping;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Shipping;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Opens, changes and closes ferry lines (issue #215): the player picks
    /// the piers at the water's edge, <see cref="FerryRoute"/> finds the way
    /// over water deep enough between them (and under the bridges, from the
    /// shipping lanes' crossings, #214), and the line is kept as built. A
    /// pier clicked by a port's ferry terminal (or, for car ferries, its
    /// linkspan; #213) stands at that berth and costs nothing more. Every
    /// change bumps <see cref="FerryNetwork.Version"/>.
    /// </summary>
    public static class FerryEditor
    {
        /// <summary>The feature a scenario locks ferries with.</summary>
        public const string Feature = Features.TransportPrefix + "ferry";

        /// <summary>A pier clicked this close to a port berth for its ferries stands at that berth, metres.</summary>
        public const float PortSnapMetres = 150f;

        /// <summary>What a ferry's piers handle at a port: vehicles for a car ferry (a linkspan), passengers otherwise (a ferry terminal).</summary>
        public static PortCargo CargoOf(FerryType type) => type != null && type.CarriesCars ? PortCargo.Vehicles : PortCargo.Passengers;

        /// <summary>A pier's footprint on the shore, metres: across and along the quay.</summary>
        public static float2 PierFootprint(FerryType type) => type != null && type.CarriesCars ? new float2(40f, 60f) : new float2(12f, 20f);

        public static Entity GetOrCreateNetwork(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(FerryNetwork));
            if (query.TryGetSingletonEntity<FerryNetwork>(out Entity e))
            {
                return e;
            }

            e = em.CreateEntity(typeof(FerryNetwork));
            em.SetComponentData(e, new FerryNetwork { NextNumber = 1 });
            em.SetName(e, "FerryNetwork");
            return e;
        }

        public static FerryNetwork GetNetwork(EntityManager em) => em.GetComponentData<FerryNetwork>(GetOrCreateNetwork(em));

        /// <summary>The version of the ferry lines; 0 before any exist.</summary>
        public static uint Version(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(FerryNetwork));
            return query.TryGetSingleton(out FerryNetwork n) ? n.Version : 0u;
        }

        /// <summary>Tells the views a line changed (renamed).</summary>
        public static void Touch(EntityManager em) => Bump(em);

        static void Bump(EntityManager em)
        {
            Entity e = GetOrCreateNetwork(em);
            FerryNetwork n = em.GetComponentData<FerryNetwork>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        /// <summary>Every ferry line, by number.</summary>
        public static List<(Entity entity, FerryLine line)> Lines(EntityManager em)
        {
            var list = new List<(Entity, FerryLine)>();
            using (var query = em.CreateEntityQuery(typeof(FerryLine)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    list.Add((e, em.GetComponentData<FerryLine>(e)));
                }
            }

            list.Sort((a, b) => a.Item2.Number.CompareTo(b.Item2.Number));
            return list;
        }

        /// <summary>A line's way over the water as built.</summary>
        public static FerryRoute Route(EntityManager em, Entity line)
        {
            var points = new List<(float, float)>();
            var piers = new List<bool>();
            if (em.HasBuffer<FerryRoutePoint>(line))
            {
                foreach (FerryRoutePoint p in em.GetBuffer<FerryRoutePoint>(line, true))
                {
                    points.Add((p.Position.x, p.Position.y));
                    piers.Add(p.Pier);
                }
            }

            return FerryRoute.Of(points, piers);
        }

        /// <summary>The port berth each of a line's piers stands at, in order (0: its own pier).</summary>
        public static List<long> PierBerths(EntityManager em, Entity line)
        {
            var list = new List<long>();
            if (em.HasBuffer<FerryRoutePoint>(line))
            {
                foreach (FerryRoutePoint p in em.GetBuffer<FerryRoutePoint>(line, true))
                {
                    if (p.Pier) list.Add(p.Berth);
                }
            }

            return list;
        }

        /// <summary>A line's piers, in order.</summary>
        public static List<(float x, float z)> Piers(FerryRoute route)
        {
            var list = new List<(float, float)>();
            foreach (int i in route.PierPoints)
            {
                list.Add(route.Points[i]);
            }

            return list;
        }

        /// <summary>A line's timetable (its own, or the default for its ferries).</summary>
        public static Timetable TimetableOf(EntityManager em, Entity line, FerryType type)
        {
            Timetable own = em.HasBuffer<BusLinePeriod>(line) ? BusLinePeriod.ToTimetable(em.GetBuffer<BusLinePeriod>(line, true)) : null;
            return own ?? FerryService.DefaultTimetable(type);
        }

        /// <summary>Water depth at a point of the map, metres; 0 on land or without a map.</summary>
        public static float Depth(float x, float z) => MapSession.HasMap ? MapSession.Current.WaterDepthAt(new float2(x, z)) : 0f;

        /// <summary>
        /// The piers as they will stand: each clicked point moved to the usable
        /// port berth for its ferries within <see cref="PortSnapMetres"/> deep
        /// enough for them (its key in <paramref name="berths"/>), or left where
        /// it is (0).
        /// </summary>
        public static List<float3> AtPorts(EntityManager em, FerryType type, IReadOnlyList<float3> piers, List<long> berths)
        {
            berths.Clear();
            var list = new List<float3>(piers.Count);
            PortFacilities ports = MapSession.HasMap ? PortSession.Refresh(em) : null;
            foreach (float3 p in piers)
            {
                PortBerth? b = type == null ? null : ports?.NearestBerth(CargoOf(type), p.x, p.z, PortSnapMetres);
                if (b.HasValue && b.Value.MaxDraughtMetres >= type.DraughtMetres)
                {
                    list.Add(new float3(b.Value.X, p.y, b.Value.Z));
                    berths.Add(b.Value.Key);
                }
                else
                {
                    list.Add(p);
                    berths.Add(0);
                }
            }

            return list;
        }

        /// <summary>The bridge decks over the water (the shipping lanes' crossings), each with its headroom, the most a movable one opens to.</summary>
        public static List<FerryBridge> Bridges(EntityManager em)
        {
            var list = new List<FerryBridge>();
            WaterwayNetwork net = MapSession.HasMap ? ShippingSession.Network : null;
            if (net == null)
            {
                return list;
            }

            ShippingSession.RefreshCrossings(em);
            foreach (WaterwayCrossing c in net.Crossings)
            {
                IBoatGate gate = ShippingSession.Traffic.Gate(c.Key);
                float clearance = gate != null ? math.max(c.Clearance, gate.OpenClearance) : c.Clearance;
                list.Add(new FerryBridge(c.A.X, c.A.Y, c.B.X, c.B.Y, clearance));
            }

            return list;
        }

        /// <summary>Plans a line through piers on the water and under the bridges as they are now; <paramref name="berths"/> gets the port berth each pier stands at (0: its own).</summary>
        public static FerryRoute Plan(EntityManager em, FerryType type, IReadOnlyList<float3> piers, List<long> berths)
        {
            List<float3> at = AtPorts(em, type, piers, berths);
            var points = new List<(float, float)>(at.Count);
            foreach (float3 p in at)
            {
                points.Add((p.x, p.z));
            }

            return FerryRoute.Plan(type, points, Depth, null, Bridges(em));
        }

        /// <summary>What opening a line through these piers costs: the piers it builds itself (not those at a port's berth), cents.</summary>
        public static long BuildCents(EntityManager em, FerryType type, IReadOnlyList<float3> piers)
        {
            var berths = new List<long>();
            AtPorts(em, type, piers, berths);
            int own = 0;
            foreach (long b in berths)
            {
                if (b == 0) own++;
            }

            return FerryService.BuildCents(type, own);
        }

        /// <summary>A pier's footprint: its long side along the shore, facing the way out to the water.</summary>
        public static Rect2 Footprint(FerryType type, FerryRoute route, int pier)
        {
            int at = route.PierPoints[pier];
            (float x, float z) p = route.Points[at];
            (float x, float z) next = route.Points[at + 1 < route.Points.Count ? at + 1 : at - 1];
            float2 d = new float2(next.x - p.x, next.z - p.z);
            float2 forward = math.lengthsq(d) > 1e-6f ? math.normalize(d) : new float2(0f, 1f);
            return new Rect2(new float2(p.x, p.z), forward, PierFootprint(type) * 0.5f);
        }

        /// <summary>
        /// Why a line cannot be opened through these piers (English, marked for
        /// translation), or null; <paramref name="route"/> is the way it would take.
        /// </summary>
        public static string Check(EntityManager em, FerryType type, IReadOnlyList<float3> piers, bool editor, out FerryRoute route) =>
            Check(em, type, piers, editor, out route, new List<long>());

        static string Check(EntityManager em, FerryType type, IReadOnlyList<float3> piers, bool editor, out FerryRoute route, List<long> berths)
        {
            route = null;
            berths.Clear();
            if (type == null)
            {
                return Translations.Mark("Unknown ferry type.");
            }

            if (!editor && !RulesStateAccess.IsUnlocked(em, Feature))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            route = Plan(em, type, piers, berths);
            if (!route.Ok)
            {
                return route.Problem;
            }

            for (int i = 0; i < route.Piers; i++)
            {
                if (berths[i] != 0)
                {
                    // At a port's berth: the terminal or linkspan was built and checked when it was placed.
                    continue;
                }

                Rect2 footprint = Footprint(type, route, i);
                if (MapSession.HasMap)
                {
                    string refusal = Core.Terrain.Layers.ProtectedAreas.BuildingRefusal(MapSession.Current, footprint.Centre, Core.Terrain.Layers.ProtectedBuilding.Transport, editor);
                    if (refusal != null)
                    {
                        return refusal;
                    }
                }

                if (TransportEditor.OverlapsBuilding(em, footprint))
                {
                    return Translations.Mark("A building is in the way of a pier.");
                }

                if (PierHeightRefusal(type, footprint) is string tooTall)
                {
                    return tooTall;
                }
            }

            return null;
        }

        /// <summary>The pier models the view draws (core.europe-ports), and a pier's height without one, metres.</summary>
        const string PierModel = "core.europe-ports/ferry-pier", CarPierModel = "core.europe-ports/car-ferry-pier";
        const float StandInPierHeight = 4f;

        /// <summary>
        /// Why a pier (its terminal building, issue #573) may not stand on a
        /// footprint under the height limits, with the wording the service tool
        /// gives a building, or null: its model's height over the water or the
        /// shore, whichever is higher there.
        /// </summary>
        public static string PierHeightRefusal(FerryType type, in Rect2 footprint)
        {
            if (type == null || !MapSession.HasMap || MapSession.Current.HeightLimits.IsEmpty) return null;
            float height = OpenSkylines.Simulation.Roads.OverheadStructures.ModelHeight(type.CarriesCars ? CarPierModel : PierModel, StandInPierHeight);
            float ground = MapSession.GroundHeight(footprint.Centre.x, footprint.Centre.y);
            float water = MapSession.Current.WaterSurfaceAt(footprint.Centre);
            float floor = float.IsNaN(water) ? ground : math.max(ground, water);
            return OpenSkylines.Simulation.Roads.OverheadStructures.HeightLimitRefusal(MapSession.Current, footprint, floor, height);
        }

        /// <summary>
        /// Opens a ferry line through piers (in order); returns it, or
        /// Entity.Null with the reason. <paramref name="costCents"/> is what its
        /// piers cost (0 in the scenario editor). It starts with the default
        /// timetable for its ferries.
        /// </summary>
        public static Entity AddLine(EntityManager em, string typeId, IReadOnlyList<float3> piers, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            FerryType type = FerryCatalog.Type(typeId);
            var berths = new List<long>();
            reason = Check(em, type, piers, editor, out FerryRoute route, berths);
            if (reason != null)
            {
                return Entity.Null;
            }

            int own = 0;
            foreach (long b in berths)
            {
                if (b == 0) own++;
            }

            Entity networkEntity = GetOrCreateNetwork(em);
            FerryNetwork network = em.GetComponentData<FerryNetwork>(networkEntity);
            int number = math.max(1, network.NextNumber);
            network.NextNumber = number + 1;
            em.SetComponentData(networkEntity, network);

            costCents = editor ? 0 : FerryService.BuildCents(type, own);
            Entity e = em.CreateEntity(typeof(FerryLine));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new FerryLine { Number = number, Type = new FixedString32Bytes(type.Id), CostCents = costCents });
            DynamicBuffer<FerryRoutePoint> points = em.AddBuffer<FerryRoutePoint>(e);
            var pierAt = new Dictionary<int, long>();
            for (int k = 0; k < route.PierPoints.Count; k++)
            {
                pierAt[route.PierPoints[k]] = berths[k];
            }

            for (int i = 0; i < route.Points.Count; i++)
            {
                bool pier = pierAt.TryGetValue(i, out long berth);
                points.Add(new FerryRoutePoint { Position = new float2(route.Points[i].x, route.Points[i].z), Pier = pier, Berth = berth });
            }

            BusLinePeriod.Write(em.AddBuffer<BusLinePeriod>(e), FerryService.DefaultTimetable(type));
            Bump(em);
            return e;
        }

        public static Entity FindLine(EntityManager em, int number)
        {
            foreach ((Entity e, FerryLine line) in Lines(em))
            {
                if (line.Number == number)
                {
                    return e;
                }
            }

            return Entity.Null;
        }

        /// <summary>The line with a pier or a stretch of its way within <paramref name="radius"/> of a point (the nearest), or 0.</summary>
        public static int LineNear(EntityManager em, float3 p, float radius)
        {
            int best = 0;
            float bestDistance = radius;
            foreach ((Entity e, FerryLine line) in Lines(em))
            {
                FerryRoute route = Route(em, e);
                float d = LinePicking.DistanceToPath(p.x, p.z, route.Points);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = line.Number;
                }
            }

            return best;
        }

        /// <summary>Closes a line. Returns whether there was one.</summary>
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

        /// <summary>Sets a line's colour (0xRRGGBB; 0 for its number's).</summary>
        public static bool SetColour(EntityManager em, int number, int colour)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return false;
            }

            FerryLine line = em.GetComponentData<FerryLine>(e);
            line.Colour = colour & 0xFFFFFF;
            em.SetComponentData(e, line);
            Bump(em);
            return true;
        }

        /// <summary>Gives a line a timetable (null: the default for its ferries). The fleet follows: as many vessels as its busiest headway needs.</summary>
        public static bool SetTimetable(EntityManager em, int number, Timetable timetable)
        {
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return false;
            }

            FerryLine line = em.GetComponentData<FerryLine>(e);
            DynamicBuffer<BusLinePeriod> periods = em.HasBuffer<BusLinePeriod>(e) ? em.GetBuffer<BusLinePeriod>(e) : em.AddBuffer<BusLinePeriod>(e);
            BusLinePeriod.Write(periods, timetable ?? FerryService.DefaultTimetable(FerryCatalog.Type(line.TypeId)));
            Bump(em);
            return true;
        }

        /// <summary>What the city pays a month to run every ferry line, cents.</summary>
        public static long MonthlyUpkeepCents(EntityManager em)
        {
            long total = 0;
            foreach ((Entity e, FerryLine line) in Lines(em))
            {
                FerryType type = FerryCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                total += FerryService.YearCents(type, Route(em, e).SectionMetres, TimetableOf(em, e, type)) / 12;
            }

            return total;
        }
    }
}
