using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// The households' car bills (issue #575, <see cref="CarCosts"/>): the
    /// per-km cost mode choice weighs, the kilometres each household's car
    /// trips drove (<see cref="HouseholdTraffic.Mileage"/>), and where the
    /// money goes in the city's economy. Main thread.
    /// </summary>
    public static class HouseholdCarBills
    {
        /// <summary>What a car costs to run a km, cents: mode choice's figure (<c>car_cost_per_km_cents</c>), so a trip and the bill agree.</summary>
        public static long PerKmCents => Core.Transit.TransitRules.Current.ModeChoice?.CarCostPerKmCents ?? CarCosts.DefaultCentsPerKm;

        /// <summary>The month's counted kilometres, or null where nobody counts (no household traffic): then the bill takes <see cref="CarCosts.KmPerCarPerMonth"/> a car.</summary>
        public static CarMileage MileageOf(World world) => HouseholdTrafficSystem.Of(world)?.Mileage;

        /// <summary>The household's bill for this month so far (the inspector): its cars, and what they drove since the month began.</summary>
        public static CarBill SoFar(World world, in Household h, int year)
        {
            CarMileage mileage = MileageOf(world);
            var fleet = new CarOwnership.Fleet(h.Cars, h.ElectricCars);
            return CarCosts.Bill(fleet, fleet, year, PerKmCents, mileage != null ? mileage.Of(h.Id) : -1);
        }

        /// <summary>
        /// The bill's money reaches the economy's sellers near the home where
        /// there are any (<see cref="EconomyWorld.SellToHousehold"/>): fuel to
        /// fuel stations, the car and its repairs to car dealers, charging to
        /// whoever sells power; insurance and road tax leave the city. Returns
        /// what local firms received.
        /// </summary>
        public static long Spend(EconomyWorld economy, float3 home, in CarBill bill)
        {
            if (economy == null)
            {
                return 0;
            }

            MapPoint at = HouseholdDirectory.ToMapPoint(home);
            return economy.SellToHousehold(at, CarCosts.FuelGood, bill.Fuel)
                + economy.SellToHousehold(at, CarCosts.ChargingGood, bill.Charging)
                + economy.SellToHousehold(at, CarCosts.CarGood, bill.Owning + bill.Deposit)
                + economy.SellToHousehold(at, CarCosts.RepairGood, bill.Upkeep);
        }
    }
}
