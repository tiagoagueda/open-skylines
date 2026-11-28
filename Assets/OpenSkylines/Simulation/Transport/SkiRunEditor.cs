using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>Singleton for the ski runs as a whole (issue #426): <see cref="Version"/> changes on every edit.</summary>
    public struct SkiRunNetwork : IComponentData
    {
        public uint Version;

        /// <summary>Number the next run gets (1, 2, 3...).</summary>
        public int NextNumber;
    }

    /// <summary>A ski run drawn on the map (issue #426): its points in a <see cref="SkiRunPoint"/> buffer, top first. Part of the save format.</summary>
    public struct SkiRun : IComponentData
    {
        public int Number;

        /// <summary>Snow guns along it and a pump house at its foot.</summary>
        public bool Snowmaking;

        /// <summary>Its grade as laid (<see cref="PisteGrade"/>).</summary>
        public byte Grade;

        public float LengthMetres;

        /// <summary>What it cost to build, cents (0 when the editor built it).</summary>
        public long CostCents;
    }

    /// <summary>A point of a ski run, on the ground as it was laid.</summary>
    [InternalBufferCapacity(4)]
    public struct SkiRunPoint : IBufferElementData
    {
        public float3 Position;
    }

    /// <summary>
    /// Lays and removes ski runs (issue #426, the arithmetic is
    /// <see cref="SkiRuns.Lay"/>): drawn from the top to the foot through up to
    /// 16 points, graded by their steepest stretch, with or without
    /// snowmaking (snow guns along the run and a pump house at its foot, which
    /// draw from the power grid while they make snow). Runs near a ski lift's
    /// stations make its resort draw tourists (<see cref="AddAttractions"/>),
    /// and snowmaking keeps its lifts running without natural snow while it is
    /// cold. Called by the commands, so it replays the same.
    /// </summary>
    public static class SkiRunEditor
    {
        public static Entity GetOrCreateNetwork(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SkiRunNetwork));
            if (query.TryGetSingletonEntity<SkiRunNetwork>(out Entity e))
            {
                return e;
            }

            e = em.CreateEntity(typeof(SkiRunNetwork));
            em.SetComponentData(e, new SkiRunNetwork { NextNumber = 1 });
            em.SetName(e, "SkiRunNetwork"); // i18n-ignore: entity name for the debugger
            return e;
        }

        public static SkiRunNetwork GetNetwork(EntityManager em) => em.GetComponentData<SkiRunNetwork>(GetOrCreateNetwork(em));

        /// <summary>The version of the runs; 0 before any exist.</summary>
        public static uint Version(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SkiRunNetwork));
            return query.TryGetSingleton(out SkiRunNetwork n) ? n.Version : 0u;
        }

        static void Bump(EntityManager em)
        {
            Entity e = GetOrCreateNetwork(em);
            SkiRunNetwork n = em.GetComponentData<SkiRunNetwork>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        /// <summary>Every run, by number.</summary>
        public static List<(Entity entity, SkiRun run)> Runs(EntityManager em)
        {
            var list = new List<(Entity, SkiRun)>();
            using (EntityQuery query = em.CreateEntityQuery(typeof(SkiRun)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    list.Add((e, em.GetComponentData<SkiRun>(e)));
                }
            }

            list.Sort((a, b) => a.Item2.Number.CompareTo(b.Item2.Number));
            return list;
        }

        /// <summary>A run's points, top first.</summary>
        public static List<float3> Points(EntityManager em, Entity run)
        {
            var list = new List<float3>();
            if (em.HasBuffer<SkiRunPoint>(run))
            {
                foreach (SkiRunPoint p in em.GetBuffer<SkiRunPoint>(run, true)) list.Add(p.Position);
            }

            return list;
        }

        static float Ground(float x, float z) => MapSession.HasMap ? MapSession.GroundHeight(x, z) : 0f;

        /// <summary>Lays a run out over the ground as it is now.</summary>
        public static SkiRuns.Plan Plan(IReadOnlyList<float3> points, bool snowmaking)
        {
            var xz = new List<(float, float)>(points?.Count ?? 0);
            if (points != null)
            {
                foreach (float3 p in points) xz.Add((p.x, p.z));
            }

            return SkiRuns.Lay(xz, Ground, snowmaking);
        }

        /// <summary>Why a run cannot be laid through these points (English, marked for translation), or null; <paramref name="plan"/> is how it would be.</summary>
        public static string Check(EntityManager em, IReadOnlyList<float3> points, bool snowmaking, bool editor, out SkiRuns.Plan plan)
        {
            plan = null;
            if (!editor && !RulesStateAccess.IsUnlocked(em, RopewayEditor.Feature))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            if (points == null || points.Count > SkiRuns.MaxPoints)
            {
                return Translations.Mark("Too many bends for one ski run.");
            }

            plan = Plan(points, snowmaking);
            if (!plan.Ok)
            {
                return plan.Problem;
            }

            if (MapSession.HasMap)
            {
                foreach (float3 p in points)
                {
                    if (!MapSession.Current.Definition.Contains(p.xz))
                    {
                        return Translations.Mark("Outside the map.");
                    }

                    if (MapSession.Current.IsWater(p.xz))
                    {
                        return Translations.Mark("A ski run cannot cross water.");
                    }
                }
            }

            // Its pump house stands at its foot, clear of roads and buildings.
            if (snowmaking)
            {
                Rect2 house = PumpHouse(points[points.Count - 1]);
                if (TransportEditor.OverlapsRoad(em, house) || TransportEditor.OverlapsBuilding(em, house))
                {
                    return Translations.Mark("Something is in the way of the snowmaking pump house.");
                }
            }

            return null;
        }

        /// <summary>A snowmaking pump house's footprint at a run's foot.</summary>
        public static Rect2 PumpHouse(float3 foot) => new Rect2(foot.xz + new float2(0f, -20f), new float2(0f, 1f), new float2(10f, 8f));

        /// <summary>Lays a run; returns it, or Entity.Null with the reason. <paramref name="costCents"/> is what it cost (0 in the editor).</summary>
        public static Entity AddRun(EntityManager em, IReadOnlyList<float3> points, bool snowmaking, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            reason = Check(em, points, snowmaking, editor, out SkiRuns.Plan plan);
            if (reason != null)
            {
                return Entity.Null;
            }

            Entity networkEntity = GetOrCreateNetwork(em);
            SkiRunNetwork network = em.GetComponentData<SkiRunNetwork>(networkEntity);
            int number = math.max(1, network.NextNumber);
            network.NextNumber = number + 1;
            em.SetComponentData(networkEntity, network);

            costCents = editor ? 0 : plan.BuildCents;
            Entity e = em.CreateEntity(typeof(SkiRun));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new SkiRun { Number = number, Snowmaking = snowmaking, Grade = (byte)plan.Grade, LengthMetres = plan.LengthMetres, CostCents = costCents });
            DynamicBuffer<SkiRunPoint> buffer = em.AddBuffer<SkiRunPoint>(e);
            foreach ((float x, float y, float z) p in plan.Points)
            {
                buffer.Add(new SkiRunPoint { Position = new float3(p.x, p.y, p.z) });
            }

            Bump(em);
            return e;
        }

        public static Entity FindRun(EntityManager em, int number)
        {
            foreach ((Entity e, SkiRun run) in Runs(em))
            {
                if (run.Number == number) return e;
            }

            return Entity.Null;
        }

        /// <summary>The run with a point within <paramref name="radius"/> of <paramref name="p"/> (the nearest), or 0.</summary>
        public static int RunNear(EntityManager em, float3 p, float radius)
        {
            int best = 0;
            float bestDistance = radius;
            foreach ((Entity e, SkiRun run) in Runs(em))
            {
                List<float3> points = Points(em, e);
                for (int i = 0; i + 1 < points.Count; i++)
                {
                    float d = DistanceToLeg(p.xz, points[i].xz, points[i + 1].xz);
                    if (d < bestDistance)
                    {
                        bestDistance = d;
                        best = run.Number;
                    }
                }
            }

            return best;
        }

        static float DistanceToLeg(float2 p, float2 a, float2 b)
        {
            float2 ab = b - a;
            float t = math.lengthsq(ab) > 1e-6f ? math.saturate(math.dot(p - a, ab) / math.lengthsq(ab)) : 0f;
            return math.distance(p, a + ab * t);
        }

        /// <summary>Removes a run. Returns whether there was one.</summary>
        public static bool RemoveRun(EntityManager em, int number)
        {
            Entity e = FindRun(em, number);
            if (e == Entity.Null) return false;
            em.DestroyEntity(e);
            Bump(em);
            return true;
        }

        /// <summary>What the city pays a month to groom the runs and keep their snowmaking, cents.</summary>
        public static long MonthlyUpkeepCents(EntityManager em)
        {
            long total = 0;
            foreach ((Entity _, SkiRun run) in Runs(em))
            {
                long metres = (long)math.round(run.LengthMetres);
                total += metres * (SkiRuns.UpkeepCentsPerMetreYear + (run.Snowmaking ? SkiRuns.SnowmakingUpkeepCentsPerMetreYear : 0)) / 12;
            }

            return total;
        }

        /// <summary>The weather now, or null before there is any.</summary>
        static WeatherState? WeatherNowOf(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(WeatherNow));
            return query.TryGetSingleton(out WeatherNow now) && now.State.Visibility > 0f ? now.State : (WeatherState?)null;
        }

        /// <summary>Whether a run with snowmaking has an end within <see cref="SkiRuns.ResortReach"/> of a point.</summary>
        public static bool SnowmakingNear(EntityManager em, float2 at)
        {
            foreach ((Entity e, SkiRun run) in Runs(em))
            {
                if (!run.Snowmaking) continue;
                List<float3> points = Points(em, e);
                if (points.Count > 0 && (math.distance(points[0].xz, at) <= SkiRuns.ResortReach || math.distance(points[points.Count - 1].xz, at) <= SkiRuns.ResortReach))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// The pump houses that make snow now (cold, and a thin base: <see cref="SkiRuns.MakingSnow"/>)
        /// as loads on the power grid at each run's foot, added to the transport's
        /// traction loads (keyed by the run's entity).
        /// </summary>
        public static void AddSnowmakingLoads(EntityManager em, Dictionary<Entity, (float3 at, long watts)> loads)
        {
            WeatherState? weather = WeatherNowOf(em);
            if (weather == null || !SkiRuns.MakingSnow(weather.Value.Temperature, weather.Value.SnowWater))
            {
                return;
            }

            foreach ((Entity e, SkiRun run) in Runs(em))
            {
                if (!run.Snowmaking) continue;
                List<float3> points = Points(em, e);
                if (points.Count == 0) continue;
                loads[e] = (points[points.Count - 1], (long)math.round(run.LengthMetres) * SkiRuns.SnowmakingWattsPerMetre);
            }
        }

        /// <summary>
        /// Counts the tourists' rides on the ski lifts (issue #426) from a
        /// day's visits to their resorts (<see cref="TourismPlan.VisitorsByAttraction"/>):
        /// each lift's riders this month grow by <see cref="SkiRuns.LiftRides"/>.
        /// Called once a day, when the day's tourism is first counted.
        /// </summary>
        public static void CountLiftRiders(EntityManager em, IReadOnlyDictionary<long, int> visitors, IReadOnlyList<Attraction> attractions)
        {
            if (visitors == null || attractions == null) return;
            foreach (Attraction a in attractions)
            {
                if (a.Source != AttractionSource.SkiLift || !visitors.TryGetValue(a.Key, out int n) || n <= 0) continue;
                Entity e = RopewayEditor.FindLine(em, a.Id);
                if (e == Entity.Null) continue;
                CableCarLine line = em.GetComponentData<CableCarLine>(e);
                line.RidersThisMonth += SkiRuns.LiftRides(a.Spec, n);
                em.SetComponentData(e, line);
            }
        }

        /// <summary>
        /// Ski lifts and mountain lines as tourist attractions (issues #426,
        /// #427, #308): each ski lift on a day it runs, drawing with the runs
        /// near its stations and selling its lift pass (or, in summer, a
        /// chairlift for hikers and bikers); each rack railway line climbing 50 m
        /// or more, from its top station, with an excursion ticket.
        /// </summary>
        public static void AddAttractions(EntityManager em, List<Attraction> into)
        {
            WeatherState? weather = WeatherNowOf(em);
            List<(Entity entity, SkiRun run)> runs = Runs(em);
            foreach ((Entity e, CableCarLine line) in RopewayEditor.Lines(em))
            {
                RopewayType type = RopewayCatalog.Type(line.TypeId);
                if (type == null || !type.IsSkiLift) continue;
                var stations = new List<float2>();
                foreach (RopewaySupport s in RopewayEditor.Supports(em, e))
                {
                    if (s.Station) stations.Add(new float2(s.X, s.Z));
                }

                if (stations.Count == 0) continue;
                var lengths = new List<float>();
                bool snowmaking = false;
                foreach ((Entity re, SkiRun run) in runs)
                {
                    List<float3> points = Points(em, re);
                    if (points.Count == 0) continue;
                    bool near = false;
                    foreach (float2 st in stations)
                    {
                        near |= math.distance(points[0].xz, st) <= SkiRuns.ResortReach || math.distance(points[points.Count - 1].xz, st) <= SkiRuns.ResortReach;
                    }

                    if (!near) continue;
                    lengths.Add(run.LengthMetres);
                    snowmaking |= run.Snowmaking;
                }

                bool snow = weather.HasValue && (SkiRuns.Skiable(weather.Value.SnowWater) || (snowmaking && weather.Value.Temperature <= RopewayOperation.MadeSnowMaxTemperature));
                Core.Services.AttractionSpec spec = SkiRuns.Attraction(type, lengths, snow);
                if (spec == null) continue;
                float2 at = stations[0];
                into.Add(new Attraction { Source = AttractionSource.SkiLift, Id = line.Number, Position = new MapPoint((int)math.round(at.x), (int)math.round(at.y)), Spec = spec });
            }

            foreach ((Entity lineEntity, BusLine line) in TransportEditor.Lines(em))
            {
                TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleType.ToString());
                if (type == null || type.Mode != TransitMode.RackRailway || !em.HasBuffer<BusLineStop>(lineEntity)) continue;
                float low = float.MaxValue, high = float.MinValue;
                float2 top = default;
                foreach (BusLineStop stop in em.GetBuffer<BusLineStop>(lineEntity, true))
                {
                    if (!em.Exists(stop.Stop) || !em.HasComponent<TransportFacility>(stop.Stop)) continue;
                    float3 p = em.GetComponentData<TransportFacility>(stop.Stop).Position;
                    low = math.min(low, p.y);
                    if (p.y > high)
                    {
                        high = p.y;
                        top = p.xz;
                    }
                }

                Core.Services.AttractionSpec spec = high > low ? SkiRuns.MountainLine(high - low) : null;
                if (spec == null) continue;
                into.Add(new Attraction { Source = AttractionSource.MountainRailway, Id = line.Number, Position = new MapPoint((int)math.round(top.x), (int)math.round(top.y)), Spec = spec });
            }
        }
    }
}
