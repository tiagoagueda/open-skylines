using System;
using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Rail;

namespace OpenSquare.Core.Transit
{
    /// <summary>
    /// A kind of public transport vehicle as the transit model sees it: how
    /// many people it holds, how fast they get on and off, and what it costs
    /// to buy and run. The model itself (size, top speed, look) comes from its
    /// asset; <see cref="Capacity"/> is the asset's passenger count.
    /// </summary>
    public sealed class TransitVehicleType
    {
        public string Id;

        /// <summary>This train built to another gauge (issue #619): a copy under <paramref name="id"/>.</summary>
        internal TransitVehicleType WithGauge(string id, int gaugeMm)
        {
            var t = (TransitVehicleType)MemberwiseClone();
            t.Id = id;
            t.GaugeMm = gaugeMm;
            return t;
        }

        /// <summary>English, translated when shown.</summary>
        public string Name;

        public TransitMode Mode;

        /// <summary>The model, as &lt;package id&gt;/&lt;asset id&gt;.</summary>
        public string AssetId;

        /// <summary>Seats, not counting the driver.</summary>
        public int Seats;

        /// <summary>Everyone it holds, seated and standing, at crush load (the asset's passengers).</summary>
        public int Capacity;

        /// <summary>
        /// Load at which it is still comfortable: every seat taken and about four
        /// people a square metre standing. Above it a vehicle is crowded; it
        /// keeps boarding up to <see cref="Capacity"/>.
        /// </summary>
        public int ComfortCapacity;

        /// <summary>Door channels people use at once (a double door is two).</summary>
        public int DoorChannels = 2;

        /// <summary>Whether people may board at every door (smartcards, no fares sold at the front).</summary>
        public bool AllDoorBoarding;

        /// <summary>Seconds per person and door channel to get on, and to get off.</summary>
        public float BoardSeconds = 2.5f;
        public float AlightSeconds = 1.5f;

        /// <summary>Seconds to open and close the doors, kneel and pull out, whoever boards.</summary>
        public float DoorSeconds = 6f;

        /// <summary>Price new, euro cents.</summary>
        public long PurchaseCents;

        /// <summary>Running cost per kilometre in service (energy and maintenance), cents.</summary>
        public long CostPerKmCents;

        /// <summary>Running cost per hour in service (crew with their overheads), cents.</summary>
        public long CostPerHourCents;

        /// <summary>Fixed cost per vehicle a year whether it runs or not: the price spread over its working life, yearly maintenance, insurance and inspection. Cents.</summary>
        public long CostPerYearCents;

        /// <summary>Length over the bumpers, metres: the lane space it takes and the stop length it needs.</summary>
        public float LengthMetres = 12f;

        /// <summary>Top speed, km/h, and comfortable acceleration, m/s².</summary>
        public float MaxSpeedKmh = 80f;
        public float AccelerationMs2 = 1f;

        /// <summary>What it runs on, and how far a full charge or tank takes it (0: not limited, as under wires).</summary>
        public EnergySource Energy;
        public float RangeKm;

        /// <summary>Exhaust CO₂ per kilometre, grams (0 for electric vehicles).</summary>
        public float Co2GramsPerKm;

        /// <summary>Whether it runs on electricity, from a battery or wires.</summary>
        public bool IsElectric => Energy == EnergySource.Battery || Energy == EnergySource.OverheadWire || Energy == EnergySource.ThirdRail;

        /// <summary>Whether it carries its energy and must recharge or refuel (a battery bus does; a tram under wires does not).</summary>
        public bool RangeLimited => RangeKm > 0 && !VehicleSpec.IsFromInfrastructure(Energy);

        /// <summary>Rail vehicles: the track gauge it runs on, millimetres; 0 for road vehicles, and for trains the rules' gauge for their kind.</summary>
        public int GaugeMm;

        /// <summary>Trains: the other gauge a variable-gauge train runs on, after passing a gauge changer; 0 for one gauge only.</summary>
        public int SecondGaugeMm;

        /// <summary>Trains: what else it runs on (a bi-mode train's diesel engine, a metro's pantograph beside its shoes); None for one source.</summary>
        public EnergySource SecondEnergy;

        /// <summary>Trains: cars coupled together; <see cref="LengthMetres"/> is the whole train's, <see cref="CarMetres"/> one car's.</summary>
        public int Cars = 1;

        /// <summary>Trains: the model of the cars between the end cars, when they differ (a high-speed train's coaches); null for all alike.</summary>
        public string MiddleAssetId;

        /// <summary>Trains: how many cars at the ends are of <see cref="AssetId"/>: two for a multiple unit or a trainset with a power car each end, one for a locomotive hauling coaches.</summary>
        public int EndCars = 2;

        /// <summary>
        /// Trains: how many whole trainsets run coupled as one train (issue #209;
        /// two high-speed units for a 400 m train), 1 for one. <see cref="Cars"/>
        /// counts every car of them all, <see cref="EndCars"/> the end cars of
        /// each unit. See <see cref="TransitVehicleCatalog.Coupled"/>.
        /// </summary>
        public int Units = 1;

        /// <summary>Cars of one of the coupled units (all of them for a train of one unit).</summary>
        public int CarsPerUnit => Math.Max(1, Cars / Math.Max(1, Units));

