using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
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

        /// <summary>Rail vehicles: the track gauge it runs on, millimetres; 0 for road vehicles.</summary>
        public int GaugeMm;

        /// <summary>Steepest slope it climbs, rise per thousand (the spec's percent times ten); 0 when not given.</summary>
        public int MaxGradientPermille;

        /// <summary>Whether it takes power from overhead wire (trams, trolleybuses).</summary>
        public bool UsesWire;

        /// <summary>Whether it cannot run without the wire: everything on wires but a trolleybus with a traction battery.</summary>
        public bool NeedsWire;

        /// <summary>How far it runs off the wire on its battery, metres (a dual-mode trolleybus); 0 when it cannot.</summary>
        public int BatteryRangeMetres;

        /// <summary>Energy per kilometre from the wire, watt-hours; 0 when it does not use wires.</summary>
        public long WireWhPerKm;

        /// <summary>Channels people get on through: all of them with all-door boarding, else the front door's.</summary>
        public int BoardingChannels => AllDoorBoarding ? Math.Max(1, DoorChannels) : Math.Min(2, Math.Max(1, DoorChannels));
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

        /// <summary>The longest id a line can store (a 32-byte fixed string).</summary>
        public const int MaxIdBytes = 29;

        /// <summary>The base game's, in the order lines offer them.</summary>
        public static readonly IReadOnlyList<TransitVehicleType> BaseTypes = new List<TransitVehicleType>
        {
            Base("bus.city", Translations.Mark("City bus, 12 m"), TransitMode.Bus, "city-bus", 12.05, 80, Grade(Spec(30, 60, 3, 2.0, 1.3, 280_000, 15, 0.35, 3_000, EnergySource.Diesel, 0.42, 500, 1_110), 15)),
            Base("bus.midi", Translations.Mark("Electric midibus, 8 m"), TransitMode.Bus, "electric-midibus", 8.55, 70, Grade(Spec(20, 35, 2, 2.5, 1.3, 380_000, 12, 0.18, 2_500, EnergySource.Battery, 0.9, 250, 0), 16)),
            Base("bus.mini", Translations.Mark("Electric minibus"), TransitMode.Bus, "electric-minibus", 7.02, 90, Grade(Spec(14, 8, 1, 4.0, 1.5, 150_000, 8, 0.1, 1_500, EnergySource.Battery, 0.35, 200, 0), 18)),
            Base("bus.articulated", Translations.Mark("Articulated bus, 18 m"), TransitMode.Bus, "articulated-bus", 18.05, 80, Grade(Spec(45, 95, 4, 2.0, 1.2, 480_000, 15, 0.45, 4_000, EnergySource.Diesel, 0.48, 550, 1_270), 14)),
            Base("trolleybus.standard", Translations.Mark("Trolleybus, 12 m"), TransitMode.Trolleybus, "trolleybus", 12.05, 70, Battery(Grade(Spec(30, 60, 3, 2.0, 1.5, 750_000, 20, 0.3, 3_000, EnergySource.OverheadWire, 1.8, 0, 0), 16), 2.0, 20)),
            Base("coach.standard", Translations.Mark("Coach, 13 m"), TransitMode.Coach, "coach", 13.01, 100, Grade(Spec(53, 0, 1, 4.0, 1.0, 350_000, 15, 0.2, 4_000, EnergySource.Diesel, 0.3, 1_500, 790), 18)),
            Base("tram.lowfloor", Translations.Mark("Low-floor tram, 30 m"), TransitMode.Tram, "tram", 30.0, 70, Rail(Spec(60, 140, 5, 1.5, 1.3, 3_200_000, 30, 1.2, 25_000, EnergySource.OverheadWire, 3.5, 0, 0), 1435, 8)),
            Base("tram.heritage", Translations.Mark("Heritage tram, 9 m"), TransitMode.Tram, "heritage-tram", 9.3, 40, Rail(Spec(22, 28, 2, 3.5, 1.0, 900_000, 60, 2.0, 30_000, EnergySource.OverheadWire, 1.5, 0, 0), 1435, 9)),
            Base("tram.hill", Translations.Mark("Hill tram, metre gauge, 9 m"), TransitMode.Tram, "hill-tram", 8.7, 35, Rail(Spec(20, 38, 2, 3.5, 1.0, 950_000, 60, 2.2, 32_000, EnergySource.OverheadWire, 1.6, 0, 0), 1000, 13.5)),
            Base("tram.streetcar", Translations.Mark("Heritage streetcar, 14 m"), TransitMode.Tram, "heritage-streetcar", 14.5, 50, Rail(Spec(52, 40, 2, 3.0, 1.0, 1_500_000, 60, 2.5, 40_000, EnergySource.OverheadWire, 2.2, 0, 0), 1435, 7)),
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

            return null;
        }

        /// <summary>The first vehicle type of a mode, the one a new line gets.</summary>
        public static TransitVehicleType DefaultFor(TransitMode mode) => s_All.FirstOrDefault(t => t.Mode == mode);

        /// <summary>The vehicles a line of <paramref name="mode"/> may run, in catalog order.</summary>
        public static List<TransitVehicleType> ChoicesFor(TransitMode mode) => s_All.Where(t => t.Mode == mode).ToList();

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
            var all = new List<TransitVehicleType>(BaseTypes);
            if (catalog != null)
            {
                var known = new HashSet<string>(BaseTypes.Select(t => t.AssetId));
                var ids = new HashSet<string>(BaseTypes.Select(t => t.Id));
                foreach (CatalogAsset a in catalog.Vehicles)
                {
                    TransitMode? mode = ModeOfRole(AssetCatalog.RoleOf(a.Definition));
                    if (mode == null || a.Definition.Passengers <= 0 || known.Contains(a.FullId))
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
                    all.Add(FromAsset(id, a.Definition.Name, mode.Value, a.FullId, a.Definition));
                }
            }

            s_All = all;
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
                CostPerHourCents = CrewCentsPerHour * Math.Max(1, spec.Crew),
                CostPerYearCents = depreciation + spec.MaintenanceCentsPerYear + InsuranceCentsPerYear,
                AccelerationMs2 = spec.AccelerationMs2 > 0 ? (float)spec.AccelerationMs2 : 1f,
                Energy = spec.Primary,
                RangeKm = (float)spec.PrimaryRangeKm,
                Co2GramsPerKm = (float)spec.Co2GramsPerKm,
                GaugeMm = rail ? (spec.GaugeMm > 0 ? spec.GaugeMm : Traction.StandardGaugeMm) : 0,
                MaxGradientPermille = (int)Math.Round(spec.MaxGradientPercent * 10),
                UsesWire = wire,
                NeedsWire = wire && !battery,
                BatteryRangeMetres = battery ? (int)Math.Round(spec.SecondaryRangeKm * 1000) : 0,
                WireWhPerKm = wire ? spec.PrimaryMilliPerKm : 0,
            };
        }
    }
}
