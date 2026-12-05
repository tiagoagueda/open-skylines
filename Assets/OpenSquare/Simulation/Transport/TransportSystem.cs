using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Transit;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Zoning;
using OpenSquare.Simulation.Traffic;
using OpenSquare.Simulation.Utilities;
using OpenSquare.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Transport
{
    /// <summary>
    /// Car parks, depots, stops and bus lines in motion. Runs after the
    /// traffic step each movement-clock tick: rebuilds the parking supply and
    /// the bus runs when the traffic network or the facilities change, parks
    /// the cars and moves on the buses whose trips ended in the step, and
    /// keeps the municipality's monthly running cost of what it owns in the
    /// budget. Everything it does follows the traffic's own order, so it
    /// replays the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TrafficSystem))]
    public sealed partial class TransportSystem : SystemBase
    {
        TrafficSim m_Sim;
        uint m_Version = uint.MaxValue;
        uint m_BuildingsVersion = uint.MaxValue;
        TransportRules m_Rules;
        MunicipalBudget m_Budget;
        long m_Upkeep = -1;
        IReadOnlyList<TransitVehicleType> m_Types;

        public ParkingTraffic Parking { get; } = new ParkingTraffic();
        public BusService Buses { get; } = new BusService();

        /// <summary>Every operator's transit vehicles (saved with <see cref="TransportSaveSection"/>); see docs/TRANSIT.md "Fleet".</summary>
        public TransitFleet Fleet { get; } = new TransitFleet();

        /// <summary>The next reconcile gives lines their vehicles free: a game saved before fleets, whose vehicles are handed over.</summary>
        bool m_HandOver;

        /// <summary>The fleet changed so that a line runs a different number of vehicles: rebuild the runs on the next update.</summary>
        bool m_FleetDirty;

        /// <summary>A saved fleet was just read: the reconcile that rebuilds the loaded lines gives out what there is and buys nothing.</summary>
        bool m_JustLoaded;

        readonly List<FleetDemand> m_Demands = new List<FleetDemand>();
        readonly List<(int vehicle, long metres)> m_Odometer = new List<(int, long)>();
        readonly List<FleetEvent> m_FleetEvents = new List<FleetEvent>();

        /// <summary>Budget lines: vehicles bought, sold, and repaired after breakdowns.</summary>
        public const string VehiclePurchaseLine = "transit:vehicles";
        public const string VehicleSalesLine = "transit:vehicle_sales";
        public const string VehicleRepairLine = "transit:repairs";

        /// <summary>Below this share of the transport department's costs paid, vehicles are not maintained and wear three times as fast.</summary>
        public const int MaintainedBp = 9_000;

        /// <summary>Budget line of the running costs.</summary>
        public const string UpkeepId = "transport.facilities";

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            ulong tick = SystemAPI.GetSingleton<SimClock>().Tick;
            TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
            TrafficSim sim = TrafficSystem.Of(World);
            uint version = TransportEditor.Version(EntityManager);
            TransportRules rules = TransportRules.Current;
            uint buildings = BuildingPlacement.Version(EntityManager);
            if (sim != m_Sim || version != m_Version || rules != m_Rules || TransitVehicleCatalog.Types != m_Types || m_FleetDirty)
            {
                m_Types = TransitVehicleCatalog.Types;
                Rebuild(sim, tick, rules);
                m_Sim = sim;
                m_Version = version;
                m_Rules = rules;
                m_Upkeep = -1;
                m_BuildingsVersion = buildings;
            }
            else if (buildings != m_BuildingsVersion)
            {
                // A building went up or came down: only the parking changes (its yard and basement bays).
                RebuildParking(sim, rules, null);
                m_BuildingsVersion = buildings;
            }

            KeepParkingZones();
            NoticeSharedDepots();
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            Parking.Update(tick);
            Buses.TimeScale = TransitSampling.Factor(clock.CalendarMsPerTick, 1);
            KeepTraction();
            KeepServiceLevel(clock.CalendarMs);
            Buses.Update(tick, clock.CalendarMs);
            KeepFleet(clock);
            NotifyCuts(clock.CalendarMs);
            NotifyMovedStops(clock.CalendarMs);
            KeepUpkeep();
            PayTransit();
        }

        Core.Terrain.TerrainMap m_ZoneMap;
        uint m_ZoneNames = uint.MaxValue, m_ZoneCells = uint.MaxValue, m_ZoneRules = uint.MaxValue, m_ZonePolicies = uint.MaxValue;
        Core.Politics.Policies.PolicyCatalog m_ZoneCatalog;

        /// <summary>
        /// The districts' parking rules (issue #183) on the supply's bays: when the
        /// districts, their land, their rules or the policies in force changed, every
        /// bay takes its district and that district's rules again (the parking
        /// policies in force there over the district's own, <see cref="ParkingZoneRules.WithPolicies"/>);
        /// the rules of deleted districts go.
        /// </summary>
        void KeepParkingZones()
        {
            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.Current : null;
            uint names = map?.Districts.Revision ?? 0, cells = map?.DistrictCells.Revision ?? 0;
            Core.Politics.Policies.PolicyBook book = Core.Politics.Policies.PolicySession.Book;
            Core.Politics.Policies.PolicyCatalog catalog = Core.Politics.Policies.PolicySession.Catalog;
            uint policies = book?.Revision ?? 0;
            if (map == m_ZoneMap && names == m_ZoneNames && cells == m_ZoneCells && Parking.Zones.Revision == m_ZoneRules
                && policies == m_ZonePolicies && catalog == m_ZoneCatalog)
            {
                return;
            }

            if (map != m_ZoneMap || names != m_ZoneNames)
            {
                Parking.Zones.Retain(id => map != null && map.Districts.Contains(id));
            }

            Parking.DistrictAt = map == null ? null : (x, z) => Core.Terrain.Layers.DistrictLayer.At(map, new float2((float)x, (float)z));
            ParkingZoneSet zones = Parking.Zones;
            Parking.RulesOf = book == null || book.Count == 0 || catalog == null ? null : district => zones.Of(district).WithPolicies(
                Core.Politics.Policies.PolicyEffects.ParkingChargeCents(book, catalog, district),
                Core.Politics.Policies.PolicyEffects.ParkingTimeLimitMinutes(book, catalog, district),
                Core.Politics.Policies.PolicyEffects.ResidentsParking(book, catalog, district));
            Parking.RefreshZones();
            m_ZoneMap = map;
            m_ZoneNames = names;
            m_ZoneCells = cells;
            m_ZoneRules = Parking.Zones.Revision;
            m_ZonePolicies = policies;
            m_ZoneCatalog = catalog;
        }

        /// <summary>Builds the parking supply and bus runs now, rather than on the next tick (commands and tests that need them at once).</summary>
        public void Refresh()
        {
            using EntityQuery query = EntityManager.CreateEntityQuery(typeof(SimClock));
            ulong tick = query.TryGetSingleton(out SimClock clock) ? clock.Tick : 0;
            TrafficSim sim = TrafficSystem.Of(World);
            m_Rules = TransportRules.Current;
            TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
            m_Types = TransitVehicleCatalog.Types;
            Rebuild(sim, tick, m_Rules);
            m_ZoneMap = null;
            KeepParkingZones();
            m_Sim = sim;
            m_Version = TransportEditor.Version(EntityManager);
            m_BuildingsVersion = BuildingPlacement.Version(EntityManager);
            m_Upkeep = -1;
        }

        /// <summary>
        /// The bays of every finished building with parking (<see cref="Building.ParkingSurface"/>
        /// in the yard, <see cref="Building.ParkingUnderground"/> in the basement), in persistent-id
        /// order, entered from the front of the plot.
        /// </summary>
        public static List<BuildingBays> BuildingBaysOf(EntityManager em)
        {
            var bays = new List<BuildingBays>();
            using EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            });
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                if (b.ParkingSurface <= 0 && b.ParkingUnderground <= 0)
                {
                    continue;
                }

                // The driveway: the middle of the plot's front, a couple of metres in from the pavement.
                Rect2 plot = b.Plot;
                float2 entrance = plot.Centre + plot.Forward * math.max(0f, plot.HalfSize.y - 2f);
                Rect2 f = b.Footprint;
                bays.Add(new BuildingBays
                {
                    Building = ids[i].Value,
                    Footprint = new BuildingFootprint(f.Centre.x, f.Centre.y, f.Forward.x, f.Forward.y, f.HalfSize.x, f.HalfSize.y),
                    EntranceX = entrance.x,
                    EntranceZ = entrance.y,
                    Yard = math.max(0, b.ParkingSurface),
                    Basement = math.max(0, b.ParkingUnderground),
                });
            }

            bays.Sort((a, b) => a.Building.CompareTo(b.Building));
            return bays;
        }

        /// <summary>The parking supply alone, on the same traffic: car parks, kerbs and buildings. Returns the car parks' keys by entity.</summary>
        Dictionary<Entity, long> RebuildParking(TrafficSim sim, TransportRules rules, Dictionary<Entity, long> keys)
        {
            EntityManager em = EntityManager;
            var carParks = new List<(long, TransportFacility)>();
            keys ??= new Dictionary<Entity, long>();
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                long key = (long)PersistentIds.Of(em, e);
                keys[e] = key;
                carParks.Add((key, f));
            }

            Parking.Rebuild(sim, carParks, rules, BuildingBaysOf(em));
            return keys;
        }

        void Rebuild(TrafficSim sim, ulong tick, TransportRules rules)
        {
            EntityManager em = EntityManager;
            Dictionary<Entity, long> keys = RebuildParking(sim, rules, null);
            TrafficFreightCarrier freight = World.GetExistingSystemManaged<TrafficSystem>()?.Freight;
            if (freight != null && freight.Parking == null)
            {
                freight.Parking = () => Parking.Supply;
            }

            var lines = new List<BusLineInput>();
            List<(long id, float x, float z)> edgeEnds = null, railEnds = null;
            foreach ((Entity e, BusLine line) in TransportEditor.Lines(em))
            {
                if (!em.Exists(line.Depot) || !em.HasComponent<TransportFacility>(line.Depot))
                {
                    continue;
                }

                TransportFacility depot = em.GetComponentData<TransportFacility>(line.Depot);
                TransportFacilityType depotType = TransportCatalog.Type(depot.Type.ToString());
                if (depotType == null)
                {
                    continue;
                }

                // A line whose depot or stops its kind cannot use (a tram line from a bus depot, a train line calling at a bus stop) does not run (#829).
                if (UnusableFacilities(em, e, line, depotType) is string unusable)
                {
                    NoticeUnusable(em, line, depot.Position, unusable);
                    continue;
                }

                var input = new BusLineInput
                {
                    Powered = DepotPowered(em, line.Depot),
                    Number = line.Number,
                    Shape = (LineShape)line.Shape,
                    Timetable = TransportEditor.TimetableOf(em, e, line),
                    VehicleType = line.VehicleTypeId,
                    Operator = line.OperatorId,
                    Depot = (keys.TryGetValue(line.Depot, out long dk) ? dk : 0, depot.Entrance(depotType)),
                    Buses = line.Buses,
                    Mix = em.HasBuffer<BusLineVehicleMix>(e) ? BusLineVehicleMix.ToShares(em.GetBuffer<BusLineVehicleMix>(e, true)) : null,
                };
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true))
                {
                    if (em.Exists(s.Stop) && em.HasComponent<TransportFacility>(s.Stop))
                    {
                        TransportFacility stop = em.GetComponentData<TransportFacility>(s.Stop);
                        long stopKey = keys.TryGetValue(s.Stop, out long k) ? k : 0;
                        input.Stops.Add((stopKey, stop.Position.xz));
                        if (TransportCatalog.Type(stop.Type.ToString())?.Kind == TransportFacilityKind.BusStop)
                        {
                            input.Levels[stopKey] = (stop.Position.y, TransportEditor.StopOffGround(stop.Position)); // issue #824
                        }
                    }
                }

                if (line.LeavesMap)
                {
                    // Out by the road (coaches) or railway (trains, #211) end at the map edge nearest where the
                    // player chose; with that way out gone, the line is suspended until one leaves there again.
                    bool byRail = OutsideLinks.ByRail(line.Mode);
                    List<(long id, float x, float z)> ends = byRail ? (railEnds ??= TransportEditor.MapEdgeEndsFor(em, line.Mode)) : (edgeEnds ??= TransportEditor.MapEdgeRoadEnds(em));
                    float2? edge = TransportEditor.NearestMapEdge(ends, line.OutsideAt);
                    input.Outside = (CoachLinks.EdgeKey(line.Number), edge ?? line.OutsideAt);
                    input.OutsideKm = line.OutsideKm;
                    input.OutsideGone = !edge.HasValue;
                }

                lines.Add(input);
            }

            m_FleetDirty = false;
            m_Demands.Clear();
            foreach (BusLineInput input in lines) m_Demands.Add(new FleetDemand(input.Number, input.VehicleType, input.Operator, input.Buses, input.Mix));
            Dictionary<int, List<int>> service = ReconcileFleet(Today());
            foreach (BusLineInput input in lines)
            {
                if (service.TryGetValue(input.Number, out List<int> ids) && ids != null)
                {
                    input.Buses = ids.Count;
                    input.Vehicles.AddRange(ids);
                    TypesOf(ids, input.VehicleTypes);
                }
            }

            // Freight trains between the railways leaving the map and a freight yard in town (#207, #208); not the city's fleet.
            AddFreightServices(sim, keys, lines);

            // Each stop's bays (#194), by its key.
            var berths = new Dictionary<long, StopBerths>();
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type != null && type.Kind == TransportFacilityKind.BusStop && keys.TryGetValue(e, out long key))
                {
                    berths[key] = StopBerths.Of(type);
                }
            }

            Buses.SetBerths(berths);
            FindChargers(keys);
            // The stair heads of underground stations, for the walk down to their platforms (issue #203).
            Buses.StopAccess.Clear();
            foreach ((Entity e, TransportFacility _) in TransportEditor.Facilities(em))
            {
                if (em.HasComponent<Underground.UndergroundStation>(e) && keys.TryGetValue(e, out long stationKey))
                {
                    Buses.StopAccess[stationKey] = Underground.UndergroundStationEditor.Access(em, e);
                }
            }

            // Underground malls' passages into their stations (issue #572): their stair pavilions are ways in too.
            Underground.UndergroundMallEditor.AddPassageAccess(em, keys, Buses.StopAccess);

            Buses.FreightBook = freight?.Rail;
            Buses.Rebuild(sim, lines, tick);
            DescribeCuts(keys);
        }

        /// <summary>Yards a freight service tries for each railway end: freight yards nearest the railway end first, then rail stations nearest the middle of the map.</summary>
        public const int FreightYardTries = 6;

        /// <summary>
        /// The freight services (#207, <see cref="RailFreight"/>): for each railway end
        /// at the map edge (in id order), a service of <see cref="RailFreight.TrainsPerService"/>
        /// freight trains to the freight yard (#208) nearest that end that they can reach
        /// from there and back (main-line and commuter track; none by metro, light rail or
        /// high-speed track alone). With no freight yard in reach, a rail station serves
        /// as the yard, the one nearest the middle of the map, as before yards were built.
        /// Depends only on the network and the facilities, so a loaded game builds the
        /// same services. Also tells the buses which stops are freight yards.
        /// </summary>
        void AddFreightServices(TrafficSim sim, Dictionary<Entity, long> keys, List<BusLineInput> lines)
        {
            EntityManager em = EntityManager;
            var yards = new List<(long key, float2 at)>();
            var info = new Dictionary<long, FreightYard>();
            List<(long key, float2 at)> stations = FreightYards(em, keys, yards, info);
            Buses.SetFreightYards(info);
            if (sim == null || (yards.Count == 0 && stations.Count == 0))
            {
                return;
            }

            var points = new List<(long key, MapPoint at)>(yards.Count);
            foreach ((long key, float2 at) y in yards) points.Add((y.key, new MapPoint((int)math.round(y.at.x), (int)math.round(y.at.y))));
            List<(long id, float x, float z)> ends = TransportEditor.MapEdgeEnds(em, Core.Roads.Lanes.TrackNetwork.Rail);
            var used = new HashSet<int>();
            foreach (BusLineInput input in lines) used.Add(input.Number);
            foreach ((long id, float x, float z) end in ends)
            {
                int number = RailFreight.LineNumberFor(end.id);
                while (!used.Add(number)) number++;
                var byEnd = new List<(long key, float2 at)>(yards.Count);
                foreach (int i in RailFreight.NearestFirst(points, new MapPoint((int)math.round(end.x), (int)math.round(end.z)))) byEnd.Add(yards[i]);
                if (!TryFreightService(sim, lines, number, end, byEnd))
                {
                    TryFreightService(sim, lines, number, end, stations);
                }
            }
        }

        /// <summary>Adds the freight service <paramref name="number"/> from a railway end to the first of the first <see cref="FreightYardTries"/> yards its trains can reach; false when none.</summary>
        static bool TryFreightService(TrafficSim sim, List<BusLineInput> lines, int number, (long id, float x, float z) end, List<(long key, float2 at)> yards)
        {
            for (int i = 0; i < yards.Count && i < FreightYardTries; i++)
            {
                var input = new BusLineInput
                {
                    Number = number,
                    Shape = LineShape.TwoWay,
                    Timetable = RailFreight.Timetable(),
                    VehicleType = RailFreight.TypeId,
                    Operator = "freight",
                    Depot = yards[i],
                    Buses = RailFreight.TrainsPerService,
                    Outside = (CoachLinks.EdgeKey(number), new float2(end.x, end.z)),
                    OutsideKm = RailFreight.OutsideKm,
                };
                input.Stops.Add(yards[i]);
                if (BusService.Reachable(sim, input, out _, out _))
                {
                    lines.Add(input);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Where freight trains load and unload: the freight yards (#208) into
        /// <paramref name="yards"/> (by key) and <paramref name="info"/> (their sidings,
        /// handling and lorry gates); returns the rail stations that stand in where no
        /// yard is in reach, by key, nearest the middle of the map first.
        /// </summary>
        static List<(long key, float2 at)> FreightYards(EntityManager em, Dictionary<Entity, long> keys, List<(long key, float2 at)> yards, Dictionary<long, FreightYard> info)
        {
            var stations = new List<(long key, float2 at)>();
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || !keys.TryGetValue(e, out long key))
                {
                    continue;
                }

                if (type.IsFreightYard)
                {
                    float2 gate = f.LorryGate(type);
                    yards.Add((key, f.Position.xz));
                    info[key] = FreightYard.Of(type, new MapPoint((int)math.round(gate.x), (int)math.round(gate.y)));
                }
                else if (type.Kind == TransportFacilityKind.RailStation)
                {
                    stations.Add((key, f.Position.xz));
                }
            }

            yards.Sort((a, b) => a.key.CompareTo(b.key));
            stations.Sort((a, b) =>
            {
                float da = math.lengthsq(a.at), db = math.lengthsq(b.at);
                return da != db ? da.CompareTo(db) : a.key.CompareTo(b.key);
            });
            return stations;
        }

        readonly HashSet<int> m_Cut = new HashSet<int>();
        readonly List<(int line, string reason)> m_NewlyCut = new List<(int, string)>();
        readonly List<int> m_Restored = new List<int>();

        /// <summary>
        /// Puts a suspended line's cut leg in words (the depot, or a stop by its
        /// place in the line) and notes which lines were cut or opened again by
        /// this rebuild, for the news on the next update.
        /// </summary>
        void DescribeCuts(Dictionary<Entity, long> keys)
        {
            EntityManager em = EntityManager;
            var cutNow = new HashSet<int>();
            foreach ((Entity e, BusLine line) in TransportEditor.Lines(em))
            {
                BusService.Line running = Buses.LineByNumber(line.Number);
                if (running == null || !running.Suspended)
                {
                    continue;
                }

                var stops = new List<long>();
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) stops.Add(keys.TryGetValue(s.Stop, out long k) ? k : 0);
                long depotKey = keys.TryGetValue(line.Depot, out long dk) ? dk : 0;
                string Name(long key) => key == depotKey ? Translations.T("the depot") : CoachLinks.IsEdgeKey(key) ? Translations.T("the edge of the map") : Translations.T("stop {0}", stops.IndexOf(key) + 1);
                (long from, long to) = running.CutLeg.Value;
                TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleTypeId);
                string vehicles = type == null ? Translations.T("buses") : TrainRoutes.KindOf(type.Mode) != null ? Translations.T("trains") : type.Mode == TransitMode.Tram ? Translations.T("trams") :
                    type.Mode == TransitMode.Coach ? Translations.T("coaches") : Translations.T("buses");
                running.CutReason = Translations.T("Suspended: its {0} cannot get from {1} to {2}.", vehicles, Name(from), Name(to));
                cutNow.Add(line.Number);
                if (!m_Cut.Contains(line.Number)) m_NewlyCut.Add((line.Number, running.CutReason));
            }

            foreach (int n in m_Cut)
            {
                if (!cutNow.Contains(n) && Buses.LineByNumber(n) != null) m_Restored.Add(n);
            }

            m_Cut.Clear();
            m_Cut.UnionWith(cutNow);
        }

        /// <summary>News of lines cut off by a road change, and of lines running again.</summary>
        /// <summary>
        /// The service level the city last told the player about (issue #567), basis points;
        /// saved with the runs (<see cref="TransitRunsSaveSection"/> version 5), so a loaded game
        /// does not tell it again.
        /// </summary>
        internal int NoticedServiceLevelBp = ServiceCuts.FullBp;

        /// <summary>
        /// The transport department's share of its costs paid sets how much service the lines run
        /// (<see cref="ServiceCuts"/>, issue #567): under budget, longer headways in proportion.
        /// The budget's level changes with its monthly step, so every machine reads the same; the
        /// player is told when it changes.
        /// </summary>
        void KeepServiceLevel(long now)
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            int level = ServiceCuts.LevelBp(budget?.ServiceLevelBp(Departments.Transport) ?? ServiceCuts.FullBp);
            Buses.ServiceLevelBp = level;
            if (level == NoticedServiceLevelBp)
            {
                return;
            }

            if (ServiceCuts.Cuts(level))
            {
                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Warning, Translations.T("Public transport cut back"),
                    Translations.T("The transport department can pay {0} % of its costs: the lines run less often, {0} % of their service.", level / 100));
            }
            else
            {
                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Info, Translations.T("Public transport back to its full service"));
            }

            NoticedServiceLevelBp = level;
        }

        int m_StopsMoved;
        readonly List<string> m_StopsLeft = new List<string>();

        /// <summary>
        /// What loading an older game did with its stops below decks (issue #824,
        /// <see cref="TransportEditor.MoveStopsToTheirDecks"/>); told once, on the
        /// next update. Replaces what an earlier load found.
        /// </summary>
        public void ReportMovedStops(int moved, IReadOnlyList<string> left)
        {
            m_StopsMoved = moved;
            m_StopsLeft.Clear();
            m_StopsLeft.AddRange(left);
        }

        void NotifyMovedStops(long now)
        {
            if (m_StopsMoved > 0)
            {
                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Info, Translations.T("Bus stops moved to their decks"),
                    Translations.T("Bus stops that stood below a bridge or above a tunnel now stand on its road: {0}.", m_StopsMoved));
            }

            if (m_StopsLeft.Count > 0)
            {
                var why = new List<string>();
                foreach (string reason in m_StopsLeft)
                {
                    if (!why.Contains(Translations.T(reason))) why.Add(Translations.T(reason));
                }

                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Warning, Translations.T("Bus stops left below a deck"),
                    Translations.T("Bus stops below a deck that takes no stop were left where they were: {0}. {1}", m_StopsLeft.Count, string.Join(" ", why)));
            }

            m_StopsMoved = 0;
            m_StopsLeft.Clear();
        }

        void NotifyCuts(long now)
        {
            foreach ((int line, string reason) in m_NewlyCut)
            {
                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Warning, Translations.T("Line {0} suspended", line), reason);
            }

            foreach (int line in m_Restored)
            {
                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Info, Translations.T("Line {0} is running again", line));
            }

            m_NewlyCut.Clear();
            m_Restored.Clear();
        }

        readonly Dictionary<int, Entity> m_LineDepot = new Dictionary<int, Entity>();
        readonly Dictionary<Entity, (float3 at, long watts)> m_Traction = new Dictionary<Entity, (float3, long)>();
        ulong m_NextTractionTick;

        /// <summary>
        /// Tells the utility system what each tram and trolleybus depot draws
        /// for its lines' wires (every few seconds), and each battery bus depot
        /// and terminus charger what its plugs draw (#189); and the lines whether
        /// their depot's feed has power.
        /// </summary>
        void KeepTraction()
        {
            EntityManager em = EntityManager;
            ulong tick = SystemAPI.GetSingleton<SimClock>().Tick;
            if (tick >= m_NextTractionTick)
            {
                m_NextTractionTick = tick + (ulong)(5 * SimConstants.TicksPerSecond);
                m_Traction.Clear();
                m_LineDepot.Clear();
                foreach ((Entity _, BusLine line) in TransportEditor.Lines(em))
                {
                    TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleTypeId);
                    if (em.Exists(line.Depot) && em.HasComponent<TransportFacility>(line.Depot) && LineHasBatteries(line.Number, type))
                    {
                        // Battery buses: the depot's plugs (#189).
                        long plugs = DepotChargingWatts(line.Number);
                        float3 depotAt = em.GetComponentData<TransportFacility>(line.Depot).Position;
                        m_Traction[line.Depot] = m_Traction.TryGetValue(line.Depot, out (float3 at, long watts) bd) ? (depotAt, bd.watts + plugs) : (depotAt, plugs);
                    }

                    if (type == null || !type.UsesWire || !em.Exists(line.Depot) || !em.HasComponent<TransportFacility>(line.Depot))
                    {
                        continue;
                    }

                    m_LineDepot[line.Number] = line.Depot;
                    // A maglev's or vacuum tube's guideway (#420) is fed from the city's grid along it, whoever owns the line.
                    bool guideway = Traction.GuidewayWatts(type, 1) > 0;
                    if (!guideway && OnNationalGrid(em, line.Depot))
                    {
                        continue; // Fed by the railway's own substations, not the city's network.
                    }

                    BusService.Line running = Buses.LineByNumber(line.Number);
                    int out_ = running == null || running.HeadwayNow <= 0 ? 0 : running.Runs.Count;
                    long watts = guideway ? Traction.GuidewayWatts(type, out_) : Traction.LineWatts(type, out_);
                    float3 at = em.GetComponentData<TransportFacility>(line.Depot).Position;
                    m_Traction[line.Depot] = m_Traction.TryGetValue(line.Depot, out (float3 at, long watts) d) ? (at, d.watts + watts) : (at, watts);
                }

                AddChargerLoads(em);
                AddDepotLoads(em);
                var loads = new List<(Entity, float3, long)>();
                foreach (KeyValuePair<Entity, (float3 at, long watts)> kv in m_Traction)
                {
                    loads.Add((kv.Key, kv.Value.at, kv.Value.watts));
                }

                // Ski runs' snow guns while they make snow (#426): worked out again from the weather, not saved here.
                var snow = new Dictionary<Entity, (float3 at, long watts)>();
                SkiRunEditor.AddSnowmakingLoads(em, snow);
                foreach (KeyValuePair<Entity, (float3 at, long watts)> kv in snow)
                {
                    loads.Add((kv.Key, kv.Value.at, kv.Value.watts));
                }

                TractionPower.SetLoads(loads);
            }

            foreach (KeyValuePair<int, Entity> kv in m_LineDepot)
            {
                Buses.SetPowered(kv.Key, DepotPowered(em, kv.Value));
            }
        }

        /// <summary>
        /// Whether a depot's trains draw on the national grid: a train depot of
        /// a railway the state or region runs, fed by its own traction
        /// substations rather than the city's network.
        /// </summary>
        static bool OnNationalGrid(EntityManager em, Entity depot)
        {
            if (!em.HasComponent<TransportFacility>(depot)) return false;
            TransportFacilityType type = TransportCatalog.Type(em.GetComponentData<TransportFacility>(depot).Type.ToString());
            // A depot's system's owner (#433): a city's metro or combined metro and tram site is on the city's grid.
            return type?.Kind == TransportFacilityKind.RailDepot &&
                   (type.Yards == null ? TransportRules.Current.RailOwner : TransportRules.Current.OwnerOf(type)) != TransportOwner.Municipal;
        }

        /// <summary>
        /// Depots' own draw (#433): workshops, washing plant, stabling heat and
        /// lighting, their type's <see cref="TransportFacilityType.PowerKw"/>, from
        /// the city's grid, on top of any wires they feed.
        /// </summary>
        void AddDepotLoads(EntityManager em)
        {
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type == null || type.PowerKw <= 0) continue;
                long watts = type.PowerKw * 1000L;
                m_Traction[e] = m_Traction.TryGetValue(e, out (float3 at, long watts) d) ? (d.at, d.watts + watts) : (f.Position, watts);
            }
        }

        /// <summary>Whether a depot's lines have power: the national grid's for the state's railways, else its feed from the city's network.</summary>
        static bool DepotPowered(EntityManager em, Entity depot) => OnNationalGrid(em, depot) || TractionPower.IsPowered(depot);

        readonly List<(string line, long cents)> m_Income = new List<(string, long)>();
        readonly List<(string line, long cents)> m_Costs = new List<(string, long)>();

        /// <summary>Budget line of the city's own transit vehicles' fixed yearly costs (maintenance growing with age, insurance), paid monthly.</summary>
        public const string FleetId = "transit.fleet";

        // Fares in, running costs and concession payments out, as the buses earn and spend them.
        void PayTransit()
        {
            m_Income.Clear();
            m_Costs.Clear();
            Buses.TakeMoney(m_Income, m_Costs);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null)
            {
                return;
            }

            foreach ((string line, long cents) in m_Income)
            {
                budget.Receive(line, cents);
            }

            foreach ((string line, long cents) in m_Costs)
            {
                budget.Pay(line, cents);
            }
        }

        /// <summary>
        /// The fixed costs a month of every vehicle the municipality's own company
        /// owns, in service, spare or idle: yearly maintenance growing with its age,
        /// and insurance, cents. (Vehicles are bought outright, so no leasing.)
        /// </summary>
        long FleetMonthlyCents()
        {
            long day = Today();
            long total = 0;
            foreach (FleetVehicle v in Fleet.Vehicles)
            {
                if (PaidByCity(v.OperatorId))
                {
                    total += FleetEconomics.YearlyFixedCents(v, day);
                }
            }

            return total / 12;
        }

        /// <summary>Whether the municipality pays for (and is paid for) an operator's vehicles: its own company's.</summary>
        public static bool PaidByCity(string operatorId) => TransitRules.Current.Operator(operatorId)?.Kind == OperatorKind.Municipal;

        long Today()
        {
            using EntityQuery query = EntityManager.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out SimClock clock) ? Core.Calendar.GameCalendar.DayNumber(clock.CalendarMs) : 0;
        }

        long TodayMs()
        {
            using EntityQuery query = EntityManager.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }

        /// <summary>
        /// Gives the lines (<see cref="m_Demands"/>) their vehicles, buying what
        /// they lack: the municipality pays for its own company's, when the
        /// calendar offers the type and the city can afford it; other operators
        /// buy their own. Free in the scenario editor and when handing over a
        /// game saved before fleets.
        /// </summary>
        Dictionary<int, List<int>> ReconcileFleet(long day)
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            bool free = m_HandOver || GameSession.IsScenarioEditor;
            bool noBuying = m_JustLoaded;
            m_JustLoaded = false;
            long calendarMs = TodayMs();
            Dictionary<int, List<int>> service = Fleet.Reconcile(m_Demands, day, (type, op) =>
            {
                if (noBuying)
                {
                    // Lines rebuilt on a loaded game: what was short stays short until the next daily step, as it would have without the save.
                    return false;
                }

                if (free)
                {
                    return true;
                }

                if (!TransitVehicleCatalog.Offered(type, calendarMs))
                {
                    return false; // Out of production: the line runs what it has.
                }

                if (budget == null || !PaidByCity(op))
                {
                    return true;
                }

                if (!budget.CanAfford(type.PurchaseCents))
                {
                    return false;
                }

                budget.Pay(VehiclePurchaseLine, type.PurchaseCents);
                return true;
            });
            m_HandOver = false;
            m_Upkeep = -1;
            return service;
        }

        /// <summary>
        /// Each tick: credits the vehicles with the distance they ran (a battery
        /// bus spends its charge) and charges battery buses at their depots and
        /// termini (<see cref="KeepBatteries"/>, #189). Once a
        /// calendar day: steps the fleet (wear, breakdowns, repairs), pays the
        /// repairs of the city's own vehicles, and gives the lines spares for
        /// vehicles that broke down (or back the repaired ones); a line that
        /// must run fewer, or can run more again, has its runs rebuilt.
        /// </summary>
        void KeepFleet(SimClock clock)
        {
            m_Odometer.Clear();
            Buses.TakeOdometer(m_Odometer);
            int climate = ClimatePermille();
            foreach ((int vehicle, long metres) in m_Odometer)
            {
                Fleet.AddMetres(vehicle, metres, climate);
            }

            long day = Core.Calendar.GameCalendar.DayNumber(clock.CalendarMs);
            bool batteries = KeepBatteries(clock.CalendarMs);
            if (day == Fleet.LastDay)
            {
                // A battery bus taken off the road to charge, or back: its line takes a spare, or it back.
                if (batteries) Reassign(day);
                return;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            bool maintained = (budget?.ServiceLevelBp(Departments.Transport) ?? EconomyMath.BasisPoints) >= MaintainedBp;
            m_FleetEvents.Clear();
            bool changed = Fleet.Step(day, clock.WorldSeed, maintained, m_FleetEvents);
            foreach (FleetEvent e in m_FleetEvents)
            {
                if (e.Kind == FleetEventKind.BrokeDown && e.Cents > 0 && budget != null && PaidByCity(e.OperatorId))
                {
                    budget.Pay(VehicleRepairLine, e.Cents);
                }
            }

            bool renewed = RenewWornVehicles(day, clock.CalendarMs, budget);

            // Older vehicles cost more to maintain: the monthly line follows their ages.
            m_Upkeep = -1;
            if (changed || renewed || batteries || Fleet.Short.Count > 0)
            {
                Reassign(day);
            }
        }

        /// <summary>
        /// Auto-replace (issue #719, <see cref="TransitFleet.Renew"/>): the
        /// city's own worn vehicles that have a rule are sold and the chosen
        /// model bought in their place, while it is on sale and affordable.
        /// A line whose mix of types moved takes it at once (so the same
        /// reconcile gives it its vehicles), and its runs are rebuilt.
        /// </summary>
        bool RenewWornVehicles(long day, long calendarMs, MunicipalBudget budget)
        {
            if (Fleet.Renewals.Count == 0)
            {
                return false;
            }

            bool free = GameSession.IsScenarioEditor;
            var moved = new List<int>();
            int sold = Fleet.Renew(day, m_Demands, PaidByCity,
                (line, model) => TransportEditor.RenewalFits(EntityManager, line.Line, line.TypeId, model),
                model =>
                {
                    if (free) return true;
                    if (!TransitVehicleCatalog.Offered(model, calendarMs)) return false;
                    if (budget == null) return true;
                    if (!budget.CanAfford(model.PurchaseCents)) return false;
                    budget.Pay(VehiclePurchaseLine, model.PurchaseCents);
                    return true;
                },
                (vehicle, cents) =>
                {
                    if (!free) budget?.Receive(VehicleSalesLine, cents);
                },
                moved);
            foreach (FleetDemand d in m_Demands)
            {
                if (moved.Contains(d.Line)) TransportEditor.SetLineTypes(EntityManager, d.Line, d.TypeId, d.Mix);
            }

            return sold > 0;
        }

        /// <summary>
        /// Sets what replaces the city's worn vehicles of a type (issue #719;
        /// null or empty: they are kept). Returns null, or why not.
        /// </summary>
        public string SetRenewal(string fromType, string toType)
        {
            TransitVehicleType from = TransitVehicleCatalog.Type(fromType);
            if (from == null)
            {
                return Translations.Mark("There is no such vehicle.");
            }

            if (string.IsNullOrEmpty(toType))
            {
                Fleet.SetRenewal(from.Id, null);
                return null;
            }

            TransitVehicleType to = TransitVehicleCatalog.Type(toType);
            if (to == null)
            {
                return Translations.Mark("There is no such vehicle.");
            }

            if (!TransportEditor.MixFits(from, to))
            {
                return Translations.Mark("That vehicle cannot take the other's place: it needs the same kind of vehicle, track and wires.");
            }

            if (!GameSession.IsScenarioEditor && !TransitVehicleCatalog.Offered(to, TodayMs()))
            {
                return Translations.Mark("That vehicle is not on sale now.");
            }

            Fleet.SetRenewal(from.Id, to.Id);
            return null;
        }

        /// <summary>Lines take spares (or buy what they lack) without a rebuild while each runs as many vehicles as before.</summary>
        void Reassign(long day)
        {
            Dictionary<int, List<int>> service = ReconcileFleet(day);
            foreach (KeyValuePair<int, List<int>> kv in service)
            {
                BusService.Line line = Buses.LineByNumber(kv.Key);
                if (line == null || kv.Value == null)
                {
                    continue;
                }

                if (kv.Value.Count != line.Runs.Count)
                {
                    m_FleetDirty = true;
                }
                else
                {
                    var types = new List<string>(kv.Value.Count);
                    TypesOf(kv.Value, types);
                    Buses.SetVehicles(kv.Key, kv.Value, types);
                }
            }
        }

        /// <summary>The type of each fleet vehicle, in order (a mixed fleet's runs each take their vehicle's, #190).</summary>
        void TypesOf(List<int> vehicles, List<string> into)
        {
            foreach (int id in vehicles) into.Add(Fleet.Find(id)?.TypeId);
        }

        /// <summary>
        /// Sells fleet vehicles: the municipality is paid what its own are worth
        /// (their price down their depreciation curve). A line that loses one
        /// buys a new one in its place, so selling an old in-service vehicle
        /// replaces it. Returns the vehicles sold and what they fetched.
        /// </summary>
        public (int sold, long cents) SellVehicles(IEnumerable<int> ids)
        {
            long day = Today();
            MunicipalBudget budget = EconomySession.Current?.Budget;
            int sold = 0;
            long total = 0;
            foreach (int id in new SortedSet<int>(ids))
            {
                FleetVehicle v = Fleet.Find(id);
                if (v == null)
                {
                    continue;
                }

                bool city = PaidByCity(v.OperatorId);
                long value = Fleet.Sell(id, day);
                sold++;
                if (city)
                {
                    total += value;
                    budget?.Receive(VehicleSalesLine, value);
                }
            }

            if (sold > 0)
            {
                m_FleetDirty = true;
                m_Upkeep = -1;
            }

            return (sold, total);
        }

        /// <summary>
        /// Buys vehicles of a type for an operator's fleet, idle until a line of
        /// that type takes them. Refused (with the reason) when the calendar
        /// does not offer the type or the city cannot afford them.
        /// </summary>
        public string BuyVehicles(string typeId, string operatorId, int count)
        {
            TransitVehicleType type = TransitVehicleCatalog.Type(typeId);
            if (type == null)
            {
                return Translations.Mark("There is no such vehicle.");
            }

            operatorId ??= TransitOperator.MunicipalId;
            if (TransitRules.Current.Operator(operatorId) == null)
            {
                return Translations.Mark("There is no such operator.");
            }

            if (count <= 0 || count > 100)
            {
                return Translations.Mark("Buy from 1 to 100 vehicles at a time.");
            }

            if (!GameSession.IsScenarioEditor && !TransitVehicleCatalog.Offered(type, TodayMs()))
            {
                return Translations.Mark("That vehicle is not on sale now.");
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            bool pays = budget != null && PaidByCity(operatorId) && !GameSession.IsScenarioEditor;
            if (pays && !budget.CanAfford(type.PurchaseCents * count))
            {
                return Translations.Mark("The city cannot afford it.");
            }

            long day = Today();
            for (int i = 0; i < count; i++)
            {
                Fleet.Buy(type, operatorId, day);
            }

            if (pays)
            {
                budget.Pay(VehiclePurchaseLine, type.PurchaseCents * count);
            }

            m_FleetDirty = true;
            m_Upkeep = -1;
            return null;
        }

        /// <summary>For saves (<see cref="TransportSaveSection"/>): the fleet.</summary>
        internal void WriteFleet(System.IO.BinaryWriter w) => Fleet.Write(w);

        /// <summary>A loaded game's fleet; with none (saved before fleets), its lines' vehicles are handed over free on the next rebuild.</summary>
        internal void ReadFleet(System.IO.BinaryReader r, int format = TransitFleet.Format)
        {
            if (r == null)
            {
                Fleet.Clear();
                m_HandOver = true;
            }
            else
            {
                Fleet.Read(r, format);
                m_HandOver = false;
                m_JustLoaded = true;
            }

            m_FleetDirty = true;
            m_Upkeep = -1;
        }

        // The economy is replaced on every new game, so check the budget each tick (a reference compare).
        void KeepUpkeep()
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null)
            {
                m_Budget = null;
                return;
            }

            if (budget == m_Budget && m_Upkeep >= 0)
            {
                return;
            }

            m_Budget = budget;
            m_Upkeep = TransportEditor.MonthlyUpkeepCents(EntityManager);
            budget.SetRecurring(UpkeepId, Translations.Mark("Car parks, bus depots and stops"), m_Upkeep);
            budget.SetRecurring(FleetId, Translations.Mark("Transit vehicles: maintenance and insurance"), FleetMonthlyCents());
        }

        /// <summary>
        /// For saves: the lines cut off now (so a loaded game does not announce them again), and
        /// the wires' load as last worked out and when it is next (see <see cref="KeepTraction"/>).
        /// </summary>
        internal void WriteState(SaveWriter w)
        {
            var cut = new List<int>(m_Cut);
            cut.Sort();
            w.Out.Write(cut.Count);
            foreach (int line in cut)
            {
                w.Out.Write(line);
            }

            w.Out.Write(m_NextTractionTick);
            var lines = new List<int>(m_LineDepot.Keys);
            lines.Sort();
            w.Out.Write(lines.Count);
            foreach (int line in lines)
            {
                w.Out.Write(line);
                w.WriteEntity(m_LineDepot[line]);
            }

            // In the order they were worked out, which is the order they are handed to the utilities.
            w.Out.Write(m_Traction.Count);
            foreach (KeyValuePair<Entity, (float3 at, long watts)> kv in m_Traction)
            {
                w.WriteEntity(kv.Key);
                w.Write(kv.Value.at);
                w.Out.Write(kv.Value.watts);
            }
        }

        /// <summary>Why a line cannot use its depot or its stops (<see cref="LineNeeds.Problem"/>), or null when it can. Untranslated.</summary>
        static string UnusableFacilities(EntityManager em, Entity lineEntity, BusLine line, TransportFacilityType depotType)
        {
            var stops = new List<TransportFacilityType>();
            foreach (BusLineStop s in em.GetBuffer<BusLineStop>(lineEntity, true))
            {
                if (em.Exists(s.Stop) && em.HasComponent<TransportFacility>(s.Stop))
                {
                    stops.Add(TransportCatalog.Type(em.GetComponentData<TransportFacility>(s.Stop).Type.ToString()));
                }
            }

            return LineNeeds.Problem(line.Mode, depotType, stops);
        }

        /// <summary>Lines already told about, so a rebuild does not tell again.</summary>
        readonly HashSet<int> m_Unusable = new HashSet<int>();

        void NoticeUnusable(EntityManager em, BusLine line, float3 at, string reason)
        {
            if (!m_Unusable.Add(line.Number)) return;
            using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
            long now = clockQuery.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
            NotificationFeed.Post(now, NotificationArea.Transport, Importance.Warning,
                new Core.Politics.LocalText("{0} {1} does not run: {2}", new Core.Politics.LocalText(LineKinds.Name(line.Mode)), line.Number, new Core.Politics.LocalText(reason)),
                location: at, source: "transport");
        }

        /// <summary>Whether the lines have been checked against their depots' yards since the game was loaded (#433).</summary>
        bool m_DepotsChecked;

        /// <summary>
        /// Once after a game loads (#433): lines that run from a depot without a
        /// yard of their kind (a metro line from a train depot, made before
        /// metro trains had depots of their own) keep running, and the player is
        /// told once, so new lines go from the right depot.
        /// </summary>
        void NoticeSharedDepots()
        {
            if (m_DepotsChecked)
            {
                return;
            }

            m_DepotsChecked = true;
            EntityManager em = EntityManager;
            foreach ((Entity _, BusLine line) in TransportEditor.Lines(em))
            {
                if (!em.Exists(line.Depot) || !em.HasComponent<TransportFacility>(line.Depot)) continue;
                TransportFacilityType depot = TransportCatalog.Type(em.GetComponentData<TransportFacility>(line.Depot).Type.ToString());
                TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleType.ToString());
                if (depot == null || type == null || !DepotYards.SharesDepot(type.Mode, depot)) continue;
                using EntityQuery clockQuery = em.CreateEntityQuery(typeof(SimClock));
                long now = clockQuery.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Info,
                    new Core.Politics.LocalText("{0} {1} runs from a depot without a yard for its trains; it keeps running, but new lines of its kind need their own depot.",
                        new Core.Politics.LocalText(LineKinds.Name(type.Mode)), line.Number),
                    location: em.GetComponentData<TransportFacility>(line.Depot).Position, source: "transport");
            }
        }

        internal void ReadState(SaveReader r)
        {
            m_DepotsChecked = false;
            m_Unusable.Clear();
            m_Cut.Clear();
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                m_Cut.Add(r.In.ReadInt32());
            }

            // The lines were built on the loaded traffic before this was read: their cuts are old news.
            m_NewlyCut.RemoveAll(c => m_Cut.Contains(c.line));
            m_Restored.RemoveAll(n => m_Cut.Contains(n));
            m_NextTractionTick = r.In.ReadUInt64();
            m_LineDepot.Clear();
            count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int line = r.In.ReadInt32();
                m_LineDepot[line] = r.ReadEntity();
            }

            m_Traction.Clear();
            var loads = new List<(Entity, float3, long)>();
            count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity depot = r.ReadEntity();
                float3 at = r.ReadFloat3();
                long watts = r.In.ReadInt64();
                m_Traction[depot] = (at, watts);
                loads.Add((depot, at, watts));
            }

            TractionPower.SetLoads(loads);
        }

        /// <summary>The transport of a world, or null when it has none.</summary>
        public static TransportSystem Of(World world) => world?.GetExistingSystemManaged<TransportSystem>();
    }
}