        /// <summary>Length of one car, metres.</summary>
        public float CarMetres => LengthMetres / Math.Max(1, Cars);

        /// <summary>Rail vehicles: whether it has a cab at each end, so it can change ends at a crossover and go back (trains, most trams); a single-ended tram turns on a loop. False for road vehicles.</summary>
        public bool DoubleEnded;

        /// <summary>Steepest slope it climbs, rise per thousand (the spec's percent times ten); 0 when not given.</summary>
        public int MaxGradientPermille;

        /// <summary>Trains: drawn by a rack-only locomotive (#427), so it keeps to rack track (<see cref="TrainRoutes.CanRun"/>).</summary>
        public bool RackOnly;

        /// <summary>Trains: its locomotive stays at the downhill end, pushing the coaches up (#427, <see cref="RackTrains"/>).</summary>
        public bool PushesUphill;

        /// <summary>Whether it takes power from overhead wire (trams, trolleybuses).</summary>
        public bool UsesWire;

        /// <summary>Whether it cannot run without the wire: everything on wires but a trolleybus with a traction battery.</summary>
        public bool NeedsWire;

        /// <summary>How far it runs off the wire on its battery, metres (a dual-mode trolleybus); 0 when it cannot.</summary>
        public int BatteryRangeMetres;

        /// <summary>Energy per kilometre from the wire, watt-hours; 0 when it does not use wires.</summary>
        public long WireWhPerKm;

        /// <summary>
        /// Whether it drives itself (issue #423): a road vehicle whose model has no crew
        /// (<c>crew = 0</c>), as an autonomous shuttle or bus. It costs remote supervision
        /// an hour instead of a driver (<see cref="TransitVehicleCatalog.RemoteSupervisionCentsPerHour"/>),
        /// and is offered only where the rules let self-driving vehicles run (<see cref="AutonomousPolicy"/>).
        /// </summary>
        public bool Autonomous;

        /// <summary>
        /// What an hour in service costs now (issue #423): <see cref="CostPerHourCents"/>,
        /// but a self-driving vehicle pays a safety operator's wage (a driver's) while the
        /// rules require one aboard (<see cref="AutonomousPolicy.CityPermit"/>).
        /// </summary>
        public long HourCostCents => Autonomous && AutonomousPolicy.CityPermit == AutonomousPermit.SafetyOperator
            ? TransitVehicleCatalog.CrewCentsPerHour
            : CostPerHourCents;

        /// <summary>Channels people get on through: all of them with all-door boarding, else the front door's.</summary>
        public int BoardingChannels => AllDoorBoarding ? Math.Max(1, DoorChannels) : Math.Min(2, Math.Max(1, DoorChannels));

        /// <summary>
        /// The spec it was made from (price, life, maintenance; for a whole train
        /// the consist's), for the fleet's ageing (<see cref="FleetEconomics"/>).
        /// A property, not a field: the pack test compares the fields only.
        /// </summary>
        public VehicleSpec Spec { get; set; }
    }

    /// <summary>
    /// What energy costs an operator, cents per unit (litre, kWh or kg), from
    /// the ruleset in time; European fleet prices of 2024 without VAT.
    /// </summary>
    public static class EnergyPrices
    {
        public static long CentsPerUnit(EnergySource source) => source switch
        {
            EnergySource.Diesel => 150,
            EnergySource.Petrol => 170,
            EnergySource.Lpg => 90,
            EnergySource.Cng => 120,
            EnergySource.Lng => 110,
            EnergySource.Hydrogen => 1_000,
            EnergySource.Battery or EnergySource.OverheadWire or EnergySource.ThirdRail => 15,
            EnergySource.Kerosene => 80,
            EnergySource.FuelOil => 70,
            _ => 0,
        };
    }

    /// <summary>
    /// The transit vehicles lines can choose from. The base game's are one
    /// for each model in core.europe-vehicles that carries passengers on a
    /// line, kept here so the model works without packages (tests, tools);
    /// every number comes from the model's asset (see docs/ASSETS.md,
    /// "Vehicles") through <see cref="FromAsset"/>, the same way a modded
    /// vehicle's does, and a test keeps this table equal to the pack. Vehicles
    /// of other packages (mods) with a transit role join through
    /// <see cref="Refresh"/>. On top of the spec: double doors are two channels
    /// (a single door one), people get off in 60 % of the time they take to get
    /// on (TCRP Report 165), comfort is every seat and two thirds of the
    /// standing room, a driver costs €28 an hour with overheads, and insurance
    /// and inspection €3 000 a year.
    /// </summary>
    public static class TransitVehicleCatalog
    {
        public const string VehiclesPack = "core.europe-vehicles";

        public const long CrewCentsPerHour = 2_800;
        public const long InsuranceCentsPerYear = 300_000;

        /// <summary>A self-driving vehicle's share of a remote supervisor an hour (one watches about five), cents (issue #423).</summary>
        public const long RemoteSupervisionCentsPerHour = CrewCentsPerHour / 5;

        /// <summary>The longest id a line can store (a 32-byte fixed string).</summary>
        public const int MaxIdBytes = 29;

