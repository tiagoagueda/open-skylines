using System;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Battery buses (issue #189): how big a fleet vehicle's traction battery
    /// is, what it spends a kilometre (more in the cold and the heat, for the
    /// heating and air conditioning), when it must leave the road to charge and
    /// when it may come back, and the chargers that fill it: a plug for every
    /// bus at its depot, and pantographs at the termini of lines that have one
    /// (opportunity charging). Energy in whole watt-hours, like the electric
    /// cars' (<see cref="EvBattery"/>, whose taper the chargers share), so every
    /// machine drains and charges a bus the same. See docs/TRANSIT.md "Battery buses".
    /// </summary>
    public static class BusBatteries
    {
        /// <summary>Below this share of a full battery (thousandths) a bus in service is taken off the road to charge: enough left to reach its depot.</summary>
        public const int ReservePermille = 200;

        /// <summary>A bus held at the depot to charge goes back to its line (as a spare) at this share.</summary>
        public const int ReturnPermille = 800;

        /// <summary>A depot plug, watts: a 150 kW DC charger for each bus (overnight and while it stands as a spare).</summary>
        public const long DepotChargerWatts = 150_000;

        /// <summary>An opportunity charger's power when its type gives none, watts: a 450 kW pantograph mast at a terminus.</summary>
        public const long PantographWatts = 450_000;

        /// <summary>What a kilometre costs without heating or cooling, thousandths; each degree below <see cref="WeatherEffects.HeatingBase"/> adds 25, each above <see cref="WeatherEffects.CoolingBase"/> 20.</summary>
        public const int MildPermille = 1000;
        public const int HeatingPermillePerDegree = 25;
        public const int CoolingPermillePerDegree = 20;

        /// <summary>Whether a type runs on a traction battery it charges off the road (a battery bus; not a trolleybus, which charges under its wires).</summary>
        public static bool HasBattery(TransitVehicleType type) => type != null && type.Energy == EnergySource.Battery && type.RangeKm > 0 && WhPerKm(type) > 0;

        /// <summary>Energy a kilometre in mild weather, Wh (the spec's kWh per km).</summary>
        public static long WhPerKm(TransitVehicleType type) => type?.Spec != null ? type.Spec.PrimaryMilliPerKm : 0;

        /// <summary>The usable battery, Wh: its range on a full charge times what a kilometre costs.</summary>
        public static long CapacityWh(TransitVehicleType type) =>
            type != null && type.Energy == EnergySource.Battery && type.RangeKm > 0 ? (long)Math.Round(type.RangeKm * (double)WhPerKm(type)) : 0;

        /// <summary>The battery of a fleet vehicle's type, Wh; 0 for none.</summary>
        public static long CapacityWh(FleetVehicle v) => HasBattery(TransitVehicleCatalog.Type(v?.TypeId)) ? CapacityWh(TransitVehicleCatalog.Type(v.TypeId)) : 0;

        /// <summary>
        /// What a kilometre costs at an outdoor temperature against a mild day,
        /// thousandths: about 40 % more at freezing (cabin heating), 20 % more
        /// at 32 °C (air conditioning).
        /// </summary>
        public static int ClimatePermille(float temperatureC)
        {
            if (float.IsNaN(temperatureC))
            {
                return MildPermille;
            }

            double heating = Math.Max(0.0, WeatherEffects.HeatingBase - temperatureC);
            double cooling = Math.Max(0.0, temperatureC - WeatherEffects.CoolingBase);
            int extra = (int)Math.Round(heating * HeatingPermillePerDegree + cooling * CoolingPermillePerDegree);
            return MildPermille + Math.Min(1000, extra);
        }

        /// <summary>
        /// Energy to run <paramref name="metres"/> more on an odometer at
        /// <paramref name="odometer"/>, Wh: the whole watt-hours the odometer
        /// passes, so many short stretches cost what one long one does.
        /// </summary>
        public static long WhFor(long whPerKm, int climatePermille, long odometer, long metres)
        {
            if (metres <= 0 || whPerKm <= 0)
            {
                return 0;
            }

            long rate = whPerKm * Math.Max(0, climatePermille);
            return Floor(odometer + metres, rate) - Floor(odometer, rate);
        }

        // Watt-hours used by the time the odometer reads x metres: x * rate / 1 000 000 (rate: Wh per km times thousandths), split by thousands of km so long odometers do not overflow.
        static long Floor(long x, long rate)
        {
            long thousands = x / 1_000_000, rest = x % 1_000_000;
            return thousands * rate + rest * rate / 1_000_000;
        }

        /// <summary>Its charge, thousandths of a full battery; 1000 for vehicles without one, and while not yet known.</summary>
        public static int Permille(FleetVehicle v)
        {
            long cap = CapacityWh(v);
            return cap <= 0 || v.ChargeWh < 0 ? 1000 : (int)(Math.Min(cap, v.ChargeWh) * 1000 / cap);
        }

        /// <summary>
        /// The depot charger a vehicle is on now, watts: every vehicle at its
        /// depot (spare, idle, in the workshop, held to charge), and those in
        /// service while their line does not run (overnight); none when the
        /// depot has no power.
        /// </summary>
        public static long DepotWatts(FleetVehicle v, bool lineRunning, bool depotPowered)
        {
            if (!depotPowered || v == null)
            {
                return 0;
            }

            return v.State != FleetVehicleState.InService || !lineRunning ? DepotChargerWatts : 0;
        }

        /// <summary>Energy a battery takes on a charger in <paramref name="seconds"/>, Wh (DC taper: full power to 80 %, half to 90 %, a quarter above).</summary>
        public static long ChargeWh(long chargeWh, long capacityWh, long watts, long seconds) =>
            EvBattery.Charge(Math.Max(0, chargeWh), capacityWh, watts, true, seconds);

        /// <summary>Watts a battery at this charge draws from a charger now.</summary>
        public static long DrawWatts(long chargeWh, long capacityWh, long watts) => EvBattery.WattsAt(Math.Max(0, chargeWh), capacityWh, watts, true);
    }
}
