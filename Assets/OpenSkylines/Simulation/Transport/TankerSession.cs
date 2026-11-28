using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The tanker trade of the game in progress (issue #428, <see cref="TankerTrade"/>):
    /// the freight carrier sends sea shipments of liquids and gases here
    /// (<see cref="TryShip"/>) instead of to the container ships, when a jetty in
    /// play handles them (<see cref="PortSession.Current"/>). Saved by <see cref="TankerTradeSaveSection"/>.
    /// </summary>
    public static class TankerSession
    {
        static readonly TankerTrade s_Trade = new TankerTrade();
        static Core.Terrain.TerrainMap s_Map;

        /// <summary>The trade of the open map: a new map (a new game) starts it afresh; a loaded game reads it back (and keeps it with its map).</summary>
        public static TankerTrade Trade
        {
            get
            {
                Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
                if (!ReferenceEquals(map, s_Map))
                {
                    s_Map = map;
                    s_Trade.Clear();
                    TankerSpills.Clear();
                }

                return s_Trade;
            }
        }

        /// <summary>A loaded game: the trade read back belongs to the map open now.</summary>
        internal static void Adopt() => s_Map = Core.Terrain.MapSession.Current;

        /// <summary>
        /// Books a sea shipment of liquid or gas on a tanker to the jetty handling it with
        /// the lowest line id that takes a tanker class; false (it goes as other sea
        /// freight) for other cargo or without such a jetty. <paramref name="seconds"/>: until delivered.
        /// </summary>
        public static bool TryShip(CargoClass cargo, long kg, out double seconds) => TryShip(cargo, kg, out seconds, out _);

        /// <summary>As above, with where tank lorries load and unload at the jetty: behind it on land (its tank farm's gate), for the land leg to or from the firm.</summary>
        public static bool TryShip(CargoClass cargo, long kg, out double seconds, out MapPoint gate)
        {
            seconds = 0;
            gate = default;
            PortCargo port = cargo == CargoClass.Gas ? PortCargo.Gas : cargo == CargoClass.Liquid ? PortCargo.Liquid : PortCargo.None;
            PortFacilities ports = PortSession.Current;
            if (port == PortCargo.None || ports == null) return false;
            foreach (PortLine line in ports.Handling(port))
            {
                TankerType type = TankerTerminals.Largest(line, port, TankerTerminals.Types);
                if (type == null) continue;
                seconds = Trade.Book(line.Id, line.X, line.Z, port, kg, type, line.PerHour[(int)PortUnit.Tonnes], PortSession.NowMs);
                gate = GateOf(ports, line);
                return true;
            }

            return false;
        }

        /// <summary>Where the cargo comes ashore at a jetty line: its tank farm when it has one, else behind the jetty on land (the tank lorries' gate and the pipelines' end).</summary>
        public static MapPoint GateOf(PortFacilities ports, PortLine line)
        {
            PortFacility at = line.Tanks.Count > 0 ? ports.Get(line.Tanks[0]) : null;
            if (at != null) return new MapPoint((int)Unity.Mathematics.math.round(at.X), (int)Unity.Mathematics.math.round(at.Z));
            PortFacility jetty = ports.Get(line.Id);
            (double fx, double fz) = jetty.Front;
            double back = jetty.DepthMetres * 0.5 + 20.0;
            return new MapPoint((int)Unity.Mathematics.math.round(jetty.X - fx * back), (int)Unity.Mathematics.math.round(jetty.Z - fz * back));
        }

        /// <summary>The gates of the jetties that take a tanker of liquids (for the oil-fired plants' pipelines, issue #428), by line id.</summary>
        public static List<MapPoint> LiquidGates()
        {
            var gates = new List<MapPoint>();
            PortFacilities ports = PortSession.Current;
            if (ports == null) return gates;
            foreach (PortLine line in ports.Handling(PortCargo.Liquid))
            {
                if (TankerTerminals.Largest(line, PortCargo.Liquid, TankerTerminals.Types) != null) gates.Add(GateOf(ports, line));
            }

            return gates;
        }

        /// <summary>
        /// The oil products network feeding an oil-fired plant at a point from a tank farm, or -1
        /// (its fuel by road tanker): <see cref="TankFarmPipelines.PlantNetwork"/> on the city's pipelines.
        /// </summary>
        public static int OilPlantNetwork(float x, float z, Core.Utilities.FacilityType type)
        {
            if (type == null || type.Fuel != Core.Utilities.PlantFuel.Oil) return -1;
            var at = new MapPoint((int)Unity.Mathematics.math.round(x), (int)Unity.Mathematics.math.round(z));
            return TankFarmPipelines.PlantNetwork(Economy.OilPipelineSession.Current, LiquidGates(), at, Core.Utilities.PowerPlants.OilKgPerDay(type, type.Capacity));
        }

        /// <summary>The LNG jetty an LNG regasification terminal at a point takes its cargoes from, or null (issue #428).</summary>
        public static PortLine LngJettyNear(float x, float z) =>
            TankerTerminals.LngJettyNear(PortSession.Current?.Lines, TankerTerminals.Types, x, z, Core.Utilities.Regasification.JettyReachMetres);

        /// <summary>
        /// The LNG a regasification terminal at a point sent out, which came in by tanker at its jetty:
        /// booked on the trade (the calls it fills, their fires), as a sea shipment of gas would be.
        /// </summary>
        public static void ShipLng(float x, float z, long kg, long nowMs)
        {
            if (kg <= 0) return;
            PortLine line = LngJettyNear(x, z);
            TankerType type = line == null ? null : TankerTerminals.Largest(line, PortCargo.Gas, TankerTerminals.Types);
            if (type == null) return;
            Trade.Book(line.Id, line.X, line.Z, PortCargo.Gas, kg, type, line.PerHour[(int)PortUnit.Tonnes], nowMs);
        }

        /// <summary>
        /// Whether a point lies in a jetty's or tank farm's safety distance (issue #428,
        /// <see cref="PortSpec.ExclusionMetres"/>, from the facility's edge).
        /// </summary>
        public static bool InExclusionZone(float x, float z)
        {
            PortFacilities ports = PortSession.Current;
            return ports != null && TankerSafety.InsideAny(ports.All, x, z);
        }

        /// <summary>Quality of life a household living there loses to a safety distance (issue #428, <see cref="TankerSafety.QualityPenalty"/>).</summary>
        public static int QualityPenaltyAt(Unity.Mathematics.float3 home) => InExclusionZone(home.x, home.z) ? TankerSafety.QualityPenalty : 0;

        /// <summary>What a plot there is worth against the same plot elsewhere, thousandths (<see cref="TankerSafety.LandValuePermille"/> inside a safety distance).</summary>
        public static int LandValuePermilleAt(float x, float z) => InExclusionZone(x, z) ? TankerSafety.LandValuePermille : 1000;

        /// <summary>Whether a building's homes or shops stand inside a safety distance (they wear faster and are not renovated: <see cref="Core.Zoning.BuildingAgeing.SafetyZoneDecay"/>).</summary>
        public static bool InSafetyZone(in Core.Zoning.Building b)
        {
            if (!TankerSafety.Sensitive(b.Homes, b.ShopsArea)) return false;
            Unity.Mathematics.float2 c = b.Footprint.Centre;
            return InExclusionZone(c.x, c.y);
        }

        /// <summary>
        /// The finished buildings with homes or shops that would stand inside a facility's safety
        /// distance (for the placing tool's warning: they are not refused, but empty over the years).
        /// </summary>
        public static int SensitiveInside(Unity.Entities.EntityManager em, PortFacility f)
        {
            if (f?.Spec == null || f.Spec.ExclusionMetres <= 0) return 0;
            using Unity.Entities.EntityQuery q = em.CreateEntityQuery(Unity.Entities.ComponentType.ReadOnly<Core.Zoning.Building>());
            using Unity.Collections.NativeArray<Core.Zoning.Building> all = q.ToComponentDataArray<Core.Zoning.Building>(Unity.Collections.Allocator.Temp);
            int n = 0;
            foreach (Core.Zoning.Building b in all)
            {
                if (!TankerSafety.Sensitive(b.Homes, b.ShopsArea)) continue;
                Unity.Mathematics.float2 c = b.Footprint.Centre;
                if (TankerSafety.Inside(f, c.x, c.y)) n++;
            }

            return n;
        }

        /// <summary>
        /// Developers' chance of building on a plot (thousandths, as the zoning's other
        /// filters): none for homes, schools' and shops' crowds inside a tanker terminal's
        /// safety distance (issue #428); industry and offices are left alone.
        /// </summary>
        public static int DevelopmentPermille(Core.Zoning.ZoneRules zone, Unity.Mathematics.float2 at)
        {
            if (zone == null) return 1000;
            bool sensitive = zone.MainUse == Core.Zoning.BuildingUse.Housing || zone.MainUse == Core.Zoning.BuildingUse.Shops;
            return sensitive && InExclusionZone(at.x, at.y) ? 0 : 1000;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Trade.Clear();
            s_Map = null;
            TankerSpills.Clear();
        }
    }

    /// <summary>The tanker trade in saved games (<see cref="TankerTrade.Write"/>). A save without it had none.</summary>
    [SaveSection]
    public sealed class TankerTradeSaveSection : SaveSection
    {
        public override string Id => "transport.tankers";
        public override int Version => TankerTrade.SaveVersion;
        public override int Order => 541;

        public override void Write(SaveWriter w) => TankerSession.Trade.Write(w.Out);

        public override void Read(SaveReader r)
        {
            TankerSpills.Clear();
            TankerSession.Adopt();
            TankerSession.Trade.Read(r.In, r.Version);
        }

        public override void ReadMissing(SaveReader r)
        {
            TankerSpills.Clear();
            TankerSession.Adopt();
            TankerSession.Trade.Clear();
        }
    }
}
