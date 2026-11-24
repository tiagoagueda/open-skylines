using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transport
{
    /// <summary>What a placed transport facility does. Part of the save format.</summary>
    public enum TransportFacilityKind : byte
    {
        /// <summary>Bays on open ground.</summary>
        SurfaceParking,
        /// <summary>A multi-storey car park above ground.</summary>
        ParkingGarage,
        /// <summary>Parking levels below ground, the player choosing how many.</summary>
        UndergroundParking,
        /// <summary>Where buses are kept, cleaned and repaired, and where their runs start and end.</summary>
        BusDepot,
        /// <summary>A place on a road where buses stop, with or without a shelter. Trams call at one beside their track.</summary>
        BusStop,
        /// <summary>Where trams are kept and repaired, on tram track; it feeds its lines' wires (a traction substation).</summary>
        TramDepot,
        /// <summary>Where trains are kept and maintained, its gate on railway track.</summary>
        RailDepot,
        /// <summary>A station beside railway track, where trains call.</summary>
        RailStation,
    }

    /// <summary>A kind of car park, depot or stop the player places.</summary>
    public sealed class TransportFacilityType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        public TransportFacilityKind Kind;

        /// <summary>The model, as &lt;package id&gt;/&lt;asset id&gt;.</summary>
        public string AssetId;

        /// <summary>Its entry in the ruleset's <c>transport_facilities</c> table (see <see cref="TransportRules"/>).</summary>
        public string CostKey;

        /// <summary>Footprint along the model's X (width) and Z (depth, the front facing +Z), metres.</summary>
        public float Width;
        public float Depth;

        /// <summary>Car parks: bays on each level.</summary>
        public int SpacesPerLevel;

        /// <summary>Car parks: levels as placed by default, and the range the player may choose (the same for all but underground car parks).</summary>
        public int DefaultLevels = 1;
        public int MinLevels = 1;
        public int MaxLevels = 1;

        /// <summary>Underground car parks: metres from one basement floor to the next.</summary>
        public float LevelHeight;

        /// <summary>Depots: buses held. Stops: buses that can stop at once.</summary>
        public int BusBays;
        public int StopBays;

        /// <summary>Trams a tram depot holds.</summary>
        public int TramBays;

        /// <summary>Trains a rail depot holds.</summary>
        public int TrainBays;

        /// <summary>Rail stations: the platform's length beside the track, metres; the longest train its lines may run.</summary>
        public float PlatformMetres;

        /// <summary>A platform's width (the rail-platform sections), and the gap between it and the station building, metres.</summary>
        public const float PlatformWidth = 6f, PlatformGap = 0.5f;

        /// <summary>How much further from the track the building stands for its platform.</summary>
        public float PlatformSetBack => PlatformMetres > 0f ? PlatformWidth + PlatformGap : 0f;

        /// <summary>People working there.</summary>
        public int Jobs;

        /// <summary>Where a line's vehicles are kept and its runs start: a bus or a tram depot.</summary>
        public bool IsDepot => Kind == TransportFacilityKind.BusDepot || Kind == TransportFacilityKind.TramDepot || Kind == TransportFacilityKind.RailDepot;

        /// <summary>Where a line's vehicles call: a bus stop (trams too, beside their track) or a rail station.</summary>
        public bool IsStop => Kind == TransportFacilityKind.BusStop || Kind == TransportFacilityKind.RailStation;

        /// <summary>Whether it stands on the railway rather than the road: its gate or platform faces railway track.</summary>
        public bool IsRail => Kind == TransportFacilityKind.RailDepot || Kind == TransportFacilityKind.RailStation;

        /// <summary>Vehicles of lines it holds: buses (and trolleybuses), trams or trains.</summary>
        public int LineBays => BusBays + TramBays + TrainBays;

        public bool IsParking => Kind == TransportFacilityKind.SurfaceParking || Kind == TransportFacilityKind.ParkingGarage || Kind == TransportFacilityKind.UndergroundParking;
        public bool IsUnderground => Kind == TransportFacilityKind.UndergroundParking;

        /// <summary>The levels the player may ask for, clamped to the type's range; 0 means the default.</summary>
        public int ClampLevels(int levels) => levels <= 0 ? DefaultLevels : System.Math.Max(MinLevels, System.Math.Min(MaxLevels, levels));

        /// <summary>Car bays with this many levels.</summary>
        public int Spaces(int levels) => SpacesPerLevel * ClampLevels(levels);

        /// <summary>Underground car parks: how deep the lowest floor's foundations go, metres (levels plus a 1.5 m raft).</summary>
        public float DepthBelowGround(int levels) => IsUnderground ? ClampLevels(levels) * LevelHeight + 1.5f : 0f;
    }

    /// <summary>
    /// The car parks, bus depots and bus stops of the base game, sized to
    /// their models in core.europe-starter (a test keeps the two in step):
    /// 2.5 x 5.0 m bays off 6 m aisles, 40 buses in a depot. Content
    /// definitions will replace this table, as for utilities.
    /// </summary>
    public static class TransportCatalog
    {
        public const string StarterPack = "core.europe-starter";
        public const string TransitPack = "core.europe-transit";
        public const string RailwaysPack = "core.europe-railways";

        /// <summary>Most basement levels an underground car park may have (deeper ones are rare and need special works).</summary>
        public const int MaxUndergroundLevels = 5;

        public static readonly IReadOnlyList<TransportFacilityType> Types = new List<TransportFacilityType>
        {
            new TransportFacilityType
            {
                Id = "parking.surface", CostKey = "surface_parking", Name = Translations.Mark("Surface car park, 24 spaces"), Kind = TransportFacilityKind.SurfaceParking,
                AssetId = StarterPack + "/surface-car-park", Width = 18f, Depth = 31.06f, SpacesPerLevel = 24,
            },
            new TransportFacilityType
            {
                Id = "parking.garage", CostKey = "parking_garage", Name = Translations.Mark("Multi-storey car park, 280 spaces"), Kind = TransportFacilityKind.ParkingGarage,
                AssetId = StarterPack + "/multi-storey-car-park", Width = 32.2f, Depth = 48.7f, SpacesPerLevel = 56,
                DefaultLevels = 5, MinLevels = 5, MaxLevels = 5, Jobs = 2,
            },
            new TransportFacilityType
            {
                Id = "parking.underground", CostKey = "underground_parking", Name = Translations.Mark("Underground car park, 76 spaces a level"), Kind = TransportFacilityKind.UndergroundParking,
                AssetId = StarterPack + "/underground-car-park", Width = 40f, Depth = 50f, SpacesPerLevel = 76,
                DefaultLevels = 2, MinLevels = 1, MaxLevels = MaxUndergroundLevels, LevelHeight = 3f, Jobs = 2,
            },
            new TransportFacilityType
            {
                Id = "bus.depot", CostKey = "bus_depot", Name = Translations.Mark("Bus depot, 40 buses"), Kind = TransportFacilityKind.BusDepot,
                AssetId = StarterPack + "/bus-depot", Width = 72.06f, Depth = 80f, BusBays = 40, Jobs = 120,
            },
            new TransportFacilityType
            {
                Id = "bus.stop", CostKey = "bus_stop", Name = Translations.Mark("Bus stop"), Kind = TransportFacilityKind.BusStop,
                AssetId = StarterPack + "/bus-stop-pole", Width = 0.46f, Depth = 1.07f, StopBays = 1,
            },
            new TransportFacilityType
            {
                Id = "bus.shelter", CostKey = "bus_shelter", Name = Translations.Mark("Bus stop with a shelter"), Kind = TransportFacilityKind.BusStop,
                AssetId = StarterPack + "/bus-shelter", Width = 4.2f, Depth = 1.65f, StopBays = 1,
            },
            new TransportFacilityType
            {
                Id = "tram.depot", CostKey = "tram_depot", Name = Translations.Mark("Tram depot, 12 trams"), Kind = TransportFacilityKind.TramDepot,
                AssetId = StarterPack + "/tram-depot", Width = 44.06f, Depth = 76f, TramBays = 12, Jobs = 90,
            },
            new TransportFacilityType
            {
                Id = "rail.station", CostKey = "rail_station", Name = Translations.Mark("Rail station, 160 m platform"), Kind = TransportFacilityKind.RailStation,
                AssetId = TransitPack + "/rail-station", Width = 18.8f, Depth = 13f, Jobs = 6, PlatformMetres = 160f,
            },
            new TransportFacilityType
            {
                Id = "rail.station.main", CostKey = "rail_station_main", Name = Translations.Mark("Main rail station, 240 m platform"), Kind = TransportFacilityKind.RailStation,
                AssetId = TransitPack + "/rail-station", Width = 18.8f, Depth = 13f, Jobs = 6, PlatformMetres = 240f,
            },
            new TransportFacilityType
            {
                Id = "rail.depot", CostKey = "rail_depot", Name = Translations.Mark("Train depot, 6 trains"), Kind = TransportFacilityKind.RailDepot,
                AssetId = RailwaysPack + "/train-depot", Width = 136f, Depth = 18f, TrainBays = 6, Jobs = 40,
            },
        };

        public static TransportFacilityType Type(string id) => Types.FirstOrDefault(t => t.Id == id);
    }
}
