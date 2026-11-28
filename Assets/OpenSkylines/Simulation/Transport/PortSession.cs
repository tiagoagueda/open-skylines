using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Fishing;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Assets;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The ports and piers of the game in progress (issue #213,
    /// docs/TRANSIT.md "Ports and piers"): every placed asset with a
    /// <c>[port]</c> table is a facility (<see cref="PortFacilities"/>), its
    /// berths sounded at low tide where it stands. The facilities are worked
    /// out again whenever a placed asset comes or goes or the ground or water
    /// changes (<see cref="Refresh"/>); the bookings and the hour's handling
    /// are saved by <see cref="PortSaveSection"/>. Placing one is refused
    /// off the shore or over water too shallow (<see cref="Refusal"/>).
    /// Main thread.
    /// <para>
    /// For the ships (#214), ferries (#215), cargo (#216), cruise (#217),
    /// fishing (#218), cranes (#390) and sea lanes (#223): call
    /// <see cref="Refresh"/> with the world's EntityManager (or read
    /// <see cref="Current"/>, which <see cref="PortSystem"/> refreshes every
    /// tick), then use <see cref="PortFacilities"/>: <c>Lines</c>,
    /// <c>Handling</c>, <c>FindBerth</c>, <c>Book</c>/<c>Release</c>,
    /// <c>Take</c>.
    /// </para>
    /// </summary>
    public static class PortSession
    {
        static PortFacilities s_Ports;
        static TerrainMap s_Map;
        static AssetCatalog s_Catalog;
        static bool s_Built;
        static ulong s_World;
        static uint s_Placed, s_Delta, s_Water;

        /// <summary>The ports on the open map, as last refreshed; null without a map.</summary>
        public static PortFacilities Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return null;
                if (s_Ports == null || s_Map != map)
                {
                    s_Ports = new PortFacilities();
                    s_Map = map;
                    s_Built = false;
                }

                return s_Ports;
            }
        }

        /// <summary>The ports, worked out again first when a placed asset, the ground or the water changed since; null without a map.</summary>
        public static PortFacilities Refresh(EntityManager em)
        {
            PortFacilities ports = Current;
            if (ports == null) return null;
            ulong world = em.World != null ? em.World.SequenceNumber : 0;
            uint placed = PlacedAssets.Version(em);
            AssetCatalog catalog = AssetCatalog.Current;
            if (s_Built && world == s_World && placed == s_Placed && s_Map.DeltaRevision == s_Delta && s_Map.WaterRevision == s_Water && ReferenceEquals(catalog, s_Catalog))
            {
                return ports;
            }

            s_Built = true;
            s_World = world;
            s_Placed = placed;
            s_Delta = s_Map.DeltaRevision;
            s_Water = s_Map.WaterRevision;
            s_Catalog = catalog;
            var facilities = new List<PortFacility>();
            foreach (PlacedAsset a in PlacedAssets.All(em))
            {
                CatalogAsset asset = catalog?.Find(a.AssetKey);
                if (asset?.Definition.Port == null) continue;
                facilities.Add(Measure(s_Map, a.Id, asset, a.Position, a.Yaw));
            }

            ports.SetFacilities(facilities);
            return ports;
        }

        /// <summary>A facility for an asset at a place on the map, its berths sounded at low tide.</summary>
        public static PortFacility Measure(TerrainMap map, int id, CatalogAsset asset, float2 position, float yaw)
        {
            AssetDefinition d = asset.Definition;
            PortFacility f = PortSiting.Measure(id, asset.FullId, d.Port, d.WidthMetres, d.DepthMetres, position.x, position.y, yaw, (x, z) => LowWaterDepth(map, x, z));
            if (f != null) f.Jobs = math.max(0, d.Jobs); // its staff, in the budget (#570)
            return f;
        }

        /// <summary>The water's depth over the ground at a point at low tide, metres; 0 where dry.</summary>
        public static float LowWaterDepth(TerrainMap map, float x, float z)
        {
            var xz = new float2(x, z);
            float surface = map.WaterSurfaceAt(xz);
            if (float.IsNaN(surface)) return 0f;
            if (map.Definition.IsTidal(surface)) surface -= map.Definition.Tide.MaxRise;
            return math.max(0f, surface - map.HeightAt(xz));
        }

        /// <summary>
        /// Why a port facility may not stand at a place (<see cref="PortSiting.Refusal"/>,
        /// marked for translation), or null when it may, or when the asset is
        /// no port facility, or there is no map.
        /// </summary>
        public static string Refusal(EntityManager em, CatalogAsset asset, float2 position, float yaw)
        {
            if (asset?.Definition.Port == null) return null;
            TerrainMap map = MapSession.Current;
            PortFacilities ports = Refresh(em);
            if (map == null || ports == null) return null;
            PortFacility f = Measure(map, 0, asset, position, yaw);
            return PortSiting.Refusal(f, (x, z) => !map.IsWater(new float2(x, z)), ports.OfKind(PortKind.Quay));
        }

        /// <summary>What placing a port facility there would give, in words (the placing tool's hint): why not, or each berth's water and the ships it takes. Empty for anything else.</summary>
        public static string Preview(EntityManager em, CatalogAsset asset, float2 position, float yaw)
        {
            if (asset?.Definition.Port == null || MapSession.Current == null) return string.Empty;
            string refusal = Refusal(em, asset, position, yaw);
            if (refusal != null) return Translations.T(refusal);
            PortFacility f = Measure(MapSession.Current, 0, asset, position, yaw);
            string text = f.Kind == PortKind.Crane ? Translations.T("It works the quay it stands on.") : PortFacilities.Describe(f);
            // A jetty or tank farm is not refused for the homes and shops inside its safety distance (#428): they empty over the years.
            int inside = TankerSession.SensitiveInside(em, f);
            if (inside > 0)
            {
                text += "\n" + Translations.T("{0} buildings with homes or shops stand inside its safety distance: their people will feel unsafe, the land will lose value and they will empty over the years.", inside);
            }

            return text;
        }

        /// <summary>The calendar time of the last tick <see cref="PortSystem"/> ran (ms), for readers outside the simulation (the cranes' parts).</summary>
        public static long NowMs { get; internal set; }

        /// <summary>
        /// How hard the crane standing at a map point works, for its moving
        /// parts (#390, <c>CraneParts.Source</c>): 1 while a ship is booked
        /// at a berth of its quay's line, 0 when none is. False (not known: the
        /// part's own driver) when no port crane or quay stands there, or while
        /// no ship has booked any berth yet in this game (before the ships of
        /// #214/#216 book berths, cranes keep working as they did).
        /// </summary>
        public static bool CraneWork(float x, float z, out float work)
        {
            work = 0f;
            PortFacilities ports = s_Ports;
            System.Func<long, int> berthed = CargoShipsBerthed;
            if (ports == null || (berthed == null && !ports.Bookings(long.MinValue).Any())) return false;
            if (!Working(x, z, NowMs, out bool working, out PortLine line)) return false;
            if (!working && berthed != null && line != null)
            {
                // A cargo ship of #216 alongside the line's cargo port.
                working = berthed(CargoPort.KeyOf(new MapPoint((int)math.round(line.X), (int)math.round(line.Z)))) > 0;
            }

            work = working ? 1f : 0f;
            return true;
        }

        /// <summary>Whether a ship is at a berth of the line the crane (or quay) standing at a map point is on: for the cranes' moving parts (#390). False when no port facility stands there.</summary>
        public static bool Working(float x, float z, long nowMs, out bool working) => Working(x, z, nowMs, out working, out PortLine _);

        static bool Working(float x, float z, long nowMs, out bool working, out PortLine line)
        {
            working = false;
            line = null;
            PortFacilities ports = s_Ports;
            if (ports == null) return false;
            foreach (PortFacility f in ports.All)
            {
                if ((f.Kind != PortKind.Crane && f.Kind != PortKind.Quay) || !f.Covers(x, z, 1.0)) continue;
                line = ports.Line(f.LineId);
                if (line == null) return true;
                foreach (PortBerth b in line.Berths)
                {
                    if (!ports.IsFree(b.Key, nowMs))
                    {
                        working = true;
                        break;
                    }
                }

                return true;
            }

            return false;
        }

        // ------------------------------------------------------------------ for the sea lanes and fishing

        /// <summary>
        /// The ports as the sea lanes see them (#223, <see cref="ISeaAirSites"/>):
        /// one per line with berths, at its middle; cargo berths on lines
        /// that handle containers, general cargo or bulk, passenger berths on
        /// lines that handle passengers, vehicles or cruise passengers.
        /// Marinas and fishing-only lines are none.
        /// </summary>
        public static void GetSeaSites(List<PortSite> into)
        {
            PortFacilities ports = s_Ports;
            if (ports == null) return;
            // Tanker jetties (#428) are cargo berths of the sea lanes too: liquids and gases come in by them.
            const PortCargo cargo = PortCargo.Containers | PortCargo.General | PortCargo.Bulk | PortCargo.Liquid | PortCargo.Gas;
            const PortCargo passengers = PortCargo.Passengers | PortCargo.Vehicles | PortCargo.Cruise;
            foreach (PortLine l in ports.Lines)
            {
                int usable = 0;
                foreach (PortBerth b in l.Berths)
                {
                    if (b.Usable) usable++;
                }

                var site = new PortSite
                {
                    Position = new MapPoint((int)math.round(l.X), (int)math.round(l.Z)),
                    CargoBerths = (l.Handles & cargo) != 0 ? usable : 0,
                    PassengerBerths = (l.Handles & passengers) != 0 ? usable : 0,
                };
                if (site.CargoBerths > 0 || site.PassengerBerths > 0) into.Add(site);
            }
        }

        /// <summary>
        /// The one <see cref="ISeaAirSites"/> the sea lanes and air routes read
        /// (<see cref="PortSystem"/> sets it as <c>TrafficSystem.ExternalConnections.Sites</c>):
        /// the ports from here, the airports from <see cref="SeaAirSites.Airports"/>,
        /// which the airports (#219) set.
        /// </summary>
        public static readonly SeaAirSites Sites = new SeaAirSites();

        /// <summary>The ports for the sea lanes (#223), and the airports from whoever reports them (#219).</summary>
        public sealed class SeaAirSites : ISeaAirSites
        {
            /// <summary>The airports, when someone reports them (#219); null for none.</summary>
            public ISeaAirSites Airports;

            public int Version => unchecked((int)(s_Ports?.FacilitiesRevision ?? 0) * 397 + (Airports?.Version ?? 0) + (s_Ports != null ? 1 : 0));

            public void GetPorts(List<PortSite> into) => GetSeaSites(into);

            public void GetAirports(List<AirportSite> into) => Airports?.GetAirports(into);
        }

        /// <summary>Where fishing boats moor (#218, <see cref="IFishingHarbours"/>): the nearest usable berth of a line that handles fish.</summary>
        public sealed class FishingHarbours : IFishingHarbours
        {
            public bool TryNearestBerth(float x, float z, float radius, out float berthX, out float berthZ)
            {
                PortBerth? b = s_Ports?.NearestBerth(PortCargo.Fish, x, z, radius);
                berthX = b?.X ?? 0f;
                berthZ = b?.Z ?? 0f;
                return b.HasValue;
            }
        }

        /// <summary>A cargo ship of this length takes one cargo berth of a quay line (the base game's feeder, 140 m, and room to moor).</summary>
        public const float CargoBerthMetres = 150f;

        static List<CargoPort> s_CargoPorts;
        static uint s_CargoRevision;
        static PortFacilities s_CargoOf;

        /// <summary>
        /// The cargo ports for the cargo ships (#216, <c>TrafficFreightCarrier.CargoPorts</c>):
        /// one per line that handles containers, general cargo or bulk, at the
        /// same point as its sea lane (<see cref="GetSeaSites"/>): a cargo berth
        /// per <see cref="CargoBerthMetres"/> of usable quay (at least one),
        /// its container cranes shared between them (no crane: the ships'
        /// own gear, three times slower), the shallowest usable berth's water,
        /// the lorry gate behind the quay. Null when there are none (the
        /// cargo ships then keep a port at each sea link).
        /// </summary>
        public static IReadOnlyList<CargoPort> CargoPorts()
        {
            PortFacilities ports = s_Ports;
            if (ports == null) return null;
            if (s_CargoPorts != null && ReferenceEquals(ports, s_CargoOf) && ports.FacilitiesRevision == s_CargoRevision)
            {
                return s_CargoPorts.Count > 0 ? s_CargoPorts : null;
            }

            s_CargoOf = ports;
            s_CargoRevision = ports.FacilitiesRevision;
            s_CargoPorts = new List<CargoPort>();
            const PortCargo cargo = PortCargo.Containers | PortCargo.General | PortCargo.Bulk;
            foreach (PortLine l in ports.Lines)
            {
                if ((l.Handles & cargo) == 0) continue;
                float length = 0f, depth = float.PositiveInfinity;
                foreach (PortBerth b in l.Berths)
                {
                    if (!b.Usable) continue;
                    length += b.LengthMetres;
                    depth = math.min(depth, b.DepthMetres);
                }

                if (length <= 0f) continue;
                int berths = math.max(1, (int)(length / CargoBerthMetres));
                int cranes = 0;
                foreach (int id in l.Cranes)
                {
                    if ((ports.Get(id).Spec.Handles & PortCargo.Containers) != 0) cranes++;
                }

                var quay = new MapPoint((int)math.round(l.X), (int)math.round(l.Z));
                PortFacility first = ports.Get(l.Id);
                (double fx, double fz) = first.Front;
                double back = first.DepthMetres * 0.5 + 20.0;   // the gate: behind the quay, on land
                CargoPort p = CargoPort.At(quay, berths);
                p.Gate = new MapPoint((int)math.round(l.X - fx * back), (int)math.round(l.Z - fz * back));
                p.CranesPerBerth = cranes > 0 ? math.max(1, cranes / berths) : 1;
                p.SecondsPerMove = cranes > 0 ? SeaFreight.SecondsPerMove : SeaFreight.SecondsPerMove * 3;
                p.DepthMetres = depth;
                s_CargoPorts.Add(p);
            }

            return s_CargoPorts.Count > 0 ? s_CargoPorts : null;
        }

        /// <summary>Cargo ships berthed at the cargo port with a key (#216, <c>SeaFreightFleet.Berthed</c>); null until the ships say.</summary>
        public static System.Func<long, int> CargoShipsBerthed { get; set; }

        // ------------------------------------------------------------------ saving

        public static void Write(System.IO.BinaryWriter w) => (Current ?? new PortFacilities()).Write(w);

        public static void Read(System.IO.BinaryReader r)
        {
            PortFacilities ports = Current;
            if (ports == null)
            {
                new PortFacilities().Read(r);   // no map: read past it
                return;
            }

            s_Built = false;   // the placed assets were read before: work the facilities out again
            ports.Read(r);
        }

        /// <summary>Forget the ports' state (a new game, tests); the facilities are worked out again.</summary>
        public static void Reset()
        {
            s_Ports = null;
            s_Map = null;
            s_Catalog = null;
            s_Built = false;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Keeps <see cref="PortSession.Current"/> up to date every tick, and
    /// tells the fishing fleets (#218) and the sea lanes (#223) where the
    /// ports are, unless something else already does.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]                // after the tick's placements
    [UpdateBefore(typeof(Economy.EconomySystem))]           // the sea lanes read the ports
    [UpdateBefore(typeof(Traffic.TrafficSystem))]           // the cargo ships too
    public sealed partial class PortSystem : SystemBase
    {
        static readonly PortSession.FishingHarbours s_Harbours = new PortSession.FishingHarbours();

        static readonly System.Action<Core.Transit.SeaService, long, long> s_Dues =
            (service, kgOff, kgOn) => EconomySession.Current?.Budget?.Receive(PortBudget.DuesLine, PortBudget.CargoCallDues(kgOff, kgOn));
        Traffic.TrafficFreightCarrier m_Freight;
        MunicipalBudget m_Budget;
        PortFacilities m_CostedPorts;
        uint m_CostedRevision = uint.MaxValue;
        int m_CostedStaff = -1;

        protected override void OnUpdate()
        {
            if (SystemAPI.TryGetSingleton(out SimClock clock)) PortSession.NowMs = clock.CalendarMs;
            PortFacilities ports = PortSession.Refresh(EntityManager);
            BookCosts(ports);
            if (Zoning.FishingSession.Harbours == null) Zoning.FishingSession.Harbours = s_Harbours;
            Traffic.TrafficSystem traffic = World.GetExistingSystemManaged<Traffic.TrafficSystem>();
            Traffic.RoadExternalConnections links = traffic?.ExternalConnections;
            if (links != null)
            {
                // Beside the airports (#219), whichever system came first.
                if (links.Sites == null) links.Sites = PortSession.Sites;
                else if (links.Sites is CitySeaAirSites city && city.Ports == null) city.Ports = PortSession.Sites;
            }
            Traffic.TrafficFreightCarrier freight = traffic?.Freight;
            if (freight != null)
            {
                // The cargo ships (#216) call at the placed ports, and say which are being worked.
                if (freight.CargoPorts == null) freight.CargoPorts = PortSession.CargoPorts;
                if (!ReferenceEquals(freight, m_Freight))
                {
                    m_Freight = freight;
                    PortSession.CargoShipsBerthed = freight.Sea.Berthed;
                }

                // Each cargo ship's call pays the harbour dues (#570).
                freight.Sea.Called = s_Dues;
            }
        }

        /// <summary>The ports' upkeep and staff on the budget (#570, <see cref="PortBudget"/>), again when the facilities or the staff change.</summary>
        void BookCosts(PortFacilities ports)
        {
            EconomyWorld economy = EconomySession.Current;
            MunicipalBudget budget = economy?.Budget;
            if (budget == null) return;
            uint revision = ports?.FacilitiesRevision ?? 0;
            int staff = economy.PublicStaff.Version;
            if (budget == m_Budget && ReferenceEquals(ports, m_CostedPorts) && revision == m_CostedRevision && staff == m_CostedStaff) return;
            m_Budget = budget;
            m_CostedPorts = ports;
            m_CostedRevision = revision;
            m_CostedStaff = staff;
            budget.SetRecurring(PortBudget.UpkeepId, Translations.Mark("Ports: upkeep and staff"), PortBudget.MonthlyCents(ports, economy.PublicStaff.MonthlyWagesCents));
        }
    }

    /// <summary>
    /// The ports' state (issue #213, <see cref="PortFacilities.Write"/>): the
    /// berths booked (berth key, vessel, until) and the hour's handling by
    /// line. The facilities are the placed assets (<c>assets.placed</c>,
    /// Order 120), worked out again after loading. A save without it has no
    /// bookings.
    /// </summary>
    [SaveSection]
    public sealed class PortSaveSection : SaveSection
    {
        public override string Id => "transport.ports";
        public override int Version => 1;

        /// <summary>After the placed assets (120) and the water (core.play-water, dams 158).</summary>
        public override int Order => 160;

        public override void Write(SaveWriter w) => PortSession.Write(w.Out);

        public override void Read(SaveReader r) => PortSession.Read(r.In);

        public override void ReadMissing(SaveReader r) => PortSession.Reset();
    }
}
