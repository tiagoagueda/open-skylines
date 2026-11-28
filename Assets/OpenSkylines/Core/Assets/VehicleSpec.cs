using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Assets
{
    /// <summary>What a vehicle runs on. Names in asset.toml are the snake_case of these.</summary>
    public enum EnergySource
    {
        /// <summary>Nothing of its own: hauled (wagons, unpowered coaches).</summary>
        None,
        /// <summary>Pedalled or rowed.</summary>
        Muscle,
        Petrol,
        Diesel,
        /// <summary>Liquefied petroleum gas (autogas, propane), kilograms.</summary>
        Lpg,
        /// <summary>Compressed natural gas or biomethane, kilograms.</summary>
        Cng,
        /// <summary>Liquefied natural gas, kilograms.</summary>
        Lng,
        Hydrogen,
        /// <summary>A traction battery charged at a depot, a charger or under wires.</summary>
        Battery,
        /// <summary>Electricity from overhead wires (trams, trolleybuses, electric trains), while under them.</summary>
        OverheadWire,
        /// <summary>Electricity from a third (conductor) rail, while on it.</summary>
        ThirdRail,
        /// <summary>Jet fuel (Jet A-1), for turbine aircraft and helicopters.</summary>
        Kerosene,
        /// <summary>Aviation petrol, for piston aircraft.</summary>
        Avgas,
        /// <summary>Heavy or intermediate marine fuel oil.</summary>
        FuelOil,
        /// <summary>Sails.</summary>
        Wind,
    }

    /// <summary>How a stored quantity of an <see cref="EnergySource"/> is measured.</summary>
    public enum EnergyUnit
    {
        None,
        Litre,
        Kilogram,
        KilowattHour,
    }

    /// <summary>How a vehicle's primary and secondary energy sources work together.</summary>
    public enum PowertrainKind
    {
        /// <summary>One source only (no secondary).</summary>
        Single,
        /// <summary>The secondary only makes electricity (a generator or fuel cell) for the primary's electric drive: both are drawn per km, the vehicle can run on its battery alone for the secondary's range.</summary>
        Series,
        /// <summary>Both drive the wheels together (a hybrid): both are drawn per km in normal running.</summary>
        Parallel,
        /// <summary>One or the other, never both: a trolleybus on wires or on its battery, a bi-mode train on wires or on diesel. Each is drawn per km only while in use.</summary>
        DualMode,
    }

    /// <summary>How a vehicle loses value with age.</summary>
    public enum DepreciationCurve
    {
        /// <summary>The same amount each year, from the price down to the residual value at the end of its service life.</summary>
        StraightLine,
        /// <summary>The same share of the remaining value each year (cars: steep at first), never below the residual value.</summary>
        DecliningBalance,
    }

    /// <summary>
    /// A vehicle's performance, capacity detail, energy, emissions and costs:
    /// the [vehicle] keys beyond mode, speed, passengers and cargo, and the
    /// [vehicle_performance], [vehicle_energy], [vehicle_emissions] and
    /// [vehicle_costs] tables of asset.toml (docs/ASSETS.md). The same fields
    /// serve road, rail, water and air vehicles. Authored values are in
    /// natural units (m/s², kWh, euros); the <c>...Milli</c>, <c>...Cents</c>
    /// and <c>...Bp</c> properties give the integers the simulation uses, so
    /// that it stays deterministic (see <see cref="VehicleEconomics"/>).
    /// A file that leaves a key out gets the default for its role
    /// (<see cref="Defaults"/>).
    /// </summary>
    public sealed class VehicleSpec
    {
        // ---- [vehicle]: capacity detail ----

        /// <summary>Seats for passengers (the driver and crew not counted).</summary>
        public int Seats;
        /// <summary>Standing places for passengers, at the operator's comfort density (about 4 people per m²).</summary>
        public int Standing;
        /// <summary>Wheelchair (or pram) spaces, part of the standing area.</summary>
        public int WheelchairSpaces;
        /// <summary>Drivers and staff on board in service: jobs for an operator. For private cars the driver is one of the travellers.</summary>
        public int Crew = 1;
        /// <summary>Cargo volume in cubic metres (0 when only the mass matters).</summary>
        public double CargoCubicMetres;
        /// <summary>What kind of cargo it takes (<see cref="CargoKinds"/>); empty without cargo.</summary>
        public string CargoKind = string.Empty;
        /// <summary>Passenger doors on the platform or kerb side; each is one boarding stream (a wide double door counts as two).</summary>
        public int Doors;
        /// <summary>Seconds for one passenger to board or alight through one door.</summary>
        public double BoardingSeconds;
        /// <summary>Step-free boarding from a kerb or platform (low floor, level boarding).</summary>
        public bool StepFree;
        /// <summary>Minutes to load or unload a full cargo.</summary>
        public double LoadingMinutes;
        /// <summary>Most vehicles of this kind run together as one (rail cars in a train, 1 elsewhere).</summary>
        public int MaxUnits = 1;
        /// <summary>Rail only: the track gauge it runs on, millimetres (1435 standard, 1668 Iberian, 1000 metre gauge). 0 for road, water and air.</summary>
        public int GaugeMm;
        /// <summary>Rail only: driving cabs, 1 (single-ended: turns on a loop) or 2 (double-ended: changes ends at a crossover); 0 when the file does not say, taken as 2.</summary>
        public int Cabs;
        /// <summary>Rail only: the other gauge of a variable-gauge train (it changes at a gauge changer), millimetres; 0 for one gauge.</summary>
        public int SecondGaugeMm;
        /// <summary>
        /// Rail only: the electrification systems an electric train takes
        /// (25 kV 50 Hz, 1.5 kV DC...): one, or several for a multi-system
        /// train. Empty when the file does not say (any system of its kind).
        /// </summary>
        public OpenSkylines.Core.Rail.PowerSystem[] PowerSystems = Array.Empty<OpenSkylines.Core.Rail.PowerSystem>();
        /// <summary>
        /// Rail only: the kind of line it is built for, one of <see cref="LineKindWords"/>
        /// (the line kinds' words); empty when not given. A train with a line
        /// kind is offered to lines of that kind (TransitVehicleCatalog.Refresh).
        /// </summary>
        public string LineKind = string.Empty;
        /// <summary>Rail only: cars in its usual train (a whole multiple unit or trainset); 0 when it is one car on its own.</summary>
        public int TrainCars;
        /// <summary>Rail only: how many of the train's cars are this model, at its ends: 2 for a unit with a cab each end, 1 for a locomotive with its coaches; 0 when not given (2).</summary>
        public int EndCars;
        /// <summary>Rail only: the asset id, in the same package, of the cars between the end cars when they differ (a trainset's coaches); empty for all alike.</summary>
        public string MiddleCar = string.Empty;
        /// <summary>
        /// Rail only: a rack-only locomotive (issue #427), driven by its cogwheels
        /// alone with no adhesion drive, so its train keeps to rack track (the
        /// Brienz Rothorn's, the Schafberg's).
        /// </summary>
        public bool RackOnly;
        /// <summary>
        /// Rail only: a locomotive that stays at the downhill end of its train
        /// (issue #427): it pushes its coaches up and leads them down, so they
        /// can never run away below it, as on Swiss and Austrian rack lines.
        /// </summary>
        public bool PushesUphill;

        /// <summary>The words <c>line_kind</c> takes, as the line kinds read them.</summary>
        public static readonly string[] LineKindWords = { "tram", "light_rail", "metro", "commuter", "intercity", "high_speed", "rack", "maglev", "vacuum_tube" };

        /// <summary>The standard gauge, 1435 mm: what a rail vehicle runs on unless its file says otherwise.</summary>
        public const int StandardGaugeMm = 1435;

        // ---- [vehicle_performance] ----

        /// <summary>Greatest acceleration from standstill at full load, m/s²; for powered rail vehicles, with their usual train; on the take-off run for aircraft. 0 when hauled.</summary>
        public double AccelerationMs2;
        /// <summary>Normal service braking, comfortable for passengers, m/s².</summary>
        public double BrakingMs2;
        /// <summary>Emergency braking, m/s²; at least the service braking.</summary>
        public double EmergencyBrakingMs2;
        /// <summary>Traction power, kW (0 when hauled or unpowered).</summary>
        public double PowerKw;
        /// <summary>Mass empty, ready to run, tonnes.</summary>
        public double EmptyMassTonnes;
        /// <summary>Most mass allowed when fully loaded, tonnes.</summary>
        public double GrossMassTonnes;
        /// <summary>Axles on the ground (0 for ships and aircraft): with the gross mass, gives the axle load that wears roads and limits which tracks and bridges it may use.</summary>
        public int Axles;
        /// <summary>Tightest turn, metres: road kerb-to-kerb turning radius, rail minimum curve radius, ships' turning circle radius, aircraft ground turn. 0 if not applicable.</summary>
        public double TurningRadiusMetres;
        /// <summary>Steepest gradient it can start on at full load, percent. 0 if not applicable (hauled, ships, aircraft).</summary>
        public double MaxGradientPercent;

        // ---- [vehicle_energy] ----

        public EnergySource Primary;
        /// <summary>Primary energy drawn per km in normal service, in the source's unit (<see cref="UnitOf"/>).</summary>
        public double PrimaryPerKm;
        /// <summary>Range on a full primary store, km; 0 when it is not stored (wires, rails, muscle, wind).</summary>
        public double PrimaryRangeKm;
        public EnergySource Secondary;
        public double SecondaryPerKm;
        public double SecondaryRangeKm;
        public PowertrainKind Powertrain = PowertrainKind.Single;

        // ---- [vehicle_emissions] (tailpipe; the grid's own emissions are counted at the power station) ----

        public double Co2GramsPerKm;
        public double NoxGramsPerKm;
        /// <summary>Exhaust particulates, milligrams per km.</summary>
        public double ParticulatesMgPerKm;
        /// <summary>Sound level beside it in normal running, dB(A) at 7.5 m (road: passing at 50 km/h; aircraft at take-off power).</summary>
        public double NoiseDb;

        // ---- [vehicle_costs] (euros at 2025 prices) ----

        public double PriceEuros;
        /// <summary>Expected service life in years and in km: whichever comes first.</summary>
        public double LifeYears;
        public double LifeKm;
        public DepreciationCurve Depreciation = DepreciationCurve.StraightLine;
        /// <summary>Declining balance only: share of the remaining value lost each year, percent.</summary>
        public double DepreciationPercentPerYear;
        /// <summary>Value left at the end of its life (resale or scrap), percent of the price.</summary>
        public double ResidualPercent;
        /// <summary>Maintenance per km run and per year owned when new, euros.</summary>
        public double MaintenanceEurosPerKm;
        public double MaintenanceEurosPerYear;
        /// <summary>Maintenance grows by this share of the new cost for each year of age, percent.</summary>
        public double MaintenanceGrowthPercentPerYear;
        /// <summary>Reliability: mean distance between failures that take it out of service, km, when new and well kept.</summary>
        public double MdbfKm;
        /// <summary>Wear: condition lost per year of age and per 100 000 km, percent, when maintained (neglect multiplies it).</summary>
        public double WearPercentPerYear;
        public double WearPercentPer100kKm;

        /// <summary>The kinds of cargo vehicles carry; these decide where they can load.</summary>
        public static readonly string[] CargoKinds =
        {
            "general", "parcels", "container", "liquid", "gas", "bulk", "chilled", "livestock", "vehicles", "refuse", "water", "mail",
        };

        public int Passengers => Seats + Standing;
        public bool IsHybrid => Secondary != EnergySource.None;
        public bool IsPowered => PowerKw > 0;

        // ---- Integers for the simulation ----

        public long PriceCents => ToLong(PriceEuros * 100);
        public long MaintenanceCentsPerKm => ToLong(MaintenanceEurosPerKm * 100);
        public long MaintenanceCentsPerYear => ToLong(MaintenanceEurosPerYear * 100);
        public int AccelerationMilli => (int)ToLong(AccelerationMs2 * 1000);
        public int BrakingMilli => (int)ToLong(BrakingMs2 * 1000);
        public int EmergencyBrakingMilli => (int)ToLong(EmergencyBrakingMs2 * 1000);
        public long LifeDays => ToLong(LifeYears * 365);
        public long LifeMetres => ToLong(LifeKm * 1000);
        public long MdbfMetres => ToLong(MdbfKm * 1000);
        /// <summary>Basis points: 1 % = 100.</summary>
        public int DepreciationBpPerYear => (int)ToLong(DepreciationPercentPerYear * 100);
        public int ResidualBp => (int)ToLong(ResidualPercent * 100);
        public int MaintenanceGrowthBpPerYear => (int)ToLong(MaintenanceGrowthPercentPerYear * 100);
        public int WearBpPerYear => (int)ToLong(WearPercentPerYear * 100);
        public int WearBpPer100kKm => (int)ToLong(WearPercentPer100kKm * 100);
        /// <summary>Primary and secondary energy per km in thousandths of their unit (millilitres, grams, watt-hours).</summary>
        public long PrimaryMilliPerKm => ToLong(PrimaryPerKm * 1000);
        public long SecondaryMilliPerKm => ToLong(SecondaryPerKm * 1000);

        static long ToLong(double v) => (long)Math.Round(v, MidpointRounding.AwayFromZero);

        public static EnergyUnit UnitOf(EnergySource s) => s switch
        {
            EnergySource.Petrol or EnergySource.Diesel or EnergySource.Kerosene or EnergySource.Avgas or EnergySource.FuelOil => EnergyUnit.Litre,
            EnergySource.Lpg or EnergySource.Cng or EnergySource.Lng or EnergySource.Hydrogen => EnergyUnit.Kilogram,
            EnergySource.Battery or EnergySource.OverheadWire or EnergySource.ThirdRail => EnergyUnit.KilowattHour,
            _ => EnergyUnit.None,
        };

        /// <summary>Whether the vehicle carries this source with it (a tank or battery with a range) rather than drawing it as it goes.</summary>
        public static bool IsStored(EnergySource s) => UnitOf(s) != EnergyUnit.None && !IsFromInfrastructure(s);

        /// <summary>Wires and conductor rails: available only where the network has them.</summary>
        public static bool IsFromInfrastructure(EnergySource s) => s == EnergySource.OverheadWire || s == EnergySource.ThirdRail;

        public static string SourceName(EnergySource s) => Snake(s.ToString());
        public static string PowertrainName(PowertrainKind p) => Snake(p.ToString());
        public static string DepreciationName(DepreciationCurve d) => Snake(d.ToString());
        public static string UnitName(EnergyUnit u) => u switch
        {
            EnergyUnit.Litre => "l",
            EnergyUnit.Kilogram => "kg",
            EnergyUnit.KilowattHour => "kWh",
            _ => string.Empty,
        };

        static string Snake(string pascal)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < pascal.Length; i++)
            {
                char c = pascal[i];
                if (char.IsUpper(c) && i > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }

            return sb.ToString();
        }

        static T ParseEnum<T>(string id, string key, string text) where T : struct, Enum
        {
            foreach (T value in Enum.GetValues(typeof(T)).Cast<T>())
            {
                if (Snake(value.ToString()) == text)
                {
                    return value;
                }
            }

            string expected = string.Join(", ", Enum.GetValues(typeof(T)).Cast<T>().Select(v => Snake(v.ToString())));
            throw new ModException($"{id}: unknown {key} '{text}' (expected {expected})");
        }

        public VehicleSpec Clone() => (VehicleSpec)MemberwiseClone();

        /// <summary>
        /// What a vehicle of this role is assumed to have when its file leaves a
        /// key out: rough European typicals, so that a community vehicle with only
        /// mode, speed and capacity still runs, costs and wears. Passengers split
        /// into seats and standing by role.
        /// </summary>
        public static VehicleSpec Defaults(string role, VehicleMode mode, int passengers, double cargoTonnes, double lengthMetres)
        {
            var s = new VehicleSpec();
            void Set(double acc, double brake, double emergency, EnergySource fuel, double perKm, double rangeKm, double price, double lifeYears, double lifeKm, double mdbfKm, double maintKm, double maintYear)
            {
                s.AccelerationMs2 = acc;
                s.BrakingMs2 = brake;
                s.EmergencyBrakingMs2 = emergency;
                s.Primary = fuel;
                s.PrimaryPerKm = perKm;
                s.PrimaryRangeKm = rangeKm;
                s.PriceEuros = price;
                s.LifeYears = lifeYears;
                s.LifeKm = lifeKm;
                s.MdbfKm = mdbfKm;
                s.MaintenanceEurosPerKm = maintKm;
                s.MaintenanceEurosPerYear = maintYear;
            }

            switch (role)
            {
                case "car": case "taxi": case "police": Set(2.8, 3.0, 9.0, EnergySource.Petrol, 0.06, 750, 25_000, 15, 200_000, 60_000, 0.05, 450); break;
                case "van": Set(2.0, 2.5, 8.0, EnergySource.Diesel, 0.09, 900, 42_000, 10, 300_000, 60_000, 0.08, 700); break;
                case "lorry": case "refuse": Set(1.0, 2.0, 6.0, EnergySource.Diesel, 0.3, 1500, 130_000, 12, 1_000_000, 80_000, 0.12, 3000); break;
                case "bus": case "coach": Set(1.3, 1.3, 5.0, EnergySource.Diesel, 0.42, 500, 280_000, 15, 900_000, 15_000, 0.35, 3000); break;
                case "trolleybus": Set(1.5, 1.3, 5.0, EnergySource.OverheadWire, 1.8, 0, 750_000, 20, 1_200_000, 20_000, 0.3, 3000); break;
                case "fire": case "ambulance": Set(1.8, 2.5, 7.0, EnergySource.Diesel, 0.2, 600, 200_000, 12, 250_000, 20_000, 0.5, 4000); break;
                case "bicycle": Set(1.0, 1.5, 4.0, EnergySource.Muscle, 0, 0, 700, 10, 30_000, 4_000, 0.02, 60); break;
                case "motorcycle": Set(4.0, 3.0, 8.5, EnergySource.Petrol, 0.045, 350, 9_000, 12, 100_000, 30_000, 0.06, 300); break;
                case "tram": Set(1.3, 1.2, 2.8, EnergySource.OverheadWire, 3.5, 0, 3_200_000, 30, 2_500_000, 25_000, 1.2, 25_000); break;
                case "metro": Set(1.2, 1.1, 1.4, EnergySource.ThirdRail, 2.8, 0, 2_000_000, 35, 4_000_000, 50_000, 0.6, 20_000); break;
                case "train": case "locomotive": Set(0.5, 0.6, 1.0, EnergySource.OverheadWire, 5, 0, 3_000_000, 35, 6_000_000, 60_000, 0.8, 25_000); break;
                case "wagon": Set(0, 0.4, 0.6, EnergySource.None, 0, 0, 130_000, 40, 4_000_000, 300_000, 0.06, 3000); break;
                case "ship": Set(0.05, 0.05, 0.1, EnergySource.Diesel, 20, 5000, 10_000_000, 30, 3_000_000, 50_000, 5, 300_000); break;
                case "aircraft": Set(2.0, 2.0, 3.5, EnergySource.Kerosene, 2, 2000, 20_000_000, 25, 25_000_000, 80_000, 2, 200_000); break;
                default:
                    switch (mode)
                    {
                        case VehicleMode.Rail: Set(0.5, 0.6, 1.0, EnergySource.OverheadWire, 5, 0, 3_000_000, 35, 6_000_000, 60_000, 0.8, 25_000); break;
                        case VehicleMode.Water: Set(0.05, 0.05, 0.1, EnergySource.Diesel, 20, 5000, 10_000_000, 30, 3_000_000, 50_000, 5, 300_000); break;
                        case VehicleMode.Air: Set(2.0, 2.0, 3.5, EnergySource.Kerosene, 2, 2000, 20_000_000, 25, 25_000_000, 80_000, 2, 200_000); break;
                        default: Set(2.0, 2.5, 8.0, EnergySource.Diesel, 0.1, 800, 40_000, 12, 300_000, 50_000, 0.08, 700); break;
                    }

                    break;
            }

            bool standees = role == "bus" || role == "trolleybus" || role == "tram" || role == "metro" || (role == "train" && mode == VehicleMode.Rail);
            s.Standing = standees ? passengers * 2 / 3 : 0;
            s.Seats = passengers - s.Standing;
            s.Crew = role == "wagon" ? 0 : 1;
            s.Doors = passengers == 0 ? 0 : standees ? 3 : 1;
            s.BoardingSeconds = passengers == 0 ? 0 : standees ? 2.0 : 5.0;
            s.StepFree = standees;
            s.GaugeMm = mode == VehicleMode.Rail ? StandardGaugeMm : 0;
            s.CargoKind = cargoTonnes > 0 ? "general" : string.Empty;
            s.LoadingMinutes = cargoTonnes > 0 ? 30 : 0;
            s.PowerKw = s.Primary == EnergySource.None ? 0 : 100;
            // Mass from length (tonnes per metre, typical of the kind), plus 75 kg a passenger and the cargo.
            double perMetre = mode switch
            {
                VehicleMode.Rail => role == "tram" ? 1.4 : role == "wagon" ? 1.3 : 2.2,
                VehicleMode.Water => 40,
                VehicleMode.Air => 1.2,
                _ => role == "car" || role == "taxi" || role == "police" ? 0.3 : role == "bicycle" ? 0.01 : role == "motorcycle" ? 0.09 : role == "van" ? 0.35 : 0.9,
            };
            s.EmptyMassTonnes = Math.Round(Math.Max(0.01, lengthMetres) * perMetre, 2);
            s.GrossMassTonnes = Math.Round(s.EmptyMassTonnes + passengers * 0.075 + Math.Max(0, cargoTonnes), 2);
            s.Axles = mode == VehicleMode.Rail ? 4 : mode == VehicleMode.Road ? Math.Max(2, (int)Math.Ceiling(s.GrossMassTonnes / 10)) : 0;
            s.ResidualPercent = 5;
            s.MaintenanceGrowthPercentPerYear = 4;
            // Worn out (about 10 % left) at the end of its life, half by age and half by distance.
            s.WearPercentPerYear = s.LifeYears > 0 ? Math.Round(45 / s.LifeYears, 2) : 0;
            s.WearPercentPer100kKm = s.LifeKm > 0 ? Math.Round(45 / (s.LifeKm / 100_000), 3) : 0;
            return s;
        }

        // ---- Reading and writing ----

        internal static VehicleSpec Read(string id, VehicleSpec defaults, Dictionary<string, object> vehicle, Dictionary<string, object> performance,
            Dictionary<string, object> energy, Dictionary<string, object> emissions, Dictionary<string, object> costs,
            Func<string, Dictionary<string, object>, string, double, double> num, Func<Dictionary<string, object>, string, string> str)
        {
            VehicleSpec s = defaults.Clone();
            // Passengers are seats plus standing; give either and the other is the rest of the passengers.
            bool hasPassengers = vehicle.ContainsKey("passengers");
            int passengers = (int)num(id, vehicle, "passengers", 0);
            bool hasSeats = vehicle.ContainsKey("seats"), hasStanding = vehicle.ContainsKey("standing");
            if (hasSeats || hasStanding)
            {
                s.Seats = (int)num(id, vehicle, "seats", hasPassengers ? passengers - num(id, vehicle, "standing", 0) : 0);
                s.Standing = (int)num(id, vehicle, "standing", hasPassengers ? passengers - s.Seats : 0);
            }

            s.WheelchairSpaces = (int)num(id, vehicle, "wheelchair_spaces", s.WheelchairSpaces);
            s.Crew = (int)num(id, vehicle, "crew", s.Crew);
            s.CargoCubicMetres = num(id, vehicle, "cargo_m3", s.CargoCubicMetres);
            s.CargoKind = str(vehicle, "cargo_kind") ?? s.CargoKind;
            if (s.CargoKind.Length > 0 && !CargoKinds.Contains(s.CargoKind))
            {
                throw new ModException($"{id}: unknown cargo_kind '{s.CargoKind}' (expected {string.Join(", ", CargoKinds)})");
            }

            s.Doors = (int)num(id, vehicle, "doors", s.Doors);
            s.BoardingSeconds = num(id, vehicle, "boarding_s", s.BoardingSeconds);
            if (vehicle.TryGetValue("step_free", out object stepFree))
            {
                s.StepFree = stepFree as bool? ?? throw new ModException($"{id}: \"step_free\" must be true or false");
            }

            s.LoadingMinutes = num(id, vehicle, "loading_min", s.LoadingMinutes);
            s.MaxUnits = (int)num(id, vehicle, "max_units", s.MaxUnits);
            s.GaugeMm = (int)num(id, vehicle, "gauge_mm", s.GaugeMm);
            s.Cabs = (int)num(id, vehicle, "cabs", s.Cabs);
            s.SecondGaugeMm = (int)num(id, vehicle, "second_gauge_mm", s.SecondGaugeMm);
            s.TrainCars = (int)num(id, vehicle, "train_cars", s.TrainCars);
            s.EndCars = (int)num(id, vehicle, "end_cars", s.EndCars);
            s.MiddleCar = str(vehicle, "middle_car") ?? s.MiddleCar;
            if (vehicle.TryGetValue("rack_only", out object rackOnly))
            {
                s.RackOnly = rackOnly as bool? ?? throw new ModException($"{id}: \"rack_only\" must be true or false");
            }

            if (vehicle.TryGetValue("pushes_uphill", out object pushes))
            {
                s.PushesUphill = pushes as bool? ?? throw new ModException($"{id}: \"pushes_uphill\" must be true or false");
            }

            string lineKind = str(vehicle, "line_kind");
            if (lineKind != null)
            {
                if (!LineKindWords.Contains(lineKind))
                {
                    throw new ModException($"{id}: unknown line_kind '{lineKind}' (expected {string.Join(", ", LineKindWords)})");
                }

                s.LineKind = lineKind;
            }

            if (vehicle.TryGetValue("power_systems", out object systems))
            {
                if (!(systems is List<object> list))
                {
                    throw new ModException($"{id}: \"power_systems\" must be a list, such as [\"25kV 50Hz\", \"1.5kV DC\"]");
                }

                var parsed = new List<OpenSkylines.Core.Rail.PowerSystem>();
                foreach (object o in list)
                {
                    if (!(o is string text) || !OpenSkylines.Core.Rail.PowerSystem.TryParse(text, out OpenSkylines.Core.Rail.PowerSystem p) || p.IsNone)
                    {
                        throw new ModException($"{id}: unknown power system '{o}' in \"power_systems\" (such as \"25kV 50Hz\", \"15kV 16.7Hz\", \"3kV DC\", \"750V DC\")");
                    }

                    parsed.Add(p);
                }

                s.PowerSystems = parsed.ToArray();
            }

            s.AccelerationMs2 = num(id, performance, "acceleration_ms2", s.AccelerationMs2);
            s.BrakingMs2 = num(id, performance, "braking_ms2", s.BrakingMs2);
            s.EmergencyBrakingMs2 = num(id, performance, "emergency_braking_ms2", s.EmergencyBrakingMs2);
            s.PowerKw = num(id, performance, "power_kw", s.PowerKw);
            s.EmptyMassTonnes = num(id, performance, "empty_mass_t", s.EmptyMassTonnes);
            s.GrossMassTonnes = num(id, performance, "gross_mass_t", s.GrossMassTonnes);
            s.Axles = (int)num(id, performance, "axles", s.Axles);
            s.TurningRadiusMetres = num(id, performance, "turning_radius_m", s.TurningRadiusMetres);
            s.MaxGradientPercent = num(id, performance, "max_gradient_pct", s.MaxGradientPercent);

            string primary = str(energy, "primary");
            if (primary != null)
            {
                s.Primary = ParseEnum<EnergySource>(id, "energy source", primary);
                // A new primary source: the defaults' consumption belongs to another source.
                s.PrimaryPerKm = 0;
                s.PrimaryRangeKm = 0;
            }

            s.PrimaryPerKm = num(id, energy, "primary_per_km", s.PrimaryPerKm);
            s.PrimaryRangeKm = num(id, energy, "primary_range_km", s.PrimaryRangeKm);
            string secondary = str(energy, "secondary");
            if (secondary != null)
            {
                s.Secondary = ParseEnum<EnergySource>(id, "energy source", secondary);
            }

            s.SecondaryPerKm = num(id, energy, "secondary_per_km", s.SecondaryPerKm);
            s.SecondaryRangeKm = num(id, energy, "secondary_range_km", s.SecondaryRangeKm);
            string powertrain = str(energy, "powertrain");
            s.Powertrain = powertrain != null ? ParseEnum<PowertrainKind>(id, "powertrain", powertrain) : s.Secondary == EnergySource.None ? PowertrainKind.Single : PowertrainKind.Parallel;

            s.Co2GramsPerKm = num(id, emissions, "co2_g_per_km", s.Co2GramsPerKm);
            s.NoxGramsPerKm = num(id, emissions, "nox_g_per_km", s.NoxGramsPerKm);
            s.ParticulatesMgPerKm = num(id, emissions, "pm_mg_per_km", s.ParticulatesMgPerKm);
            s.NoiseDb = num(id, emissions, "noise_db", s.NoiseDb);

            s.PriceEuros = num(id, costs, "price_eur", s.PriceEuros);
            s.LifeYears = num(id, costs, "life_years", s.LifeYears);
            s.LifeKm = num(id, costs, "life_km", s.LifeKm);
            string depreciation = str(costs, "depreciation");
            if (depreciation != null)
            {
                s.Depreciation = ParseEnum<DepreciationCurve>(id, "depreciation", depreciation);
            }

            s.DepreciationPercentPerYear = num(id, costs, "depreciation_pct_per_year", s.DepreciationPercentPerYear);
            s.ResidualPercent = num(id, costs, "residual_pct", s.ResidualPercent);
            s.MaintenanceEurosPerKm = num(id, costs, "maintenance_eur_per_km", s.MaintenanceEurosPerKm);
            s.MaintenanceEurosPerYear = num(id, costs, "maintenance_eur_per_year", s.MaintenanceEurosPerYear);
            s.MaintenanceGrowthPercentPerYear = num(id, costs, "maintenance_growth_pct_per_year", s.MaintenanceGrowthPercentPerYear);
            s.MdbfKm = num(id, costs, "mdbf_km", s.MdbfKm);
            s.WearPercentPerYear = num(id, costs, "wear_pct_per_year", s.WearPercentPerYear);
            s.WearPercentPer100kKm = num(id, costs, "wear_pct_per_100k_km", s.WearPercentPer100kKm);
            return s;
        }

        /// <summary>Writes the [vehicle] keys after role, then the other vehicle tables.</summary>
        internal void Write(TomlWriter w)
        {
            w.Set("seats", Seats);
            w.Set("standing", Standing);
            w.Set("wheelchair_spaces", WheelchairSpaces);
            w.Set("crew", Crew);
            w.Set("cargo_m3", AssetDefinition.Round(CargoCubicMetres));
            if (CargoKind.Length > 0) w.Set("cargo_kind", CargoKind);
            w.Set("doors", Doors);
            w.Set("boarding_s", BoardingSeconds);
            w.Set("step_free", StepFree);
            w.Set("loading_min", LoadingMinutes);
            w.Set("max_units", MaxUnits);
            if (GaugeMm > 0) w.Set("gauge_mm", GaugeMm);
            if (Cabs > 0) w.Set("cabs", Cabs);
            if (SecondGaugeMm > 0) w.Set("second_gauge_mm", SecondGaugeMm);
            if (PowerSystems.Length > 0) w.Set("power_systems", PowerSystems.Select(p => p.ToString()).ToArray());
            if (LineKind.Length > 0) w.Set("line_kind", LineKind);
            if (TrainCars > 0) w.Set("train_cars", TrainCars);
            if (EndCars > 0) w.Set("end_cars", EndCars);
            if (MiddleCar.Length > 0) w.Set("middle_car", MiddleCar);
            if (RackOnly) w.Set("rack_only", true);
            if (PushesUphill) w.Set("pushes_uphill", true);

            w.Table("vehicle_performance");
            w.Set("acceleration_ms2", AccelerationMs2);
            w.Set("braking_ms2", BrakingMs2);
            w.Set("emergency_braking_ms2", EmergencyBrakingMs2);
            w.Set("power_kw", PowerKw);
            w.Set("empty_mass_t", EmptyMassTonnes);
            w.Set("gross_mass_t", GrossMassTonnes);
            w.Set("axles", Axles);
            w.Set("turning_radius_m", TurningRadiusMetres);
            w.Set("max_gradient_pct", MaxGradientPercent);

            w.Table("vehicle_energy");
            w.Set("primary", SourceName(Primary));
            w.Set("primary_per_km", PrimaryPerKm);
            w.Set("primary_range_km", PrimaryRangeKm);
            if (Secondary != EnergySource.None)
            {
                w.Set("secondary", SourceName(Secondary));
                w.Set("secondary_per_km", SecondaryPerKm);
                w.Set("secondary_range_km", SecondaryRangeKm);
            }

            w.Set("powertrain", PowertrainName(Powertrain));

            w.Table("vehicle_emissions");
            w.Set("co2_g_per_km", Co2GramsPerKm);
            w.Set("nox_g_per_km", NoxGramsPerKm);
            w.Set("pm_mg_per_km", ParticulatesMgPerKm);
            w.Set("noise_db", NoiseDb);

            w.Table("vehicle_costs");
            w.Set("price_eur", PriceEuros);
            w.Set("life_years", LifeYears);
            w.Set("life_km", LifeKm);
            w.Set("depreciation", DepreciationName(Depreciation));
            if (Depreciation == DepreciationCurve.DecliningBalance) w.Set("depreciation_pct_per_year", DepreciationPercentPerYear);
            w.Set("residual_pct", ResidualPercent);
            w.Set("maintenance_eur_per_km", MaintenanceEurosPerKm);
            w.Set("maintenance_eur_per_year", MaintenanceEurosPerYear);
            w.Set("maintenance_growth_pct_per_year", MaintenanceGrowthPercentPerYear);
            w.Set("mdbf_km", MdbfKm);
            w.Set("wear_pct_per_year", WearPercentPerYear);
            w.Set("wear_pct_per_100k_km", WearPercentPer100kKm);
        }
    }
}
