using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Builds and changes monorail lines (issue #199): the player picks the
    /// stations and the bends, <see cref="MonorailLayout"/> rounds the bends
    /// and puts the piers under the beam, and the line is kept as built.
    /// Every change bumps <see cref="MonorailNetwork.Version"/>.
    /// </summary>
    public static class MonorailEditor
    {
        /// <summary>The feature a scenario locks monorails with.</summary>
        public const string Feature = Features.TransportPrefix + "monorail";

        /// <summary>A pier's footprint, metres a side.</summary>
        public const float PierFootprint = 3f;

        /// <summary>Metres kept clear of buildings beyond the beams on either side.</summary>
        public const float BeamClearance = 1.5f;

        public static Entity GetOrCreateNetwork(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(MonorailNetwork));
            if (query.TryGetSingletonEntity<MonorailNetwork>(out Entity e))
            {
                return e;
            }

            e = em.CreateEntity(typeof(MonorailNetwork));
            em.SetComponentData(e, new MonorailNetwork { NextNumber = 1 });
            em.SetName(e, "MonorailNetwork");
            return e;
        }

        public static MonorailNetwork GetNetwork(EntityManager em) => em.GetComponentData<MonorailNetwork>(GetOrCreateNetwork(em));

        /// <summary>The version of the monorails; 0 before any exist.</summary>
        public static uint Version(EntityManager em)
        {
            using var query = em.CreateEntityQuery(typeof(MonorailNetwork));
            return query.TryGetSingleton(out MonorailNetwork n) ? n.Version : 0u;
        }

        /// <summary>Marks the lines as changed, for the views (a line's new name).</summary>
        public static void Touch(EntityManager em) => Bump(em);

        static void Bump(EntityManager em)
        {
            Entity e = GetOrCreateNetwork(em);
            MonorailNetwork n = em.GetComponentData<MonorailNetwork>(e);
            n.Version++;
            em.SetComponentData(e, n);
        }

        /// <summary>Every monorail line, by number.</summary>
        public static List<(Entity entity, MonorailLine line)> Lines(EntityManager em)
        {
            var list = new List<(Entity, MonorailLine)>();
            using (var query = em.CreateEntityQuery(typeof(MonorailLine)))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    list.Add((e, em.GetComponentData<MonorailLine>(e)));
                }
            }

            list.Sort((a, b) => a.Item2.Number.CompareTo(b.Item2.Number));
            return list;
        }

        /// <summary>A line's beam: stations, piers and points of curves, in order.</summary>
        public static List<MonorailSupport> Supports(EntityManager em, Entity line)
        {
            var list = new List<MonorailSupport>();
            if (!em.HasBuffer<MonorailBeamPoint>(line))
            {
                return list;
            }

            foreach (MonorailBeamPoint s in em.GetBuffer<MonorailBeamPoint>(line, true))
            {
                list.Add(new MonorailSupport(s.Position.x, s.Position.y, s.Position.z, s.Station, s.Pier));
            }

            return list;
        }

        /// <summary>A line in motion with its trains (none when its type is unknown).</summary>
        public static MonorailRun Run(EntityManager em, Entity e)
        {
            MonorailLine line = em.GetComponentData<MonorailLine>(e);
            return new MonorailRun(MonorailCatalog.Type(line.TypeId), Supports(em, e), line.Trains);
        }

        /// <summary>The ground under the beam: the terrain, or the water over it (0 without a map).</summary>
        public static float Ground(float x, float z)
        {
            if (!MapSession.HasMap)
            {
                return 0f;
            }

            float ground = MapSession.GroundHeight(x, z);
            float water = MapSession.Current.WaterSurfaceAt(new float2(x, z));
            return float.IsNaN(water) ? ground : math.max(ground, water);
        }

        /// <summary>The player's points as waypoints: <paramref name="stations"/>[i] says whether point i is a station (missing: a station).</summary>
        public static List<MonorailWaypoint> Waypoints(IReadOnlyList<float3> points, IReadOnlyList<bool> stations)
        {
            var list = new List<MonorailWaypoint>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                bool station = stations == null || i >= stations.Count || stations[i];
                list.Add(new MonorailWaypoint(points[i].x, points[i].z, station));
            }

            return list;
        }

        /// <summary>Lays out a line through the points on the ground as it is now.</summary>
        public static MonorailLayout Plan(MonorailType type, IReadOnlyList<float3> points, IReadOnlyList<bool> stations) =>
            MonorailLayout.Plan(type, Waypoints(points, stations), Ground);

        /// <summary>A station's footprint: its long side along the beam.</summary>
        public static Rect2 StationFootprint(MonorailType type, IReadOnlyList<MonorailSupport> supports, int i)
        {
            MonorailSupport before = supports[math.max(0, i - 1)], after = supports[math.min(supports.Count - 1, i + 1)];
            float2 d = new float2(after.X - before.X, after.Z - before.Z);
            float2 forward = math.lengthsq(d) > 1e-6f ? math.normalize(d) : new float2(0f, 1f);
            return new Rect2(new float2(supports[i].X, supports[i].Z), forward, new float2(type.StationWidth, type.StationLength) * 0.5f);
        }

        static Rect2 SpanFootprint(MonorailType type, MonorailSupport a, MonorailSupport b)
        {
            float2 pa = new float2(a.X, a.Z), pb = new float2(b.X, b.Z);
            float2 d = pb - pa;
            float length = math.length(d);
            return new Rect2((pa + pb) * 0.5f, length > 1e-4f ? d / length : new float2(0f, 1f),
                new float2(type.BeamGaugeM * 0.5f + 1f + BeamClearance, length * 0.5f));
        }

        // Whether two segments come within the clearance of each other, or cross.
        static bool SegmentsMeet(float2 a, float2 b, float2 c, float2 d, float clearance)
        {
            if (FunicularLines.DistanceToSegment(a, c, d) < clearance || FunicularLines.DistanceToSegment(b, c, d) < clearance ||
                FunicularLines.DistanceToSegment(c, a, b) < clearance || FunicularLines.DistanceToSegment(d, a, b) < clearance)
            {
                return true;
            }

            static float Cross(float2 u, float2 v) => u.x * v.y - u.y * v.x;
            float d1 = Cross(b - a, c - a), d2 = Cross(b - a, d - a), d3 = Cross(d - c, a - c), d4 = Cross(d - c, b - c);
            return ((d1 > 0f && d2 < 0f) || (d1 < 0f && d2 > 0f)) && ((d3 > 0f && d4 < 0f) || (d3 < 0f && d4 > 0f));
        }

        /// <summary>
        /// Why a line cannot be built through these points (English, marked
        /// for translation), or null; <paramref name="layout"/> is how it would
        /// be laid out. The beam may run over roads and its piers stand in them
        /// (as in a median); not over buildings, another monorail, protected
        /// land at a station, or off the map.
        /// </summary>
        public static string Check(EntityManager em, MonorailType type, IReadOnlyList<float3> points, IReadOnlyList<bool> stations, bool editor, out MonorailLayout layout)
        {
            layout = null;
            if (type == null)
            {
                return Translations.Mark("Unknown monorail type.");
            }

            if (!editor && !RulesStateAccess.IsUnlocked(em, Feature))
            {
                return Translations.Mark("Not unlocked yet in this scenario.");
            }

            layout = Plan(type, points, stations);
            if (!layout.Ok)
            {
                return layout.Problem;
            }

            List<MonorailSupport> s = layout.Supports;
            if (MapSession.HasMap)
            {
                TerrainMap map = MapSession.Current;
                foreach (MonorailSupport p in s)
                {
                    if (!map.Definition.Contains(new float2(p.X, p.Z)))
                    {
                        return Translations.Mark("Outside the map.");
                    }
                }

                foreach (MonorailSupport p in s)
                {
                    if (!p.Station)
                    {
                        continue;
                    }

                    string refusal = Core.Terrain.Layers.ProtectedAreas.BuildingRefusal(map, new float2(p.X, p.Z), Core.Terrain.Layers.ProtectedBuilding.Transport, editor);
                    if (refusal != null)
                    {
                        return refusal;
                    }

                    if (map.IsWater(new float2(p.X, p.Z)))
                    {
                        return Translations.Mark("A station cannot stand in water.");
                    }
                }
            }

            // Other monorails' beams and stations.
            foreach ((Entity e, MonorailLine other) in Lines(em))
            {
                MonorailType otherType = MonorailCatalog.Type(other.TypeId);
                if (otherType == null)
                {
                    continue;
                }

                List<MonorailSupport> o = Supports(em, e);
                float clearance = (type.BeamGaugeM + otherType.BeamGaugeM) * 0.5f + 2f;
                for (int i = 1; i < s.Count; i++)
                {
                    for (int j = 1; j < o.Count; j++)
                    {
                        if (SegmentsMeet(new float2(s[i - 1].X, s[i - 1].Z), new float2(s[i].X, s[i].Z), new float2(o[j - 1].X, o[j - 1].Z), new float2(o[j].X, o[j].Z), clearance))
                        {
                            return Translations.Mark("Another monorail is in the way.");
                        }
                    }
                }
            }

            // Buildings under the beam, the stations or the piers (only those near the line are looked at).
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using NativeArray<Building> all = query.ToComponentDataArray<Building>(Allocator.Temp);
            var near = new List<Rect2>();
            float reach = math.max(type.StationLength, type.StationWidth);
            foreach (Building b in all)
            {
                float radius = math.length(b.Plot.HalfSize) + reach;
                for (int i = 1; i < s.Count; i++)
                {
                    if (FunicularLines.DistanceToSegment(b.Plot.Centre, new float2(s[i - 1].X, s[i - 1].Z), new float2(s[i].X, s[i].Z)) <= radius)
                    {
                        near.Add(b.Plot);
                        break;
                    }
                }
            }

            bool Hits(in Rect2 footprint)
            {
                foreach (Rect2 r in near)
                {
                    if (Rect2.Overlap(footprint, r))
                    {
                        return true;
                    }
                }

                return false;
            }

            for (int i = 0; i < s.Count; i++)
            {
                if (s[i].Station && Hits(StationFootprint(type, s, i)))
                {
                    return Translations.Mark("Buildings are in the way of a station.");
                }

                if (s[i].Pier && !s[i].Station && Hits(new Rect2(new float2(s[i].X, s[i].Z), new float2(0f, 1f), new float2(PierFootprint, PierFootprint) * 0.5f)))
                {
                    return Translations.Mark("A pier would stand on a building.");
                }

                if (i > 0 && Hits(SpanFootprint(type, s[i - 1], s[i])))
                {
                    return Translations.Mark("Buildings are in the way of the beam.");
                }
            }

            return HeightRefusal(em, type, s);
        }

        /// <summary>
        /// The top of a train over the running surface, metres: a straddling
        /// car's roof over the beam's top, or for a suspended line the beam
        /// its cars hang from over the rail inside it.
        /// </summary>
        public const float StraddleTrainTop = 4f, SuspendedBeamTop = 1.5f;

        /// <summary>
        /// A station model's platforms over its origin and where they meet the
        /// cars' floors (as <c>MonorailView</c> stands the model), metres, and
        /// how tall a station is with no model.
        /// </summary>
        const float StationModelFloor = 7.5f, StraddleCarFloor = 0.75f, SuspendedCarFloor = 4.5f, StandInStationHeight = 14f;

        /// <summary>
        /// Why a line laid out so may not be built under the height limits
        /// (issue #573), with the wording the service tool gives a building, or
        /// null: each station as a building on its footprint, to its model's
        /// top as the view stands it, and the beam with its trains along the
        /// whole line (every pier is under the beam it carries, so its top is checked with it).
        /// </summary>
        public static string HeightRefusal(EntityManager em, MonorailType type, IReadOnlyList<MonorailSupport> s)
        {
            if (!MapSession.HasMap || MapSession.Current.HeightLimits.IsEmpty || type == null || s == null) return null;
            float stationHeight = OpenSkylines.Simulation.Roads.OverheadStructures.ModelHeight(type.StationAsset, StandInStationHeight);
            var beam = new List<(float x, float z, float top)>(s.Count);
            for (int i = 0; i < s.Count; i++)
            {
                beam.Add((s[i].X, s[i].Z, s[i].Y + (type.Suspended ? SuspendedBeamTop : StraddleTrainTop)));
                if (!s[i].Station)
                {
                    continue;
                }

                float platform = s[i].Y + (type.Suspended ? -SuspendedCarFloor : StraddleCarFloor);
                float top = platform - StationModelFloor + stationHeight;
                float ground = MapSession.GroundHeight(s[i].X, s[i].Z);
                if (OpenSkylines.Simulation.Roads.OverheadStructures.HeightLimitRefusal(MapSession.Current, StationFootprint(type, s, i), ground, math.max(0f, top - ground)) is string station)
                {
                    return station;
                }
            }

            return OpenSkylines.Simulation.Roads.OverheadStructures.LineHeightRefusal(beam, type.BeamGaugeM * 0.5f + 1.5f);
        }

        /// <summary>
        /// Builds a monorail line through points (in order; <paramref name="stations"/>
        /// says which are stations, the rest are bends) with a number of trains
        /// (0 for the default for its length); returns it, or Entity.Null with the
        /// reason. <paramref name="costCents"/> is what it cost (0 in the scenario editor).
        /// </summary>
        public static Entity AddLine(EntityManager em, string typeId, IReadOnlyList<float3> points, IReadOnlyList<bool> stations, int trains, bool editor, out string reason, out long costCents)
        {
            costCents = 0;
            MonorailType type = MonorailCatalog.Type(typeId);
            reason = Check(em, type, points, stations, editor, out MonorailLayout layout);
            if (reason != null)
            {
                return Entity.Null;
            }

            Entity networkEntity = GetOrCreateNetwork(em);
            MonorailNetwork network = em.GetComponentData<MonorailNetwork>(networkEntity);
            int number = math.max(1, network.NextNumber);
            network.NextNumber = number + 1;
            em.SetComponentData(networkEntity, network);

            int count = TrainsFor(type, layout.SectionMetres, trains);
            costCents = editor ? 0 : layout.BuildCents(type, count);
            Entity e = em.CreateEntity(typeof(MonorailLine));
            PersistentIds.Assign(em, e);
            em.SetComponentData(e, new MonorailLine { Number = number, Type = new FixedString32Bytes(type.Id), Trains = count, CostCents = costCents });
            DynamicBuffer<MonorailBeamPoint> beam = em.AddBuffer<MonorailBeamPoint>(e);
            foreach (MonorailSupport s in layout.Supports)
            {
                beam.Add(new MonorailBeamPoint { Position = new float3(s.X, s.Y, s.Z), Station = s.Station, Pier = s.Pier });
            }

            Bump(em);
            return e;
        }

        /// <summary>The trains a line of these sections runs when asked for <paramref name="trains"/> (0 or less: the default).</summary>
        public static int TrainsFor(MonorailType type, IReadOnlyList<float> sectionMetres, int trains) =>
            Monorails.ClampTrains(type, Monorails.CycleSeconds(type, sectionMetres), trains);

        public static Entity FindLine(EntityManager em, int number)
        {
            foreach ((Entity e, MonorailLine line) in Lines(em))
            {
                if (line.Number == number)
                {
                    return e;
                }
            }

            return Entity.Null;
        }

        /// <summary>The line with a point of its beam within <paramref name="radius"/> of a point (the nearest), or 0.</summary>
        public static int LineNear(EntityManager em, float3 p, float radius)
        {
            int best = 0;
            float bestDistance = radius;
            foreach ((Entity e, MonorailLine line) in Lines(em))
            {
                List<MonorailSupport> s = Supports(em, e);
                for (int i = 1; i < s.Count; i++)
                {
                    float d = FunicularLines.DistanceToSegment(p.xz, new float2(s[i - 1].X, s[i - 1].Z), new float2(s[i].X, s[i].Z));
                    if (d < bestDistance)
                    {
                        bestDistance = d;
                        best = line.Number;
                    }
                }
            }

            return best;
        }

        /// <summary>Takes a line down. Returns whether there was one.</summary>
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

            MonorailLine line = em.GetComponentData<MonorailLine>(e);
            line.Colour = colour & 0xFFFFFF;
            em.SetComponentData(e, line);
            Bump(em);
            return true;
        }

        /// <summary>
        /// Sets how many trains a line runs (kept between one and what the
        /// signalling allows). Returns the trains it now has, or 0 when there
        /// is no such line; <paramref name="bought"/> is how many new ones that
        /// took (trains taken off are kept nowhere: nothing comes back).
        /// </summary>
        public static int SetTrains(EntityManager em, int number, int trains, out int bought)
        {
            bought = 0;
            Entity e = FindLine(em, number);
            if (e == Entity.Null)
            {
                return 0;
            }

            MonorailLine line = em.GetComponentData<MonorailLine>(e);
            MonorailType type = MonorailCatalog.Type(line.TypeId);
            int count = math.max(1, TrainsFor(type, MonorailLayout.Of(Supports(em, e)).SectionMetres, math.max(1, trains)));
            bought = math.max(0, count - line.Trains);
            line.Trains = count;
            em.SetComponentData(e, line);
            Bump(em);
            return count;
        }

        /// <summary>What the city pays a month to keep every monorail (the beam and the stations), cents.</summary>
        public static long MonthlyUpkeepCents(EntityManager em)
        {
            long total = 0;
            foreach ((Entity e, MonorailLine line) in Lines(em))
            {
                MonorailType type = MonorailCatalog.Type(line.TypeId);
                if (type == null)
                {
                    continue;
                }

                total += MonorailLayout.Of(Supports(em, e)).UpkeepYearCents(type) / 12;
            }

            return total;
        }
    }
}
