using System;
using System.Collections.Generic;
using System.Linq;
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

        /// <summary>Running cost per kilometre in service (energy, tyres, maintenance), cents.</summary>
        public long CostPerKmCents;

        /// <summary>Running cost per hour in service (crew with their overheads), cents.</summary>
        public long CostPerHourCents;

        /// <summary>Fixed cost per vehicle a year whether it runs or not: the price spread over its working life (12 years for a bus, 25 for a tram), insurance and inspection. Cents.</summary>
        public long CostPerYearCents;

        /// <summary>Channels people get on through: all of them with all-door boarding, else the front door's.</summary>
        public int BoardingChannels => AllDoorBoarding ? Math.Max(1, DoorChannels) : Math.Min(2, Math.Max(1, DoorChannels));
    }

    /// <summary>
    /// The base game's transit vehicles, one for each model in
    /// core.europe-vehicles that carries passengers on a line (a test keeps
    /// the capacities in step with the pack). Boarding times follow the
    /// Transit Capacity and Quality of Service Manual (TCRP Report 165):
    /// 2.5 s a person through the front door with a smartcard, 1.5 s to get
    /// off, about 1 s a person a door on low-floor trams. Prices are typical
    /// of European tenders in 2024.
    /// </summary>
    public static class TransitVehicleCatalog
    {
        public const string VehiclesPack = "core.europe-vehicles";

        public static readonly IReadOnlyList<TransitVehicleType> Types = new List<TransitVehicleType>
        {
            new TransitVehicleType
            {
                Id = "bus.city", Name = Translations.Mark("City bus, 12 m"), Mode = TransitMode.Bus, AssetId = VehiclesPack + "/city-bus",
                Seats = 30, Capacity = 90, ComfortCapacity = 70, DoorChannels = 6, AllDoorBoarding = false,
                PurchaseCents = 30_000_000, CostPerKmCents = 80, CostPerHourCents = 2_800, CostPerYearCents = 3_700_000,
            },
            new TransitVehicleType
            {
                Id = "bus.articulated", Name = Translations.Mark("Articulated bus, 18 m"), Mode = TransitMode.Bus, AssetId = VehiclesPack + "/articulated-bus",
                Seats = 45, Capacity = 140, ComfortCapacity = 110, DoorChannels = 8, AllDoorBoarding = true, BoardSeconds = 2f,
                PurchaseCents = 45_000_000, CostPerKmCents = 110, CostPerHourCents = 2_800, CostPerYearCents = 5_300_000,
            },
            new TransitVehicleType
            {
                Id = "trolleybus.standard", Name = Translations.Mark("Trolleybus, 12 m"), Mode = TransitMode.Trolleybus, AssetId = VehiclesPack + "/trolleybus",
                Seats = 30, Capacity = 90, ComfortCapacity = 70, DoorChannels = 6,
                PurchaseCents = 80_000_000, CostPerKmCents = 60, CostPerHourCents = 2_800, CostPerYearCents = 8_000_000,
            },
            new TransitVehicleType
            {
                Id = "coach.standard", Name = Translations.Mark("Coach, 13 m"), Mode = TransitMode.Coach, AssetId = VehiclesPack + "/coach",
                Seats = 53, Capacity = 53, ComfortCapacity = 53, DoorChannels = 1, BoardSeconds = 4.5f, AlightSeconds = 3f, DoorSeconds = 10f,
                PurchaseCents = 35_000_000, CostPerKmCents = 90, CostPerHourCents = 3_000, CostPerYearCents = 4_500_000,
            },
            new TransitVehicleType
            {
                Id = "tram.lowfloor", Name = Translations.Mark("Low-floor tram, 30 m"), Mode = TransitMode.Tram, AssetId = VehiclesPack + "/tram",
                Seats = 60, Capacity = 200, ComfortCapacity = 160, DoorChannels = 10, AllDoorBoarding = true, BoardSeconds = 1.2f, AlightSeconds = 1f, DoorSeconds = 8f,
                PurchaseCents = 300_000_000, CostPerKmCents = 250, CostPerHourCents = 3_200, CostPerYearCents = 14_000_000,
            },
        };

        public static TransitVehicleType Type(string id) => Types.FirstOrDefault(t => t.Id == id);

        /// <summary>The first vehicle type of a mode, the one a new line gets.</summary>
        public static TransitVehicleType DefaultFor(TransitMode mode) => Types.FirstOrDefault(t => t.Mode == mode);
    }
}
