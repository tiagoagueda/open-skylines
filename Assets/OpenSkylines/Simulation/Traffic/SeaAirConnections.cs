using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>A port's sea lane as the economy sees it (#223), with where the lane leaves the map (for the map).</summary>
    public struct SeaLinkInfo
    {
        /// <summary>The economy's link id (<see cref="ExternalLinkView.Id"/>): <see cref="RoadExternalConnections.SeaIdBase"/> and up.</summary>
        public int Id;

        /// <summary>The port, where goods and passengers land.</summary>
        public MapPoint Position;

        /// <summary>Where its sea lane crosses the map edge.</summary>
        public MapPoint Exit;

        public int CargoBerths;
        public int PassengerBerths;

        /// <summary>Below 0: none (no cargo berth, no passenger berth).</summary>
        public long CapacityKgPerDay;
        public int PassengersPerDay;
    }

    /// <summary>An airport's air routes as the economy sees them (#223).</summary>
    public struct AirLinkInfo
    {
        /// <summary>The economy's link id: <see cref="RoadExternalConnections.AirIdBase"/> and up.</summary>
        public int Id;
        public MapPoint Position;
        public int Runways;
        public int LongestRunwayM;

        /// <summary>Below 0: none (no plane that carries any lands there).</summary>
        public long CapacityKgPerDay;
        public int PassengersPerDay;
    }

    /// <summary>
    /// Sea lanes and air routes (issue #223, docs/ECONOMY.md, "Sea lanes and
    /// air routes"): each port whose sea reaches the map edge
    /// (<see cref="SeaLanes.TryFindExit"/>) is a sea link at the port, and each
    /// airport that airliners or freighters land at an air link at its terminal, both to the
    /// outside world (region 0). The ports (#213) and airports (#219) report
    /// themselves through <see cref="Sites"/>; without them there are none.
    /// </summary>
    public sealed partial class RoadExternalConnections
    {
        /// <summary>The first sea link's id; the first air link's.</summary>
        public const int SeaIdBase = 2 << 20;
        public const int AirIdBase = 3 << 20;

        /// <summary>A sea lane starts at most this far from its port's quay, metres.</summary>
        public const float PortReachMetres = 300f;

        /// <summary>The ports and airports (set by the ports and airports, #213 and #219); null for none.</summary>
        public ISeaAirSites Sites { get; set; }

        readonly List<SeaLinkInfo> m_SeaLinks = new();
        readonly List<AirLinkInfo> m_AirLinks = new();
        readonly List<PortSite> m_Ports = new();
        readonly List<AirportSite> m_Airports = new();

        /// <summary>The ports' sea lanes as the economy last read them, in id order.</summary>
        public IReadOnlyList<SeaLinkInfo> SeaLinks => m_SeaLinks;

        /// <summary>The airports' air routes as the economy last read them, in id order.</summary>
        public IReadOnlyList<AirLinkInfo> AirLinks => m_AirLinks;

        int SitesVersion => Sites?.Version ?? 0;

        /// <summary>
        /// The sea and air links, after the road and rail ones: ports in position order (then by their
        /// berths), then airports likewise. A port on a lake, or one with neither kind of berth, is none;
        /// so is an airport no plane that carries anything lands at.
        /// </summary>
        void AddSeaAirLinks(float2 min, float2 max, List<ExternalLinkView> into)
        {
            m_SeaLinks.Clear();
            m_AirLinks.Clear();
            m_Ports.Clear();
            m_Airports.Clear();
            if (Sites == null)
            {
                return;
            }

            Sites.GetPorts(m_Ports);
            Sites.GetAirports(m_Airports);
            m_Ports.Sort((a, b) =>
                a.Position.X != b.Position.X ? a.Position.X.CompareTo(b.Position.X)
                : a.Position.Z != b.Position.Z ? a.Position.Z.CompareTo(b.Position.Z)
                : a.CargoBerths != b.CargoBerths ? a.CargoBerths.CompareTo(b.CargoBerths)
                : a.PassengerBerths.CompareTo(b.PassengerBerths));
            m_Airports.Sort((a, b) =>
                a.Position.X != b.Position.X ? a.Position.X.CompareTo(b.Position.X)
                : a.Position.Z != b.Position.Z ? a.Position.Z.CompareTo(b.Position.Z)
                : a.Runways != b.Runways ? a.Runways.CompareTo(b.Runways)
                : a.LongestRunwayM != b.LongestRunwayM ? a.LongestRunwayM.CompareTo(b.LongestRunwayM)
                : a.TerminalPassengersPerDay.CompareTo(b.TerminalPassengersPerDay));

            var grid = new SeaGrid(min, max);
            for (int i = 0; i < m_Ports.Count; i++)
            {
                PortSite port = m_Ports[i];
                if (!grid.TryExit(port.Position, out MapPoint exit))
                {
                    continue;
                }

                var view = new ExternalLinkView { Id = SeaIdBase + i, Mode = TransportMode.Sea, Position = port.Position, RegionId = 0 };
                SeaLinkCapacity.Apply(ref view, port);
                if (view.CapacityKgPerDay <= 0 && view.CommutersPerDay < 0)
                {
                    continue;
                }

                m_SeaLinks.Add(new SeaLinkInfo
                {
                    Id = view.Id, Position = port.Position, Exit = exit, CargoBerths = port.CargoBerths, PassengerBerths = port.PassengerBerths,
                    CapacityKgPerDay = view.CapacityKgPerDay, PassengersPerDay = view.CommutersPerDay,
                });
                into.Add(view);
            }

            for (int i = 0; i < m_Airports.Count; i++)
            {
                AirportSite airport = m_Airports[i];
                var view = new ExternalLinkView { Id = AirIdBase + i, Mode = TransportMode.Air, Position = airport.Position, RegionId = 0 };
                AirLinkCapacity.Apply(ref view, airport);
                if (view.CapacityKgPerDay <= 0 && view.CommutersPerDay < 0)
                {
                    continue;
                }

                m_AirLinks.Add(new AirLinkInfo
                {
                    Id = view.Id, Position = airport.Position, Runways = airport.Runways, LongestRunwayM = airport.LongestRunwayM,
                    CapacityKgPerDay = view.CapacityKgPerDay, PassengersPerDay = view.CommutersPerDay,
                });
                into.Add(view);
            }
        }

        /// <summary>
        /// The map's sea on a coarse grid, for the sea lanes: a cell is sea where
        /// the fixed water at its centre stands at sea level (the tide's water,
        /// <c>MapDefinition.IsTidal</c>). Cells are at least 32 m and at most 400
        /// to a side. Without a map (tests) every cell is sea.
        /// </summary>
        readonly struct SeaGrid
        {
            readonly float2 m_Min;
            readonly float m_Step;
            readonly int m_Cols, m_Rows;

            public SeaGrid(float2 min, float2 max)
            {
                float2 size = math.max(max - min, new float2(1f));
                m_Min = min;
                m_Step = math.max(32f, math.cmax(size) / 400f);
                m_Cols = math.max(1, (int)math.ceil(size.x / m_Step));
                m_Rows = math.max(1, (int)math.ceil(size.y / m_Step));
            }

            float2 Centre(int col, int row) => m_Min + (new float2(col, row) + 0.5f) * m_Step;

            public bool TryExit(MapPoint port, out MapPoint exit)
            {
                exit = default;
                OpenSkylines.Core.Terrain.TerrainMap map = OpenSkylines.Core.Terrain.MapSession.Current;
                float2 min = m_Min;
                float step = m_Step;
                int col = (int)math.floor((port.X - min.x) / step);
                int row = (int)math.floor((port.Z - min.y) / step);
                int reach = (int)math.ceil(PortReachMetres / step);
                SeaGrid self = this;
                bool IsSea(int x, int z)
                {
                    if (map == null) return true;
                    float surface = map.WaterSurfaceAt(self.Centre(x, z));
                    return map.Definition.IsTidal(surface);
                }

                if (!SeaLanes.TryFindExit(m_Cols, m_Rows, IsSea, col, row, reach, out int exitCol, out int exitRow))
                {
                    return false;
                }

                float2 at = Centre(exitCol, exitRow);
                exit = new MapPoint((int)math.round(at.x), (int)math.round(at.y));
                return true;
            }
        }
    }
}