        /// <summary>The base game's, in the order lines offer them.</summary>
        public static readonly IReadOnlyList<TransitVehicleType> BaseTypes = new List<TransitVehicleType>
        {
            // No lengths in the names (#776): the lines panel shows them in the player's units.
            Base("bus.city", Translations.Mark("City bus"), TransitMode.Bus, "city-bus", 12.05, 80, Grade(Spec(30, 60, 3, 2.0, 1.3, 280_000, 15, 0.35, 3_000, EnergySource.Diesel, 0.42, 500, 1_110), 15)),
            Base("bus.midi", Translations.Mark("Electric midibus"), TransitMode.Bus,"electric-midibus", 8.55, 70, Grade(Spec(20, 35, 2, 2.5, 1.3, 380_000, 12, 0.18, 2_500, EnergySource.Battery, 0.9, 250, 0), 16)),
            Base("bus.mini", Translations.Mark("Electric minibus"), TransitMode.Bus, "electric-minibus", 7.02, 90, Grade(Spec(14, 8, 1, 4.0, 1.5, 150_000, 8, 0.1, 1_500, EnergySource.Battery, 0.35, 200, 0), 18)),
            Base("bus.articulated", Translations.Mark("Articulated bus"), TransitMode.Bus, "articulated-bus", 18.05, 80, Grade(Spec(45, 95, 4, 2.0, 1.2, 480_000, 15, 0.45, 4_000, EnergySource.Diesel, 0.48, 550, 1_270), 14)),
            // The articulated trolleybus first: the high-capacity trolleybus new lines get (#429).
            Base("trolleybus.articulated", Translations.Mark("Articulated trolleybus"), TransitMode.Trolleybus, "articulated-trolleybus", 18.05, 70, Battery(Grade(Spec(45, 100, 4, 2.0, 1.4, 1_100_000, 20, 0.4, 4_000, EnergySource.OverheadWire, 2.4, 0, 0), 15), 2.6, 20)),
            // High capacity (#421): a 24 m double-articulated bus for bus rapid transit.
            Base("bus.biarticulated", Translations.Mark("Bi-articulated bus"), TransitMode.Bus, "biarticulated-bus", 24.05, 70, Grade(Spec(50, 140, 5, 2.0, 1.1, 750_000, 15, 0.6, 6_000, EnergySource.Diesel, 0.6, 550, 1_600), 12)),
            // Self-driving (#423): no driver, so remote supervision instead of a wage.
            Base("bus.autonomous", Translations.Mark("Autonomous shuttle"), TransitMode.Bus, "autonomous-shuttle", 6.04, 40, Driverless(Grade(Spec(8, 7, 1, 3.0, 1.0, 350_000, 8, 0.25, 8_000, EnergySource.Battery, 0.25, 120, 0), 12))),
            Base("trolleybus.standard", Translations.Mark("Trolleybus"), TransitMode.Trolleybus, "trolleybus", 12.05, 70, Battery(Grade(Spec(30, 60, 3, 2.0, 1.5, 750_000, 20, 0.3, 3_000, EnergySource.OverheadWire, 1.8, 0, 0), 16), 2.0, 20)),
            Base("coach.standard", Translations.Mark("Coach"), TransitMode.Coach, "coach", 13.01, 100, Grade(Spec(53, 0, 1, 4.0, 1.0, 350_000, 15, 0.2, 4_000, EnergySource.Diesel, 0.3, 1_500, 790), 18)),
            // Coaches are seated only: 80 seats on two decks is their ceiling, below a high-capacity bus (#431).
            Base("coach.doubledeck", Translations.Mark("Double-deck coach"), TransitMode.Coach, "double-deck-coach", 13.81, 100, Grade(Spec(80, 0, 2, 4.0, 0.9, 480_000, 15, 0.26, 5_000, EnergySource.Diesel, 0.34, 1_400, 900), 16)),
            Base("tram.lowfloor", Translations.Mark("Low-floor tram"), TransitMode.Tram, "tram", 30.0, 70, Rail(Spec(60, 140, 5, 1.5, 1.3, 3_200_000, 30, 1.2, 25_000, EnergySource.OverheadWire, 3.5, 0, 0), 1435, 8)),
            Base("tram.heritage", Translations.Mark("Heritage tram"), TransitMode.Tram, "heritage-tram", 9.3, 40, Rail(Spec(22, 28, 2, 3.5, 1.0, 900_000, 60, 2.0, 30_000, EnergySource.OverheadWire, 1.5, 0, 0), 1435, 9)),
            Base("tram.hill", Translations.Mark("Hill tram, metre gauge"), TransitMode.Tram, "hill-tram", 8.7, 35, Rail(Spec(20, 38, 2, 3.5, 1.0, 950_000, 60, 2.2, 32_000, EnergySource.OverheadWire, 1.6, 0, 0), 1000, 13.5)),
            Base("tram.streetcar", Translations.Mark("Heritage streetcar"), TransitMode.Tram, "heritage-streetcar", 14.5, 50, Rail(Spec(52, 40, 2, 3.0, 1.0, 1_500_000, 60, 2.5, 40_000, EnergySource.OverheadWire, 2.2, 0, 0), 1435, 7)),
            // Trains: a whole consist; gauge 0 runs on the rules' gauge for the kind of line.
            Train("metro.4car", Translations.Mark("Metro train, 4 cars"), TransitMode.Metro, "metro-car", null, 4, 72, 90, Rail(Spec(160, 440, 12, 1.0, 1.1, 8_000_000, 35, 4.0, 200_000, EnergySource.ThirdRail, 11, 0, 0), 1435, 4)),
            Train("commuter.emu4", Translations.Mark("Electric commuter train, 4 cars"), TransitMode.CommuterRail, "commuter-train-car", null, 4, 100, 160, Rail(Spec(320, 400, 8, 1.5, 1.0, 12_000_000, 35, 5.0, 250_000, EnergySource.OverheadWire, 14, 0, 0), 0, 3.5)),
            Train("regional.dmu2", Translations.Mark("Diesel regional train, 2 cars"), TransitMode.CommuterRail, "commuter-train-car", null, 2, 50, 120, Rail(Spec(160, 200, 4, 2.0, 0.8, 5_500_000, 35, 3.0, 120_000, EnergySource.Diesel, 1.6, 1_000, 3_400), 0, 3)),
            Hauled(Train("intercity.loco", Translations.Mark("Intercity train, locomotive and 6 coaches"), TransitMode.HeavyRail, "electric-locomotive", "high-speed-coach", 7, 175, 200, Rail(Spec(360, 0, 6, 3.0, 0.5, 20_000_000, 40, 8.0, 400_000, EnergySource.OverheadWire, 22, 0, 0), 0, 2.5))),
            HighSpeed8(),
            Variable(Train("highspeed.variable", Translations.Mark("Variable-gauge high-speed train, 8 cars"), TransitMode.HighSpeedRail, "high-speed-power-car", "high-speed-coach", 8, 200, 250, Rail(Spec(360, 0, 6, 3.0, 0.5, 36_000_000, 30, 14.0, 700_000, EnergySource.OverheadWire, 26, 0, 0), 1435, 3)), 1668),
            // Two of the 8-car sets coupled (#209): a 400 m train for the busiest high-speed services, calling only at 400 m platforms.
            Coupled(HighSpeed8(),
                2, "highspeed.8car.x2", Translations.Mark("High-speed train, two 8-car units")),
        };

