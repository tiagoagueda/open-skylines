using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Core.Air
{
    /// <summary>
    /// A runway as the flights see it (issue #220): its two ends on the centre
    /// line, map metres, its height above sea level and its width. Planes use
    /// it either way, into the wind: "from A" means rolling from end A
    /// (<see cref="X0"/>, <see cref="Z0"/>) towards end B.
    /// </summary>
    public struct Runway
    {
        public double X0, Z0, X1, Z1;

        /// <summary>Height of its surface, metres above sea level.</summary>
        public double Elevation;

        /// <summary>Width of the paved runway, metres (45 for an airliner runway).</summary>
        public double Width;

        public Runway(double x0, double z0, double x1, double z1, double elevation, double width = 45)
        {
            X0 = x0;
            Z0 = z0;
            X1 = x1;
            Z1 = z1;
            Elevation = elevation;
            Width = width;
        }

        public double Length => Math.Sqrt((X1 - X0) * (X1 - X0) + (Z1 - Z0) * (Z1 - Z0));

        /// <summary>The end planes start their roll from (and land at) when using it from A or from B.</summary>
        public FlightPoint Start(bool fromA) => fromA ? new FlightPoint(X0, Elevation, Z0) : new FlightPoint(X1, Elevation, Z1);

        /// <summary>Unit ground direction planes roll in when using it from A or from B.</summary>
        public void Direction(bool fromA, out double ux, out double uz)
        {
            double l = Length;
            ux = l > 1e-9 ? (X1 - X0) / l : 0;
            uz = l > 1e-9 ? (Z1 - Z0) / l : 1;
            if (!fromA)
            {
                ux = -ux;
                uz = -uz;
            }
        }

        public FlightPoint Middle => new FlightPoint((X0 + X1) * 0.5, Elevation, (Z0 + Z1) * 0.5);
    }

    /// <summary>
    /// Where a plane parks at an airport (issue #220): where its nose stops
    /// (the stop bar), map metres, the way the nose points (radians clockwise from north) and,
    /// when the stand is small, the widest wingspan it takes (0: any).
    /// </summary>
    public struct Stand
    {
        public double X, Y, Z, Yaw;
        public double MaxWingspan;

        public Stand(double x, double y, double z, double yaw, double maxWingspan = 0)
        {
            X = x;
            Y = y;
            Z = z;
            Yaw = yaw;
            MaxWingspan = maxWingspan;
        }

        public FlightPoint Point => new FlightPoint(X, Y, Z);

        /// <summary>Where a plane of this type stands parked: its middle (the model's origin), half its length behind the nose.</summary>
        public FlightPoint ParkedAt(AircraftType type) =>
            Point.Moved(Math.Sin(Yaw), Math.Cos(Yaw), -(type != null ? type.Length * 0.5 : 0));

        public bool Takes(AircraftType type) => !(MaxWingspan > 0) || type.Wingspan <= MaxWingspan + 1e-6;
    }

    /// <summary>
    /// An airport as its flights see it (issue #220): its runways and stands,
    /// optionally the taxiway planes keep to between them (a line through the
    /// apron and along the runway, map metres) and the air routes it is linked
    /// to the outside by (bearings in degrees clockwise from north, issue #223;
    /// none: straight out along the runway). The airports (#219) report these
    /// through an <see cref="IAirfieldSource"/>; <see cref="FixedAirfields"/>
    /// stands in for tests and until they do. Its <see cref="Id"/> must be
    /// stable across saves (the airport's persistent id).
    /// </summary>
    public sealed class Airfield
    {
        public long Id;
        public readonly List<Runway> Runways = new List<Runway>();
        public readonly List<Stand> Stands = new List<Stand>();
        public readonly List<FlightPoint> Taxiway = new List<FlightPoint>();
        public readonly List<double> RouteBearings = new List<double>();

        /// <summary>
        /// Take-offs and landings an hour of the movement clock, both together;
        /// 0 for what its runways handle in a day by the economy's reckoning
        /// (<see cref="AirLinkCapacity.MovementsPerRunwayPerDay"/>) spread over
        /// <see cref="FlightPlans.FlyingHoursPerDay"/> hours.
        /// </summary>
        public double MovementsPerHour;

        /// <summary>
        /// The planes it takes, as &lt;package id&gt;/&lt;asset id&gt; (the city's
        /// airports: those its type and runway are built for, #219); empty for
        /// any plane whose runs fit its runway (<see cref="AircraftType.Suits"/>).
        /// </summary>
        public readonly List<string> Aircraft = new List<string>();

        public Airfield(long id) => Id = id;

        /// <summary>Whether it takes planes of that type (<see cref="Aircraft"/>).</summary>
        public bool Takes(AircraftType type)
        {
            if (Aircraft.Count == 0) return true;
            foreach (string id in Aircraft)
            {
                if (string.Equals(id, type.FullId, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        /// <summary>The longest runway's index, -1 without runways (the first of equal ones).</summary>
        public int LongestRunway
        {
            get
            {
                int best = -1;
                for (int i = 0; i < Runways.Count; i++)
                {
                    if (best < 0 || Runways[i].Length > Runways[best].Length + 1e-6) best = i;
                }

                return best;
            }
        }

        /// <summary><see cref="MovementsPerHour"/>, or its default when that is 0.</summary>
        public double MovementsPerHourOrDefault
        {
            get
            {
                if (MovementsPerHour > 0) return MovementsPerHour;
                int longest = LongestRunway;
                if (longest < 0) return 0;
                double perDay = Runways.Count * (double)AirLinkCapacity.MovementsPerRunwayPerDay((int)Runways[longest].Length);
                return perDay / FlightPlans.FlyingHoursPerDay;
            }
        }

        /// <summary>The middle of the stands (the apron), or of the longest runway when it has none.</summary>
        public FlightPoint Apron
        {
            get
            {
                if (Stands.Count == 0) return LongestRunway >= 0 ? Runways[LongestRunway].Middle : new FlightPoint(0, 0, 0);
                double x = 0, y = 0, z = 0;
                foreach (Stand s in Stands)
                {
                    x += s.X;
                    y += s.Y;
                    z += s.Z;
                }

                return new FlightPoint(x / Stands.Count, y / Stands.Count, z / Stands.Count);
            }
        }
    }

    /// <summary>Where the airports come from: the airports (#219) implement it; <see cref="FixedAirfields"/> for tests.</summary>
    public interface IAirfieldSource
    {
        /// <summary>Changes whenever an airport is built, changed or removed.</summary>
        int Version { get; }

        /// <summary>Adds every airport, in a fixed order (by id).</summary>
        void GetAirfields(List<Airfield> into);
    }

    /// <summary>A fixed list of airports, for tests and the console until the airports report theirs.</summary>
    public sealed class FixedAirfields : IAirfieldSource
    {
        readonly List<Airfield> m_Airfields = new List<Airfield>();

        public int Version { get; private set; }

        public void Set(IEnumerable<Airfield> airfields)
        {
            m_Airfields.Clear();
            if (airfields != null) m_Airfields.AddRange(airfields);
            m_Airfields.Sort((a, b) => a.Id.CompareTo(b.Id));
            Version++;
        }

        public void Add(Airfield airfield)
        {
            m_Airfields.RemoveAll(a => a.Id == airfield.Id);
            m_Airfields.Add(airfield);
            m_Airfields.Sort((a, b) => a.Id.CompareTo(b.Id));
            Version++;
        }

        public void GetAirfields(List<Airfield> into) => into.AddRange(m_Airfields);
    }

    /// <summary>The map's rectangle, map metres: flights join and leave their air routes <see cref="FlightPlans.EdgeMarginM"/> beyond it.</summary>
    public struct FlightBounds
    {
        public double MinX, MinZ, MaxX, MaxZ;

        public FlightBounds(double minX, double minZ, double maxX, double maxZ)
        {
            MinX = minX;
            MinZ = minZ;
            MaxX = maxX;
            MaxZ = maxZ;
        }
    }

    /// <summary>What a plane is doing (issue #220), in the order of a visit: it lands, parks, leaves.</summary>
    public enum FlightPhase : byte
    {
        /// <summary>Flying in from its air route at the map edge, down the glide slope to the runway.</summary>
        Approach,

        /// <summary>On the runway from touchdown, braking to taxiing speed.</summary>
        Landing,

        /// <summary>From the runway to its stand.</summary>
        TaxiIn,

        /// <summary>Parked, turned round: unloaded, cleaned, fuelled, boarded.</summary>
        AtStand,

        /// <summary>Pushed back off the stand by a tug, tail first.</summary>
        Pushback,

        /// <summary>To the holding point beside the runway's end.</summary>
        TaxiOut,

        /// <summary>Waiting at the holding point for the runway to be clear.</summary>
        Holding,

        /// <summary>Onto the runway and lined up on the centre line.</summary>
        LineUp,

        /// <summary>The take-off run, to lift-off.</summary>
        TakeOffRoll,

        /// <summary>Climbing out to its air route; gone at the map edge.</summary>
        Climb,
    }

    /// <summary>
    /// A kind of plane as the flights need it (issue #220), from a vehicle
    /// asset with mode "air" and role "aircraft" fast enough to need a runway
    /// (<see cref="FixedWingKmh"/>; helicopters and balloons are slower):
    /// size, speeds, take-off and landing runs, noise and turnaround.
    /// Speeds are worked out from the asset's top speed: rotation at about a
    /// third of it (an airliner's 145 knots), the approach a little slower,
    /// the climb at most 250 knots (the limit below 10 000 ft).
    /// </summary>
    public sealed class AircraftType
    {
        /// <summary>Slowest top speed of a plane that takes off from a runway, km/h.</summary>
        public const double FixedWingKmh = 300;

        /// <summary>250 knots, the speed limit below 10 000 ft, m/s.</summary>
        public const double ClimbLimit = 128.6;

        /// <summary>From a sound level at 7.5 m (the assets' noise_db) to sound power over the half sphere above the ground: 10 log10(2 pi 7.5²).</summary>
        public const double PowerFromLevelAt7m5 = 25.5;

        /// <summary>The asset's key (<see cref="AssetCatalog.KeyOf"/>), what saves keep; 0 for a made-up type.</summary>
        public uint Key;

        public string FullId = string.Empty;

        /// <summary>Wingspan (the model's width) and length, metres.</summary>
        public double Wingspan = 34, Length = 38;

        /// <summary>Top speed, m/s.</summary>
        public double TopSpeed = 233;

        /// <summary>On the take-off run, m/s².</summary>
        public double Acceleration = 2;

        /// <summary>On the landing run, m/s².</summary>
        public double Braking = 2;

        /// <summary>Sound level at 7.5 m at take-off power, dB(A).</summary>
        public double NoiseDb = 125;

        /// <summary>Time parked between landing and pushback, seconds of the movement clock.</summary>
        public double TurnaroundSeconds = 1800;

        /// <summary>Speed it lifts off at, m/s.</summary>
        public double RotationSpeed => Math.Max(40, Math.Min(85, 0.32 * TopSpeed));

        /// <summary>Speed on the final approach, m/s.</summary>
        public double ApproachSpeed => 0.95 * RotationSpeed;

        /// <summary>Speed in the climb and while joining or leaving the air route, m/s.</summary>
        public double ClimbSpeed => Math.Max(RotationSpeed, Math.Min(ClimbLimit, 0.62 * TopSpeed));

        /// <summary>Length of the take-off run from standing to lift-off, metres.</summary>
        public double TakeOffRun => RotationSpeed * RotationSpeed / (2 * Math.Max(0.5, Acceleration));

        /// <summary>Length of the landing run from touchdown to taxiing speed, metres.</summary>
        public double LandingRun
        {
            get
            {
                double v = ApproachSpeed, t = FlightPlans.TaxiSpeed;
                return Math.Max(0, v * v - t * t) / (2 * Math.Max(1, Braking));
            }
        }

        /// <summary>Shortest runway it uses: the longer of the take-off and the landing, with their lead-ins and a margin, metres.</summary>
        public double RunwayNeeded =>
            Math.Max(FlightPlans.LineUpM + FlightPlans.LineUpRunM + TakeOffRun, FlightPlans.AimPointM + LandingRun) + FlightPlans.RunwayMarginM;

        /// <summary>Sound power at take-off power, dB(A) re 1 pW.</summary>
        public double SoundPowerDb => NoiseDb + PowerFromLevelAt7m5;

        public bool Suits(in Runway runway) => runway.Length + 1e-6 >= RunwayNeeded;

        /// <summary>A typical narrow-body airliner, for the noise of the flight paths and for tests.</summary>
        public static AircraftType Typical => new AircraftType { FullId = "typical-airliner" };

        /// <summary>The type of a vehicle asset, or null when it is not a plane that needs a runway.</summary>
        public static AircraftType From(CatalogAsset asset)
        {
            AssetDefinition d = asset?.Definition;
            if (d == null || d.Type != BuildingType.Vehicle || d.Mode != VehicleMode.Air) return null;
            if (AssetCatalog.RoleOf(d) != "aircraft" || d.MaxSpeedKmh < FixedWingKmh) return null;
            VehicleSpec s = d.Spec ?? new VehicleSpec();
            return new AircraftType
            {
                Key = asset.Key,
                FullId = asset.FullId ?? string.Empty,
                Wingspan = d.WidthMetres > 0 ? d.WidthMetres : 34,
                Length = d.DepthMetres > 0 ? d.DepthMetres : 38,
                TopSpeed = d.MaxSpeedKmh / 3.6,
                Acceleration = s.AccelerationMs2 > 0 ? s.AccelerationMs2 : 2,
                Braking = s.BrakingMs2 > 0 ? s.BrakingMs2 : 2,
                NoiseDb = s.NoiseDb > 0 ? s.NoiseDb : 120,
                TurnaroundSeconds = s.LoadingMinutes > 0 ? s.LoadingMinutes * 60 : 1800,
            };
        }

        /// <summary>The planes of a catalog offered at a calendar time, by key (so every machine picks alike).</summary>
        public static List<AircraftType> FromCatalog(AssetCatalog catalog, long calendarMs)
        {
            var types = new List<AircraftType>();
            if (catalog == null) return types;
            foreach (CatalogAsset a in catalog.Vehicles)
            {
                AircraftType t = From(a);
                if (t != null && AssetAvailability.IsAvailable(a, calendarMs)) types.Add(t);
            }

            types.Sort((a, b) => a.Key.CompareTo(b.Key));
            return types;
        }

        public override string ToString() => FullId;
    }

    /// <summary>
    /// One plane (issue #220): an agent that lands at an airport, taxis to a
    /// stand, turns round, taxis out, takes off and leaves by an air route.
    /// What is saved: its type, airport, runway and the way it uses it, stand,
    /// air route, phase, place and speed on the phase's path, and time left
    /// waiting. The path itself is derived (<see cref="FlightPlans.PathFor"/>).
    /// </summary>
    public sealed class Aircraft
    {
        public int Id;
        public uint TypeKey;
        public long AirfieldId;
        public int Runway;
        public bool FromA = true;
        public int Stand;

        /// <summary>The air route it came in by or leaves by, degrees clockwise from north.</summary>
        public double RouteBearing;

        public FlightPhase Phase;
        public FlyingAgent Agent;

        /// <summary>Seconds left parked (<see cref="FlightPhase.AtStand"/>).</summary>
        public double Wait;

        /// <summary>Its type (not saved: looked up by <see cref="TypeKey"/>).</summary>
        public AircraftType Type { get; set; }

        /// <summary>The path of the current phase (not saved: rebuilt), null while parked or holding.</summary>
        public FlightPath Path { get; set; }

        /// <summary>On the runway: lining up, rolling for take-off or landing.</summary>
        public bool OnRunway => Phase == FlightPhase.LineUp || Phase == FlightPhase.TakeOffRoll || Phase == FlightPhase.Landing;

        public bool Airborne => Phase == FlightPhase.Approach || Phase == FlightPhase.Climb;

        /// <summary>Keeps its stand: from the start of the approach until pushed back.</summary>
        public bool HoldsStand => Phase <= FlightPhase.Pushback;

        /// <summary>Where it is and which way its nose points: tail first while pushed back; parked at its stand.</summary>
        public FlightPose PoseOn(Airfield airfield)
        {
            if (Path == null || Path.Count == 0)
            {
                if (airfield != null && Stand >= 0 && Stand < airfield.Stands.Count)
                {
                    Stand s = airfield.Stands[Stand];
                    FlightPoint at = s.ParkedAt(Type);
                    if (Phase == FlightPhase.AtStand) return new FlightPose(at.X, at.Y, at.Z, s.Yaw, 0);
                }

                return new FlightPose(0, 0, 0, 0, 0);
            }

            FlightPose p = Agent.Pose(Path);
            if (Phase == FlightPhase.Pushback) return new FlightPose(p.X, p.Y, p.Z, p.Yaw + Math.PI, -p.Pitch);
            // On the ground the nose stays level; the wheels follow the taxiway's slope only.
            return Phase == FlightPhase.Climb || Phase == FlightPhase.Approach ? p : new FlightPose(p.X, p.Y, p.Z, p.Yaw, 0);
        }

        public override string ToString() => $"#{Id} {Type?.FullId ?? TypeKey.ToString()} {Phase} {Agent}";
    }

    /// <summary>
    /// The geometry of flights (issue #220): taxi routes, take-offs and climbs
    /// out to an air route, approaches down the glide slope and landing runs.
    /// Everything a plane flies follows from its airport, runway, direction,
    /// stand, air route and type, so nothing of it is saved. Plain C#.
    /// </summary>
    public static class FlightPlans
    {
        /// <summary>The standard instrument glide slope, degrees.</summary>
        public const double GlideSlopeDegrees = 3;

        /// <summary>How far before the runway the final approach starts (the final approach fix), metres.</summary>
        public const double FinalApproachM = 6000;

        /// <summary>Where on the runway the glide slope meets it, from the end, metres (the aiming point markings).</summary>
        public const double AimPointM = 300;

        /// <summary>Climb gradient after lift-off, rise per metre (8 %, about 4.6°).</summary>
        public const double ClimbGradient = 0.08;

        /// <summary>Straight ahead after lift-off before turning to the air route, metres.</summary>
        public const double ClimbOutM = 2500;

        /// <summary>Descent gradient while joining the approach, rise per metre.</summary>
        public const double DescentGradient = 0.05;

        /// <summary>Height above the runway at which planes join and leave their air routes, metres.</summary>
        public const double RouteHeightM = 1500;

        /// <summary>How far beyond the map's edge planes appear and disappear, metres.</summary>
        public const double EdgeMarginM = 1500;

        /// <summary>Radius of turns in the air, metres (about 25° of bank at 200 knots, a little tight).</summary>
        public const double AirTurnRadiusM = 1200;

        /// <summary>How wide the turn onto the approach swings out, metres beside the centre line.</summary>
        public const double BaseOffsetM = 3000;

        /// <summary>Taxiing speed, m/s (about 20 knots), and the radius of taxiway turns, metres.</summary>
        public const double TaxiSpeed = 10, TaxiTurnRadiusM = 30;

        /// <summary>How far into the runway planes turn onto it, and how far they then roll lining up, metres.</summary>
        public const double LineUpM = 30, LineUpRunM = 30;

        /// <summary>How far from the runway's edge planes hold and turn off, metres.</summary>
        public const double HoldingOffsetM = 60;

        /// <summary>Runway left over at the end of the take-off or landing run, metres.</summary>
        public const double RunwayMarginM = 100;

        /// <summary>How far before the stand planes taxiing in are lined up with it, metres.</summary>
        public const double StandLeadM = 40;

        /// <summary>Speed of a pushback, m/s.</summary>
        public const double PushbackSpeed = 1.5;

        /// <summary>Speeding up and slowing down in the air, m/s², and on the ground while taxiing.</summary>
        public const double AirAccel = 1.0, AirDecel = 0.8, TaxiAccel = 0.5, TaxiDecel = 1.0;

        /// <summary>The hours of a day an airport's daily movements are spread over (fewer at night).</summary>
        public const double FlyingHoursPerDay = 16;

        /// <summary>Most tail wind a runway is used with before planes turn it round, m/s (about 5 knots).</summary>
        public const double TailwindLimit = 2.5;

        /// <summary>Planes join the approach no more often than this on one runway, and take off no more often, seconds.</summary>
        public const double ArrivalSpacingS = 120, DepartureSpacingS = 60;

        /// <summary>A departure does not line up when an arrival is closer than this to touching down, seconds.</summary>
        public const double ArrivalGapS = 75;

        static double Tan(double degrees) => Math.Tan(degrees * Math.PI / 180);

        /// <summary>The side of the runway the apron is on: +1 to the left of the direction from A, -1 to the right.</summary>
        public static int ApronSide(Airfield airfield, in Runway runway)
        {
            runway.Direction(true, out double ux, out double uz);
            FlightPoint apron = airfield.Apron, mid = runway.Middle;
            double left = (apron.X - mid.X) * -uz + (apron.Z - mid.Z) * ux;
            return left < 0 ? -1 : 1;
        }

        /// <summary>The left normal of a direction (ux, uz): (-uz, ux).</summary>
        static void Left(double ux, double uz, out double nx, out double nz)
        {
            nx = -uz;
            nz = ux;
        }

        /// <summary>
        /// Where an air route at <paramref name="bearingDegrees"/> from
        /// <paramref name="from"/> crosses the map's edge, <see cref="EdgeMarginM"/>
        /// beyond it, on the ground (height from <paramref name="from"/>).
        /// </summary>
        public static FlightPoint EdgePoint(FlightPoint from, double bearingDegrees, FlightBounds bounds)
        {
            double a = bearingDegrees * Math.PI / 180, dx = Math.Sin(a), dz = Math.Cos(a);
            double minX = bounds.MinX - EdgeMarginM, maxX = bounds.MaxX + EdgeMarginM, minZ = bounds.MinZ - EdgeMarginM, maxZ = bounds.MaxZ + EdgeMarginM;
            double t = double.PositiveInfinity;
            if (dx > 1e-9) t = Math.Min(t, (maxX - from.X) / dx);
            else if (dx < -1e-9) t = Math.Min(t, (minX - from.X) / dx);
            if (dz > 1e-9) t = Math.Min(t, (maxZ - from.Z) / dz);
            else if (dz < -1e-9) t = Math.Min(t, (minZ - from.Z) / dz);
            if (double.IsInfinity(t) || t < EdgeMarginM) t = EdgeMarginM;
            return new FlightPoint(from.X + dx * t, from.Y, from.Z + dz * t);
        }

        /// <summary>Bearing of a ground direction, degrees clockwise from north, 0 to 360.</summary>
        public static double BearingOf(double dx, double dz)
        {
            double b = Math.Atan2(dx, dz) * 180 / Math.PI;
            return b < 0 ? b + 360 : b;
        }

        /// <summary>The path of a plane's current phase; null while parked or holding (it stands still).</summary>
        public static FlightPath PathFor(Aircraft a, Airfield f, FlightBounds bounds)
        {
            if (a == null || f == null || a.Type == null || a.Runway < 0 || a.Runway >= f.Runways.Count) return null;
            Runway r = f.Runways[a.Runway];
            switch (a.Phase)
            {
                case FlightPhase.Approach: return Approach(f, r, a.FromA, a.RouteBearing, bounds);
                case FlightPhase.Landing: return Landing(r, a.FromA, a.Type);
                case FlightPhase.TaxiIn: return TaxiIn(f, r, a.FromA, a.Type, a.Stand);
                case FlightPhase.Pushback: return Pushback(f, r, a.FromA, a.Type, a.Stand);
                case FlightPhase.TaxiOut:
                case FlightPhase.Holding: return TaxiOut(f, r, a.FromA, a.Type, a.Stand);
                case FlightPhase.LineUp: return LineUp(f, r, a.FromA);
                case FlightPhase.TakeOffRoll: return TakeOffRoll(r, a.FromA, a.Type);
                case FlightPhase.Climb: return Climb(r, a.FromA, a.Type, a.RouteBearing, bounds);
                default: return null;
            }
        }

        /// <summary>The holding point beside the runway's end, on the apron's side.</summary>
        public static FlightPoint HoldingPoint(Airfield f, in Runway r, bool fromA)
        {
            r.Direction(fromA, out double ux, out double uz);
            Left(ux, uz, out double nx, out double nz);
            double side = ApronSide(f, r) * (fromA ? 1 : -1);
            FlightPoint s = r.Start(fromA);
            double off = r.Width * 0.5 + HoldingOffsetM;
            return new FlightPoint(s.X + ux * LineUpM + nx * side * off, r.Elevation, s.Z + uz * LineUpM + nz * side * off);
        }

        /// <summary>Where the take-off run starts, lined up on the centre line.</summary>
        public static FlightPoint RollStart(in Runway r, bool fromA)
        {
            r.Direction(fromA, out double ux, out double uz);
            return r.Start(fromA).Moved(ux, uz, LineUpM + LineUpRunM);
        }

        /// <summary>From the holding point onto the runway, turning onto the centre line.</summary>
        public static FlightPath LineUp(Airfield f, in Runway r, bool fromA)
        {
            r.Direction(fromA, out double ux, out double uz);
            FlightPoint corner = r.Start(fromA).Moved(ux, uz, LineUpM);
            return FlightPath.Rounded(new[] { HoldingPoint(f, r, fromA), corner, RollStart(r, fromA) }, TaxiTurnRadiusM, 5);
        }

        /// <summary>The take-off run, from lined up to lift-off.</summary>
        public static FlightPath TakeOffRoll(in Runway r, bool fromA, AircraftType type)
        {
            r.Direction(fromA, out double ux, out double uz);
            FlightPoint start = RollStart(r, fromA);
            return new FlightPath(new[] { start, start.Moved(ux, uz, type.TakeOffRun) });
        }

        /// <summary>
        /// From lift-off straight ahead for <see cref="ClimbOutM"/>, then a turn
        /// onto the air route (through a point to the side when it lies behind),
        /// climbing at <see cref="ClimbGradient"/> up to <see cref="RouteHeightM"/>,
        /// to where it leaves the map.
        /// </summary>
        public static FlightPath Climb(in Runway r, bool fromA, AircraftType type, double bearing, FlightBounds bounds)
        {
            r.Direction(fromA, out double ux, out double uz);
            FlightPoint lift = RollStart(r, fromA).Moved(ux, uz, type.TakeOffRun);
            double top = r.Elevation + RouteHeightM;
            var corners = new List<FlightPoint> { lift };
            FlightPoint c1 = lift.Moved(ux, uz, ClimbOutM, ClimbOutM * ClimbGradient);
            corners.Add(c1);
            // The route leaves from the airport (as arrivals come in to it), not from where the climb turns.
            FlightPoint exit = EdgePoint(r.Middle, bearing, bounds);
            double ex = exit.X - c1.X, ez = exit.Z - c1.Z;
            if (ex * ux + ez * uz < 0)
            {
                // The route lies behind: turn out to the side it is on first.
                Left(ux, uz, out double nx, out double nz);
                double side = ex * nx + ez * nz >= 0 ? 1 : -1;
                corners.Add(c1.Moved(nx * side + ux * 0.5, nz * side + uz * 0.5, BaseOffsetM));
            }

            corners.Add(exit);
            Climbing(corners, top);
            return FlightPath.Rounded(corners, AirTurnRadiusM, 150);
        }

        /// <summary>Sets the heights of the points after the second to a steady climb, capped at <paramref name="top"/>.</summary>
        static void Climbing(List<FlightPoint> corners, double top)
        {
            for (int i = 2; i < corners.Count; i++)
            {
                double y = Math.Min(top, Math.Max(corners[i - 1].Y, corners[i - 1].Y + corners[i - 1].GroundDistanceTo(corners[i]) * ClimbGradient));
                corners[i] = corners[i].WithY(Math.Max(y, corners[i - 1].Y));
            }
        }

        /// <summary>
        /// From the air route at the map's edge to touchdown: descending onto
        /// the final approach fix <see cref="FinalApproachM"/> before the runway
        /// (swinging out to the side first when the route comes from ahead or
        /// abeam), then straight down the <see cref="GlideSlopeDegrees"/> glide
        /// slope to the aiming point.
        /// </summary>
        public static FlightPath Approach(Airfield f, in Runway r, bool fromA, double bearing, FlightBounds bounds)
        {
            r.Direction(fromA, out double ux, out double uz);
            Left(ux, uz, out double nx, out double nz);
            FlightPoint start = r.Start(fromA);
            FlightPoint aim = start.Moved(ux, uz, AimPointM);
            FlightPoint fix = start.Moved(ux, uz, -FinalApproachM, (FinalApproachM + AimPointM) * Tan(GlideSlopeDegrees));
            FlightPoint entry = EdgePoint(r.Middle, bearing, bounds);
            double top = r.Elevation + RouteHeightM;

            // From the fix back towards the entry: each point higher by the descent, at most the route's height.
            var back = new List<FlightPoint> { fix };
            double along = (entry.X - start.X) * ux + (entry.Z - start.Z) * uz;
            double side = (entry.X - start.X) * nx + (entry.Z - start.Z) * nz >= 0 ? 1 : -1;
            if (along > -FinalApproachM * 0.5)
            {
                back.Add(fix.Moved(nx * side, nz * side, BaseOffsetM));
                if (along > 0) back.Add(start.Moved(nx * side, nz * side, BaseOffsetM).Moved(ux, uz, 1000));
            }

            back.Add(entry);
            for (int i = 1; i < back.Count; i++)
            {
                double y = Math.Min(top, back[i - 1].Y + back[i - 1].GroundDistanceTo(back[i]) * DescentGradient);
                back[i] = back[i].WithY(Math.Max(y, back[i - 1].Y));
            }

            back.Reverse();
            back.Add(aim);
            return FlightPath.Rounded(back, AirTurnRadiusM, 150);
        }

        /// <summary>Where the landing run ends: at taxiing speed, kept short of the far end.</summary>
        public static FlightPoint RollOut(in Runway r, bool fromA, AircraftType type)
        {
            r.Direction(fromA, out double ux, out double uz);
            double run = Math.Min(AimPointM + type.LandingRun, Math.Max(AimPointM + 1, r.Length - RunwayMarginM));
            return r.Start(fromA).Moved(ux, uz, run);
        }

        /// <summary>From touchdown on the aiming point to the end of the landing run.</summary>
        public static FlightPath Landing(in Runway r, bool fromA, AircraftType type)
        {
            r.Direction(fromA, out double ux, out double uz);
            return new FlightPath(new[] { r.Start(fromA).Moved(ux, uz, AimPointM), RollOut(r, fromA, type) });
        }

        /// <summary>Off the runway to the apron's side and along the taxiway to the stand, lined up with it.</summary>
        public static FlightPath TaxiIn(Airfield f, in Runway r, bool fromA, AircraftType type, int stand)
        {
            r.Direction(fromA, out double ux, out double uz);
            Left(ux, uz, out double nx, out double nz);
            double side = ApronSide(f, r) * (fromA ? 1 : -1);
            FlightPoint stop = RollOut(r, fromA, type);
            FlightPoint off = stop.Moved(ux, uz, 40).Moved(nx * side, nz * side, r.Width * 0.5 + HoldingOffsetM);
            var corners = new List<FlightPoint> { stop };
            if (stand < 0 || stand >= f.Stands.Count)
            {
                corners.Add(off);
                return FlightPath.Rounded(corners, TaxiTurnRadiusM, 5);
            }

            Stand s = f.Stands[stand];
            FlightPoint at = s.ParkedAt(type);
            FlightPoint lead = at.Moved(Math.Sin(s.Yaw), Math.Cos(s.Yaw), -StandLeadM);
            Route(corners, off, lead, f.Taxiway);
            corners.Add(at);
            return FlightPath.Rounded(corners, TaxiTurnRadiusM, 5);
        }

        /// <summary>Tail first off the stand, swinging the tail away from the way it will taxi.</summary>
        public static FlightPath Pushback(Airfield f, in Runway r, bool fromA, AircraftType type, int stand)
        {
            if (stand < 0 || stand >= f.Stands.Count) return null;
            Stand s = f.Stands[stand];
            double fx = Math.Sin(s.Yaw), fz = Math.Cos(s.Yaw);
            FlightPoint at = s.ParkedAt(type);
            FlightPoint back = at.Moved(fx, fz, -(type.Length * 0.8 + 10));
            FlightPoint hold = HoldingPoint(f, r, fromA);
            Left(fx, fz, out double nx, out double nz);
            double towards = (hold.X - back.X) * nx + (hold.Z - back.Z) * nz >= 0 ? 1 : -1;
            // The tail swings to the side away from the holding point, so the nose ends up pointing towards it.
            FlightPoint swung = back.Moved(-nx * towards, -nz * towards, type.Length * 0.6);
            return FlightPath.Rounded(new[] { at, back, swung }, type.Length * 0.6, 3);
        }

        /// <summary>From the end of the pushback along the taxiway to the holding point.</summary>
        public static FlightPath TaxiOut(Airfield f, in Runway r, bool fromA, AircraftType type, int stand)
        {
            FlightPath push = Pushback(f, r, fromA, type, stand);
            FlightPoint from = push != null ? push.End : f.Apron;
            var corners = new List<FlightPoint> { from };
            Route(corners, from, HoldingPoint(f, r, fromA), f.Taxiway);
            return FlightPath.Rounded(corners, TaxiTurnRadiusM, 5);
        }

        /// <summary>
        /// Adds the way from <paramref name="from"/> to <paramref name="to"/>
        /// along the taxiway (onto it at its nearest point, off at the point
        /// nearest <paramref name="to"/>), ending at <paramref name="to"/>;
        /// straight across without a taxiway. <paramref name="from"/> itself is
        /// not added.
        /// </summary>
        public static void Route(List<FlightPoint> into, FlightPoint from, FlightPoint to, IReadOnlyList<FlightPoint> taxiway)
        {
            if (taxiway != null && taxiway.Count >= 2)
            {
                FlightPoint on = Nearest(taxiway, from, out int i, out double ti);
                FlightPoint off = Nearest(taxiway, to, out int j, out double tj);
                into.Add(on);
                if (i < j || (i == j && tj > ti))
                {
                    for (int k = i + 1; k <= j; k++) into.Add(taxiway[k]);
                }
                else if (i > j || (i == j && tj < ti))
                {
                    for (int k = i; k > j; k--) into.Add(taxiway[k]);
                }

                into.Add(off);
            }

            into.Add(to);
        }

        /// <summary>The point of a line through <paramref name="points"/> nearest <paramref name="p"/> on the ground, its piece and how far along it.</summary>
        public static FlightPoint Nearest(IReadOnlyList<FlightPoint> points, FlightPoint p, out int piece, out double t)
        {
            piece = 0;
            t = 0;
            double best = double.PositiveInfinity;
            FlightPoint nearest = points[0];
            for (int k = 0; k + 1 < points.Count; k++)
            {
                FlightPoint a = points[k], b = points[k + 1];
                double dx = b.X - a.X, dz = b.Z - a.Z, l2 = dx * dx + dz * dz;
                double u = l2 > 1e-12 ? Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Z - a.Z) * dz) / l2)) : 0;
                FlightPoint c = FlightPoint.Lerp(a, b, u);
                double d = c.GroundDistanceTo(p);
                if (d < best - 1e-9)
                {
                    best = d;
                    nearest = c;
                    piece = k;
                    t = u;
                }
            }

            return nearest;
        }
    }

    /// <summary>
    /// The planes over the city (issue #220): agents that fly in along an
    /// air route from the map's edge, land, taxi to a stand, turn round, push
    /// back, taxi out, wait their turn, take off and climb out to an air route.
    /// Each airport's arrivals come at its <see cref="Airfield.MovementsPerHourOrDefault"/>
    /// (half of the movements land), one plane per free stand; the runway
    /// takes one plane at a time, departures wait for arrivals about to touch
    /// down, and runways are used into the wind (turned round when idle and
    /// the tail wind passes <see cref="FlightPlans.TailwindLimit"/>). Planes
    /// move on the movement clock, true to speed. Every take-off and landing
    /// is heard: <see cref="NoiseLines"/> gives the flight paths' noise for
    /// the noise layer (issue #110). Deterministic: airports by id, planes by
    /// id, chance from a hash of the seed, the airport and a counter. Plain C#.
    /// </summary>
    public sealed class AirTraffic
    {
        /// <summary>How long the noise remembers a take-off or landing (an exponential mean), seconds.</summary>
        public const double NoiseMemoryS = 3600;

        /// <summary>A landing is this much quieter than a take-off, dB (engines near idle on the approach).</summary>
        public const double ApproachQuieterDb = 8;

        /// <summary>Noise lines are drawn up to this height above the runway, metres, in pieces of <see cref="NoisePieceM"/>.</summary>
        public const double NoiseCeilingM = 600, NoisePieceM = 100;

        /// <summary>A height <c>h</c> above the ground takes 10 log10(1 + h / this) dB from a noise line (the listener is farther).</summary>
        public const double NoiseHeightScaleM = 50;

        /// <summary>One runway's state: the way it is used, the last take-off and arrival, and its noise.</summary>
        public sealed class RunwayState
        {
            public bool FromA = true;
            public double LastTakeOff = double.NegativeInfinity;
            /// <summary>When the last arrival given the runway is due to touch down, seconds of <see cref="Clock"/>.</summary>
            public double LastArrival = double.NegativeInfinity;

            /// <summary>Sound energy a second (sum of 10^(Lw/10)) of take-offs and landings, from A and from B: [from A take-off, from A landing, from B take-off, from B landing].</summary>
            public readonly double[] Energy = new double[4];

            /// <summary><see cref="Energy"/> as of the last noise build (<see cref="FoldNoise"/>): what the noise layer hears.</summary>
            public readonly double[] Heard = new double[4];
        }

        /// <summary>One airport's state.</summary>
        public sealed class AirfieldState
        {
            public long Id;
            public double NextArrival;
            public ulong Draws;
            public bool Seeded;
            public readonly List<RunwayState> Runways = new List<RunwayState>();
        }

        readonly List<Aircraft> m_Aircraft = new List<Aircraft>();
        readonly SortedDictionary<long, AirfieldState> m_States = new SortedDictionary<long, AirfieldState>();
        readonly Dictionary<long, Airfield> m_Airfields = new Dictionary<long, Airfield>();
        readonly Dictionary<uint, AircraftType> m_Types = new Dictionary<uint, AircraftType>();
        readonly List<AircraftType> m_Candidates = new List<AircraftType>();
        readonly List<long> m_Gone = new List<long>();
        IReadOnlyList<AircraftType> m_TypeList;
        FlightBounds m_Bounds;

        /// <summary>Seconds of the movement clock flown so far.</summary>
        public double Clock;

        public int NextId = 1;

        /// <summary>Mixed into every chance (the world seed).</summary>
        public uint Seed;

        /// <summary>
        /// Whether an airport (by id) is shut now, or null for none: no
        /// arrivals come in, parked planes stay at their stands and planes
        /// waiting to take off hold; planes already on the approach still
        /// land. Volcanic ash shuts airports (issue #354). Not saved: whoever
        /// sets it works it out from saved state.
        /// </summary>
        public Func<long, bool> Shut;

        bool IsShut(long airfieldId) => Shut != null && Shut(airfieldId);

        /// <summary>Take-offs and landings so far.</summary>
        public long TakeOffs, Landings;

        /// <summary>
        /// Called as each plane touches down, or null: the airport's charges
        /// are booked then (issue #570, <see cref="AirportCharges"/>). Not saved:
        /// whoever sets it does so before each step.
        /// </summary>
        public Action<Aircraft> Landed;

        /// <summary>Every plane, by id.</summary>
        public IReadOnlyList<Aircraft> Aircraft => m_Aircraft;

        /// <summary>No planes and no airport's state (nothing to fly, nothing heard).</summary>
        public bool IsEmpty => m_Aircraft.Count == 0 && m_States.Count == 0;

        /// <summary>Each airport's state, by id.</summary>
        public IEnumerable<AirfieldState> States => m_States.Values;

        public AirfieldState StateOf(long airfieldId) => m_States.TryGetValue(airfieldId, out AirfieldState s) ? s : null;

        /// <summary>The airport of the last step with that id, or null.</summary>
        public Airfield AirfieldOf(long id) => m_Airfields.TryGetValue(id, out Airfield f) ? f : null;

        /// <summary>No planes, nothing heard (a new game).</summary>
        public void Clear()
        {
            m_Aircraft.Clear();
            m_States.Clear();
            m_Airfields.Clear();
            Clock = 0;
            NextId = 1;
            TakeOffs = Landings = 0;
        }

        /// <summary>
        /// Flies <paramref name="seconds"/> of the movement clock: brings in
        /// arrivals, moves every plane along its path, hands the runway on. The
        /// wind is the hour's mean, as a unit vector towards where it comes
        /// from and a speed (m/s), for the runways' direction.
        /// </summary>
        public void Step(double seconds, IReadOnlyList<Airfield> airfields, IReadOnlyList<AircraftType> types, FlightBounds bounds,
            double upwindX = 0, double upwindZ = 0, double windSpeed = 0)
        {
            if (!(seconds > 0)) return;
            Sync(airfields, types, bounds);
            Clock += seconds;
            double fade = Math.Exp(-seconds / NoiseMemoryS);
            foreach (AirfieldState state in m_States.Values)
            {
                Airfield f = m_Airfields[state.Id];
                foreach (RunwayState rs in state.Runways)
                {
                    for (int k = 0; k < 4; k++) rs.Energy[k] *= fade;
                }

                if (!state.Seeded) SeedStands(state, f);
                TurnRunways(state, f, upwindX, upwindZ, windSpeed);
                if (Clock >= state.NextArrival)
                {
                    if (IsShut(state.Id)) state.NextArrival = Clock + 60; // look again in a minute
                    else TryArrival(state, f);
                }
            }

            for (int i = 0; i < m_Aircraft.Count; i++)
            {
                if (!Advance(m_Aircraft[i], seconds))
                {
                    m_Aircraft.RemoveAt(i);
                    i--;
                }
            }
        }

        /// <summary>Takes in the airports and types of this step; drops planes whose airport, runway, stand or type has gone.</summary>
        void Sync(IReadOnlyList<Airfield> airfields, IReadOnlyList<AircraftType> types, FlightBounds bounds)
        {
            m_Bounds = bounds;
            if (!ReferenceEquals(types, m_TypeList) || types == null || m_Types.Count != types.Count)
            {
                m_TypeList = types;
                m_Types.Clear();
                if (types != null)
                {
                    foreach (AircraftType t in types) m_Types[t.Key] = t;
                }
            }

            m_Airfields.Clear();
            if (airfields != null)
            {
                foreach (Airfield f in airfields)
                {
                    if (f != null && f.Runways.Count > 0) m_Airfields[f.Id] = f;
                }
            }

            m_Gone.Clear();
            foreach (long id in m_States.Keys)
            {
                if (!m_Airfields.ContainsKey(id)) m_Gone.Add(id);
            }

            foreach (long id in m_Gone) m_States.Remove(id);
            foreach (Airfield f in m_Airfields.Values)
            {
                if (!m_States.TryGetValue(f.Id, out AirfieldState s))
                {
                    m_States[f.Id] = s = new AirfieldState { Id = f.Id, NextArrival = Clock };
                }

                while (s.Runways.Count < f.Runways.Count) s.Runways.Add(new RunwayState());
                if (s.Runways.Count > f.Runways.Count) s.Runways.RemoveRange(f.Runways.Count, s.Runways.Count - f.Runways.Count);
            }

            for (int i = 0; i < m_Aircraft.Count; i++)
            {
                Aircraft a = m_Aircraft[i];
                bool keep = m_Airfields.TryGetValue(a.AirfieldId, out Airfield f) && a.Runway >= 0 && a.Runway < f.Runways.Count &&
                            a.Stand >= 0 && a.Stand < f.Stands.Count && m_Types.ContainsKey(a.TypeKey);
                if (keep)
                {
                    m_Types.TryGetValue(a.TypeKey, out AircraftType t);
                    if (!ReferenceEquals(a.Type, t))
                    {
                        a.Type = t;
                        a.Path = null;
                    }
                }
                else
                {
                    m_Aircraft.RemoveAt(i);
                    i--;
                }
            }
        }

        /// <summary>A number from 0 (inclusive) to 1 (exclusive) for this airport's next draw.</summary>
        double Draw(AirfieldState s)
        {
            s.Draws++;
            ulong z = (ulong)s.Id * 0x9E3779B97F4A7C15UL ^ s.Draws * 0xBF58476D1CE4E5B9UL ^ Seed * 0x94D049BB133111EBUL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53));
        }

        double Interval(Airfield f)
        {
            double arrivalsPerHour = f.MovementsPerHourOrDefault * 0.5;
            return arrivalsPerHour > 0 ? 3600 / arrivalsPerHour : double.PositiveInfinity;
        }

        double PickRoute(AirfieldState s, Airfield f, int runway, bool fromA)
        {
            if (f.RouteBearings.Count > 0) return f.RouteBearings[(int)(Draw(s) * f.RouteBearings.Count) % f.RouteBearings.Count];
            f.Runways[runway].Direction(fromA, out double ux, out double uz);
            return FlightPlans.BearingOf(ux, uz);
        }

        /// <summary>The planes the airport takes that use this runway and fit the stand, by key; empty when none.</summary>
        List<AircraftType> Candidates(Airfield f, in Runway runway, in Stand stand)
        {
            m_Candidates.Clear();
            if (m_TypeList == null) return m_Candidates;
            foreach (AircraftType t in m_TypeList)
            {
                if (t.Suits(runway) && stand.Takes(t) && f.Takes(t)) m_Candidates.Add(t);
            }

            return m_Candidates;
        }

        bool StandFree(long airfield, int stand)
        {
            foreach (Aircraft a in m_Aircraft)
            {
                if (a.AirfieldId == airfield && a.Stand == stand && a.HoldsStand) return false;
            }

            return true;
        }

        /// <summary>A new airport starts with planes on every other stand, part way through their turnaround.</summary>
        void SeedStands(AirfieldState s, Airfield f)
        {
            s.Seeded = true;
            int runway = f.LongestRunway;
            for (int stand = 0; stand < f.Stands.Count; stand += 2)
            {
                List<AircraftType> types = Candidates(f, f.Runways[runway], f.Stands[stand]);
                if (types.Count == 0 || !StandFree(f.Id, stand)) continue;
                AircraftType type = types[(int)(Draw(s) * types.Count) % types.Count];
                bool fromA = s.Runways[runway].FromA;
                Add(new Aircraft
                {
                    TypeKey = type.Key, Type = type, AirfieldId = f.Id, Runway = runway, FromA = fromA, Stand = stand,
                    RouteBearing = PickRoute(s, f, runway, fromA), Phase = FlightPhase.AtStand,
                    Wait = type.TurnaroundSeconds * (0.1 + 0.9 * Draw(s)),
                });
            }

            double interval = Interval(f);
            s.NextArrival = double.IsInfinity(interval) ? double.PositiveInfinity : Clock + interval * Draw(s);
        }

        void Add(Aircraft a)
        {
            a.Id = NextId++;
            m_Aircraft.Add(a);
        }

        /// <summary>Turns idle runways round when the wind is behind the planes.</summary>
        void TurnRunways(AirfieldState s, Airfield f, double upwindX, double upwindZ, double windSpeed)
        {
            if (!(windSpeed > 0)) return;
            for (int r = 0; r < f.Runways.Count; r++)
            {
                RunwayState rs = s.Runways[r];
                f.Runways[r].Direction(rs.FromA, out double ux, out double uz);
                double tail = -(ux * upwindX + uz * upwindZ) * windSpeed;
                if (tail > FlightPlans.TailwindLimit && RunwayIdle(f.Id, r)) rs.FromA = !rs.FromA;
            }
        }

        /// <summary>No plane is on its way to, on or just off the runway (parked and taxiing-in planes do not count).</summary>
        bool RunwayIdle(long airfield, int runway)
        {
            foreach (Aircraft a in m_Aircraft)
            {
                if (a.AirfieldId != airfield || a.Runway != runway) continue;
                if (a.Phase != FlightPhase.AtStand && a.Phase != FlightPhase.TaxiIn) return false;
            }

            return true;
        }

        void TryArrival(AirfieldState s, Airfield f)
        {
            double interval = Interval(f);
            if (double.IsInfinity(interval))
            {
                s.NextArrival = double.PositiveInfinity;
                return;
            }

            int runway = f.LongestRunway;
            RunwayState rs = s.Runways[runway];
            for (int stand = 0; stand < f.Stands.Count; stand++)
            {
                // Stands are tried from a different one each time, so all get used.
                int k = (stand + (int)(s.Draws % (ulong)f.Stands.Count)) % f.Stands.Count;
                if (!StandFree(f.Id, k)) continue;
                List<AircraftType> types = Candidates(f, f.Runways[runway], f.Stands[k]);
                if (types.Count == 0) continue;
                AircraftType type = types[(int)(Draw(s) * types.Count) % types.Count];
                var a = new Aircraft
                {
                    TypeKey = type.Key, Type = type, AirfieldId = f.Id, Runway = runway, FromA = rs.FromA, Stand = k,
                    RouteBearing = PickRoute(s, f, runway, rs.FromA), Phase = FlightPhase.Approach,
                    Agent = new FlyingAgent(0, type.ClimbSpeed),
                };
                a.Path = FlightPlans.PathFor(a, f, m_Bounds);
                if (a.Path == null) continue;
                // Sequenced by touchdown: routes differ in length, so planes are spaced where they land, not where they appear.
                double touchdown = Clock + ApproachSeconds(a.Path.Length, type);
                if (touchdown < rs.LastArrival + FlightPlans.ArrivalSpacingS)
                {
                    s.NextArrival = Clock + (rs.LastArrival + FlightPlans.ArrivalSpacingS - touchdown) + 1;
                    return;
                }

                Add(a);
                rs.LastArrival = touchdown;
                s.NextArrival = Clock + interval * (0.6 + 0.8 * Draw(s));
                return;
            }

            // Every stand taken (or none takes a plane that uses the runway): look again in a minute.
            s.NextArrival = Clock + 60;
        }

        /// <summary>
        /// Seconds an approach of <paramref name="metres"/> takes: at the climb
        /// speed, then slowing at <see cref="FlightPlans.AirDecel"/> to the
        /// approach speed by touchdown (as <see cref="FlyingAgent.Step"/> flies it).
        /// </summary>
        public static double ApproachSeconds(double metres, AircraftType type)
        {
            double v1 = type.ClimbSpeed, v2 = type.ApproachSpeed, a = FlightPlans.AirDecel;
            double slowing = Math.Max(0, v1 * v1 - v2 * v2) / (2 * a);
            if (metres >= slowing) return (metres - slowing) / v1 + (v1 - v2) / a;
            return metres / Math.Max(1, (v1 + v2) * 0.5);
        }

        /// <summary>Whether a plane at the holding point may line up now.</summary>
        bool MayLineUp(Aircraft plane)
        {
            RunwayState rs = m_States[plane.AirfieldId].Runways[plane.Runway];
            if (Clock < rs.LastTakeOff + FlightPlans.DepartureSpacingS) return false;
            foreach (Aircraft a in m_Aircraft)
            {
                if (a == plane || a.AirfieldId != plane.AirfieldId || a.Runway != plane.Runway) continue;
                if (a.OnRunway) return false;
                if (a.Phase == FlightPhase.Approach && a.Path != null)
                {
                    double left = (a.Path.Length - a.Agent.Distance) / Math.Max(1, a.Agent.Speed);
                    if (left < FlightPlans.ArrivalGapS) return false;
                }
            }

            return true;
        }

        /// <summary>Moves one plane; false when it has left the map.</summary>
        bool Advance(Aircraft a, double seconds)
        {
            Airfield f = m_Airfields[a.AirfieldId];
            AircraftType t = a.Type;
            switch (a.Phase)
            {
                case FlightPhase.AtStand:
                    a.Wait -= seconds;
                    if (a.Wait <= 0 && !IsShut(a.AirfieldId))
                    {
                        // The runway's direction now decides which end it taxis to.
                        a.FromA = m_States[a.AirfieldId].Runways[a.Runway].FromA;
                        Enter(a, FlightPhase.Pushback, false);
                    }

                    return true;
                case FlightPhase.Holding:
                    if (!IsShut(a.AirfieldId) && MayLineUp(a)) Enter(a, FlightPhase.LineUp, false);
                    else if (a.Path == null) a.Path = FlightPlans.PathFor(a, f, m_Bounds); // after a load: back at the end of its taxi path
                    return true;
            }

            if (a.Path == null) a.Path = FlightPlans.PathFor(a, f, m_Bounds);
            if (a.Path == null) return a.Phase != FlightPhase.Climb;
            switch (a.Phase)
            {
                case FlightPhase.Approach:
                    if (a.Agent.Step(a.Path, seconds, t.ClimbSpeed, t.ApproachSpeed, FlightPlans.AirAccel, FlightPlans.AirDecel))
                    {
                        Heard(a, false);
                        Landings++;
                        Landed?.Invoke(a);
                        Enter(a, FlightPhase.Landing, true);
                    }

                    return true;
                case FlightPhase.Landing:
                    if (a.Agent.Step(a.Path, seconds, t.ApproachSpeed, FlightPlans.TaxiSpeed, 0, t.Braking)) Enter(a, FlightPhase.TaxiIn, true);
                    return true;
                case FlightPhase.TaxiIn:
                    if (a.Agent.Step(a.Path, seconds, FlightPlans.TaxiSpeed, 0, FlightPlans.TaxiAccel, FlightPlans.TaxiDecel))
                    {
                        a.Wait = t.TurnaroundSeconds;
                        Enter(a, FlightPhase.AtStand, false);
                    }

                    return true;
                case FlightPhase.Pushback:
                    if (a.Agent.Step(a.Path, seconds, FlightPlans.PushbackSpeed, 0, 0.3, 0.5)) Enter(a, FlightPhase.TaxiOut, false);
                    return true;
                case FlightPhase.TaxiOut:
                    if (a.Agent.Step(a.Path, seconds, FlightPlans.TaxiSpeed, 0, FlightPlans.TaxiAccel, FlightPlans.TaxiDecel))
                    {
                        // It waits at the end of the taxi path, which it keeps to be drawn there.
                        a.Phase = FlightPhase.Holding;
                        a.Agent.Speed = 0;
                    }

                    return true;
                case FlightPhase.LineUp:
                    if (a.Agent.Step(a.Path, seconds, FlightPlans.TaxiSpeed * 0.5, 0, FlightPlans.TaxiAccel, FlightPlans.TaxiDecel))
                    {
                        m_States[a.AirfieldId].Runways[a.Runway].LastTakeOff = Clock;
                        Heard(a, true);
                        TakeOffs++;
                        Enter(a, FlightPhase.TakeOffRoll, false);
                    }

                    return true;
                case FlightPhase.TakeOffRoll:
                    if (a.Agent.Step(a.Path, seconds, t.RotationSpeed, t.RotationSpeed, t.Acceleration, t.Braking)) Enter(a, FlightPhase.Climb, true);
                    return true;
                case FlightPhase.Climb:
                    return !a.Agent.Step(a.Path, seconds, t.ClimbSpeed, t.ClimbSpeed, FlightPlans.AirAccel, FlightPlans.AirDecel);
            }

            return true;
        }

        /// <summary>Starts a phase at the start of its path (built now, so the plane is drawn on it at once).</summary>
        void Enter(Aircraft a, FlightPhase phase, bool keepSpeed)
        {
            a.Phase = phase;
            a.Agent = new FlyingAgent(0, keepSpeed ? a.Agent.Speed : 0);
            a.Path = m_Airfields.TryGetValue(a.AirfieldId, out Airfield f) ? FlightPlans.PathFor(a, f, m_Bounds) : null;
        }

        /// <summary>Counts a take-off or landing into its runway's noise.</summary>
        void Heard(Aircraft a, bool takeOff)
        {
            RunwayState rs = m_States[a.AirfieldId].Runways[a.Runway];
            double db = a.Type.SoundPowerDb - (takeOff ? 0 : ApproachQuieterDb);
            rs.Energy[(a.FromA ? 0 : 2) + (takeOff ? 0 : 1)] += Math.Pow(10, db / 10) / NoiseMemoryS;
        }

        /// <summary>What the noise layer hears from now on: the noise as of now (called when the noise layers are built).</summary>
        public void FoldNoise()
        {
            foreach (AirfieldState s in m_States.Values)
            {
                foreach (RunwayState rs in s.Runways) Array.Copy(rs.Energy, rs.Heard, 4);
            }
        }

        /// <summary>
        /// The noise of the flight paths as heard at the last <see cref="FoldNoise"/>,
        /// as noise lines for <see cref="TrafficNoise.Build"/>: for each runway,
        /// each way it is used and take-offs and landings apart, the path of a
        /// typical airliner (<see cref="AircraftType.Typical"/>) from where the
        /// take-off run starts (and the final approach down to the end of the
        /// landing run) up to <see cref="NoiseCeilingM"/>, in pieces, each with
        /// the sound power a metre of the planes' stream: the energy a second
        /// over the speed there, less 10 log10(1 + height / <see cref="NoiseHeightScaleM"/>)
        /// for its height. Airports by id, runways in order.
        /// </summary>
        public void NoiseLines(List<NoiseLine> into)
        {
            AircraftType typical = AircraftType.Typical;
            foreach (AirfieldState s in m_States.Values)
            {
                if (!m_Airfields.TryGetValue(s.Id, out Airfield f)) continue;
                for (int r = 0; r < s.Runways.Count && r < f.Runways.Count; r++)
                {
                    Runway runway = f.Runways[r];
                    for (int k = 0; k < 4; k++)
                    {
                        double energy = s.Runways[r].Heard[k];
                        if (!(energy > 0)) continue;
                        bool fromA = k < 2, takeOff = (k & 1) == 0;
                        if (takeOff) AddDepartureNoise(into, runway, fromA, typical, energy);
                        else AddArrivalNoise(into, f, runway, fromA, typical, energy);
                    }
                }
            }
        }

        void AddDepartureNoise(List<NoiseLine> into, in Runway runway, bool fromA, AircraftType type, double energy)
        {
            runway.Direction(fromA, out double ux, out double uz);
            FlightPath roll = FlightPlans.TakeOffRoll(runway, fromA, type);
            FlightPath climb = FlightPlans.Climb(runway, fromA, type, FlightPlans.BearingOf(ux, uz), m_Bounds);
            AddPieces(into, roll, runway.Elevation, energy, s => Math.Max(FlightPlans.TaxiSpeed, Math.Sqrt(2 * type.Acceleration * s)));
            AddPieces(into, climb, runway.Elevation, energy, s => type.RotationSpeed);
        }

        void AddArrivalNoise(List<NoiseLine> into, Airfield f, in Runway runway, bool fromA, AircraftType type, double energy)
        {
            runway.Direction(fromA, out double ux, out double uz);
            FlightPoint start = runway.Start(fromA);
            FlightPoint aim = start.Moved(ux, uz, FlightPlans.AimPointM);
            FlightPoint fix = start.Moved(ux, uz, -FlightPlans.FinalApproachM, (FlightPlans.FinalApproachM + FlightPlans.AimPointM) * Math.Tan(FlightPlans.GlideSlopeDegrees * Math.PI / 180));
            var final = new FlightPath(new[] { aim, fix });
            AddPieces(into, final, runway.Elevation, energy, s => type.ApproachSpeed);
            FlightPath landing = FlightPlans.Landing(runway, fromA, type);
            double v0 = type.ApproachSpeed;
            AddPieces(into, landing, runway.Elevation, energy, s => Math.Max(FlightPlans.TaxiSpeed, Math.Sqrt(Math.Max(0, v0 * v0 - 2 * type.Braking * s))));
        }

        static void AddPieces(List<NoiseLine> into, FlightPath path, double ground, double energy, Func<double, double> speedAt)
        {
            int pieces = Math.Max(1, (int)Math.Ceiling(path.Length / NoisePieceM));
            FlightPoint from = path.PointAt(0);
            for (int p = 1; p <= pieces; p++)
            {
                double s1 = path.Length * p / pieces, mid = path.Length * (p - 0.5) / pieces;
                FlightPoint to = path.PointAt(s1);
                double height = Math.Max(0, path.PointAt(mid).Y - ground);
                if (height > NoiseCeilingM) break;
                double v = Math.Max(1, speedAt(mid));
                double power = 10 * Math.Log10(energy / v) - 10 * Math.Log10(1 + height / NoiseHeightScaleM);
                into.Add(new NoiseLine((float)from.X, (float)from.Y, (float)from.Z, (float)to.X, (float)to.Y, (float)to.Z, (float)power));
                from = to;
            }
        }

        // ---------------------------------------------------------------- saving

        /// <summary>The layout <see cref="Write"/> writes (the save section's version).</summary>
        public const int FormatVersion = 1;

        /// <summary>Writes the whole state: clock, counters, each airport's runways and every plane.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Clock);
            w.Write(NextId);
            w.Write(Seed);
            w.Write(TakeOffs);
            w.Write(Landings);
            w.Write(m_States.Count);
            foreach (AirfieldState s in m_States.Values)
            {
                w.Write(s.Id);
                w.Write(s.NextArrival);
                w.Write(s.Draws);
                w.Write(s.Seeded);
                w.Write(s.Runways.Count);
                foreach (RunwayState rs in s.Runways)
                {
                    w.Write(rs.FromA);
                    w.Write(rs.LastTakeOff);
                    w.Write(rs.LastArrival);
                    for (int k = 0; k < 4; k++) w.Write(rs.Energy[k]);
                    for (int k = 0; k < 4; k++) w.Write(rs.Heard[k]);
                }
            }

            w.Write(m_Aircraft.Count);
            foreach (Aircraft a in m_Aircraft)
            {
                w.Write(a.Id);
                w.Write(a.TypeKey);
                w.Write(a.AirfieldId);
                w.Write(a.Runway);
                w.Write(a.FromA);
                w.Write(a.Stand);
                w.Write(a.RouteBearing);
                w.Write((byte)a.Phase);
                w.Write(a.Agent.Distance);
                w.Write(a.Agent.Speed);
                w.Write(a.Wait);
            }
        }

        /// <summary>Puts back a state written by <see cref="Write"/> (layout <paramref name="version"/>). Types and paths come back on the next step.</summary>
        public void Read(BinaryReader r, int version)
        {
            Clear();
            Clock = r.ReadDouble();
            NextId = r.ReadInt32();
            Seed = r.ReadUInt32();
            TakeOffs = r.ReadInt64();
            Landings = r.ReadInt64();
            int airfields = r.ReadInt32();
            for (int i = 0; i < airfields; i++)
            {
                var s = new AirfieldState { Id = r.ReadInt64(), NextArrival = r.ReadDouble(), Draws = r.ReadUInt64(), Seeded = r.ReadBoolean() };
                int runways = r.ReadInt32();
                for (int k = 0; k < runways; k++)
                {
                    var rs = new RunwayState { FromA = r.ReadBoolean(), LastTakeOff = r.ReadDouble(), LastArrival = r.ReadDouble() };
                    for (int e = 0; e < 4; e++) rs.Energy[e] = r.ReadDouble();
                    for (int e = 0; e < 4; e++) rs.Heard[e] = r.ReadDouble();
                    s.Runways.Add(rs);
                }

                m_States[s.Id] = s;
            }

            int planes = r.ReadInt32();
            for (int i = 0; i < planes; i++)
            {
                var a = new Aircraft
                {
                    Id = r.ReadInt32(), TypeKey = r.ReadUInt32(), AirfieldId = r.ReadInt64(), Runway = r.ReadInt32(), FromA = r.ReadBoolean(),
                    Stand = r.ReadInt32(), RouteBearing = r.ReadDouble(), Phase = (FlightPhase)r.ReadByte(),
                };
                a.Agent = new FlyingAgent(r.ReadDouble(), r.ReadDouble());
                a.Wait = r.ReadDouble();
                m_Aircraft.Add(a);
            }

            m_Aircraft.Sort((x, y) => x.Id.CompareTo(y.Id));
        }
    }
}
