using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The plugin API's queries about places and lists (issue #587, API
    /// level 2, docs/PLUGINS.md "Queries about places"): what is at a
    /// point, a building's details, the buildings or households around a
    /// point, the districts and their figures, the transit lines. They read
    /// only simulation state, return records nearest first then by
    /// persistent id (<see cref="PluginPlaceRules"/>), so the same tick
    /// answers the same on every machine, and charge what they look at to
    /// the asking entry's instruction budget
    /// (<see cref="PluginPlaceRules.CostPerScanned"/>, <see cref="PluginPlaceRules.CostPerRecord"/>),
    /// so a plugin that asks too much is stopped like one that loops.
    /// Without a running game they answer nothing (nil or empty lists).
    /// </summary>
    public static class PluginPlaceQueries
    {
        /// <summary>The names, for <see cref="ScriptQueries"/> and the docs.</summary>
        public static readonly string[] Names = { "at", "building", "buildings", "districts", "district", "households", "lines" };

        /// <summary>Adds the queries to <see cref="ScriptQueries"/>. Called once by its static constructor.</summary>
        internal static void RegisterAll(Action<string, Func<ScriptQuery, object>> register)
        {
            register("at", At);
            register("building", BuildingQuery);
            register("buildings", Buildings);
            register("districts", Districts);
            register("district", District);
            register("households", Households);
            register("lines", Lines);
        }

        static void Charge(ScriptQuery q, long scanned, long returned) =>
            q.Sandbox.ChargeInstructions(scanned * PluginPlaceRules.CostPerScanned + returned * PluginPlaceRules.CostPerRecord);

        static double Coordinate(ScriptQuery q, string key)
        {
            double v = q.Args.Number(key);
            if (Math.Abs(v) > 1e7) throw new ArgumentException($"'{key}' is far outside any map");
            return v;
        }

        /// <summary>
        /// The buildings and households of one tick, in grids (#587,
        /// <see cref="PlaceGrid"/>), with each district's figures: built the
        /// first time a query asks in a tick and kept until the tick, or the
        /// number of buildings or households, changes. Building it is not
        /// charged to anyone (whoever asks first, a panel on one machine or a
        /// hook on all, would pay it), so what a query is charged depends only
        /// on what it looks at: the same on every machine.
        /// </summary>
        sealed class PlaceIndex
        {
            public World World;
            public ulong Tick;
            public int BuildingCount, HouseholdCount;
            public readonly PlaceGrid Buildings = new PlaceGrid();
            public readonly PlaceGrid Households = new PlaceGrid();

            /// <summary>By district (0 for none): buildings, homes, jobs, households, people.</summary>
            public readonly Dictionary<byte, double[]> Districts = new Dictionary<byte, double[]>();

            public double[] Figures(byte district)
            {
                if (!Districts.TryGetValue(district, out double[] f)) Districts[district] = f = new double[5];
                return f;
            }
        }

        static PlaceIndex s_Index;

        static PlaceIndex IndexOf(EntityManager em)
        {
            using EntityQuery bq = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using EntityQuery hq = em.CreateEntityQuery(ComponentType.ReadOnly<Household>());
            using EntityQuery cq = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            ulong tick = cq.TryGetSingleton(out SimClock clock) ? clock.Tick : 0;
            int buildings = bq.CalculateEntityCount(), households = hq.CalculateEntityCount();
            PlaceIndex index = s_Index;
            if (index != null && index.World == em.World && index.Tick == tick && index.BuildingCount == buildings && index.HouseholdCount == households)
            {
                return index;
            }

            index = new PlaceIndex { World = em.World, Tick = tick, BuildingCount = buildings, HouseholdCount = households };
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            using (NativeArray<Entity> entities = bq.ToEntityArray(Allocator.Temp))
            using (NativeArray<Building> data = bq.ToComponentDataArray<Building>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    ulong id = PersistentIds.Of(em, entities[i]);
                    if (id == 0) continue;
                    Building b = data[i];
                    PlaceRecord r = Record(em, id, entities[i], b);
                    r.Tag = b;
                    index.Buildings.Add(r, math.length(b.Footprint.HalfSize));
                    double[] f = index.Figures(map != null ? DistrictLayer.At(map, b.Footprint.Centre) : (byte)0);
                    f[0]++;
                    f[1] += b.Homes;
                    f[2] += b.Jobs;
                }
            }

            using (NativeArray<Entity> hs = hq.ToEntityArray(Allocator.Temp))
            using (NativeArray<Household> hd = hq.ToComponentDataArray<Household>(Allocator.Temp))
            {
                for (int i = 0; i < hs.Length; i++)
                {
                    Household h = hd[i];
                    if (h.HomeId < 0) continue;
                    double people = em.HasBuffer<Person>(hs[i]) ? em.GetBuffer<Person>(hs[i], true).Length : 0;
                    var r = new PlaceRecord { Id = h.Id, X = h.HomePosition.x, Z = h.HomePosition.z };
                    r.Fields["people"] = people;
                    r.Fields["building"] = (double)PersistentIds.Of(em, h.HomeBuilding);
                    r.Fields["kind"] = PluginEventSourcesWords.Snake(h.Kind.ToString());
                    index.Households.Add(r);
                    double[] f = index.Figures(map != null ? DistrictLayer.At(map, h.HomePosition.xz) : (byte)0);
                    f[3]++;
                    f[4] += people;
                }
            }

            s_Index = index;
            return index;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Index = null;

        static PlaceRecord Record(EntityManager em, ulong id, Entity e, in Building b)
        {
            var r = new PlaceRecord { Id = id, X = b.Footprint.Centre.x, Z = b.Footprint.Centre.y };
            r.Fields["zone"] = ZoneCatalog.FromValue(b.Zone)?.Id ?? string.Empty;
            r.Fields["floors"] = (double)b.Floors;
            r.Fields["homes"] = (double)b.Homes;
            r.Fields["jobs"] = (double)b.Jobs;
            r.Fields["width"] = (double)(b.Footprint.HalfSize.x * 2f);
            r.Fields["depth"] = (double)(b.Footprint.HalfSize.y * 2f);
            r.Fields["ground"] = (double)b.GroundLevel;
            r.Fields["under_construction"] = em.HasComponent<UnderConstruction>(e);
            r.Fields["coming_down"] = em.HasComponent<UnderDemolition>(e);
            r.Fields["district"] = MapSession.HasMap ? (double)DistrictLayer.At(MapSession.Current, b.Footprint.Centre) : 0d;
            return r;
        }

        static bool Covers(in Building b, float2 p)
        {
            float2 local = p - b.Footprint.Centre;
            float2 f = math.normalizesafe(b.Footprint.Forward, new float2(0, 1));
            float2 right = new float2(f.y, -f.x);
            return math.abs(math.dot(local, f)) <= b.Footprint.HalfSize.y && math.abs(math.dot(local, right)) <= b.Footprint.HalfSize.x;
        }

        /// <summary><c>at { x, z }</c>: the ground there: height, zone, district and the building standing on it, if any.</summary>
        static object At(ScriptQuery q)
        {
            double x = Coordinate(q, "x"), z = Coordinate(q, "z");
            if (!MapSession.HasMap) return null;
            TerrainMap map = MapSession.Current;
            var p = new float2((float)x, (float)z);
            byte district = DistrictLayer.At(map, p);
            var result = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["x"] = x,
                ["z"] = z,
                ["height"] = (double)map.HeightAt(p),
                ["zone"] = ZoningMap.ZoneAt(map, p)?.Id ?? string.Empty,
                ["district"] = (double)district,
                ["district_name"] = map.Districts?.Find(district)?.Name ?? string.Empty,
            };

            if (ScriptWorld.TryWorld(out EntityManager em))
            {
                // Only the buildings listed in the point's cell: those whose reach covers it.
                List<PlaceRecord> candidates = IndexOf(em).Buildings.Candidates(x, z, 0);
                Charge(q, candidates.Count, 1);
                foreach (PlaceRecord r in candidates)
                {
                    // Sorted by id: the first that covers the point is the smallest id, as a full scan finds.
                    if (r.Tag is Building b && Covers(b, p))
                    {
                        result["building"] = (double)r.Id;
                        break;
                    }
                }
            }

            return result;
        }

        /// <summary><c>building { id }</c>: one building's details, or nil when there is none with that id.</summary>
        static object BuildingQuery(ScriptQuery q)
        {
            long id = q.Args.Integer("id");
            if (id <= 0 || !ScriptWorld.TryWorld(out EntityManager em)) return null;
            PlaceRecord r = IndexOf(em).Buildings.Find((ulong)id);
            Charge(q, 1, r == null ? 0 : 1);
            if (r == null || !(r.Tag is Building b)) return null;
            Dictionary<string, object> data = PluginPlaceRules.ToData(r);
            data["housing_area"] = (double)b.HousingArea;
            data["shops_area"] = (double)b.ShopsArea;
            data["offices_area"] = (double)b.OfficesArea;
            data["industry_area"] = (double)b.IndustryArea;
            data["farming_area"] = (double)b.FarmingArea;
            data["basement_levels"] = (double)b.BasementLevels;
            data["parking"] = (double)(b.ParkingSurface + b.ParkingUnderground);
            return data;
        }

        static (double x, double z, double radius, int limit) Circle(ScriptQuery q, string name)
        {
            double x = Coordinate(q, "x"), z = Coordinate(q, "z");
            double radius = PluginPlaceRules.Radius(q.Args.Number("radius"), name);
            int limit = q.Args.Has("limit") ? PluginPlaceRules.Limit(q.Args.Integer("limit"), name) : PluginPlaceRules.DefaultLimit;
            return (x, z, radius, limit);
        }

        /// <summary><c>buildings { x, z, radius, limit, zone }</c>: the buildings around a point, nearest first.</summary>
        static object Buildings(ScriptQuery q)
        {
            (double x, double z, double radius, int limit) = Circle(q, "buildings");
            string zone = q.Args.Has("zone") ? q.Args.String("zone") : null;
            var result = new List<object>();
            if (!ScriptWorld.TryWorld(out EntityManager em)) return result;
            List<PlaceRecord> candidates = IndexOf(em).Buildings.Candidates(x, z, radius);
            if (zone != null) candidates = candidates.Where(r => (r.Fields["zone"] as string) == zone).ToList();
            List<PlaceRecord> near = PluginPlaceRules.Nearest(candidates, x, z, radius, limit);
            Charge(q, candidates.Count, near.Count);
            foreach (PlaceRecord r in near) result.Add(PluginPlaceRules.ToData(r));
            return result;
        }

        /// <summary><c>districts</c>: every district, by id: <c>{ id, name }</c>.</summary>
        static object Districts(ScriptQuery q)
        {
            var result = new List<object>();
            DistrictSet set = MapSession.HasMap ? MapSession.Current.Districts : null;
            if (set == null) return result;
            foreach (Core.Districts.District d in set.All.OrderBy(x => x.Id))
            {
                result.Add(new Dictionary<string, object>(StringComparer.Ordinal) { ["id"] = (double)d.Id, ["name"] = d.Name ?? string.Empty });
            }

            Charge(q, 0, result.Count);
            return result;
        }

        /// <summary>
        /// <c>district { id }</c>: a district's figures (0 for the land in no
        /// district): <c>{ id, name, buildings, homes, jobs, households, people }</c>.
        /// Charged as if it had looked at the district's own buildings and households.
        /// </summary>
        static object District(ScriptQuery q)
        {
            int id = q.Args.Integer("id", 0, 255);
            if (!MapSession.HasMap) return null;
            TerrainMap map = MapSession.Current;
            if (id != 0 && map.Districts?.Find((byte)id) == null) return null;
            var f = new double[5];
            if (ScriptWorld.TryWorld(out EntityManager em) && IndexOf(em).Districts.TryGetValue((byte)id, out double[] found)) f = found;
            Charge(q, (long)(f[0] + f[3]), 1);
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["id"] = (double)id,
                ["name"] = id == 0 ? string.Empty : map.Districts.Find((byte)id)?.Name ?? string.Empty,
                ["buildings"] = f[0],
                ["homes"] = f[1],
                ["jobs"] = f[2],
                ["households"] = f[3],
                ["people"] = f[4],
            };
        }

        /// <summary><c>households { x, z, radius, limit }</c>: the households living around a point, nearest first: <c>{ id, x, z, people, building, kind }</c>.</summary>
        static object Households(ScriptQuery q)
        {
            (double x, double z, double radius, int limit) = Circle(q, "households");
            var result = new List<object>();
            if (!ScriptWorld.TryWorld(out EntityManager em)) return result;
            List<PlaceRecord> near = IndexOf(em).Households.Nearest(x, z, radius, limit, out int scanned);
            Charge(q, scanned, near.Count);
            foreach (PlaceRecord r in near) result.Add(PluginPlaceRules.ToData(r));
            return result;
        }

        /// <summary><c>lines</c>: every public transport line, by number: <c>{ number, mode, vehicle_type, vehicles, stops }</c>.</summary>
        static object Lines(ScriptQuery q)
        {
            var result = new List<object>();
            if (!ScriptWorld.TryWorld(out EntityManager em)) return result;
            using EntityQuery lq = em.CreateEntityQuery(ComponentType.ReadOnly<BusLine>());
            using NativeArray<Entity> ls = lq.ToEntityArray(Allocator.Temp);
            using NativeArray<BusLine> ld = lq.ToComponentDataArray<BusLine>(Allocator.Temp);
            var lines = new List<(int number, Dictionary<string, object> data)>();
            for (int i = 0; i < ls.Length; i++)
            {
                BusLine line = ld[i];
                string type = line.VehicleType.ToString();
                TransitVehicleType vehicle = TransitVehicleCatalog.Type(type) ?? TransitVehicleCatalog.DefaultFor(TransitMode.Bus);
                lines.Add((line.Number, new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["number"] = (double)line.Number,
                    ["mode"] = PluginEventSourcesWords.Snake(vehicle?.Mode.ToString() ?? "Bus"),
                    ["vehicle_type"] = vehicle?.Id ?? type,
                    ["vehicles"] = (double)line.Buses,
                    ["stops"] = em.HasBuffer<BusLineStop>(ls[i]) ? (double)em.GetBuffer<BusLineStop>(ls[i], true).Length : 0d,
                }));
            }

            lines.Sort((a, b) => a.number.CompareTo(b.number));
            Charge(q, ls.Length, lines.Count);
            foreach ((int _, Dictionary<string, object> data) in lines) result.Add(data);
            return result;
        }
    }

    /// <summary>The event bus's snake_case words (<see cref="Core.Modding.PluginEventSources.SnakeCase"/>), for query fields too.</summary>
    static class PluginEventSourcesWords
    {
        public static string Snake(string word) => Core.Modding.PluginEventSources.SnakeCase(word);
    }
}