        static List<TransitVehicleType> s_All = new List<TransitVehicleType>(BaseTypes);
        static AssetCatalog s_RefreshedFor;

        /// <summary>Every vehicle a line can choose: the base game's, then those of other packages.</summary>
        public static IReadOnlyList<TransitVehicleType> Types => s_All;

        public static TransitVehicleType Type(string id)
        {
            foreach (TransitVehicleType t in s_All)
            {
                if (t.Id == id) return t;
            }

            // The freight train (#207) runs only the freight services, so lines are never offered it.
            if (id == RailFreight.TypeId) return RailFreight.Train;
            int at = id?.LastIndexOf('@') ?? -1;
            return at > 0 && int.TryParse(id.Substring(at + 1), out int gauge) ? AtGauge(Type(id.Substring(0, at)), gauge) : null;
        }

        /// <summary>Gauge variants made so far, by id: one object each, so a line's vehicles share it.</summary>
        static readonly Dictionary<string, TransitVehicleType> s_Gauged = new Dictionary<string, TransitVehicleType>();

        /// <summary>
        /// A train built to another gauge (issue #619): a train with no gauge
        /// of its own (<see cref="TransitVehicleType.GaugeMm"/> 0, the rules'
        /// gauge for its kind) comes in every gauge its kind of track is laid
        /// to (<see cref="RailRules.GaugesOf"/>), as Iberian-gauge commuter
        /// trains are built like standard-gauge ones. Its id is the train's
        /// with "@" and the gauge. The train itself for its own gauge, and null
        /// for a gauge it is not built to (a train with a gauge of its own, a
        /// road vehicle, a gauge its kind is never laid to).
        /// </summary>
        public static TransitVehicleType AtGauge(TransitVehicleType type, int gaugeMm)
        {
            RailKind? kind = type == null ? null : TrainRoutes.KindOf(type.Mode);
            if (kind == null) return null;
            if (gaugeMm == TrainRoutes.GaugeOf(type, RailRules.Current)) return type;
            if (type.GaugeMm != 0 || !RailRules.Current.GaugesOf(kind.Value).Contains(gaugeMm)) return null;
            string id = type.Id + "@" + gaugeMm;
            if (System.Text.Encoding.UTF8.GetByteCount(id) > MaxIdBytes) return null;
            if (!s_Gauged.TryGetValue(id, out TransitVehicleType t) || t.AssetId != type.AssetId)
            {
                s_Gauged[id] = t = type.WithGauge(id, gaugeMm);
            }

            return t;
        }

        /// <summary>A train and its builds to the other gauges of its kind's track (<see cref="AtGauge"/>), its own gauge first.</summary>
        public static IEnumerable<TransitVehicleType> AtEveryGauge(TransitVehicleType type)
        {
            if (type == null) yield break;
            yield return type;
            RailKind? kind = TrainRoutes.KindOf(type.Mode);
            if (kind == null || type.GaugeMm != 0) yield break;
            int own = TrainRoutes.GaugeOf(type, RailRules.Current);
            foreach (int gauge in RailRules.Current.GaugesOf(kind.Value))
            {
                if (gauge != own && AtGauge(type, gauge) is TransitVehicleType built) yield return built;
            }
        }

