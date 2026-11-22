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
    /// The base game's transit vehicles, one for each model in
    /// core.europe-vehicles that carries passengers on a line. Every number
    /// comes from the model's vehicle spec (see docs/ASSETS.md, "Vehicles")
    /// through <see cref="FromSpec"/>, the same way a modded vehicle's does; a
    /// test keeps this table equal to the pack. On top of the spec: double
    /// doors are two channels (a single door one), people get off in 60 % of
    /// the time they take to get on (TCRP Report 165), comfort is every seat
    /// and two thirds of the standing room, a driver costs €28 an hour with
    /// overheads, and insurance and inspection €3 000 a year.
    /// </summary>
    public static class TransitVehicleCatalog
    {
        public const string VehiclesPack = "core.europe-vehicles";

        public const long CrewCentsPerHour = 2_800;
        public const long InsuranceCentsPerYear = 300_000;

        public static readonly IReadOnlyList<TransitVehicleType> Types = new List<TransitVehicleType>
        {
            FromSpec("bus.city", Translations.Mark("City bus, 12 m"), TransitMode.Bus, "city-bus", Grade(Spec(30, 60, 3, 2.0, 280_000, 15, 0.35, 3_000, EnergySource.Diesel, 0.42), 15)),
            FromSpec("bus.midi", Translations.Mark("Electric midibus, 8 m"), TransitMode.Bus, "electric-midibus", Grade(Spec(20, 35, 2, 2.5, 380_000, 12, 0.18, 2_500, EnergySource.Battery, 0.9), 16)),
            FromSpec("bus.mini", Translations.Mark("Electric minibus"), TransitMode.Bus, "electric-minibus", Grade(Spec(14, 8, 1, 4.0, 150_000, 8, 0.1, 1_500, EnergySource.Battery, 0.35), 18)),
            FromSpec("bus.articulated", Translations.Mark("Articulated bus, 18 m"), TransitMode.Bus, "articulated-bus", Grade(Spec(45, 95, 4, 2.0, 480_000, 15, 0.45, 4_000, EnergySource.Diesel, 0.48), 14)),
            FromSpec("trolleybus.standard", Translations.Mark("Trolleybus, 12 m"), TransitMode.Trolleybus, "trolleybus", Battery(Grade(Spec(30, 60, 3, 2.0, 750_000, 20, 0.3, 3_000, EnergySource.OverheadWire, 1.8), 16), 2.0, 20)),
            FromSpec("coach.standard", Translations.Mark("Coach, 13 m"), TransitMode.Coach, "coach", Grade(Spec(53, 0, 1, 4.0, 350_000, 15, 0.2, 4_000, EnergySource.Diesel, 0.3), 18)),
            FromSpec("tram.lowfloor", Translations.Mark("Low-floor tram, 30 m"), TransitMode.Tram, "tram", Rail(Spec(60, 140, 5, 1.5, 3_200_000, 30, 1.2, 25_000, EnergySource.OverheadWire, 3.5), 1435, 8)),
            FromSpec("tram.heritage", Translations.Mark("Heritage tram, 9 m"), TransitMode.Tram, "heritage-tram", Rail(Spec(22, 28, 2, 3.5, 900_000, 60, 2.0, 30_000, EnergySource.OverheadWire, 1.5), 1435, 9)),
            FromSpec("tram.hill", Translations.Mark("Hill tram, metre gauge, 9 m"), TransitMode.Tram, "hill-tram", Rail(Spec(20, 38, 2, 3.5, 950_000, 60, 2.2, 32_000, EnergySource.OverheadWire, 1.6), 1000, 13.5)),
            FromSpec("tram.streetcar", Translations.Mark("Heritage streetcar, 14 m"), TransitMode.Tram, "heritage-streetcar", Rail(Spec(52, 40, 2, 3.0, 1_500_000, 60, 2.5, 40_000, EnergySource.OverheadWire, 2.2), 1435, 7)),
        };

        public static TransitVehicleType Type(string id) => Types.FirstOrDefault(t => t.Id == id);

        /// <summary>The first vehicle type of a mode, the one a new line gets.</summary>
        public static TransitVehicleType DefaultFor(TransitMode mode) => Types.FirstOrDefault(t => t.Mode == mode);

        static VehicleSpec Spec(int seats, int standing, int doors, double boarding, double price, double lifeYears, double maintKm, double maintYear, EnergySource energy, double perKm) =>
            new VehicleSpec
            {
                Seats = seats, Standing = standing, Doors = doors, BoardingSeconds = boarding, Crew = 1,
                PriceEuros = price, LifeYears = lifeYears, MaintenanceEurosPerKm = maintKm, MaintenanceEurosPerYear = maintYear,
                Primary = energy, PrimaryPerKm = perKm,
            };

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
