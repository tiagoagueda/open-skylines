using System.Collections.Generic;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Which rail stations take which trains (issue #209): a train calls only
    /// where the platform is as long as the whole train, coupled units and all.
    /// The surface stations, shortest platform first, are the 160 m station,
    /// the 240 m main station and the 400 m high-speed station; a line's
    /// stations are checked against its trains when it is made or its vehicle
    /// changes (TransportEditor), and imported lines get a station their
    /// trains fit (<see cref="ForMode"/>). See docs/TRANSIT.md, "High-speed
    /// lines and stations".
    /// </summary>
    public static class RailStations
    {
        /// <summary>How much longer than its platform a train may be, metres: buffers and couplings overhang the ends.</summary>
        public const float ToleranceMetres = 0.5f;

        /// <summary>The station a high-speed line gets where none stands.</summary>
        public const string HighSpeedStation = "rail.station.highspeed";

        /// <summary>Whether a train this long fits the station's platform; anything that is no station with platforms takes it.</summary>
        public static bool Fits(TransportFacilityType station, float trainMetres) =>
            station == null || station.PlatformMetres <= 0f || trainMetres <= station.PlatformMetres + ToleranceMetres;

        /// <summary>Whether the station's platform takes this train (a road vehicle always fits).</summary>
        public static bool Fits(TransportFacilityType station, TransitVehicleType train) =>
            train == null || TrainRoutes.KindOf(train.Mode) == null || Fits(station, train.LengthMetres);

        /// <summary>
        /// Whether a line of this kind may call at the station (issue #420): a
        /// vacuum tube's pods only where there are airlocks between the tube and
        /// the platform (<see cref="Rail.RailKindRules.Airlocks"/>,
        /// <see cref="TransportFacilityType.Airlocks"/>); every other train anywhere.
        /// </summary>
        public static bool CallsAt(TransportFacilityType station, TransitMode mode) =>
            station == null || station.Kind != TransportFacilityKind.RailStation || !(TrainRoutes.KindOf(mode) is Rail.RailKind kind) ||
            !Rail.RailRules.Current.NeedsAirlocks(kind) || station.Airlocks > 0;

        /// <summary>The surface rail stations of the catalog, shortest platform first (ties in catalog order).</summary>
        public static List<TransportFacilityType> Surface()
        {
            var list = new List<TransportFacilityType>();
            foreach (TransportFacilityType t in TransportCatalog.Types)
            {
                if (t.Kind == TransportFacilityKind.RailStation && !t.BelowGround && t.PlatformMetres > 0f && t.Airlocks == 0) list.Add(t);
            }

            // A stable insertion sort: the catalog's order among equal platforms.
            for (int i = 1; i < list.Count; i++)
            {
                TransportFacilityType x = list[i];
                int j = i - 1;
                while (j >= 0 && list[j].PlatformMetres > x.PlatformMetres)
                {
                    list[j + 1] = list[j];
                    j--;
                }

                list[j + 1] = x;
            }

            return list;
        }

        /// <summary>The surface station with the shortest platform a train this long fits, or null when none is long enough.</summary>
        public static TransportFacilityType ShortestFor(float trainMetres)
        {
            foreach (TransportFacilityType t in Surface())
            {
                if (Fits(t, trainMetres)) return t;
            }

            return null;
        }

        /// <summary>
        /// The station a line of this kind gets where it has none (an imported
        /// real line): the high-speed station for high-speed lines, so their
        /// coupled trains fit later too; otherwise the shortest platform the
        /// kind's first train fits, and the plain station when none does.
        /// </summary>
        public static TransportFacilityType ForMode(TransitMode mode)
        {
            if (mode == TransitMode.HighSpeedRail && TransportCatalog.Type(HighSpeedStation) is TransportFacilityType hs)
            {
                return hs;
            }

            TransitVehicleType first = TransitVehicleCatalog.DefaultFor(mode);
            return (first != null ? ShortestFor(first.LengthMetres) : null) ?? TransportCatalog.Type("rail.station");
        }
    }
}