        /// <summary>The first vehicle type of a mode, the one a new line gets.</summary>
        public static TransitVehicleType DefaultFor(TransitMode mode) => s_All.FirstOrDefault(t => t.Mode == mode);

        /// <summary>The vehicles a line of <paramref name="mode"/> may run, in catalog order.</summary>
        public static List<TransitVehicleType> ChoicesFor(TransitMode mode) => s_All.Where(t => t.Mode == mode).ToList();

        /// <summary>
        /// Whether the calendar offers a vehicle type for order at a calendar
        /// millisecond: its model's dates (and its middle cars' model's) and the
        /// date rules decide (<see cref="AssetAvailability"/>). A type whose model
        /// is not loaded has no dates and is offered. Vehicles already running stay.
        /// </summary>
        public static bool Offered(TransitVehicleType type, long calendarMs, AssetCatalog catalog = null)
        {
            if (type == null) return false;
            // Self-driving vehicles (#423) only where the rules let them run.
            if (type.Autonomous && AutonomousPolicy.CityPermit == AutonomousPermit.Banned) return false;
            catalog ??= AssetCatalog.Current;
            if (catalog == null) return true;
            return AssetAvailability.IsAvailable(catalog.Find(type.AssetId), calendarMs) &&
                (type.MiddleAssetId == null || AssetAvailability.IsAvailable(catalog.Find(type.MiddleAssetId), calendarMs));
        }

        /// <summary>
        /// The model an achievement locks when that is all that keeps the type
        /// from being ordered (the pickers show it greyed, saying which
        /// achievement unlocks it); null when it is offered, or withheld for
        /// another reason.
        /// </summary>
        public static string LockedAsset(TransitVehicleType type, long calendarMs, AssetCatalog catalog = null)
        {
            if (type == null || Offered(type, calendarMs, catalog)) return null;
            if (type.Autonomous && AutonomousPolicy.CityPermit == AutonomousPermit.Banned) return null;
            catalog ??= AssetCatalog.Current;
            if (catalog == null) return null;
            OpenSquare.Core.Calendar.CalendarDate today = OpenSquare.Core.Calendar.GameCalendar.ToDate(calendarMs);
            string locked = null;
            foreach (string id in new[] { type.AssetId, type.MiddleAssetId })
            {
                CatalogAsset asset = id == null ? null : catalog.Find(id);
                if (asset == null || AssetAvailability.IsAvailable(asset, today)) continue;
                if (!OpenSquare.Core.Achievements.AchievementAssetRule.HidesOnly(asset, today)) return null;
                locked = asset.FullId;
            }

            return locked;
        }

        /// <summary>The first vehicle type of a mode the calendar offers: the one a new line gets then. Null when none is offered.</summary>
        public static TransitVehicleType DefaultFor(TransitMode mode, long calendarMs, AssetCatalog catalog = null) =>
            s_All.FirstOrDefault(t => t.Mode == mode && Offered(t, calendarMs, catalog));

        /// <summary>The transit mode of a vehicle role, or null when the role carries nobody on a line.</summary>
        public static TransitMode? ModeOfRole(string role) => role switch
        {
            "bus" => TransitMode.Bus,
            "trolleybus" => TransitMode.Trolleybus,
            "coach" => TransitMode.Coach,
            "tram" => TransitMode.Tram,
            "metro" => TransitMode.Metro,
            _ => null,
        };

        /// <summary>
        /// Adds the passenger vehicles of the loaded packages that are not in
        /// the base table (a mod's bus, a second tram), by role, in the
        /// catalog's load order so every machine lists them alike. Their id is
        /// the asset id, cut to fit a line's save. Called when the catalog
        /// changes; cheap when it has not.
        /// </summary>
        public static void Refresh(AssetCatalog catalog)
        {
            if (catalog == s_RefreshedFor)
            {
                return;
            }

            s_RefreshedFor = catalog;
            s_Gauged.Clear();
            var all = new List<TransitVehicleType>(BaseTypes);
            if (catalog != null)
            {
                var known = new HashSet<string>(BaseTypes.Select(t => t.AssetId));
                var ids = new HashSet<string>(BaseTypes.Select(t => t.Id));
                // A trainset's middle cars run inside its type, not as types of their own.
                var middles = new HashSet<string>();
                foreach (CatalogAsset a in catalog.Vehicles)
                {
                    if (a.Definition.Spec.MiddleCar.Length > 0 && a.Package != null)
                    {
                        middles.Add(AssetDefinition.FullId(a.Package.Id, a.Definition.Spec.MiddleCar));
                    }
                }

                foreach (CatalogAsset a in catalog.Vehicles)
                {
                    TransitMode? mode = ModeOf(a.Definition);
                    CatalogAsset middle = null;
                    if (mode != null && a.Definition.Spec.MiddleCar.Length > 0 && a.Package != null)
                    {
                        middle = catalog.Find(AssetDefinition.FullId(a.Package.Id, a.Definition.Spec.MiddleCar));
                        if (middle == null) continue; // A trainset without its coaches is no train.
                    }

                    int capacity = a.Definition.Spec.TrainCars > 1 ? Consist(a.Definition, middle?.Definition).Passengers : a.Definition.Passengers;
                    if (mode == null || capacity <= 0 || known.Contains(a.FullId) || middles.Contains(a.FullId))
                    {
                        continue;
                    }

                    // A left-hand traffic version (city-bus-lh) is the same type drawn for the other side, not a type of its own.
                    if (a.Definition.TrafficSide == "left" && a.FullId.EndsWith("-lh", StringComparison.Ordinal) &&
                        catalog.Find(a.FullId.Substring(0, a.FullId.Length - 3)) != null)
                    {
                        continue;
                    }

                    string id = CutToBytes(a.Definition.Id, MaxIdBytes);
                    for (int n = 2; ids.Contains(id); n++)
                    {
                        string suffix = "~" + n;
                        id = CutToBytes(a.Definition.Id, MaxIdBytes - suffix.Length) + suffix;
                    }

                    ids.Add(id);
                    all.Add(a.Definition.Spec.TrainCars > 1
                        ? FromTrain(id, a.Definition.Name, mode.Value, a.FullId, a.Definition, middle?.FullId, middle?.Definition)
                        : FromAsset(id, a.Definition.Name, mode.Value, a.FullId, a.Definition));
                }
            }

            s_All = all;
        }

