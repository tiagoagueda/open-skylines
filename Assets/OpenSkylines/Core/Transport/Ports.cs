using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Transport
{
    /// <summary>What a port facility is (issue #213). Named in asset.toml's <c>[port]</c> kind by <see cref="PortSpec.KindName"/>.</summary>
    public enum PortKind : byte
    {
        /// <summary>"quay": a length of quay wall ships lie alongside. Quays side by side in a straight line make one quay (<see cref="PortLine"/>).</summary>
        Quay,

        /// <summary>"ferry-terminal": a passenger terminal with its walkway to the ship's side.</summary>
        FerryTerminal,

        /// <summary>"linkspan": a ro-ro ramp a ferry's stern door comes up to; ships lie stern-on (<see cref="PortMooringSide.SternTo"/>).</summary>
        Linkspan,

        /// <summary>"marina": pontoons with finger berths for leisure boats.</summary>
        Marina,

        /// <summary>"crane": no berth of its own; it stands on a quay and adds what it handles to that quay's line.</summary>
        Crane,

        /// <summary>"jetty": a tanker berth out in deep water at the head of a trestle, with its loading arms (issue #428); oil, chemicals or liquefied gas, kept clear around (<see cref="PortSpec.ExclusionMetres"/>).</summary>
        Jetty,

        /// <summary>"tank-farm": storage tanks on land (an LNG terminal's tanks and regasification), no berth; it holds the cargo of the nearest jetty within <see cref="PortSiting.PipeMetres"/> handling the same (issue #428).</summary>
        TankFarm,
    }

    /// <summary>What a port facility handles (issue #213). Named in asset.toml's <c>[port]</c> handles by <see cref="PortSpec.CargoName"/>.</summary>
    [Flags]
    public enum PortCargo : ushort
    {
        None = 0,

        /// <summary>"containers", counted in TEU.</summary>
        Containers = 1 << 0,

        /// <summary>"general": break-bulk, pallets, steel, timber; tonnes.</summary>
        General = 1 << 1,

        /// <summary>"bulk": grain, coal, ore, aggregates; tonnes.</summary>
        Bulk = 1 << 2,

        /// <summary>"passengers" on foot, ferries; people.</summary>
        Passengers = 1 << 3,

        /// <summary>"vehicles" rolled on and off: cars and lorries; vehicles.</summary>
        Vehicles = 1 << 4,

        /// <summary>"fish" landed by fishing boats; tonnes.</summary>
        Fish = 1 << 5,

        /// <summary>"leisure" boats on a marina's berths; boats (no hourly limit).</summary>
        Leisure = 1 << 6,

        /// <summary>"cruise" passengers; people.</summary>
        Cruise = 1 << 7,

        /// <summary>"liquid" in bulk by tanker: crude oil, oil products, chemicals; tonnes (issue #428).</summary>
        Liquid = 1 << 8,

        /// <summary>"gas" liquefied by gas carrier: LNG and LPG; tonnes (issue #428).</summary>
        Gas = 1 << 9,
    }

    /// <summary>The unit a cargo is counted in (<see cref="PortSpec.UnitOf"/>).</summary>
    public enum PortUnit : byte
    {
        Teu,
        Tonnes,
        Passengers,
        Vehicles,
        Boats,
    }

    /// <summary>Where a facility may stand (<see cref="PortSiting"/>).</summary>
    public enum PortPlacement : byte
    {
        /// <summary>"shore": its back (-Z) on dry land, its front (+Z) to water deep enough at the berth.</summary>
        Shore,

        /// <summary>"quay": on a quay, facing the same way (cranes).</summary>
        Quay,

        /// <summary>"land": all of it on dry land, away from the water (tank farms).</summary>
        Land,
    }

    /// <summary>How a ship lies at a berth.</summary>
    public enum PortMooringSide : byte
    {
        /// <summary>Alongside: the ship lies along the berth line (along the facility's X).</summary>
        Alongside,

        /// <summary>Stern-to: the ship lies at right angles to the berth line, its stern against it (a ro-ro linkspan).</summary>
        SternTo,
    }

    /// <summary>
    /// A port facility's asset.toml <c>[port]</c> table (issue #213): what it
    /// is, what it handles, its berths along its front (+Z) edge, the water
    /// it needs and the ships it takes, and how much it handles an hour.
    /// <code>
    /// [port]
    /// kind = "quay"                    # quay, ferry-terminal, linkspan, marina, crane, jetty, tank-farm
    /// handles = ["general", "bulk"]    # containers, general, bulk, passengers, vehicles, fish, leisure, cruise, liquid, gas
    /// berths = 1                       # berths along the front edge (0 for a crane)
    /// berth_length_m = 50.0            # a berth's length: the longest ship one berth takes on its own
    /// min_depth_m = 4.0                # the shallowest water at low tide the berths work in (placement refuses less)
    /// max_draught_m = 11.0             # the deepest draught the berths are built for
    /// keel_clearance_m = 1.0           # water kept under the keel
    /// berth_offset_m = 3.0             # where the berth's water is measured: metres out from the front edge (negative: inside it)
    /// tonnes_per_hour = 100.0          # also teu_per_hour, passengers_per_hour, vehicles_per_hour
    /// storage_tonnes = 0.0             # jetties and tank farms (#428): what the tanks hold
    /// exclusion_m = 0.0                # jetties and tank farms: the safety distance kept clear of homes
    /// upkeep_cents_per_year = 4000000  # the city's yearly upkeep besides the staff (issue #570; each kind has a default)
    /// </code>
    /// Keys left out take the kind's defaults (<see cref="Defaults"/>).
    /// </summary>
    public sealed class PortSpec
    {
        public PortKind Kind;
        public PortCargo Handles;
        public PortPlacement Site;
        public PortMooringSide Side;
        public int Berths;
        public double BerthLengthMetres;
        public double MinDepthMetres;
        public double MaxDraughtMetres;
        public double KeelClearanceMetres;
        public double BerthOffsetMetres;
        public double TeuPerHour;
        public double TonnesPerHour;
        public double PassengersPerHour;
        public double VehiclesPerHour;

        /// <summary>Tonnes of liquid or liquefied gas it stores (a tank farm's tanks, a jetty's own); 0 for none (issue #428).</summary>
        public double StorageTonnes;

        /// <summary>The safety distance kept clear of homes and crowds around it, metres (a jetty's or tank farm's); 0 for none (issue #428).</summary>
        public double ExclusionMetres;

        /// <summary>
        /// What keeping it up costs the city a year, cents, besides its staff's
        /// wages (issue #570): the quay wall, dredging, fenders, the cranes'
        /// maintenance, the terminal. Each kind has a default (<see cref="Defaults"/>).
        /// </summary>
        public long UpkeepCentsPerYear;

        public static readonly string[] KindNames = { "quay", "ferry-terminal", "linkspan", "marina", "crane", "jetty", "tank-farm" };

        public static readonly (PortCargo Cargo, string Name)[] CargoNames =
        {
            (PortCargo.Containers, "containers"), (PortCargo.General, "general"), (PortCargo.Bulk, "bulk"), (PortCargo.Passengers, "passengers"),
            (PortCargo.Vehicles, "vehicles"), (PortCargo.Fish, "fish"), (PortCargo.Leisure, "leisure"), (PortCargo.Cruise, "cruise"),
            (PortCargo.Liquid, "liquid"), (PortCargo.Gas, "gas"),
        };

        public static string KindName(PortKind kind) => KindNames[(int)kind];

        public static string CargoName(PortCargo cargo)
        {
            foreach ((PortCargo c, string name) in CargoNames)
            {
                if (c == cargo) return name;
            }

            return string.Empty;
        }

        /// <summary>Every single cargo in a set, in <see cref="CargoNames"/> order.</summary>
        public static IEnumerable<PortCargo> Each(PortCargo set)
        {
            foreach ((PortCargo c, string _) in CargoNames)
            {
                if ((set & c) != 0) yield return c;
            }
        }

        /// <summary>The unit a cargo is counted in.</summary>
        public static PortUnit UnitOf(PortCargo cargo) => cargo switch
        {
            PortCargo.Containers => PortUnit.Teu,
            PortCargo.Passengers or PortCargo.Cruise => PortUnit.Passengers,
            PortCargo.Vehicles => PortUnit.Vehicles,
            PortCargo.Leisure => PortUnit.Boats,
            _ => PortUnit.Tonnes,
        };

        /// <summary>The port cargo a vehicle's <c>cargo_kind</c> lands as (<see cref="Assets.VehicleSpec.CargoKinds"/>): container, vehicles, chilled (fish), bulk, liquid and gas (at jetties, #428), the rest general.</summary>
        public static PortCargo FromVehicleCargo(string cargoKind) => cargoKind switch
        {
            "container" => PortCargo.Containers,
            "vehicles" => PortCargo.Vehicles,
            "chilled" => PortCargo.Fish,
            "bulk" => PortCargo.Bulk,
            "liquid" => PortCargo.Liquid,
            "gas" => PortCargo.Gas,
            null or "" => PortCargo.None,
            _ => PortCargo.General,
        };

        /// <summary>Handled an hour, in the unit's own count (0: none; boats are never limited).</summary>
        public double PerHour(PortUnit unit) => unit switch
        {
            PortUnit.Teu => TeuPerHour,
            PortUnit.Tonnes => TonnesPerHour,
            PortUnit.Passengers => PassengersPerHour,
            PortUnit.Vehicles => VehiclesPerHour,
            _ => 0,
        };

        /// <summary>A kind's defaults, before the file's own keys.</summary>
        public static PortSpec Defaults(PortKind kind)
        {
            var s = new PortSpec { Kind = kind, Site = PortPlacement.Shore, Side = PortMooringSide.Alongside, Berths = 1, KeelClearanceMetres = 1.0, BerthOffsetMetres = 3.0 };
            switch (kind)
            {
                case PortKind.Quay:
                    s.Handles = PortCargo.General | PortCargo.Bulk | PortCargo.Fish;
                    s.MinDepthMetres = 4.0;
                    s.MaxDraughtMetres = 11.0;
                    s.TonnesPerHour = 100;
                    break;
                case PortKind.FerryTerminal:
                    s.Handles = PortCargo.Passengers;
                    s.BerthLengthMetres = 130;
                    s.MinDepthMetres = 5.0;
                    s.MaxDraughtMetres = 6.0;
                    s.PassengersPerHour = 1200;
                    break;
                case PortKind.Linkspan:
                    s.Handles = PortCargo.Vehicles;
                    s.Side = PortMooringSide.SternTo;
                    s.BerthLengthMetres = 130;
                    s.MinDepthMetres = 5.0;
                    s.MaxDraughtMetres = 6.0;
                    s.VehiclesPerHour = 300;
                    break;
                case PortKind.Marina:
                    s.Handles = PortCargo.Leisure;
                    s.Side = PortMooringSide.SternTo;   // boats lie between the fingers, at right angles to the walkway
                    s.Berths = 6;
                    s.BerthLengthMetres = 10;
                    s.MinDepthMetres = 1.5;
                    s.MaxDraughtMetres = 2.5;
                    s.KeelClearanceMetres = 0.3;
                    break;
                case PortKind.Crane:
                    s.Site = PortPlacement.Quay;
                    s.Berths = 0;
                    s.KeelClearanceMetres = 0;
                    s.BerthOffsetMetres = 0;
                    break;
                case PortKind.Jetty:
                    // A product tanker's berth: deep water, loading arms pumping some 2 000 t an hour, 200 m kept clear.
                    s.Handles = PortCargo.Liquid;
                    s.BerthLengthMetres = 250;
                    s.MinDepthMetres = 12.0;
                    s.MaxDraughtMetres = 16.0;
                    s.KeelClearanceMetres = 1.5;
                    s.TonnesPerHour = 2_000;
                    s.ExclusionMetres = 200;
                    break;
                case PortKind.TankFarm:
                    s.Site = PortPlacement.Land;
                    s.Handles = PortCargo.Liquid;
                    s.Berths = 0;
                    s.KeelClearanceMetres = 0;
                    s.BerthOffsetMetres = 0;
                    s.StorageTonnes = 100_000;
                    s.ExclusionMetres = 300;
                    break;
            }

            s.UpkeepCentsPerYear = DefaultUpkeepCentsPerYear(kind);
            return s;
        }

        /// <summary>
        /// A kind's yearly upkeep, cents (issue #570): about 1 % a year of what
        /// it costs to build (a 50 m quay section some 4 million euros, a ferry
        /// terminal 15 million, a container crane 8 million, a tanker jetty 20
        /// million), a marina's pontoons less.
        /// </summary>
        public static long DefaultUpkeepCentsPerYear(PortKind kind) => kind switch
        {
            PortKind.Quay => 40_000_00,
            PortKind.FerryTerminal => 150_000_00,
            PortKind.Linkspan => 60_000_00,
            PortKind.Marina => 10_000_00,
            PortKind.Crane => 80_000_00,
            PortKind.Jetty => 200_000_00,
            PortKind.TankFarm => 150_000_00,
            _ => 0,
        };

        /// <summary>
        /// Reads an asset's <c>[port]</c> table; null when it has none.
        /// <paramref name="widthMetres"/> is the asset's width, the length of its
        /// front edge (a berth's length when the file gives none).
        /// Throws <see cref="ModException"/> with the reason when it is wrong.
        /// </summary>
        public static PortSpec Read(string id, Dictionary<string, object> asset, double widthMetres)
        {
            if (asset == null || !asset.TryGetValue("port", out object o)) return null;
            if (!(o is Dictionary<string, object> t)) throw new ModException($"{id}: [port] must be a table");
            string kindName = t.TryGetValue("kind", out object k) ? k as string : null;
            int kind = kindName == null ? -1 : Array.IndexOf(KindNames, kindName);
            if (kind < 0) throw new ModException($"{id}: [port] needs a kind ({string.Join(", ", KindNames)})");
            PortSpec s = Defaults((PortKind)kind);
            if (t.TryGetValue("handles", out object h))
            {
                if (!(h is List<object> list)) throw new ModException($"{id}: [port] handles must be a list of names");
                s.Handles = PortCargo.None;
                foreach (object item in list)
                {
                    PortCargo c = CargoNames.FirstOrDefault(n => n.Name == item as string).Cargo;
                    if (c == PortCargo.None) throw new ModException($"{id}: [port] handles '{item}' (expected {string.Join(", ", CargoNames.Select(n => n.Name))})");
                    s.Handles |= c;
                }
            }

            double Num(string key, double fallback)
            {
                if (!t.TryGetValue(key, out object v)) return fallback;
                return v switch
                {
                    long l => l,
                    double d => d,
                    _ => throw new ModException($"{id}: [port] {key} must be a number"),
                };
            }

            s.Berths = (int)Num("berths", s.Berths);
            s.BerthLengthMetres = Num("berth_length_m", s.BerthLengthMetres > 0 ? s.BerthLengthMetres : widthMetres / Math.Max(1, s.Berths));
            s.MinDepthMetres = Num("min_depth_m", s.MinDepthMetres);
            s.MaxDraughtMetres = Num("max_draught_m", s.MaxDraughtMetres);
            s.KeelClearanceMetres = Num("keel_clearance_m", s.KeelClearanceMetres);
            s.BerthOffsetMetres = Num("berth_offset_m", s.BerthOffsetMetres);
            s.TeuPerHour = Num("teu_per_hour", s.TeuPerHour);
            s.TonnesPerHour = Num("tonnes_per_hour", s.TonnesPerHour);
            s.PassengersPerHour = Num("passengers_per_hour", s.PassengersPerHour);
            s.VehiclesPerHour = Num("vehicles_per_hour", s.VehiclesPerHour);
            s.StorageTonnes = Num("storage_tonnes", s.StorageTonnes);
            s.ExclusionMetres = Num("exclusion_m", s.ExclusionMetres);
            s.UpkeepCentsPerYear = (long)Num("upkeep_cents_per_year", s.UpkeepCentsPerYear);
            if (s.Check() is string wrong) throw new ModException($"{id}: [port] {wrong}");
            return s;
        }

        /// <summary>Null when it is sound, else why not.</summary>
        public string Check()
        {
            bool berthless = Kind == PortKind.Crane || Kind == PortKind.TankFarm;
            if (berthless ? Berths != 0 : Berths < 1 || Berths > 64) return berthless ? $"a {KindName(Kind)} has no berths" : "berths must be 1 to 64";
            if (StorageTonnes < 0 || StorageTonnes > 10_000_000 || ExclusionMetres < 0 || ExclusionMetres > 5_000) return "storage_tonnes must be 0 to 10 000 000 and exclusion_m 0 to 5 000";
            if (Kind == PortKind.TankFarm && (Handles & ~(PortCargo.Liquid | PortCargo.Gas)) != 0) return "a tank farm holds liquid or gas only";
            if (Berths > 0 && (BerthLengthMetres <= 0 || BerthLengthMetres > 500)) return "berth_length_m must be above 0 and at most 500";
            if (MinDepthMetres < 0 || MaxDraughtMetres < 0 || KeelClearanceMetres < 0) return "depths and draughts cannot be negative";
            if (Berths > 0 && MaxDraughtMetres <= 0) return "max_draught_m must be above 0";
            if (Math.Abs(BerthOffsetMetres) > 100) return "berth_offset_m must be within 100 m of the front edge";
            if (TeuPerHour < 0 || TonnesPerHour < 0 || PassengersPerHour < 0 || VehiclesPerHour < 0) return "what it handles an hour cannot be negative";
            if (Handles == PortCargo.None) return "handles nothing";
            if (UpkeepCentsPerYear < 0 || UpkeepCentsPerYear > 100_000_000_00) return "upkeep_cents_per_year must be 0 to 10 000 000 000";
            return null;
        }

        /// <summary>Writes the table back (the asset editor's <see cref="Assets.AssetDefinition.ToToml"/>), every key.</summary>
        public void Write(TomlWriter w)
        {
            w.Table("port");
            w.Set("kind", KindName(Kind));
            w.Set("handles", Each(Handles).Select(CargoName));
            w.Set("berths", Berths);
            if (Berths > 0)
            {
                w.Set("berth_length_m", BerthLengthMetres);
                w.Set("min_depth_m", MinDepthMetres);
                w.Set("max_draught_m", MaxDraughtMetres);
                w.Set("keel_clearance_m", KeelClearanceMetres);
                w.Set("berth_offset_m", BerthOffsetMetres);
            }

            if (TeuPerHour > 0) w.Set("teu_per_hour", TeuPerHour);
            if (TonnesPerHour > 0) w.Set("tonnes_per_hour", TonnesPerHour);
            if (PassengersPerHour > 0) w.Set("passengers_per_hour", PassengersPerHour);
            if (VehiclesPerHour > 0) w.Set("vehicles_per_hour", VehiclesPerHour);
            if (StorageTonnes > 0) w.Set("storage_tonnes", StorageTonnes);
            if (ExclusionMetres > 0) w.Set("exclusion_m", ExclusionMetres);
            if (UpkeepCentsPerYear != DefaultUpkeepCentsPerYear(Kind)) w.Set("upkeep_cents_per_year", UpkeepCentsPerYear);
        }
    }

    /// <summary>
    /// One berth of a port facility: a stretch of its front (+Z) edge a ship
    /// lies at, with the water measured there at low tide. Positions are map
    /// metres (x east, z north); headings degrees clockwise from north.
    /// </summary>
    public readonly struct PortBerth
    {
        /// <summary>The facility's id (its placed asset's id).</summary>
        public readonly int FacilityId;

        /// <summary>Its place along the facility's front, 0 at the facility's -X end.</summary>
        public readonly int Index;

        /// <summary>The middle of the berth on the front edge.</summary>
        public readonly float X, Z;

        /// <summary>The way the facility faces, out to the water, degrees clockwise from north.</summary>
        public readonly float Heading;

        /// <summary>Its length along the edge; for one berth on its own the longest ship it takes.</summary>
        public readonly float LengthMetres;

        /// <summary>The shallowest water measured along it at low tide (<see cref="PortSiting.Measure"/>), metres.</summary>
        public readonly float DepthMetres;

        /// <summary>The deepest draught it takes now: the design draught, or less where the water is shallower than that and the keel clearance; 0 when it is unusable.</summary>
        public readonly float MaxDraughtMetres;

        public readonly PortMooringSide Side;

        public PortBerth(int facilityId, int index, float x, float z, float heading, float lengthMetres, float depthMetres, float maxDraughtMetres, PortMooringSide side)
        {
            FacilityId = facilityId;
            Index = index;
            X = x;
            Z = z;
            Heading = heading;
            LengthMetres = lengthMetres;
            DepthMetres = depthMetres;
            MaxDraughtMetres = maxDraughtMetres;
            Side = side;
        }

        /// <summary>The berth's key in bookings: the facility id and the index.</summary>
        public long Key => Of(FacilityId, Index);

        public static long Of(int facilityId, int index) => ((long)facilityId << 8) | (uint)(index & 0xff);

        public bool Usable => MaxDraughtMetres > 0f;

        /// <summary>
        /// Where a ship of a given length and beam lies at this berth on its
        /// own: its middle and its heading (bow first). Alongside: its side on
        /// the edge, bow towards the facility's +X; stern-to: its stern at
        /// the edge, bow out to the water.
        /// </summary>
        public (float x, float z, float heading) Ship(float lengthMetres, float beamMetres)
        {
            double yaw = Heading * Math.PI / 180.0;
            double fx = Math.Sin(yaw), fz = Math.Cos(yaw);
            double out_ = Side == PortMooringSide.SternTo ? lengthMetres * 0.5 : beamMetres * 0.5 + 0.5;
            float heading = Side == PortMooringSide.SternTo ? Heading : PortSiting.Wrap(Heading + 90f);
            return ((float)(X + fx * out_), (float)(Z + fz * out_), heading);
        }
    }

    /// <summary>
    /// A port facility in play (issue #213): a placed asset with a
    /// <c>[port]</c> table, where it stands, its berths with the water
    /// measured at them, and (cranes) the quay it works.
    /// </summary>
    public sealed class PortFacility
    {
        /// <summary>The placed asset's id: never reused.</summary>
        public int Id;

        /// <summary>The asset's full id (<c>core.europe-ports/quay-section</c>).</summary>
        public string AssetId = string.Empty;

        public PortSpec Spec;

        /// <summary>Where it stands (the middle of its footprint), map metres, and its heading: the way its front faces, out to the water.</summary>
        public float X, Z, Yaw;

        /// <summary>Its footprint: width along its front edge, depth from back to front.</summary>
        public float WidthMetres, DepthMetres;

        public readonly List<PortBerth> Berths = new List<PortBerth>();

        /// <summary>A crane's quay (the facility id), 0 when it stands on none; a tank farm's jetty (#428); 0 for anything else.</summary>
        public int QuayId;

        /// <summary>The line it belongs to (<see cref="PortLine.Id"/>); a crane's is its quay's, 0 without one.</summary>
        public int LineId;

        /// <summary>People working there: the asset's <c>[capacity] jobs</c> (issue #570, <see cref="PortBudget"/>).</summary>
        public int Jobs;

        public PortKind Kind => Spec.Kind;

        /// <summary>The way it faces as a unit vector (x, z).</summary>
        public (double x, double z) Front => (Math.Sin(Yaw * Math.PI / 180.0), Math.Cos(Yaw * Math.PI / 180.0));

        /// <summary>Its +X (the berth line's direction) as a unit vector (x, z).</summary>
        public (double x, double z) Right => (Math.Cos(Yaw * Math.PI / 180.0), -Math.Sin(Yaw * Math.PI / 180.0));

        /// <summary>A point in the facility's own axes (x along the front, z towards the water, metres from its middle) on the map.</summary>
        public (float x, float z) ToMap(double mx, double mz)
        {
            (double rx, double rz) = Right;
            (double fx, double fz) = Front;
            return ((float)(X + rx * mx + fx * mz), (float)(Z + rz * mx + fz * mz));
        }

        /// <summary>A map point in the facility's own axes.</summary>
        public (double x, double z) ToLocal(double x, double z)
        {
            (double rx, double rz) = Right;
            (double fx, double fz) = Front;
            double dx = x - X, dz = z - Z;
            return (dx * rx + dz * rz, dx * fx + dz * fz);
        }

        /// <summary>Whether a map point is on its footprint, grown by <paramref name="margin"/> metres.</summary>
        public bool Covers(double x, double z, double margin = 0)
        {
            (double lx, double lz) = ToLocal(x, z);
            return Math.Abs(lx) <= WidthMetres * 0.5 + margin && Math.Abs(lz) <= DepthMetres * 0.5 + margin;
        }
    }

    /// <summary>
    /// A run of berths ships use as one (issue #213): quays placed end to end
    /// in a straight line, facing the same way, make one quay a long ship
    /// lies along over several of them; every other facility is a line of
    /// its own. What the line handles and how much an hour are its
    /// facilities' and the cranes standing on them together.
    /// </summary>
    public sealed class PortLine
    {
        /// <summary>The lowest facility id on it: stays the same while that facility stands.</summary>
        public int Id;

        public PortKind Kind;

        /// <summary>Its facilities (cranes not included), in order along the line.</summary>
        public readonly List<int> Facilities = new List<int>();

        /// <summary>The cranes standing on its quays, by id.</summary>
        public readonly List<int> Cranes = new List<int>();

        /// <summary>A jetty's tank farms (issue #428), by id.</summary>
        public readonly List<int> Tanks = new List<int>();

        /// <summary>Tonnes its facilities and tank farms store (issue #428).</summary>
        public double StorageTonnes;

        /// <summary>Its berths, in order along the line.</summary>
        public readonly List<PortBerth> Berths = new List<PortBerth>();

        public PortCargo Handles;

        /// <summary>Handled an hour, by <see cref="PortUnit"/>.</summary>
        public readonly double[] PerHour = new double[5];

        /// <summary>Its middle, map metres.</summary>
        public float X, Z;

        public bool HandlesAll(PortCargo cargo) => cargo != PortCargo.None && (Handles & cargo) == cargo;

        /// <summary>Handled an hour of one cargo's unit; <see cref="double.PositiveInfinity"/> for boats.</summary>
        public double Capacity(PortCargo cargo)
        {
            PortUnit unit = PortSpec.UnitOf(cargo);
            return unit == PortUnit.Boats ? double.PositiveInfinity : PerHour[(int)unit];
        }
    }

    /// <summary>A place found for a ship (<see cref="PortFacilities.FindBerth"/>): the berths it takes, in order along the line, and where it lies.</summary>
    public sealed class PortMooring
    {
        public int LineId;
        public readonly List<long> Berths = new List<long>();

        /// <summary>The shallowest water under it at low tide, metres.</summary>
        public float DepthMetres;

        /// <summary>The ship's middle and heading (bow first).</summary>
        public float X, Z, Heading;
    }

    /// <summary>A ship at a berth (<see cref="PortFacilities.Book"/>).</summary>
    public readonly struct PortBooking
    {
        /// <summary>Whoever booked it: the ship's id in its owner's system (#214).</summary>
        public readonly long Vessel;

        /// <summary>Calendar time it is booked until (ms); it is free from then on.</summary>
        public readonly long UntilMs;

        public PortBooking(long vessel, long untilMs)
        {
            Vessel = vessel;
            UntilMs = untilMs;
        }
    }

    /// <summary>
    /// Where a port facility may stand (issue #213, #38's quays by depth):
    /// on the shore, its back on dry land and its berths over water deep
    /// enough at low tide; a crane on a quay, facing the same way. Measures
    /// the water at each berth, which sets the deepest ship it takes.
    /// </summary>
    public static class PortSiting
    {
        /// <summary>How far apart the water is sounded along a berth, metres.</summary>
        public const double SoundingStep = 5.0;

        /// <summary>How far a crane may turn from its quay's heading, degrees.</summary>
        public const float CraneTurn = 10f;

        public static float Wrap(float degrees)
        {
            float d = degrees % 360f;
            return d < 0f ? d + 360f : d;
        }

        /// <summary>The smaller angle between two headings, degrees (0 to 180).</summary>
        public static float Turn(float a, float b)
        {
            float d = Math.Abs(Wrap(a) - Wrap(b));
            return d > 180f ? 360f - d : d;
        }

        /// <summary>
        /// A facility for an asset at a place, its berths sounded.
        /// <paramref name="lowWaterDepth"/>(x, z) is the water's depth there at
        /// low tide, 0 where dry.
        /// </summary>
        public static PortFacility Measure(int id, string assetId, PortSpec spec, double widthMetres, double depthMetres, float x, float z, float yaw,
            Func<float, float, float> lowWaterDepth)
        {
            var f = new PortFacility
            {
                Id = id, AssetId = assetId ?? string.Empty, Spec = spec, X = x, Z = z, Yaw = Wrap(yaw),
                WidthMetres = (float)widthMetres, DepthMetres = (float)depthMetres,
            };
            int n = spec.Berths;
            if (n <= 0) return f;
            double w = Math.Max(1.0, widthMetres);
            // Sounded at the offset; the berth itself is on the front edge, or at the offset when that is inside (a marina's walkway).
            double mz = depthMetres * 0.5 + spec.BerthOffsetMetres;
            double edge = depthMetres * 0.5 + Math.Min(0, spec.BerthOffsetMetres);
            for (int i = 0; i < n; i++)
            {
                double a = -w * 0.5 + w * i / n, b = -w * 0.5 + w * (i + 1) / n;
                int steps = Math.Max(2, (int)Math.Ceiling((b - a) / SoundingStep));
                float shallowest = float.PositiveInfinity;
                for (int s = 0; s <= steps; s++)
                {
                    // Not quite to the corners: the next berth's sounding is its own.
                    double mx = a + (b - a) * (0.05 + 0.9 * s / steps);
                    (float px, float pz) = f.ToMap(mx, mz);
                    shallowest = Math.Min(shallowest, Math.Max(0f, lowWaterDepth(px, pz)));
                }

                (float cx, float cz) = f.ToMap((a + b) * 0.5, edge);
                float draught = shallowest < spec.MinDepthMetres ? 0f
                    : (float)Math.Max(0, Math.Min(spec.MaxDraughtMetres, shallowest - spec.KeelClearanceMetres));
                // Alongside, a berth among several is its share of the edge; stern-to (or alone), the longest ship it takes.
                float length = n == 1 || spec.Side == PortMooringSide.SternTo ? (float)spec.BerthLengthMetres : (float)Math.Min(spec.BerthLengthMetres, b - a);
                f.Berths.Add(new PortBerth(id, i, cx, cz, f.Yaw, length, shallowest, draught, spec.Side));
            }

            return f;
        }

        /// <summary>
        /// Why a facility may not stand where it is measured (<see cref="Measure"/>),
        /// or null when it may. <paramref name="dry"/>(x, z) says whether the
        /// ground there is dry land, even at high tide; <paramref name="quays"/>
        /// are the quays already in play (for a crane). The reasons are marked
        /// for translation (show them with <see cref="Translations.T(string)"/>).
        /// </summary>
        public static string Refusal(PortFacility f, Func<float, float, bool> dry, IEnumerable<PortFacility> quays)
        {
            PortSpec spec = f.Spec;
            if (spec.Site == PortPlacement.Quay)
            {
                return QuayUnder(f, quays) == null ? Translations.Mark("A crane stands on a quay, facing the water.") : null;
            }

            if (spec.Site == PortPlacement.Land)
            {
                // A tank farm (#428): every corner and its middle on dry land.
                double hx = f.WidthMetres * 0.45, hz = f.DepthMetres * 0.45;
                foreach ((double mx, double mz) in new[] { (-hx, -hz), (hx, -hz), (-hx, hz), (hx, hz), (0.0, 0.0) })
                {
                    (float x, float z) = f.ToMap(mx, mz);
                    if (!dry(x, z)) return Translations.Mark("Tanks stand on dry land.");
                }

                return null;
            }

            double back = -f.DepthMetres * 0.5 + Math.Min(1.0, f.DepthMetres * 0.25);
            double hw = f.WidthMetres * 0.5;
            foreach (double mx in new[] { -hw * 0.9, 0, hw * 0.9 })
            {
                (float x, float z) = f.ToMap(mx, back);
                if (!dry(x, z)) return Translations.Mark("Its back must stand on dry land, its front to the water.");
            }

            bool anyWater = false;
            foreach (PortBerth b in f.Berths)
            {
                if (b.DepthMetres > 0f) anyWater = true;
                if (!b.Usable)
                {
                    return anyWater || b.DepthMetres > 0f
                        ? Translations.Mark("The water at the berth is too shallow.")
                        : Translations.Mark("Its front must face the water.");
                }
            }

            return null;
        }

        /// <summary>Furthest a tank farm stands from the jetty it serves (the pipes between them), metres (issue #428).</summary>
        public const double PipeMetres = 2_000.0;

        /// <summary>
        /// The jetty a tank farm serves (issue #428): the nearest within
        /// <see cref="PipeMetres"/> that handles something the farm holds; the
        /// lowest id when two are as near. Null when none.
        /// </summary>
        public static PortFacility JettyFor(PortFacility farm, IEnumerable<PortFacility> facilities)
        {
            if (facilities == null) return null;
            PortFacility best = null;
            double bestD = PipeMetres * PipeMetres;
            foreach (PortFacility j in facilities)
            {
                if (j.Kind != PortKind.Jetty || (j.Spec.Handles & farm.Spec.Handles) == 0) continue;
                double dx = j.X - farm.X, dz = j.Z - farm.Z, d = dx * dx + dz * dz;
                if (d < bestD || (d == bestD && best != null && j.Id < best.Id) || (d <= bestD && best == null))
                {
                    best = j;
                    bestD = d;
                }
            }

            return best;
        }

        /// <summary>
        /// The points (homes, schools, crowds) within a facility's safety distance
        /// (<see cref="PortSpec.ExclusionMetres"/>, issue #428) of its middle, by
        /// their index in <paramref name="points"/>; empty when it has none.
        /// </summary>
        public static List<int> InExclusionZone(PortFacility f, IReadOnlyList<(float x, float z)> points)
        {
            var inside = new List<int>();
            double r = f?.Spec?.ExclusionMetres ?? 0;
            if (r <= 0 || points == null) return inside;
            double reach = r + Math.Max(f.WidthMetres, f.DepthMetres) * 0.5;
            for (int i = 0; i < points.Count; i++)
            {
                double dx = points[i].x - f.X, dz = points[i].z - f.Z;
                if (dx * dx + dz * dz <= reach * reach) inside.Add(i);
            }

            return inside;
        }

        /// <summary>The quay a crane stands on: its middle on the quay (or within 5 m of it), facing the same way within <see cref="CraneTurn"/>; the lowest id when several. Null when none.</summary>
        public static PortFacility QuayUnder(PortFacility crane, IEnumerable<PortFacility> quays)
        {
            if (quays == null) return null;
            PortFacility best = null;
            foreach (PortFacility q in quays)
            {
                if (q.Kind != PortKind.Quay || q.Id == crane.Id) continue;
                if (Turn(q.Yaw, crane.Yaw) > CraneTurn || !q.Covers(crane.X, crane.Z, 5.0)) continue;
                if (best == null || q.Id < best.Id) best = q;
            }

            return best;
        }
    }

    /// <summary>
    /// The port facilities in play (issue #213), the base of the ships (#214),
    /// ferries (#215), cargo (#216), cruise (#217), fishing (#218), cranes
    /// (#390) and sea lanes (#223): every facility and its berths, the lines
    /// they make, what each handles, a berth found and booked for a ship,
    /// and cargo handled within each line's hourly capacity.
    /// <para>
    /// The facilities themselves are worked out from the placed assets and
    /// the water (<see cref="SetFacilities"/>, the simulation's
    /// <c>PortSession</c>) whenever either changes; the bookings and the
    /// hour's handling are the state, saved by <see cref="Write"/>. Every list
    /// is in id order, so every machine agrees.
    /// </para>
    /// </summary>
    public sealed class PortFacilities
    {
        /// <summary>Two quays join into one line when their front edges are within this of one line and of each other's ends, metres.</summary>
        public const double JoinGap = 2.0;

        /// <summary>... and face the same way within this, degrees.</summary>
        public const float JoinTurn = 2f;

        public const long MsPerHour = 3_600_000L;

        readonly List<PortFacility> m_Facilities = new List<PortFacility>();
        readonly Dictionary<int, PortFacility> m_ById = new Dictionary<int, PortFacility>();
        readonly List<PortLine> m_Lines = new List<PortLine>();
        readonly Dictionary<int, PortLine> m_LineById = new Dictionary<int, PortLine>();
        readonly SortedDictionary<long, PortBooking> m_Bookings = new SortedDictionary<long, PortBooking>();

        // Handled this hour, by line: the hour (calendar ms / MsPerHour) and the count by PortUnit.
        readonly SortedDictionary<int, (long hour, double[] used)> m_Handled = new SortedDictionary<int, (long, double[])>();

        /// <summary>Changes whenever the facilities, their lines or the bookings change.</summary>
        public uint Revision { get; private set; }

        /// <summary>Changes whenever the facilities or their lines change (not the bookings).</summary>
        public uint FacilitiesRevision { get; private set; }

        /// <summary>Every facility, by id.</summary>
        public IReadOnlyList<PortFacility> All => m_Facilities;

        /// <summary>Every line, by id.</summary>
        public IReadOnlyList<PortLine> Lines => m_Lines;

        public PortFacility Get(int id) => m_ById.TryGetValue(id, out PortFacility f) ? f : null;

        public PortLine Line(int id) => m_LineById.TryGetValue(id, out PortLine l) ? l : null;

        /// <summary>The line a facility is on (a crane's: its quay's), or null.</summary>
        public PortLine LineOf(int facilityId) => Get(facilityId) is PortFacility f ? Line(f.LineId) : null;

        /// <summary>A berth by key, or null.</summary>
        public PortBerth? Berth(long key)
        {
            PortFacility f = Get((int)(key >> 8));
            int i = (int)(key & 0xff);
            return f != null && i < f.Berths.Count ? f.Berths[i] : (PortBerth?)null;
        }

        /// <summary>Lines that handle every cargo in <paramref name="cargo"/>, by id.</summary>
        public IEnumerable<PortLine> Handling(PortCargo cargo) => m_Lines.Where(l => l.HandlesAll(cargo));

        /// <summary>Facilities of a kind, by id.</summary>
        public IEnumerable<PortFacility> OfKind(PortKind kind) => m_Facilities.Where(f => f.Kind == kind);

        /// <summary>The line nearest a point that handles <paramref name="cargo"/>, within <paramref name="within"/> metres of its middle; null when none.</summary>
        public PortLine Nearest(float x, float z, PortCargo cargo, float within = float.PositiveInfinity)
        {
            PortLine best = null;
            double bestD = (double)within * within;
            foreach (PortLine l in Handling(cargo))
            {
                double d = Sq(l.X - x, l.Z - z);
                if (d <= bestD && (best == null || d < bestD))
                {
                    best = l;
                    bestD = d;
                }
            }

            return best;
        }

        /// <summary>The usable berth nearest a point on a line that handles <paramref name="cargo"/> (None: any), within <paramref name="within"/> metres; the lowest key when two are as near. Null when none.</summary>
        public PortBerth? NearestBerth(PortCargo cargo, float x, float z, float within = float.PositiveInfinity)
        {
            PortBerth? best = null;
            double bestD = (double)within * within;
            foreach (PortLine l in cargo == PortCargo.None ? m_Lines : Handling(cargo))
            {
                foreach (PortBerth b in l.Berths)
                {
                    if (!b.Usable) continue;
                    double d = Sq(b.X - x, b.Z - z);
                    if (d < bestD || (d == bestD && best.HasValue && b.Key < best.Value.Key) || (d <= bestD && !best.HasValue))
                    {
                        best = b;
                        bestD = d;
                    }
                }
            }

            return best;
        }

        // ------------------------------------------------------------------ facilities

        /// <summary>
        /// Puts in the facilities in play (measured by <see cref="PortSiting.Measure"/>):
        /// works out which quay each crane stands on, joins the quays into
        /// lines, and forgets bookings of berths that are gone and the hour's
        /// handling of lines that are gone.
        /// </summary>
        public void SetFacilities(IEnumerable<PortFacility> facilities)
        {
            m_Facilities.Clear();
            m_ById.Clear();
            foreach (PortFacility f in facilities.OrderBy(f => f.Id))
            {
                if (f?.Spec == null || m_ById.ContainsKey(f.Id)) continue;
                f.QuayId = 0;
                f.LineId = 0;
                m_Facilities.Add(f);
                m_ById[f.Id] = f;
            }

            List<PortFacility> quays = m_Facilities.Where(f => f.Kind == PortKind.Quay).ToList();
            foreach (PortFacility crane in m_Facilities.Where(f => f.Kind == PortKind.Crane))
            {
                crane.QuayId = PortSiting.QuayUnder(crane, quays)?.Id ?? 0;
            }

            // A tank farm's jetty (#428), as a crane's quay.
            foreach (PortFacility farm in m_Facilities.Where(f => f.Kind == PortKind.TankFarm))
            {
                farm.QuayId = PortSiting.JettyFor(farm, m_Facilities)?.Id ?? 0;
            }

            BuildLines(quays);

            var gone = new List<long>();
            foreach (long key in m_Bookings.Keys)
            {
                if (!Berth(key).HasValue) gone.Add(key);
            }

            foreach (long key in gone) m_Bookings.Remove(key);
            foreach (int line in m_Handled.Keys.Where(id => !m_LineById.ContainsKey(id)).ToList()) m_Handled.Remove(line);
            Revision++;
            FacilitiesRevision++;
        }

        void BuildLines(List<PortFacility> quays)
        {
            m_Lines.Clear();
            m_LineById.Clear();

            // Quays: join each to the lowest-id quay it touches, in a straight line, facing the same way.
            var parent = new Dictionary<int, int>();
            int Root(int id)
            {
                while (parent[id] != id) id = parent[id] = parent[parent[id]];
                return id;
            }

            foreach (PortFacility q in quays) parent[q.Id] = q.Id;
            for (int i = 0; i < quays.Count; i++)
            {
                for (int j = i + 1; j < quays.Count; j++)
                {
                    if (!Joined(quays[i], quays[j])) continue;
                    int a = Root(quays[i].Id), b = Root(quays[j].Id);
                    if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
                }
            }

            foreach (PortFacility f in m_Facilities)
            {
                if (f.Kind == PortKind.Crane || f.Kind == PortKind.TankFarm) continue;
                int id = f.Kind == PortKind.Quay ? Root(f.Id) : f.Id;
                if (!m_LineById.TryGetValue(id, out PortLine line))
                {
                    line = new PortLine { Id = id, Kind = f.Kind };
                    m_LineById[id] = line;
                    m_Lines.Add(line);
                }

                f.LineId = id;
                line.Facilities.Add(f.Id);
            }

            foreach (PortFacility crane in m_Facilities.Where(f => f.Kind == PortKind.Crane && f.QuayId != 0))
            {
                crane.LineId = Get(crane.QuayId).LineId;
                m_LineById[crane.LineId].Cranes.Add(crane.Id);
            }

            foreach (PortFacility farm in m_Facilities.Where(f => f.Kind == PortKind.TankFarm && f.QuayId != 0))
            {
                farm.LineId = Get(farm.QuayId).LineId;
                m_LineById[farm.LineId].Tanks.Add(farm.Id);
            }

            m_Lines.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach (PortLine line in m_Lines)
            {
                PortFacility first = Get(line.Id);
                (double rx, double rz) = first.Right;
                double Along(PortFacility f) => (f.X - first.X) * rx + (f.Z - first.Z) * rz;
                line.Facilities.Sort((a, b) =>
                {
                    int c = Along(Get(a)).CompareTo(Along(Get(b)));
                    return c != 0 ? c : a.CompareTo(b);
                });

                double sx = 0, sz = 0;
                foreach (int id in line.Facilities)
                {
                    PortFacility f = Get(id);
                    sx += f.X;
                    sz += f.Z;
                    // Joined quays face the same way within JoinTurn: their berths run the line's way, -X end first.
                    line.Berths.AddRange(f.Berths);
                    Add(line, f.Spec);
                }

                line.X = (float)(sx / line.Facilities.Count);
                line.Z = (float)(sz / line.Facilities.Count);
                foreach (int id in line.Cranes) Add(line, Get(id).Spec);
                // Tank farms add their storage, not what the line handles (a farm of gas tanks does not make an oil jetty a gas one).
                foreach (int id in line.Tanks) line.StorageTonnes += Get(id).Spec.StorageTonnes;
            }
        }

        static void Add(PortLine line, PortSpec spec)
        {
            line.StorageTonnes += spec.StorageTonnes;
            line.Handles |= spec.Handles;
            for (int u = 0; u < line.PerHour.Length; u++) line.PerHour[u] += spec.PerHour((PortUnit)u);
        }

        /// <summary>Whether two quays make one: facing the same way, their front edges on one line, end to end.</summary>
        public static bool Joined(PortFacility a, PortFacility b)
        {
            if (a.Kind != PortKind.Quay || b.Kind != PortKind.Quay) return false;
            if (PortSiting.Turn(a.Yaw, b.Yaw) > JoinTurn) return false;
            (double bx, double bz) = a.ToLocal(b.X, b.Z);
            double frontA = a.DepthMetres * 0.5, frontB = bz + b.DepthMetres * 0.5;
            if (Math.Abs(frontA - frontB) > JoinGap) return false;
            double gap = Math.Abs(bx) - (a.WidthMetres + b.WidthMetres) * 0.5;
            return gap <= JoinGap && gap >= -JoinGap;
        }

        // ------------------------------------------------------------------ berths

        /// <summary>Whoever has a berth at a moment, or null when it is free.</summary>
        public PortBooking? Occupant(long berth, long nowMs) =>
            m_Bookings.TryGetValue(berth, out PortBooking b) && b.UntilMs > nowMs ? b : (PortBooking?)null;

        public bool IsFree(long berth, long nowMs) => Occupant(berth, nowMs) == null;

        /// <summary>Every booking still running at a moment, by berth key.</summary>
        public IEnumerable<(long berth, PortBooking booking)> Bookings(long nowMs)
        {
            foreach (KeyValuePair<long, PortBooking> kv in m_Bookings)
            {
                if (kv.Value.UntilMs > nowMs) yield return (kv.Key, kv.Value);
            }
        }

        /// <summary>
        /// A place for a ship that brings or takes <paramref name="cargo"/>
        /// (None: any line), <paramref name="lengthMetres"/> long and
        /// <paramref name="draughtMetres"/> deep, free now: on a line that
        /// handles it, the fewest free berths in a row, each deep enough,
        /// together long enough (a berth on its own: one long enough). Lines
        /// nearest <paramref name="x"/>, <paramref name="z"/> first (NaN: by
        /// id), then the lowest berth along. Null when there is none.
        /// </summary>
        public PortMooring FindBerth(PortCargo cargo, float lengthMetres, float draughtMetres, float beamMetres, long nowMs, float x = float.NaN, float z = float.NaN)
        {
            IEnumerable<PortLine> lines = cargo == PortCargo.None ? m_Lines : Handling(cargo);
            if (!float.IsNaN(x) && !float.IsNaN(z))
            {
                lines = lines.OrderBy(l => Sq(l.X - x, l.Z - z)).ThenBy(l => l.Id);
            }

            foreach (PortLine line in lines)
            {
                List<PortBerth> b = line.Berths;
                int bestStart = -1, bestCount = int.MaxValue;
                double bestDistance = double.PositiveInfinity;
                bool near = !float.IsNaN(x) && !float.IsNaN(z);
                for (int start = 0; start < b.Count; start++)
                {
                    double length = 0;
                    for (int k = start; k < b.Count && k - start < bestCount; k++)
                    {
                        PortBerth berth = b[k];
                        if (berth.MaxDraughtMetres < draughtMetres || !IsFree(berth.Key, nowMs)) break;
                        if (k > start && (berth.Side != PortMooringSide.Alongside || line.Kind != PortKind.Quay)) break;
                        length += berth.LengthMetres;
                        if (length >= lengthMetres)
                        {
                            // The fewest berths; as few, the run nearest the point (else the lowest along).
                            double distance = near ? Sq((b[start].X + b[k].X) * 0.5 - x, (b[start].Z + b[k].Z) * 0.5 - z) : 0;
                            if (k - start + 1 < bestCount || (k - start + 1 == bestCount && distance < bestDistance))
                            {
                                bestStart = start;
                                bestCount = k - start + 1;
                                bestDistance = distance;
                            }

                            break;
                        }
                    }
                }

                if (bestStart < 0) continue;
                var m = new PortMooring { LineId = line.Id, DepthMetres = float.PositiveInfinity };
                double cx = 0, cz = 0;
                for (int k = bestStart; k < bestStart + bestCount; k++)
                {
                    m.Berths.Add(b[k].Key);
                    m.DepthMetres = Math.Min(m.DepthMetres, b[k].DepthMetres);
                    cx += b[k].X;
                    cz += b[k].Z;
                }

                PortBerth firstBerth = b[bestStart];
                var middle = new PortBerth(firstBerth.FacilityId, firstBerth.Index, (float)(cx / bestCount), (float)(cz / bestCount), firstBerth.Heading,
                    firstBerth.LengthMetres, m.DepthMetres, firstBerth.MaxDraughtMetres, firstBerth.Side);
                (m.X, m.Z, m.Heading) = middle.Ship(lengthMetres, beamMetres);
                return m;
            }

            return null;
        }

        /// <summary>Books berths for a vessel until a moment: all of them, or none when one is taken by another vessel now. True when booked.</summary>
        public bool Book(IEnumerable<long> berths, long vessel, long nowMs, long untilMs)
        {
            List<long> keys = berths?.Distinct().ToList() ?? new List<long>();
            if (keys.Count == 0 || untilMs <= nowMs) return false;
            foreach (long key in keys)
            {
                if (!Berth(key).HasValue) return false;
                if (Occupant(key, nowMs) is PortBooking other && other.Vessel != vessel) return false;
            }

            foreach (long key in keys) m_Bookings[key] = new PortBooking(vessel, untilMs);
            Revision++;
            return true;
        }

        public bool Book(PortMooring mooring, long vessel, long nowMs, long untilMs) => mooring != null && Book(mooring.Berths, vessel, nowMs, untilMs);

        /// <summary>Frees every berth a vessel has; returns how many.</summary>
        public int Release(long vessel)
        {
            List<long> keys = m_Bookings.Where(kv => kv.Value.Vessel == vessel).Select(kv => kv.Key).ToList();
            foreach (long key in keys) m_Bookings.Remove(key);
            if (keys.Count > 0) Revision++;
            return keys.Count;
        }

        // ------------------------------------------------------------------ handling

        /// <summary>
        /// Handles up to <paramref name="amount"/> of a cargo at a line this
        /// hour (in its unit, <see cref="PortSpec.UnitOf"/>): as much as the
        /// line has left of its hourly capacity for that unit (boats: all).
        /// Returns what it handled; 0 when the line is gone or does not handle it.
        /// </summary>
        public double Take(int lineId, PortCargo cargo, double amount, long nowMs)
        {
            PortLine line = Line(lineId);
            if (line == null || amount <= 0 || !line.HandlesAll(cargo)) return 0;
            PortUnit unit = PortSpec.UnitOf(cargo);
            if (unit == PortUnit.Boats) return amount;
            long hour = Math.Max(0, nowMs) / MsPerHour;
            if (!m_Handled.TryGetValue(lineId, out (long hour, double[] used) h) || h.hour != hour)
            {
                h = (hour, new double[5]);
            }

            double take = Math.Max(0, Math.Min(amount, line.PerHour[(int)unit] - h.used[(int)unit]));
            h.used[(int)unit] += take;
            m_Handled[lineId] = h;
            return take;
        }

        /// <summary>Handled at a line so far this hour, in a unit.</summary>
        public double Handled(int lineId, PortUnit unit, long nowMs) =>
            m_Handled.TryGetValue(lineId, out (long hour, double[] used) h) && h.hour == Math.Max(0, nowMs) / MsPerHour ? h.used[(int)unit] : 0;

        // ------------------------------------------------------------------ saving

        public const byte FormatVersion = 1;

        /// <summary>The state: the bookings (berth key, vessel, until), then the hour's handling by line (id, hour, five counts). Facilities are worked out again from the placed assets.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(m_Bookings.Count);
            foreach (KeyValuePair<long, PortBooking> kv in m_Bookings)
            {
                w.Write(kv.Key);
                w.Write(kv.Value.Vessel);
                w.Write(kv.Value.UntilMs);
            }

            w.Write(m_Handled.Count);
            foreach (KeyValuePair<int, (long hour, double[] used)> kv in m_Handled)
            {
                w.Write(kv.Key);
                w.Write(kv.Value.hour);
                foreach (double u in kv.Value.used) w.Write(u);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing the state. Bookings of berths that are not there are dropped at the next <see cref="SetFacilities"/>.</summary>
        public void Read(BinaryReader r)
        {
            ClearState();
            byte version = r.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException($"port state format {version} is newer than this game's ({FormatVersion})");
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                long key = r.ReadInt64();
                m_Bookings[key] = new PortBooking(r.ReadInt64(), r.ReadInt64());
            }

            int lines = r.ReadInt32();
            for (int i = 0; i < lines; i++)
            {
                int id = r.ReadInt32();
                long hour = r.ReadInt64();
                var used = new double[5];
                for (int u = 0; u < used.Length; u++) used[u] = r.ReadDouble();
                m_Handled[id] = (hour, used);
            }

            Revision++;
        }

        /// <summary>Forgets the bookings and the hour's handling (not the facilities).</summary>
        public void ClearState()
        {
            m_Bookings.Clear();
            m_Handled.Clear();
            Revision++;
        }

        static double Sq(double dx, double dz) => dx * dx + dz * dz;

        /// <summary>A facility's berths in words, for the placing tool and the info panel: each berth's depth at low tide and the deepest draught it takes.</summary>
        public static string Describe(PortFacility f)
        {
            if (f == null) return string.Empty;
            var parts = new List<string>();
            foreach (PortBerth b in f.Berths)
            {
                parts.Add(b.Usable
                    ? Translations.T("Berth {0}: {1} deep at low tide, ships up to {2} draught.", b.Index + 1,
                        DisplayUnits.Height(b.DepthMetres), DisplayUnits.Height(b.MaxDraughtMetres))
                    : Translations.T("Berth {0}: {1} deep at low tide, too shallow.", b.Index + 1, DisplayUnits.Height(b.DepthMetres)));
            }

            return string.Join("\n", parts);
        }
    }

    /// <summary>
    /// The city's ports in the budget (issue #570, docs/TRANSIT.md "Ports and
    /// piers"): each facility with jobs (its asset's <c>[capacity] jobs</c>) is
    /// a public employer on the labour market, and the ports cost their
    /// facilities' upkeep (<see cref="PortSpec.UpkeepCentsPerYear"/>) and
    /// their staff's wages every month, as the recurring cost <see cref="UpkeepId"/>.
    /// </summary>
    public static class PortBudget
    {
        public const string UpkeepId = "transport.ports";

        /// <summary>Port facilities' posts carry ids from here (plus the placed asset's id), above the airports'.</summary>
        public const int PostIdBase = 1 << 28;

        /// <summary>Dockers and deckhands, crane drivers and clerks, engineers and pilots, the harbour master.</summary>
        public static readonly int[] StaffSkillsMilli = { 350, 450, 160, 40 };

        public static int PostId(int facilityId) => PostIdBase + facilityId;

        /// <summary>The budget line of harbour dues (issue #570).</summary>
        public const string DuesLine = "tariff:harbour_dues";

        /// <summary>What a cargo ship pays for each call, cents, before its cargo: the port's dues for the ship (pilotage and mooring are its own).</summary>
        public const long CallDuesCents = 1_000_00;

        /// <summary>Cargo dues, cents a tonne lifted off or on.</summary>
        public const long DuesCentsPerTonne = 80;

        /// <summary>A cargo ship's harbour dues for one call at which it lifts <paramref name="kgOff"/> off and <paramref name="kgOn"/> on, cents.</summary>
        public static long CargoCallDues(long kgOff, long kgOn) =>
            CallDuesCents + (Math.Max(0, kgOff) + Math.Max(0, kgOn)) / 1000 * DuesCentsPerTonne;

        /// <summary>Every facility's posts, where it stands; none for one without jobs.</summary>
        public static void AddPosts(PortFacilities ports, List<Economy.PublicPost> into)
        {
            if (ports == null) return;
            foreach (PortFacility f in ports.All)
            {
                if (f.Jobs <= 0 || f.Id < 0 || f.Id >= PostIdBase) continue;
                into.Add(new Economy.PublicPost
                {
                    Id = PostId(f.Id),
                    Position = new Economy.MapPoint((int)Math.Round(f.X, MidpointRounding.AwayFromZero), (int)Math.Round(f.Z, MidpointRounding.AwayFromZero)),
                    Posts = Air.AirportCharges.Split(f.Jobs, StaffSkillsMilli),
                });
            }
        }

        /// <summary>The ports' monthly cost, cents: every facility's upkeep and its staff's wages (<paramref name="wages"/>, by post id; null: none known).</summary>
        public static long MonthlyCents(PortFacilities ports, Func<int, long> wages)
        {
            if (ports == null) return 0;
            long yearly = 0, monthlyWages = 0;
            foreach (PortFacility f in ports.All)
            {
                yearly += Math.Max(0, f.Spec?.UpkeepCentsPerYear ?? 0);
                if (wages != null && f.Jobs > 0) monthlyWages += wages(PostId(f.Id));
            }

            return yearly / 12 + monthlyWages;
        }
    }
}
