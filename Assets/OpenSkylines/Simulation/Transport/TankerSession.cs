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
                seconds = Trade.Book(line.Id, line.X, line.Z, port, kg, type, line.PerHour[(int)PortUnit.Tonnes]);
                // The tank lorries' gate: at the line's tank farm when it has one, else behind the jetty on land.
                PortFacility at = line.Tanks.Count > 0 ? ports.Get(line.Tanks[0]) : null;
                if (at != null)
                {
                    gate = new MapPoint((int)Unity.Mathematics.math.round(at.X), (int)Unity.Mathematics.math.round(at.Z));
                }
                else
                {
                    PortFacility jetty = ports.Get(line.Id);
                    (double fx, double fz) = jetty.Front;
                    double back = jetty.DepthMetres * 0.5 + 20.0;
                    gate = new MapPoint((int)Unity.Mathematics.math.round(jetty.X - fx * back), (int)Unity.Mathematics.math.round(jetty.Z - fz * back));
                }

                return true;
            }

            return false;
        }

        /// <summary>
        /// Whether a point lies in a jetty's or tank farm's safety distance (issue #428,
        /// <see cref="PortSpec.ExclusionMetres"/>, from the facility's edge).
        /// </summary>
        public static bool InExclusionZone(float x, float z)
        {
            PortFacilities ports = PortSession.Current;
            if (ports == null) return false;
            var point = new System.Collections.Generic.List<(float x, float z)> { (x, z) };
            foreach (PortFacility f in ports.All)
            {
                if (f.Spec == null || f.Spec.ExclusionMetres <= 0) continue;
                if (PortSiting.InExclusionZone(f, point).Count > 0) return true;
            }

            return false;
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
