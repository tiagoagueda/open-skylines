using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Transport
{
    /// <summary>
    /// What a depot, stop or station needs before anything runs (issue #609):
    /// the <c>needs</c> list of its type in a transport file, shown by the
    /// tool, ticked by the selected card and written into docs/NEEDS.md.
    /// What each says and which tool provides it are worked out here.
    /// </summary>
    public static class TransportNeeds
    {
        /// <summary>A line that runs from the depot, or calls at the stop or station.</summary>
        public const string Line = "line";
        /// <summary>Two stops to run between: stations for a train depot, bus stops or coach terminals for the rest.</summary>
        public const string Stops = "stops";
        /// <summary>A depot to run the lines that call here.</summary>
        public const string Depot = "depot";
        /// <summary>Electricity from the grid, for wires, chargers and workshops.</summary>
        public const string Power = "power";

        public static readonly IReadOnlyList<string> All = new[] { Line, Stops, Depot, Power };

        /// <summary>The HUD tool that draws a line.</summary>
        public const string LineToolId = "transport.bus.line";

        public static void Check(TransportFacilityType type, List<string> problems)
        {
            foreach (string need in type.Needs ?? Array.Empty<string>())
            {
                if (!All.Contains(need)) problems.Add($"'{need}' is not a need ({string.Join(", ", All)})");
            }
        }

        static bool ForTrains(TransportFacilityType type) =>
            type.Kind == TransportFacilityKind.RailDepot || type.Kind == TransportFacilityKind.RailStation;

        /// <summary>A rail depot with a yard for trams on street track (a combined metro and tram depot), whose tram lines call at bus stops.</summary>
        public static bool HasTramYard(TransportFacilityType type) =>
            type != null && type.Kind == TransportFacilityKind.RailDepot && Transit.DepotYards.IndexOf(type, Transit.TransitMode.Tram) >= 0;

        /// <summary>A rail depot with a yard for trains on rail, or one without yards (it runs every train).</summary>
        static bool HasTrainYard(TransportFacilityType type)
        {
            if (type.Yards == null) return true;
            foreach (string word in type.Yards)
            {
                if (Transit.LineKinds.TryParse(word, out Transit.TransitMode mode) && Transit.TrainRoutes.KindOf(mode) != null) return true;
            }

            return false;
        }

        /// <summary>
        /// Whether two stops to run between are there (issue #829): two rail
        /// stations for a train depot or station; two bus stops or coach
        /// terminals otherwise. A depot with a tram yard is also content with
        /// two bus stops, where its tram lines call, however few rail stations
        /// there are (and one with only a tram yard needs no rail station).
        /// </summary>
        public static bool StopsMet(TransportFacilityType type, int railStations, int roadStops)
        {
            if (!ForTrains(type)) return roadStops >= 2;
            if (HasTramYard(type) && roadStops >= 2) return true;
            return HasTrainYard(type) && railStations >= 2;
        }

        /// <summary>What a need says, translated.</summary>
        public static string Text(TransportFacilityType type, string need)
        {
            switch (need)
            {
                case Line:
                    return type.IsStop && type.Kind != TransportFacilityKind.CoachTerminal
                        ? Translations.T("A line calling here")
                        : Translations.T("A line running from it");
                case Stops:
                    if (HasTramYard(type)) return Translations.T("Two rail stations, or two bus stops for its trams, to run between");
                    return ForTrains(type) ? Translations.T("Two rail stations to run between") : Translations.T("Two bus stops to run between");
                case Depot:
                    return ForTrains(type) ? Translations.T("A train depot to run its lines") : Translations.T("A depot to run its lines: a bus or tram depot, or a coach terminal");
                default:
                    return Translations.T("Electricity: a power line of 15 kV or below near it, with power on it");
            }
        }

        /// <summary>The checklist's text for the tool, before placing; null when it needs nothing.</summary>
        public static string Hint(TransportFacilityType type) =>
            type?.Needs == null || type.Needs.Length == 0 ? null
                : Translations.T("To work, this needs:") + " " + string.Join(" · ", type.Needs.Select(n => Text(type, n)));

        /// <summary>
        /// What provides a missing need: a HUD tool id of a transport type or
        /// of the line tool; null for electricity, which the power line tool
        /// builds (<see cref="Utilities.FacilityNeed.Electricity"/>).
        /// </summary>
        public static string ToolId(TransportFacilityType type, string need)
        {
            switch (need)
            {
                case Line:
                    return LineToolId;
                case Stops:
                    return ForTrains(type) ? "transport.rail.station" : "transport.bus.stop";
                case Depot:
                    if (type.Airlocks > 0) return "transport.tube.depot";
                    return ForTrains(type) ? "transport.rail.depot" : "transport.bus.depot";
                default:
                    return null;
            }
        }
    }
}
