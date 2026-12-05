using System.Collections.Generic;

namespace OpenSquare.Core.Transport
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
        /// <summary>Where long-distance coaches start, call and lay over: a coach line's depot and a stop of its own (issue #185).</summary>
        CoachTerminal,
        /// <summary>Where freight trains load and unload (issue #208): sidings or a goods shed beside the railway, lorry gates on a road at the back.</summary>
        FreightYard,
    }

    /// <summary>A kind of car park, depot or stop the player places.</summary>
    public sealed class TransportFacilityType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>The first year it can be built, or 0 for any (the HUD greys the tool before it; see <see cref="TransportEra"/>).</summary>
        public int FirstYear;

        public TransportFacilityKind Kind;

        /// <summary>The group its tool is listed in (<see cref="TransportGroups.Of(TransportFacilityType)"/>).</summary>
        public TransportGroup Group;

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

        /// <summary>Stops: whether the bays are off the carriageway (a lay-by, an interchange), so buses stand out of the traffic lane (see <see cref="StopBerths"/>).</summary>
        public bool OffStreet;

        /// <summary>Stops: an opportunity charger for battery buses laying over there (a pantograph mast at a terminus, #189), kW; 0 for none. It draws from the power network.</summary>
        public int ChargerKw;

        /// <summary>
        /// Stops: a bus rapid transit station (issue #421): a platform at the bus floor's
        /// height, so people step on and off without steps or ramps, and tickets checked
        /// at the station's gates, so they board at every door without paying the
        /// driver. Both shorten the dwell (<see cref="Transit.StopBoarding"/>).
        /// </summary>
        public bool LevelBoarding;
        public bool OffBoardFares;

        /// <summary>
        /// Stops: coaches call here as well as buses (an interchange's coach bays, #431).
        /// Coach lines call only at these, at coach terminals and at stops in a hub with a
        /// railway station or coach terminal (<see cref="Transit.CoachLinks.MayCall"/>).
        /// </summary>
        public bool CoachStop;

        /// <summary>Trams a tram depot holds.</summary>
        public int TramBays;

        /// <summary>Trains a rail depot holds.</summary>
        public int TrainBays;

        /// <summary>
        /// Rail depots: the kinds of line its yards serve (issue #433), as the
        /// line tool's words (<c>metro</c>, <c>light_rail</c>, <c>commuter</c>,
        /// <c>intercity</c>, <c>high_speed</c>, <c>rack</c>, <c>maglev</c>,
        /// <c>vacuum_tube</c>), one yard each; null (the key left out) for a
        /// depot of the old kind, which runs every train. Systems do not share
        /// a yard: a combined site lists a yard per system, its tracks kept
        /// apart, and each counts as a depot of its own system
        /// (<see cref="Transit.DepotYards"/>).
        /// </summary>
        public string[] Yards;

        /// <summary>What it needs before anything runs (issue #609), the words of <see cref="TransportNeeds"/>; null (the key left out) for nothing.</summary>
        public string[] Needs;

        /// <summary>Rail depots with yards: the trains each yard holds, in the order of <see cref="Yards"/>; left out, every yard may use all of <see cref="TrainBays"/>.</summary>
        public int[] YardBays;

        /// <summary>What it draws from the city's grid itself, kW (a depot's workshops, wash and stabling: #433); 0 for nothing.</summary>
        public int PowerKw;

        /// <summary>The sound power of its yard and sheds, dB(A) (shunting, the wash, compressors: #433); 0 for none. Underground depots make none at the street.</summary>
        public float NoiseDb;

        /// <summary>Rail stations: airlocks between the platform and the vacuum tube's pods (#420); vacuum-tube lines call only where there are some.</summary>
        public int Airlocks;

        /// <summary>Coaches a coach terminal keeps (they lay over in its coach park between runs).</summary>
        public int CoachBays;

        /// <summary>Rail stations: the platform's length beside the track, metres; the longest train its lines may run.</summary>
        public float PlatformMetres;

        /// <summary>A platform's width (the rail-platform sections), and the gap between it and the station building, metres.</summary>
        public const float PlatformWidth = 6f, PlatformGap = 0.5f;

        /// <summary>
        /// Rail stations: underground (issue #203), a box dug round tunnelled
        /// track with its platforms inside, reached by stair heads at street
        /// level (the model, <see cref="Width"/> and <see cref="Depth"/> are a
        /// stair head's). See Core/Underground/UndergroundStations.cs.
        /// Rail depots too (issue #433): an underground depot is the same box
        /// round its tunnelled track, its stabling roads inside
        /// (<see cref="PlatformMetres"/> long), the stair heads its staff
        /// access and ventilation shafts.
        /// </summary>
        public bool BelowGround;

        /// <summary>
        /// Freight yards (issue #208, docs/TRANSIT.md "Freight yards"): the
        /// sidings beside the running line, and each one's length, metres. A
        /// freight train that fits in them (<see cref="Transit.FreightYard.TrainsHeld"/>)
        /// stands there while its wagons are worked, off the track the
        /// passenger trains need; otherwise it stands on the running line.
        /// </summary>
        public int Sidings;
        public float SidingMetres;

        /// <summary>Freight yards: lorries loaded or unloaded at once, at the gates on the road side.</summary>
        public int LorryGates;

        /// <summary>Freight yards: seconds each wagon adds to a train's loading or unloading (how the yard is worked: reach stackers, forklifts).</summary>
        public int SecondsPerWagon;

        /// <summary>A freight yard (<see cref="TransportFacilityKind.FreightYard"/>).</summary>
        public bool IsFreightYard => Kind == TransportFacilityKind.FreightYard;

        /// <summary>A rail station underground (<see cref="BelowGround"/>), or an underground depot built the same way (issue #433, <see cref="IsUndergroundDepot"/>): a box round tunnelled track, placed and saved as a station's.</summary>
        public bool IsUndergroundStation => (Kind == TransportFacilityKind.RailStation || Kind == TransportFacilityKind.RailDepot) && BelowGround;

        /// <summary>An underground depot (issue #433): built as an underground station's box (<see cref="IsUndergroundStation"/>), but a depot.</summary>
        public bool IsUndergroundDepot => Kind == TransportFacilityKind.RailDepot && BelowGround;

        /// <summary>How much further from the track the building stands for its platform.</summary>
        public float PlatformSetBack => PlatformMetres > 0f ? PlatformWidth + PlatformGap : 0f;

        /// <summary>People working there.</summary>
        public int Jobs;

        /// <summary>Where a line's vehicles are kept and its runs start: a bus, tram or train depot, or a coach terminal.</summary>
        public bool IsDepot => Kind == TransportFacilityKind.BusDepot || Kind == TransportFacilityKind.TramDepot || Kind == TransportFacilityKind.RailDepot || Kind == TransportFacilityKind.CoachTerminal;

        /// <summary>Where a line's vehicles call: a bus stop (trams too, beside their track), a rail station or a coach terminal.</summary>
        public bool IsStop => Kind == TransportFacilityKind.BusStop || Kind == TransportFacilityKind.RailStation || Kind == TransportFacilityKind.CoachTerminal;

        /// <summary>Whether it stands on the railway rather than the road: its gate or platform faces railway track.</summary>
        public bool IsRail => Kind == TransportFacilityKind.RailDepot || Kind == TransportFacilityKind.RailStation || Kind == TransportFacilityKind.FreightYard;

        /// <summary>Vehicles of lines it holds: buses (and trolleybuses), trams, trains or coaches.</summary>
        public int LineBays => BusBays + TramBays + TrainBays + CoachBays;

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
    /// The car parks, depots, stops and stations in play. They are package
    /// data (issue #79, <see cref="TransportContent"/>): the base game's are
    /// in <c>core.transport/transport/facilities.toml</c>, sized to their
    /// models in core.europe-starter, -transit and -railways (a test keeps
    /// the two in step): 2.5 x 5.0 m bays off 6 m aisles, 40 buses in a
    /// depot. Mods add types and retune these.
    /// </summary>
    public static class TransportCatalog
    {
        public const string StarterPack = "core.europe-starter";
        public const string TransitPack = "core.europe-transit";
        public const string RailwaysPack = "core.europe-railways";

        /// <summary>Most basement levels an underground car park may have (deeper ones are rare and need special works).</summary>
        public const int MaxUndergroundLevels = 5;

        /// <summary>The types in play, in catalogue order (what the tools offer).</summary>
        public static IReadOnlyList<TransportFacilityType> Types => TransportContent.Current.Facilities.All;

        /// <summary>The type with this id, or null.</summary>
        public static TransportFacilityType Type(string id) => TransportContent.Current.Facilities.Find(id);
    }
}
