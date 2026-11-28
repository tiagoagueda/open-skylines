namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Every kind of public transport the game knows, road and otherwise. The
    /// transit model (lines, stops, timetables, vehicles, operators, fares,
    /// passengers) is the same for all of them; only the guideway a vehicle
    /// runs on and a few defaults differ. Buses run first; the rest reuse the
    /// same rules when their networks exist. Part of the save format.
    /// </summary>
    public enum TransitMode : byte
    {
        Bus,
        Trolleybus,
        Coach,
        Tram,
        LightRail,
        Metro,
        CommuterRail,
        HeavyRail,
        HighSpeedRail,
        Ferry,
        CableCar,
        /// <summary>Two counterbalanced cars hauled up a slope on one cable (Core/Transit/Funiculars.cs).</summary>
        Funicular,
        /// <summary>Freight trains carrying the economy's goods on main-line track (issue #207, Core/Transit/RailFreight.cs); no passengers.</summary>
        Freight,
        /// <summary>Trains on a beam held up on piers (issue #199, Core/Transit/Monorails.cs).</summary>
        Monorail,
        /// <summary>Rack (cog) railway trains (issue #427): rack track on the steep stretches (<see cref="Rail.RailKind.Rack"/>), adhesion track between.</summary>
        RackRailway,
        /// <summary>Maglev trains on their own guideway (issue #420, <see cref="Rail.RailKind.Maglev"/>).</summary>
        Maglev,
        /// <summary>Pods in a vacuum tube (issue #420, hyperloop-style, <see cref="Rail.RailKind.VacuumTube"/>).</summary>
        VacuumTube,
    }

    /// <summary>What a mode's vehicles run on.</summary>
    public enum Guideway : byte
    {
        Road,
        Rail,
        Water,
        Cable,
        /// <summary>A monorail's beam on piers.</summary>
        Beam,
    }

    /// <summary>Defaults per mode that are not part of a vehicle type.</summary>
    public static class TransitModes
    {
        public static Guideway GuidewayOf(TransitMode mode) => mode switch
        {
            TransitMode.Bus or TransitMode.Trolleybus or TransitMode.Coach => Guideway.Road,
            TransitMode.Ferry => Guideway.Water,
            TransitMode.CableCar => Guideway.Cable,
            TransitMode.Monorail => Guideway.Beam,
            _ => Guideway.Rail,
        };

        /// <summary>
        /// How far people walk to a stop of this mode, metres (straight line).
        /// People walk further to faster, rarer modes, as surveys find: about
        /// 400 m to a bus stop, 800 m to a metro or railway station.
        /// </summary>
        public static float WalkReachMetres(TransitMode mode) => mode switch
        {
            TransitMode.Bus or TransitMode.Trolleybus or TransitMode.Tram or TransitMode.Funicular => 500f,
            TransitMode.Coach or TransitMode.Ferry or TransitMode.CableCar => 800f,
            TransitMode.LightRail or TransitMode.Metro or TransitMode.Monorail => 900f,
            _ => 1200f,
        };

        /// <summary>
        /// The least time a vehicle rests at the end of the line before it sets
        /// off again (driver's break, timetable recovery), seconds.
        /// </summary>
        public static int MinLayoverSeconds(TransitMode mode) => mode switch
        {
            TransitMode.Bus or TransitMode.Trolleybus or TransitMode.Tram => 180,
            TransitMode.Metro or TransitMode.LightRail or TransitMode.Monorail => 120,
            TransitMode.Coach or TransitMode.Ferry => 600,
            TransitMode.CableCar => 0,
            _ => 300,
        };

        /// <summary>Layover as a share of the running time, basis points: buses lose time in traffic, so get more recovery.</summary>
        public static int LayoverShareBp(TransitMode mode) => GuidewayOf(mode) == Guideway.Road ? 1_200 : 800;

        /// <summary>The ruleset's <c>networks</c> part for the mode (network <c>transit</c> for road and water, <c>rail</c> for rails).</summary>
        public static (string network, string part) RulesetPart(TransitMode mode) => mode switch
        {
            TransitMode.Bus or TransitMode.Trolleybus => ("transit", "bus"),
            TransitMode.Coach => ("transit", "coach"),
            TransitMode.Ferry => ("transit", "ferry"),
            TransitMode.CableCar => ("transit", "cable"),
            TransitMode.Tram => ("rail", "tram"),
            TransitMode.Funicular => ("rail", "funicular"),
            // A monorail has no ruleset part of its own yet (its types and prices are in the code); light rail's is the nearest.
            TransitMode.LightRail or TransitMode.Monorail => ("rail", "light_rail"),
            TransitMode.Metro => ("rail", "metro"),
            TransitMode.CommuterRail => ("rail", "commuter"),
            TransitMode.HighSpeedRail => ("rail", "high_speed"),
            // Any other train: its kind of track's part ("rack", "maglev", "vacuum_tube"), as the rail rules name them.
            _ => TrainRoutes.KindOf(mode) is Rail.RailKind kind && kind != Rail.RailKind.Heavy ? Rail.RailRules.RulesetPart(kind) : ("rail", "heavy"),
        };
    }
}
