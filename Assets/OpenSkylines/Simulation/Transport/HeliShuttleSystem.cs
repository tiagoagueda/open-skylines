using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Assets;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Passenger helicopter shuttles (issue #425, docs/TRANSIT.md "Passenger
    /// helicopters"), once per movement-clock tick: the pads are every placed
    /// asset with a passenger <c>[helipad]</c> (core.europe-airports' heliport, an
    /// office tower's roof) and every airport (its terminal, the external air
    /// link: helicopters bring its passengers in and out of town, planes take
    /// them beyond the map); the lines (<see cref="HeliLineSet"/>) fly their day
    /// each calendar day, and their fares and costs go to the budget. Lines are
    /// opened and closed by <c>AddHeliLineCommand</c> and <c>RemoveHeliLineCommand</c>
    /// (the <c>heli</c> console command). Saved by <see cref="HeliShuttleSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class HeliShuttleSystem : SystemBase
    {
        public const string FareIncomeLine = "fee:helicopter_fares";
        public const string CostLine = "transport:helicopters";

        /// <summary>An airport's passengers a day when it does not say (a regional airport).</summary>
        public const int DefaultAirportPassengersPerDay = 5_000;

        readonly List<AirportSite> m_Airports = new List<AirportSite>();

        public HeliLineSet Lines { get; } = new HeliLineSet();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SyncHeightLimits();
            if (Lines.Count == 0)
            {
                m_LastPads.Clear();
                return;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            int residents = SystemAPI.TryGetSingleton(out PopulationStats pop) ? pop.Residents : 0;
            Dictionary<long, HeliPad> pads = Pads(EntityManager, out int airportPassengers);
            m_LastPads = pads;
            TrafficTravelTimes driving = World.GetExistingSystemManaged<TrafficSystem>()?.TravelTimes;
            // The town as the helicopters see it (#425), built afresh once on a day the lines fly (never kept, so a loaded game plans the same).
            HeliAirspace space = null;
            bool built = false;
            Lines.Update(clock.CalendarMs, id => pads.TryGetValue(id, out HeliPad p) ? p : (HeliPad?)null,
                (a, b) =>
                {
                    int s = driving?.DriveSeconds(new MapPoint((int)math.round(a.X), (int)math.round(a.Z)), new MapPoint((int)math.round(b.X), (int)math.round(b.Z))) ?? 0;
                    return s > 0 ? s / 60f : (float)(HeliShuttles.Km(a, b) * 1.3 / 30.0 * 60.0);
                },
                residents, airportPassengers, id => TransportContent.Current.Helicopters.Find(id),
                (a, b) =>
                {
                    if (!built)
                    {
                        space = BuildAirspace(EntityManager);
                        built = true;
                    }

                    return HeliCorridors.Plan(space, a, b, TransitRules.Current.Helicopters);
                });
            Lines.TakeMoney(out long income, out long cost);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            budget?.Receive(FareIncomeLine, income);
            budget?.Pay(CostLine, cost);
        }

        Dictionary<long, HeliPad> m_LastPads = new Dictionary<long, HeliPad>();
        uint m_LimitsVersion = uint.MaxValue;
        Core.Terrain.TerrainMap m_LimitsMap;
        readonly HashSet<ulong> m_Limited = new HashSet<ulong>();

        /// <summary>Height-limit ids of pads start here, above any airport's number.</summary>
        public const ulong HeightLimitIdBase = 1UL << 40;

        /// <summary>
        /// Every placed passenger helipad's approach and departure surfaces in the map's
        /// height limits (issue #425, <see cref="Core.Terrain.Layers.AerodromeClass.Heliport"/>),
        /// at its height over the ground and along its heading; lifted when the pad goes.
        /// Followed whenever placed assets change, and on a new map.
        /// </summary>
        void SyncHeightLimits()
        {
            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
            if (map == null) return;
            uint version = PlacedAssets.Version(EntityManager);
            if (ReferenceEquals(map, m_LimitsMap) && version == m_LimitsVersion) return;
            if (!ReferenceEquals(map, m_LimitsMap)) m_Limited.Clear();
            m_LimitsMap = map;
            m_LimitsVersion = version;
            Core.Terrain.Layers.HeightLimitSet limits = map.HeightLimits;
            var now = new HashSet<ulong>();
            AssetCatalog catalog = AssetCatalog.Current;
            if (catalog != null)
            {
                foreach (PlacedAsset a in PlacedAssets.All(EntityManager))
                {
                    HelipadSpec h = catalog.Find(a.AssetKey)?.Definition?.Helipad;
                    if (h == null || !h.Passengers) continue;
                    ulong id = HeightLimitIdBase + (ulong)(uint)a.Id;
                    (float x0, float z0, float x1, float z1) = HeliShuttles.PadLine(a.Position.x, a.Position.y, a.Yaw + (float)h.ApproachHeading);
                    float ground = Core.Terrain.MapSession.GroundHeight(a.Position.x, a.Position.y);
                    limits.SetAirport(id, Core.Terrain.Layers.AerodromeClass.Heliport, ground + (float)h.HeightM, new[] { (x0, z0, x1, z1) });
                    now.Add(id);
                }
            }

            foreach (ulong gone in m_Limited)
            {
                if (!now.Contains(gone)) limits.RemoveAirport(gone);
            }

            m_Limited.Clear();
            m_Limited.UnionWith(now);
        }

        /// <summary>
        /// The town as passenger helicopters see it (issue #425, <see cref="HeliAirspace"/>):
        /// every building's floor area and height in its cell, marked dense under the rules
        /// (<see cref="HelicopterRules.DenseFloorAreaRatio"/>), and the corridors over it, the
        /// water and the main roads (arterials, trunk roads, motorways). Null without a map.
        /// Built from the saved state only, so every machine and a loaded game get the same.
        /// </summary>
        public static HeliAirspace BuildAirspace(EntityManager em)
        {
            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
            if (map == null) return null;
            float2 min = map.Definition.Min, max = map.Definition.Max;
            var space = new HeliAirspace(min.x, min.y, max.x, max.y);
            using (EntityQuery buildings = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Zoning.Building>()))
            {
                using Unity.Collections.NativeArray<Core.Zoning.Building> all = buildings.ToComponentDataArray<Core.Zoning.Building>(Unity.Collections.Allocator.Temp);
                foreach (Core.Zoning.Building b in all) space.AddBuilding(b.Footprint.Centre.x, b.Footprint.Centre.y, b.FloorArea, b.Height);
            }

            using (EntityQuery roads = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Roads.RoadSegment>(), ComponentType.ReadOnly<Core.Roads.RoadCrossSectionInfo>()))
            {
                using Unity.Collections.NativeArray<Core.Roads.RoadSegment> segments = roads.ToComponentDataArray<Core.Roads.RoadSegment>(Unity.Collections.Allocator.Temp);
                using Unity.Collections.NativeArray<Core.Roads.RoadCrossSectionInfo> kinds = roads.ToComponentDataArray<Core.Roads.RoadCrossSectionInfo>(Unity.Collections.Allocator.Temp);
                for (int i = 0; i < segments.Length; i++)
                {
                    Core.Roads.Lanes.RoadClass c = kinds[i].Class;
                    if (c != Core.Roads.Lanes.RoadClass.Arterial && c != Core.Roads.Lanes.RoadClass.Trunk && c != Core.Roads.Lanes.RoadClass.Motorway) continue;
                    Core.Roads.Bezier3 curve = segments[i].Curve;
                    int steps = math.max(1, (int)math.ceil(segments[i].Length / HeliAirspace.CellMetres));
                    for (int s = 0; s < steps; s++)
                    {
                        float3 p0 = curve.Position(s / (float)steps), p1 = curve.Position((s + 1) / (float)steps);
                        space.AddCorridorLine(p0.x, p0.z, p1.x, p1.z);
                    }
                }
            }

            // Water under a cell's middle: rivers, estuaries, lakes and the sea.
            for (int cz = 0; cz < space.Height; cz++)
            {
                for (int cx = 0; cx < space.Width; cx++)
                {
                    (float x, float z) = space.Centre(cx, cz);
                    if (map.IsWater(new float2(x, z))) space.AddCorridor(x, z);
                }
            }

            // And the corridors the player drew.
            Of(em.World)?.Lines.Corridors.AddTo(space);
            space.Finish(TransitRules.Current.Helicopters.DenseFloorAreaRatio);
            return space;
        }

        /// <summary>The way a line would fly between two pads over the town as it is now (issue #425), for the line tool and the command.</summary>
        public static HeliRoute Route(EntityManager em, in HeliPad from, in HeliPad to) => HeliCorridors.Plan(BuildAirspace(em), from, to, TransitRules.Current.Helicopters);

        /// <summary>The pad nearest a point within <paramref name="withinMetres"/>, for the line tool; false when none.</summary>
        public bool NearestPad(EntityManager em, float x, float z, float withinMetres, out HeliPad pad)
        {
            pad = default;
            bool found = false;
            float best = withinMetres * withinMetres;
            foreach (HeliPad p in Pads(em, out _).Values)
            {
                float dx = p.X - x, dz = p.Z - z, d = dx * dx + dz * dz;
                if (d <= best && (!found || d < best || (d == best && p.Id < pad.Id)))
                {
                    best = d;
                    pad = p;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>
        /// The pads' take-offs and landings for the noise layer (issue #425): each flying
        /// line's movements a day at both its pads, at its craft's noise
        /// (<see cref="HeliShuttles.PadNoise"/>), and its flights along the way between
        /// them at their cruise height (<see cref="HeliCorridors.PathNoise"/>). Nothing without the system or lines.
        /// </summary>
        public static void NoiseLines(World world, List<Core.Traffic.NoiseLine> into)
        {
            HeliShuttleSystem system = Of(world);
            if (system == null || into == null) return;
            foreach (HeliLine l in system.Lines.Lines)
            {
                if (!l.Flying || l.Stats.LastDay.Movements <= 0) continue;
                HelicopterServiceType type = TransportContent.Current.Helicopters.Find(l.TypeId);
                float db = type?.NoiseDb ?? 85f;
                foreach (long padId in new[] { l.FromPad, l.ToPad })
                {
                    if (!system.m_LastPads.TryGetValue(padId, out HeliPad p)) continue;
                    float ground = Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.GroundHeight(p.X, p.Z) : 0f;
                    into.Add(HeliShuttles.PadNoise(p.X, ground + p.HeightM, p.Z, l.Stats.LastDay.Movements / 2, db));
                }

                // And under the way between them (#425): every flight passing at its cruise height.
                if (l.Route != null && l.Route.Ok)
                {
                    into.AddRange(HeliCorridors.PathNoise(l.Route, l.Stats.LastDay.Departures, db, type?.CruiseSpeedMs ?? 60f,
                        (x, z) => Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.GroundHeight(x, z) : 0f));
                }
            }
        }

        /// <summary>The id an airport's pad goes by: below 0, from where its terminal stands (placed assets' ids are above 0).</summary>
        public static long AirportPadId(MapPoint at) => -1 - CargoPort.KeyOf(at);

        /// <summary>
        /// The pads passenger helicopters may use now, by id: placed assets whose model has a
        /// passenger helipad (at its height), and the airports; <paramref name="airportPassengers"/>
        /// is what the airports handle a day together.
        /// </summary>
        public Dictionary<long, HeliPad> Pads(EntityManager em, out int airportPassengers)
        {
            var pads = new Dictionary<long, HeliPad>();
            AssetCatalog catalog = AssetCatalog.Current;
            if (catalog != null)
            {
                foreach (PlacedAsset a in PlacedAssets.All(em))
                {
                    HelipadSpec h = catalog.Find(a.AssetKey)?.Definition?.Helipad;
                    if (h == null) continue;
                    pads[a.Id] = new HeliPad { Id = a.Id, X = a.Position.x, Z = a.Position.y, HeightM = (float)h.HeightM, Passengers = h.Passengers };
                }
            }

            airportPassengers = 0;
            m_Airports.Clear();
            PortSession.Sites.GetAirports(m_Airports);
            foreach (AirportSite s in m_Airports)
            {
                long id = AirportPadId(s.Position);
                pads[id] = new HeliPad { Id = id, X = s.Position.X, Z = s.Position.Z, Airport = true, Passengers = true };
                airportPassengers += s.TerminalPassengersPerDay > 0 ? s.TerminalPassengersPerDay : DefaultAirportPassengersPerDay;
            }

            return pads;
        }

        public static HeliShuttleSystem Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<HeliShuttleSystem>();
    }

    /// <summary>Helicopter shuttle lines in saved games (<see cref="HeliLineSet.Write"/>). A save without it had none.</summary>
    [SaveSection]
    public sealed class HeliShuttleSaveSection : SaveSection
    {
        public override string Id => "transport.helicopters";
        public override int Version => HeliLineSet.SaveVersion;
        public override int Order => 542;

        public override void Write(SaveWriter w)
        {
            HeliShuttleSystem system = HeliShuttleSystem.Of(w.EntityManager.World);
            w.Out.Write(system != null);
            system?.Lines.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            HeliShuttleSystem system = HeliShuttleSystem.Of(r.EntityManager.World);
            if (!r.In.ReadBoolean())
            {
                system?.Lines.Clear();
                return;
            }

            (system?.Lines ?? new HeliLineSet()).Read(r.In, r.Version);
        }

        public override void ReadMissing(SaveReader r) => HeliShuttleSystem.Of(r.EntityManager.World)?.Lines.Clear();
    }
}
