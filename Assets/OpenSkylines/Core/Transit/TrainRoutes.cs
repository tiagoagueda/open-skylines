using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Rail;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Which railway track a train may run on: its kind of line, its gauge and
    /// how it is powered. High-speed trains run on high-speed lines and on
    /// main and commuter lines of their gauge; main-line and commuter trains
    /// never run on high-speed lines, whatever the gauge; metro and light rail
    /// keep to their own track. A gauge changer lets only variable-gauge trains
    /// through, from one of their gauges to the other (as Spain's high-speed
    /// trains do between standard-gauge high-speed lines and Iberian-gauge main
    /// lines). Electric trains need their wire or third rail; diesel and
    /// bi-mode trains run anywhere they fit.
    /// </summary>
    public static class TrainRoutes
    {
        /// <summary>The kind of line a rail transit mode runs on, or null for anything not on railway track.</summary>
        public static RailKind? KindOf(TransitMode mode) => mode switch
        {
            TransitMode.LightRail => RailKind.LightRail,
            TransitMode.Metro => RailKind.Metro,
            TransitMode.CommuterRail => RailKind.Commuter,
            TransitMode.HeavyRail => RailKind.Heavy,
            TransitMode.HighSpeedRail => RailKind.HighSpeed,
            TransitMode.Freight => RailKind.Heavy, // freight trains run on main-line and commuter track (#207)
            TransitMode.RackRailway => RailKind.Rack,
            TransitMode.Maglev => RailKind.Maglev,
            TransitMode.VacuumTube => RailKind.VacuumTube,
            _ => null,
        };

        /// <summary>The gauge a train runs on: its own, or (0) the rules' gauge for its kind of line.</summary>
        public static int GaugeOf(TransitVehicleType type, RailRules rules)
        {
            if (type.GaugeMm > 0) return type.GaugeMm;
            RailKind? kind = KindOf(type.Mode);
            return kind != null && rules != null ? rules.Kind(kind.Value).GaugeMm : Traction.StandardGaugeMm;
        }

        /// <summary>
        /// Whether a train of one kind may run on a line of another. Kinds
        /// other than the main lines keep to their own track, unless their
        /// rules let them onto others (<see cref="RailKindRules.AlsoRunsOn"/>:
        /// rack trains on light-rail and commuter track between rack sections).
        /// Nothing else runs on rack track, a maglev guideway or a vacuum tube.
        /// </summary>
        public static bool KindRunsOn(RailKind train, RailKind track) => train switch
        {
            RailKind.HighSpeed => track == RailKind.HighSpeed || track == RailKind.Heavy || track == RailKind.Commuter,
            RailKind.Heavy or RailKind.Commuter => track == RailKind.Heavy || track == RailKind.Commuter,
            _ => track == train || RailRules.Current.AlsoRunsOn(train, track),
        };

        /// <summary>
        /// Whether railway track of one kind may join another's at a junction
        /// (issue #433): track of the same kind; kinds where some train runs on
        /// both (<see cref="KindRunsOn"/> either way: main lines and high speed,
        /// rack and the adhesion track it runs on, a ruleset's tram-trains
        /// through <see cref="RailKindRules.AlsoRunsOn"/>); or an interchange the
        /// rules allow (<see cref="RailRules.Interchange"/>). Metro track never
        /// joins commuter or main-line track otherwise: the two systems' running
        /// tracks are kept apart outside the depots.
        /// </summary>
        public static bool TracksJoin(RailKind a, RailKind b) =>
            a == b || KindRunsOn(a, b) || KindRunsOn(b, a) || RailRules.Current.Interchange(a, b);

        /// <summary>
        /// Whether a train of these gauges fits a track: either gauge matches,
        /// and a gauge changer takes only trains that have two.
        /// </summary>
        public static bool GaugeFits(int gaugeMm, int secondGaugeMm, int trackGaugeMm, bool gaugeChanger)
        {
            if (gaugeChanger) return secondGaugeMm > 0;
            int track = Traction.TrackGauge(trackGaugeMm);
            return track == Traction.TrackGauge(gaugeMm) || (secondGaugeMm > 0 && track == secondGaugeMm);
        }

        /// <summary>Whether a train with these energy sources can move on a track: its wire, its third rail, or something it carries.</summary>
        public static bool PowerFits(EnergySource energy, EnergySource secondEnergy, bool wired, bool thirdRail, bool gaugeChanger) =>
            gaugeChanger || Fits(energy, wired, thirdRail) || (secondEnergy != EnergySource.None && Fits(secondEnergy, wired, thirdRail));

        static bool Fits(EnergySource e, bool wired, bool thirdRail) => e switch
        {
            EnergySource.OverheadWire => wired,
            EnergySource.ThirdRail => thirdRail,
            EnergySource.None => false,
            _ => true,
        };

        /// <summary>
        /// All three together, for a train of a transit type on a railway lane
        /// (kind of line + 1, as lanes keep it). On a guideway that drives its
        /// trains (maglev, vacuum tube) power is not checked; its trains fit
        /// it whatever their nominal gauge, since nothing else runs there.
        /// </summary>
        public static bool CanRun(TransitVehicleType type, int gaugeMm, byte laneRailKind, int trackGaugeMm, bool wired, bool thirdRail, bool gaugeChanger)
        {
            RailKind? train = KindOf(type.Mode);
            if (train == null) return false;
            // A rack-only locomotive (#427) has no adhesion drive: its train keeps to the rack.
            if (type.RackOnly && (gaugeChanger || laneRailKind != (byte)(RailKind.Rack + 1))) return false;
            bool kind = gaugeChanger || (laneRailKind > 0 && KindRunsOn(train.Value, (RailKind)(laneRailKind - 1)));
            if (kind && !gaugeChanger && RailRules.Current.PoweredGuideway((RailKind)(laneRailKind - 1)))
            {
                return true;
            }

            return kind && GaugeFits(gaugeMm, type.SecondGaugeMm, trackGaugeMm, gaugeChanger) &&
                   PowerFits(type.Energy, type.SecondEnergy, wired, thirdRail, gaugeChanger);
        }
    }

    /// <summary>
    /// Rack locomotives pushing their coaches (issue #427), as on the Brienz
    /// Rothorn, the Schynige Platte and Austria's Schafberg and Schneeberg:
    /// the locomotive is never coupled above its coaches, so they cannot run
    /// away down the rack. It stays at the downhill end: on the climb it pushes
    /// from behind, coming down it leads. Pure rules; the presenter draws the
    /// train by them. Its speed on the rack is the rack's
    /// (<see cref="RackSystemRules.RackSpeed"/>, the lane's limit) or the
    /// locomotive's own top speed, whichever is lower.
    /// </summary>
    public static class RackTrains
    {
        /// <summary>Rise over the train's length, metres, below which it counts as level: the locomotive keeps its end (stations, sidings).</summary>
        public const float LevelRise = 0.5f;

        /// <summary>
        /// Whether a pushing train's locomotive is at its front, going this way:
        /// at the front when the front is the lower end (descending), at the back
        /// when it climbs; on the level where it was (<paramref name="wasAtFront"/>).
        /// A train whose locomotive does not push always has it at the front.
        /// </summary>
        public static bool LocoAtFront(bool pushesUphill, float frontHeight, float backHeight, bool wasAtFront)
        {
            if (!pushesUphill) return true;
            float rise = frontHeight - backHeight;
            if (rise > LevelRise) return false;
            if (rise < -LevelRise) return true;
            return wasAtFront;
        }
    }
}