        /// <summary>
        /// The kind of line a vehicle asset runs: a rail vehicle's
        /// <c>line_kind</c> when it has one (a country pack's commuter, intercity
        /// or high-speed train), else by its role (<see cref="ModeOfRole"/>).
        /// Null for vehicles that carry nobody on a line.
        /// </summary>
        public static TransitMode? ModeOf(AssetDefinition a)
        {
            if (a == null) return null;
            if (a.Mode == VehicleMode.Rail && a.Spec.LineKind.Length > 0 && LineKinds.TryParse(a.Spec.LineKind, out TransitMode kind) &&
                (kind == TransitMode.Tram || TrainRoutes.KindOf(kind) != null))
            {
                return kind;
            }

            return ModeOfRole(AssetCatalog.RoleOf(a));
        }

        /// <summary>
        /// The figures of a whole train of a rail asset with <c>train_cars</c>:
        /// its end cars and (of <paramref name="middle"/>, or of itself) the
        /// cars between, added up: seats, standing, doors, masses, price and
        /// maintenance. Acceleration, power, energy and emissions are the
        /// powered car's, which are for its usual train (docs/ASSETS.md). One
        /// car's own spec when it is no train.
        /// </summary>
        public static VehicleSpec Consist(AssetDefinition end, AssetDefinition middle)
        {
            VehicleSpec e = end.Spec;
            int cars = e.TrainCars;
            if (cars <= 1) return e;
            int endCars = Math.Min(cars, e.EndCars == 1 ? 1 : 2);
            int mids = cars - endCars;
            VehicleSpec m = middle?.Spec ?? e;
            VehicleSpec s = e.Clone();
            s.Seats = e.Seats * endCars + m.Seats * mids;
            s.Standing = e.Standing * endCars + m.Standing * mids;
            s.WheelchairSpaces = e.WheelchairSpaces * endCars + m.WheelchairSpaces * mids;
            s.Doors = e.Doors * endCars + m.Doors * mids;
            s.BoardingSeconds = Math.Max(e.BoardingSeconds, m.BoardingSeconds);
            s.EmptyMassTonnes = e.EmptyMassTonnes * endCars + m.EmptyMassTonnes * mids;
            s.GrossMassTonnes = e.GrossMassTonnes * endCars + m.GrossMassTonnes * mids;
            s.Axles = e.Axles * endCars + m.Axles * mids;
            s.PriceEuros = e.PriceEuros * endCars + m.PriceEuros * mids;
            s.MaintenanceEurosPerKm = e.MaintenanceEurosPerKm * endCars + m.MaintenanceEurosPerKm * mids;
            s.MaintenanceEurosPerYear = e.MaintenanceEurosPerYear * endCars + m.MaintenanceEurosPerYear * mids;
            s.Crew = Math.Max(1, e.Crew + m.Crew * mids);
            return s;
        }

        /// <summary>A whole train from a rail asset with <c>train_cars</c> (and its middle car's asset, if any).</summary>
        public static TransitVehicleType FromTrain(string id, string name, TransitMode mode, string assetId, AssetDefinition end, string middleAssetId, AssetDefinition middle)
        {
            VehicleSpec s = Consist(end, middle);
            TransitVehicleType t = FromSpec(id, name, mode, assetId, s);
            int cars = Math.Max(1, end.Spec.TrainCars);
            int endCars = Math.Min(cars, end.Spec.EndCars == 1 ? 1 : 2);
            t.Cars = cars;
            t.EndCars = endCars;
            t.MiddleAssetId = middle != null ? middleAssetId : null;
            t.LengthMetres = (float)(end.DepthMetres * endCars + (middle ?? end).DepthMetres * (cars - endCars));
            t.MaxSpeedKmh = (float)Math.Min(end.MaxSpeedKmh, middle?.MaxSpeedKmh ?? end.MaxSpeedKmh);
            return t;
        }

