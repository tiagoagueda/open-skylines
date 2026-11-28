using System;
using OpenSkylines.Core.Roads;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// Electricity storage on the grid (issue #248): battery containers and
    /// pumped-storage hydro (<see cref="OutputProfile.Storage"/>). A storage
    /// plant has a power rating (<see cref="FacilityType.Capacity"/>, the same
    /// charging and discharging), an energy rating (<see cref="FacilityType.EnergyWh"/>)
    /// and a round-trip efficiency (<see cref="FacilityType.RoundTripPermille"/>).
    /// <list type="bullet">
    /// <item><b>In the merit order.</b> It gives back at
    /// <see cref="DischargeMeritCentsPerMwh"/>: the national grid's bulk price
    /// plus its wear, so it runs when the cheaper plants and the grid
    /// connections cannot meet the load (a peak, a plant still ramping, a
    /// grid connection full or cut), before the gas peakers.</item>
    /// <item><b>Charging.</b> Once every consumer is served it takes what the
    /// sources cheaper than <see cref="ChargeBelowCentsPerMwh"/> have spare
    /// (what it gives back is worth that much after its losses): sun, wind,
    /// rivers, waste, nuclear and hydro at the default prices, not the grid
    /// and not gas or coal. It never charges while a rota cut is on, and not
    /// at the same solve as it gives power (<see cref="PowerSolver"/>).</item>
    /// <item><b>State of charge.</b> Kept in watt-hours that can be given
    /// back: charging adds what it takes through its round-trip efficiency,
    /// discharging takes away what it gives (<see cref="Step"/>). Saved with
    /// the plant. A new plant starts empty.</item>
    /// </list>
    /// Integers throughout, so the same state gives the same dispatch on every
    /// machine.
    /// </summary>
    public static class PowerStorage
    {
        public const string BatteryTypeId = "power.battery";
        public const string PumpedTypeId = "power.pumped_storage";

        /// <summary>Battery wear: cycling ages the cells, cents a MWh given back.</summary>
        public const long BatteryWearCentsPerMwh = 500;

        /// <summary>Pumped storage: wear of the pump-turbines, cents a MWh given back.</summary>
        public const long PumpedWearCentsPerMwh = 200;

        /// <summary>Shortest interval a solve's charge and discharge rates are worked out for, milliseconds (the first solve of a session has none).</summary>
        public const long MinIntervalMs = 60_000;

        const long MsPerHour = 3_600_000;

        /// <summary>Whether a facility is a storage plant.</summary>
        public static bool IsStorage(FacilityType type) =>
            type != null && type.Kind == Networks.UtilityKind.Power && type.Role == FacilityRole.Producer && type.Output == OutputProfile.Storage;

        /// <summary>
        /// The energy a storage plant can hold where it stands, watt-hours. Its
        /// type's rating; issue #396 sets this to read a pumped-storage plant's
        /// upper reservoir behind its dam.
        /// </summary>
        public static Func<float, float, FacilityType, long> EnergyRatingWh = (x, z, type) => type?.EnergyWh ?? 0;

        /// <summary>
        /// The energy a storage plant holds where it stands, watt-hours, from
        /// what its state kept (the last argument). Its own state; issue #396
        /// sets this to read the water above a pumped-storage plant's dam
        /// (<see cref="HydroPower.StoredWh"/>), inflow from the river included.
        /// </summary>
        public static Func<float, float, FacilityType, long, long> StoredWhAt = (x, z, type, keptWh) => keptWh;

        /// <summary>
        /// The most a storage plant may give back where it stands, watts, beyond
        /// its own rating and charge (long.MaxValue: no other limit). Issue #396:
        /// what the dam's operating rules let the turbines have.
        /// </summary>
        public static Func<float, float, FacilityType, long> DischargeLimitW = (x, z, type) => long.MaxValue;

        /// <summary>Wear a MWh given back costs, cents.</summary>
        public static long WearCentsPerMwh(FacilityType type) => type?.Fuel == PlantFuel.Water ? PumpedWearCentsPerMwh : BatteryWearCentsPerMwh;

        /// <summary>Its place in the merit order while giving power back, cents a MWh: the grid's bulk price and its wear.</summary>
        public static long DischargeMeritCentsPerMwh(FacilityType type, RoadCostRules prices) =>
            PowerPlants.ImportMeritCentsPerMwh(prices) + WearCentsPerMwh(type);

        /// <summary>
        /// It charges only from sources whose merit is below this, cents a MWh:
        /// what it gives back for, less its losses, so a cycle never costs more
        /// than it saves.
        /// </summary>
        public static long ChargeBelowCentsPerMwh(FacilityType type, RoadCostRules prices) =>
            type == null ? 0 : DischargeMeritCentsPerMwh(type, prices) * Math.Clamp(type.RoundTripPermille, 0, 1000) / 1000;

        static long Interval(long elapsedMs) => Math.Max(MinIntervalMs, elapsedMs);

        /// <summary>Most it can give back at this solve, watts: its rating, and no more than empties it over <paramref name="elapsedMs"/>.</summary>
        public static long DischargeAvailable(FacilityType type, long storedWh, long elapsedMs)
        {
            if (!IsStorage(type) || type.Capacity <= 0 || storedWh <= 0)
            {
                return 0;
            }

            return Math.Min(type.Capacity, storedWh * MsPerHour / Interval(elapsedMs));
        }

        /// <summary>Most it can take in at this solve, watts: its rating, and no more than fills it to <paramref name="energyWh"/> over <paramref name="elapsedMs"/>.</summary>
        public static long ChargeAvailable(FacilityType type, long storedWh, long energyWh, long elapsedMs)
        {
            if (!IsStorage(type) || type.Capacity <= 0 || type.RoundTripPermille <= 0)
            {
                return 0;
            }

            long room = energyWh - Math.Max(0, storedWh);
            if (room <= 0)
            {
                return 0;
            }

            // Watt-hours stored per hour of charging at P watts: P × round trip.
            long watts = room * MsPerHour / Interval(elapsedMs) * 1000 / type.RoundTripPermille;
            return Math.Min(type.Capacity, watts);
        }

        /// <summary>
        /// The energy held after <paramref name="elapsedMs"/> of taking in
        /// <paramref name="chargeW"/> and giving <paramref name="dischargeW"/>,
        /// watt-hours, between empty and <paramref name="energyWh"/>.
        /// </summary>
        public static long Step(FacilityType type, long storedWh, long energyWh, long chargeW, long dischargeW, long elapsedMs)
        {
            long ms = Math.Max(0, elapsedMs);
            int roundTrip = type == null ? 0 : Math.Clamp(type.RoundTripPermille, 0, 1000);
            long gained = Math.Max(0, chargeW) * ms / MsPerHour * roundTrip / 1000;
            long given = Math.Max(0, dischargeW) * ms / MsPerHour;
            return Math.Clamp(storedWh + gained - given, 0, Math.Max(0, energyWh));
        }

        /// <summary>State of charge, thousandths of full.</summary>
        public static int ChargePermille(long storedWh, long energyWh) =>
            energyWh <= 0 ? 0 : (int)Math.Clamp(storedWh * 1000 / energyWh, 0, 1000);
    }
}
