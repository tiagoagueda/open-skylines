using OpenSkylines.Core.Air;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Transport
{
    /// <summary>
    /// The nine groups the transport tools are listed in (issues #419 and #610),
    /// in the order they are offered. A type says its own with <c>group = "..."</c>
    /// in its transport file; <see cref="Auto"/> (the key left out, as a mod's
    /// from before) takes the group of its kind (<see cref="TransportGroups"/>).
    /// </summary>
    public enum TransportGroup : byte
    {
        Auto,
        Rail,
        /// <summary>Metro, light rail, monorail and people movers.</summary>
        MetroAndLightRail,
        /// <summary>Trams and trolleybuses.</summary>
        Trams,
        /// <summary>Buses, bus rapid transit and coaches.</summary>
        Buses,
        /// <summary>Taxis and individual vehicles: parking, car and bike sharing.</summary>
        Individual,
        Air,
        Water,
        /// <summary>Cable cars and ski lifts.</summary>
        CableCars,
        /// <summary>Funiculars and similar: inclined lifts, public lifts.</summary>
        Funiculars,
    }

    /// <summary>The group of each transport type.</summary>
    public static class TransportGroups
    {
        /// <summary>A group as content and the HUD's tabs write it: "cable-cars".</summary>
        public static string Id(TransportGroup group) => TransportContent.KebabCase(group.ToString());

        public static TransportGroup Of(TransportFacilityType type)
        {
            if (type.Group != TransportGroup.Auto) return type.Group;
            if (type.IsParking) return TransportGroup.Individual;
            switch (type.Kind)
            {
                case TransportFacilityKind.BusDepot:
                case TransportFacilityKind.BusStop:
                case TransportFacilityKind.CoachTerminal:
                    return TransportGroup.Buses;
                case TransportFacilityKind.TramDepot:
                    return TransportGroup.Trams;
                case TransportFacilityKind.RailDepot:
                    foreach (string yard in type.Yards ?? System.Array.Empty<string>())
                    {
                        if (yard == "metro" || yard == "light_rail") return TransportGroup.MetroAndLightRail;
                    }

                    return TransportGroup.Rail;
                default:
                    return TransportGroup.Rail;
            }
        }

        public static TransportGroup Of(FerryType type) => Or(type.Group, TransportGroup.Water);

        public static TransportGroup Of(MonorailType type) => Or(type.Group, TransportGroup.MetroAndLightRail);

        public static TransportGroup Of(RopewayType type) => Or(type.Group, TransportGroup.CableCars);

        public static TransportGroup Of(AirTourType type) => Or(type.Group, TransportGroup.Air);

        public static TransportGroup Of(AirportType type) => Or(type.Group, TransportGroup.Air);

        public static TransportGroup Of(HelicopterServiceType type) => Or(type.Group, TransportGroup.Air);

        public static TransportGroup Of(StreetLiftType type) => Or(type.Group, TransportGroup.Funiculars);

        public static TransportGroup Of(FunicularType type) => Or(type.Group, TransportGroup.Funiculars);

        static TransportGroup Or(TransportGroup stated, TransportGroup byKind) => stated != TransportGroup.Auto ? stated : byKind;
    }
}