        static string CutToBytes(string s, int bytes)
        {
            while (System.Text.Encoding.UTF8.GetByteCount(s) > bytes) s = s.Substring(0, s.Length - 1);
            return s;
        }

        static TransitVehicleType Base(string id, string name, TransitMode mode, string assetId, double length, double kmh, VehicleSpec spec)
        {
            TransitVehicleType t = FromSpec(id, name, mode, assetId, spec);
            t.LengthMetres = (float)length;
            t.MaxSpeedKmh = (float)kmh;
            return t;
        }

        /// <summary>A train of <paramref name="cars"/> cars, end cars of one model and those between of another (or alike).</summary>
        static TransitVehicleType Train(string id, string name, TransitMode mode, string assetId, string middleAssetId, int cars, double length, double kmh, VehicleSpec spec)
        {
            TransitVehicleType t = Base(id, name, mode, assetId, length, kmh, spec);
            t.Cars = cars;
            t.MiddleAssetId = middleAssetId == null ? null : VehiclesPack + "/" + middleAssetId;
            if (spec.GaugeMm == 0) t.GaugeMm = 0; // The rules' gauge for its kind of line.
            return t;
        }

        /// <summary>The base game's 8-car high-speed train, alone and as two coupled units.</summary>
        static TransitVehicleType HighSpeed8() =>
            Train("highspeed.8car", Translations.Mark("High-speed train, 8 cars"), TransitMode.HighSpeedRail, "high-speed-power-car", "high-speed-coach", 8, 200, 300, Rail(Spec(360, 0, 6, 3.0, 0.5, 30_000_000, 30, 12.0, 600_000, EnergySource.OverheadWire, 28, 0, 0), 1435, 3.5));

        /// <summary>
        /// <paramref name="units"/> trains of <paramref name="unit"/> coupled as one
        /// (multiple working, issue #209): every car, place, door, price, maintenance
        /// and energy figure times the units; the same top speed, acceleration and
        /// gauges; one crew drives it, so the hourly cost stays one train's. The
        /// unit itself when <paramref name="units"/> is below 2.
        /// </summary>
        public static TransitVehicleType Coupled(TransitVehicleType unit, int units, string id, string name)
        {
            if (unit == null || units < 2) return unit;
            VehicleSpec s = (unit.Spec ?? new VehicleSpec()).Clone();
            s.Seats *= units;
            s.Standing *= units;
            s.WheelchairSpaces *= units;
            s.Doors *= units;
            s.EmptyMassTonnes *= units;
            s.GrossMassTonnes *= units;
            s.Axles *= units;
            s.PowerKw *= units;
            s.PriceEuros *= units;
            s.MaintenanceEurosPerKm *= units;
            s.MaintenanceEurosPerYear *= units;
            s.PrimaryPerKm *= units;
            s.SecondaryPerKm *= units;
            s.Co2GramsPerKm *= units;
            s.NoxGramsPerKm *= units;
            s.ParticulatesMgPerKm *= units;
            TransitVehicleType t = FromSpec(id, name, unit.Mode, unit.AssetId, s);
            t.GaugeMm = unit.GaugeMm;
            t.SecondGaugeMm = unit.SecondGaugeMm;
            t.Cars = Math.Max(1, unit.Cars) * units;
            t.EndCars = unit.EndCars;
            t.Units = Math.Max(1, unit.Units) * units;
            t.MiddleAssetId = unit.MiddleAssetId;
            t.LengthMetres = unit.LengthMetres * units;
            t.MaxSpeedKmh = unit.MaxSpeedKmh;
            t.CostPerHourCents = unit.CostPerHourCents;
            return t;
        }

        /// <summary>
        /// Cars of one coupled unit of the line vehicle drawn as <paramref name="assetId"/>
        /// with <paramref name="cars"/> cars in all (the presenter puts the end cars at
        /// each unit's ends); <paramref name="cars"/> when no coupled type matches.
        /// </summary>
        public static int CarsPerUnit(string assetId, int cars)
        {
            if (assetId == null || cars <= 1) return Math.Max(1, cars);
            foreach (TransitVehicleType t in s_All)
            {
                if (t.Units > 1 && t.Cars == cars && t.AssetId == assetId) return t.CarsPerUnit;
            }

            return cars;
        }

        /// <summary>A locomotive and its coaches: one end car.</summary>
        static TransitVehicleType Hauled(TransitVehicleType t)
        {
            t.EndCars = 1;
            return t;
        }

        /// <summary>A variable-gauge train: through a gauge changer it runs on <paramref name="secondGaugeMm"/> too.</summary>
        static TransitVehicleType Variable(TransitVehicleType t, int secondGaugeMm)
        {
            t.SecondGaugeMm = secondGaugeMm;
            return t;
        }

        static VehicleSpec Spec(int seats, int standing, int doors, double boarding, double accel, double price, double lifeYears, double maintKm, double maintYear, EnergySource energy, double perKm, double rangeKm, double co2) =>
            new VehicleSpec
            {
                Seats = seats, Standing = standing, Doors = doors, BoardingSeconds = boarding, Crew = 1, AccelerationMs2 = accel,
                PriceEuros = price, LifeYears = lifeYears, MaintenanceEurosPerKm = maintKm, MaintenanceEurosPerYear = maintYear,
                Primary = energy, PrimaryPerKm = perKm, PrimaryRangeKm = rangeKm, Co2GramsPerKm = co2,
            };

