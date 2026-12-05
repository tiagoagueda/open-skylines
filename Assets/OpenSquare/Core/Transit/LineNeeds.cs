using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Transport;

namespace OpenSquare.Core.Transit
{
    /// <summary>
    /// What a kind of line needs before it runs (issue #829, from #609): a
    /// depot that runs the kind, and two stops it calls at. The depot and stop
    /// types declare their own needs (<see cref="TransportNeeds"/>); this is
    /// the same list seen from the line's side, and the check that a line's
    /// depot and stops are ones the kind can use at all (a tram line from a
    /// bus depot, a metro line calling at a bus stop). Ferries, monorails,
    /// cable cars, funiculars and air services are built whole by their own
    /// tools and have no list here. Pure, so tested in .NET.
    /// </summary>
    public static class LineNeeds
    {
        /// <summary>A depot that runs this kind of line.</summary>
        public const string Depot = "depot";
        /// <summary>Two stops (road kinds) or stations (train kinds) to call at.</summary>
        public const string Stops = "stops";

        /// <summary>Whether the kind is one the line tool makes, so it has needs and its depot and stops can be checked.</summary>
        public static bool Covers(TransitMode mode)
        {
            for (int i = 0; i < LineKinds.All.Count; i++)
            {
                if (LineKinds.All[i] == mode) return true;
            }

            return false;
        }

        /// <summary>The needs of a kind of line, in the order they are met; empty for a kind the line tool does not make.</summary>
        public static IReadOnlyList<string> Of(TransitMode mode) =>
            Covers(mode) ? new[] { Depot, Stops } : new string[0];

        /// <summary>Whether the kind calls at rail stations (trains) rather than at stops on a street.</summary>
        public static bool AtStations(TransitMode mode) => TrainRoutes.KindOf(mode) != null;

        /// <summary>What a need of a kind of line says, translated.</summary>
        public static string Text(TransitMode mode, string need)
        {
            if (need == Depot) return Translations.T("A depot that runs this kind of line");
            return AtStations(mode) ? Translations.T("Two rail stations to call at") : Translations.T("Two stops to call at");
        }

        /// <summary>The checklist for the line tool's hint, or null for a kind with none.</summary>
        public static string Hint(TransitMode mode)
        {
            IReadOnlyList<string> needs = Of(mode);
            if (needs.Count == 0) return null;
            var parts = new List<string>();
            foreach (string need in needs) parts.Add(Text(mode, need));
            return Translations.T("To work, this needs:") + " " + string.Join(" · ", parts);
        }

        /// <summary>
        /// Whether a line of this kind may call at a stop or station of this type:
        /// trains at rail stations (a vacuum tube's pods only where there are airlocks),
        /// the road kinds and trams at bus stops and coach terminals. An unknown type passes.
        /// </summary>
        public static bool CallsAt(TransitMode mode, TransportFacilityType stop)
        {
            if (stop == null || !Covers(mode)) return true;
            if (AtStations(mode)) return stop.Kind == TransportFacilityKind.RailStation && RailStations.CallsAt(stop, mode);
            return stop.Kind == TransportFacilityKind.BusStop || stop.Kind == TransportFacilityKind.CoachTerminal;
        }

        /// <summary>
        /// Why a line of this kind cannot use this depot and these stops, or null
        /// when it can. A line from a depot without a yard of its kind that was
        /// made before depots were per system keeps running
        /// (<see cref="DepotYards.SharesDepot"/>). Untranslated.
        /// </summary>
        public static string Problem(TransitMode mode, TransportFacilityType depot, IReadOnlyList<TransportFacilityType> stops)
        {
            if (!Covers(mode)) return null;
            if (depot != null && !LineKinds.RunsFrom(mode, depot) && !DepotYards.SharesDepot(mode, depot))
            {
                return LineKinds.DepotReason(mode, depot);
            }

            if (stops != null)
            {
                for (int i = 0; i < stops.Count; i++)
                {
                    if (!CallsAt(mode, stops[i]))
                    {
                        return AtStations(mode) ? Translations.Mark("A train line calls only at rail stations.") : Translations.Mark("A road line or tram calls only at bus stops.");
                    }
                }
            }

            return null;
        }
    }
}
