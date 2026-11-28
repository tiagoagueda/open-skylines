using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// A port as the external connections see it (issue #223): where it is and
    /// the berths it has for cargo ships and for ferries and cruise ships. The
    /// ports themselves (#213) report these through <see cref="ISeaAirSites"/>.
    /// </summary>
    public struct PortSite
    {
        /// <summary>Where goods and passengers land: the port's quay, map metres.</summary>
        public MapPoint Position;

        /// <summary>Berths for cargo ships (bulk, containers, general cargo).</summary>
        public int CargoBerths;

        /// <summary>Berths for ferries and cruise ships.</summary>
        public int PassengerBerths;
    }

    /// <summary>
    /// An airport as the external connections see it (issue #223): where it
    /// is, its runways and, when it says, what its terminals take in a day.
    /// The airports themselves (#219) report these through <see cref="ISeaAirSites"/>.
    /// </summary>
    public struct AirportSite
    {
        /// <summary>Where goods and passengers land: the terminal, map metres.</summary>
        public MapPoint Position;

        public int Runways;

        /// <summary>Length of its longest runway, metres: what planes it takes (<see cref="AirLinkCapacity"/>).</summary>
        public int LongestRunwayM;

        /// <summary>Passengers its terminals handle in a day, both ways; 0 for as many as its runways bring.</summary>
        public int TerminalPassengersPerDay;
    }

    /// <summary>
    /// The ports and airports of the city, for its sea lanes and air routes
    /// (issue #223). The ports (#213) and airports (#219) supply them;
    /// <see cref="FixedSeaAirSites"/> stands in for tests and until they do.
    /// </summary>
    public interface ISeaAirSites
    {
        /// <summary>Changes whenever a port or airport is built, changed or removed.</summary>
        int Version { get; }

        void GetPorts(List<PortSite> into);

        void GetAirports(List<AirportSite> into);
    }

    /// <summary>A fixed list of ports and airports, for tests and until the ports and airports report theirs.</summary>
    public sealed class FixedSeaAirSites : ISeaAirSites
    {
        readonly List<PortSite> m_Ports = new List<PortSite>();
        readonly List<AirportSite> m_Airports = new List<AirportSite>();

        public int Version { get; private set; }

        public void Set(IEnumerable<PortSite> ports, IEnumerable<AirportSite> airports)
        {
            m_Ports.Clear();
            m_Airports.Clear();
            if (ports != null) m_Ports.AddRange(ports);
            if (airports != null) m_Airports.AddRange(airports);
            Version++;
        }

        public void GetPorts(List<PortSite> into) => into.AddRange(m_Ports);

        public void GetAirports(List<AirportSite> into) => into.AddRange(m_Airports);
    }

    /// <summary>
    /// What a port's sea lane carries to and from the outside world (issue #223;
    /// docs/ECONOMY.md, "Sea lanes and air routes"). Each cargo berth handles
    /// <see cref="KgPerCargoBerthPerDay"/> a day both ways (about 1.1 million
    /// tonnes a year, a busy general-cargo berth); each ferry or cruise berth
    /// <see cref="PassengersPerBerthPerDay"/> people coming in a day (two calls
    /// of 1 000). A port has a sea lane only when the sea it stands on reaches
    /// the map edge (<see cref="SeaLanes.TryFindExit"/>). Whole numbers only.
    /// </summary>
    public static class SeaLinkCapacity
    {
        public const long KgPerCargoBerthPerDay = 3_000_000;
        public const int PassengersPerBerthPerDay = 2_000;

        /// <summary>Freight a day both ways, kilograms; below 0 (none) without a cargo berth.</summary>
        public static long FreightKgPerDay(int cargoBerths) => cargoBerths > 0 ? cargoBerths * KgPerCargoBerthPerDay : -1;

        /// <summary>Passengers coming in a day; below 0 (none) without a passenger berth.</summary>
        public static int PassengersPerDay(int passengerBerths) =>
            passengerBerths > 0 ? (int)Math.Min(int.MaxValue, (long)passengerBerths * PassengersPerBerthPerDay) : -1;

        /// <summary>
        /// The link view's capacities for a port: freight as <see cref="ExternalLinkView.CapacityKgPerDay"/>;
        /// the passengers who come in by it as <see cref="ExternalLinkView.CommutersPerDay"/> (travellers,
        /// not in-commuters: <see cref="ExternalLink.CarriesCommuters"/> is false for sea links).
        /// </summary>
        public static void Apply(ref ExternalLinkView view, PortSite port)
        {
            view.CapacityKgPerDay = FreightKgPerDay(port.CargoBerths);
            view.CommutersPerDay = PassengersPerDay(port.PassengerBerths);
        }
    }

    /// <summary>
    /// What an airport's air routes carry to and from the outside world (issue
    /// #223). Its longest runway says what planes it takes: under
    /// <see cref="RegionalRunwayM"/> regional turboprops (40 movements a runway a
    /// day, 50 seats, 200 kg of cargo each), under <see cref="MainRunwayM"/>
    /// narrow-body jets (150 movements, 150 seats, 1 t) and from there wide-bodies
    /// too (300 movements, 200 seats, 3 t); none under <see cref="MinRunwayM"/>
    /// (an airfield, a heliport). Half the movements land; planes fly
    /// <see cref="LoadFactorPercent"/> full. Its terminals may take fewer
    /// passengers (<see cref="AirportSite.TerminalPassengersPerDay"/>). Only goods
    /// worth at least 20 a kilogram go by air (<c>EconomyWorld.ModeCarries</c>).
    /// </summary>
    public static class AirLinkCapacity
    {
        public const int MinRunwayM = 800;
        public const int RegionalRunwayM = 1_800;
        public const int MainRunwayM = 2_800;
        public const int LoadFactorPercent = 80;

        /// <summary>Movements (take-offs and landings) one runway handles in a day, by the longest runway.</summary>
        public static int MovementsPerRunwayPerDay(int longestRunwayM) =>
            longestRunwayM < MinRunwayM ? 0 : longestRunwayM < RegionalRunwayM ? 40 : longestRunwayM < MainRunwayM ? 150 : 300;

        /// <summary>Seats of the typical plane, by the longest runway.</summary>
        public static int SeatsPerMovement(int longestRunwayM) =>
            longestRunwayM < MinRunwayM ? 0 : longestRunwayM < RegionalRunwayM ? 50 : longestRunwayM < MainRunwayM ? 150 : 200;

        /// <summary>Cargo of the typical plane (in the hold and on freighters), kilograms.</summary>
        public static long CargoKgPerMovement(int longestRunwayM) =>
            longestRunwayM < MinRunwayM ? 0 : longestRunwayM < RegionalRunwayM ? 200 : longestRunwayM < MainRunwayM ? 1_000 : 3_000;

        static long Movements(AirportSite a) => (long)Math.Max(0, a.Runways) * MovementsPerRunwayPerDay(a.LongestRunwayM);

        /// <summary>Freight a day both ways, kilograms; below 0 (none) when no plane can land.</summary>
        public static long FreightKgPerDay(AirportSite airport)
        {
            long kg = Movements(airport) * CargoKgPerMovement(airport.LongestRunwayM);
            return kg > 0 ? kg : -1;
        }

        /// <summary>
        /// Passengers coming in a day: the landings' seats, <see cref="LoadFactorPercent"/> full, at most half
        /// what the terminals take (the other half fly out); below 0 (none) when no plane can land.
        /// </summary>
        public static int PassengersPerDay(AirportSite airport)
        {
            long landings = Movements(airport) / 2;
            long people = landings * SeatsPerMovement(airport.LongestRunwayM) * LoadFactorPercent / 100;
            if (airport.TerminalPassengersPerDay > 0) people = Math.Min(people, airport.TerminalPassengersPerDay / 2);
            return people > 0 ? (int)Math.Min(int.MaxValue, people) : -1;
        }

        /// <summary>The link view's capacities for an airport (passengers in <see cref="ExternalLinkView.CommutersPerDay"/>, as for ports).</summary>
        public static void Apply(ref ExternalLinkView view, AirportSite airport)
        {
            view.CapacityKgPerDay = FreightKgPerDay(airport);
            view.CommutersPerDay = PassengersPerDay(airport);
        }
    }

    /// <summary>
    /// Where a port's sea lane leaves the map (issue #223): over the sea, from
    /// the water next to the port to the nearest cell on the map's edge, on a
    /// coarse grid of the map. A port on a lake, or on a bay closed off from
    /// the edge, has none. Breadth-first in a fixed order (east, west, north,
    /// south), so the same water always gives the same exit.
    /// </summary>
    public static class SeaLanes
    {
        /// <summary>
        /// The edge cell the sea lane from (<paramref name="col"/>, <paramref name="row"/>) leaves by.
        /// The port itself stands on the quay: the lane starts in the nearest sea cell within
        /// <paramref name="reachCells"/> (by grid steps, the first found in row-major order).
        /// False when no sea is within reach or the sea there does not reach the edge.
        /// </summary>
        public static bool TryFindExit(int cols, int rows, Func<int, int, bool> isSea, int col, int row, int reachCells,
            out int exitCol, out int exitRow)
        {
            exitCol = exitRow = -1;
            if (cols <= 0 || rows <= 0 || isSea == null) return false;
            col = Math.Max(0, Math.Min(cols - 1, col));
            row = Math.Max(0, Math.Min(rows - 1, row));

            int startCol = -1, startRow = -1;
            for (int r = 0; r <= Math.Max(0, reachCells) && startCol < 0; r++)
            {
                for (int z = row - r; z <= row + r && startCol < 0; z++)
                {
                    for (int x = col - r; x <= col + r; x++)
                    {
                        if (x < 0 || z < 0 || x >= cols || z >= rows) continue;
                        if (Math.Max(Math.Abs(x - col), Math.Abs(z - row)) != r || !isSea(x, z)) continue;
                        startCol = x;
                        startRow = z;
                        break;
                    }
                }
            }

            if (startCol < 0) return false;

            var seen = new bool[cols * rows];
            var queue = new Queue<int>();
            seen[startRow * cols + startCol] = true;
            queue.Enqueue(startRow * cols + startCol);
            while (queue.Count > 0)
            {
                int k = queue.Dequeue();
                int x = k % cols, z = k / cols;
                if (x == 0 || z == 0 || x == cols - 1 || z == rows - 1)
                {
                    exitCol = x;
                    exitRow = z;
                    return true;
                }

                Visit(x + 1, z);
                Visit(x - 1, z);
                Visit(x, z + 1);
                Visit(x, z - 1);
            }

            return false;

            void Visit(int x, int z)
            {
                if (x < 0 || z < 0 || x >= cols || z >= rows) return;
                int k = z * cols + x;
                if (seen[k]) return;
                seen[k] = true;
                if (isSea(x, z)) queue.Enqueue(k);
            }
        }
    }
}