        /// <summary>A transit vehicle type from a vehicle asset: its spec, length and top speed.</summary>
        public static TransitVehicleType FromAsset(string id, string name, TransitMode mode, string assetId, AssetDefinition asset)
        {
            TransitVehicleType t = FromSpec(id, name, mode, assetId, asset.Spec);
            t.LengthMetres = (float)asset.DepthMetres;
            t.MaxSpeedKmh = (float)asset.MaxSpeedKmh;
            return t;
        }

        /// <summary>A vehicle with nobody at the wheel (#423).</summary>
        static VehicleSpec Driverless(VehicleSpec spec)
        {
            spec.Crew = 0;
            return spec;
        }

        static VehicleSpec Grade(VehicleSpec spec, double gradientPercent)
        {
            spec.MaxGradientPercent = gradientPercent;
            return spec;
        }

        static VehicleSpec Rail(VehicleSpec spec, int gaugeMm, double gradientPercent)
        {
            spec.GaugeMm = gaugeMm;
            return Grade(spec, gradientPercent);
        }

        /// <summary>A dual-mode trolleybus: wires first, a traction battery for <paramref name="rangeKm"/> off them.</summary>
        static VehicleSpec Battery(VehicleSpec spec, double perKm, double rangeKm)
        {
            spec.Secondary = EnergySource.Battery;
            spec.SecondaryPerKm = perKm;
            spec.SecondaryRangeKm = rangeKm;
            spec.Powertrain = PowertrainKind.DualMode;
            return spec;
        }

        /// <summary>A transit vehicle type from a vehicle's spec (the base game's, or a mod's).</summary>
        public static TransitVehicleType FromSpec(string id, string name, TransitMode mode, string assetId, VehicleSpec spec)
        {
            int doors = Math.Max(1, spec.Doors);
            long energyPerKm = (long)Math.Round(spec.PrimaryPerKm * EnergyPrices.CentsPerUnit(spec.Primary));
            long depreciation = spec.LifeYears > 0 ? (long)Math.Round(spec.PriceCents / spec.LifeYears) : 0;
            bool rail = TransitModes.GuidewayOf(mode) == Guideway.Rail;
            bool autonomous = TransitModes.GuidewayOf(mode) == Guideway.Road && spec.Crew == 0;
            bool wire = spec.Primary == EnergySource.OverheadWire;
            bool battery = wire && spec.Powertrain == PowertrainKind.DualMode && spec.Secondary == EnergySource.Battery && spec.SecondaryRangeKm > 0;
            return new TransitVehicleType
            {
                Id = id,
                Name = name,
                Mode = mode,
                AssetId = assetId.Contains("/") ? assetId : VehiclesPack + "/" + assetId,
                Seats = spec.Seats,
                Capacity = spec.Passengers,
                ComfortCapacity = spec.Seats + spec.Standing * 2 / 3,
                DoorChannels = doors == 1 ? 1 : doors * 2,
                AllDoorBoarding = rail || doors >= 4,
                BoardSeconds = (float)spec.BoardingSeconds,
                AlightSeconds = (float)(spec.BoardingSeconds * 0.6),
                DoorSeconds = doors == 1 ? 10f : rail ? 8f : 6f,
                PurchaseCents = spec.PriceCents,
                CostPerKmCents = spec.MaintenanceCentsPerKm + energyPerKm,
                CostPerHourCents = autonomous ? RemoteSupervisionCentsPerHour : CrewCentsPerHour * Math.Max(1, spec.Crew),
                Autonomous = autonomous,
                CostPerYearCents = depreciation + spec.MaintenanceCentsPerYear + InsuranceCentsPerYear,
                AccelerationMs2 = spec.AccelerationMs2 > 0 ? (float)spec.AccelerationMs2 : 1f,
                Energy = spec.Primary,
                RangeKm = (float)spec.PrimaryRangeKm,
                Co2GramsPerKm = (float)spec.Co2GramsPerKm,
                GaugeMm = rail ? (spec.GaugeMm > 0 ? spec.GaugeMm : Traction.StandardGaugeMm) : 0,
                SecondGaugeMm = rail ? spec.SecondGaugeMm : 0,
                SecondEnergy = rail && spec.Powertrain == PowertrainKind.DualMode ? spec.Secondary : EnergySource.None,
                DoubleEnded = rail && spec.Cabs != 1,
                MaxGradientPermille = (int)Math.Round(spec.MaxGradientPercent * 10),
                RackOnly = rail && spec.RackOnly,
                PushesUphill = rail && spec.PushesUphill,
                UsesWire = wire,
                NeedsWire = wire && !battery && !(rail && spec.Powertrain == PowertrainKind.DualMode && spec.Secondary != EnergySource.None),
                BatteryRangeMetres = battery ? (int)Math.Round(spec.SecondaryRangeKm * 1000) : 0,
                WireWhPerKm = wire ? spec.PrimaryMilliPerKm : 0,
                Spec = spec,
            };
        }
    }
}
