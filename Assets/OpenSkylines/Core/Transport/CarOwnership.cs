namespace OpenSkylines.Core.Transport
{
    /// <summary>How built up the area around a home is, for car ownership.</summary>
    public enum HomeDensity : byte
    {
        /// <summary>Shops within a short walk: a town centre or dense neighbourhood.</summary>
        Dense,
        /// <summary>Shops within a longer walk.</summary>
        Mixed,
        /// <summary>No shops within walking distance: suburbs and the edge of town.</summary>
        Sparse,
    }

    /// <summary>
    /// How many cars a household owns, and how many of them are electric.
    /// Plain integer arithmetic (permille and a fixed hash), so every machine
    /// agrees; the people simulation keeps the counts on the household and
    /// applies <see cref="MonthlyStep"/> once a month.
    ///
    /// <para>The target number of cars grows with income per adult, falls where
    /// shops are close (people walk and take transit), and is never more than
    /// the household's adults (or <see cref="MaxCars"/>). A household's own seed
    /// rounds the fractional part, so the same household always gets the same
    /// answer and a population averages to the expected value.</para>
    /// </summary>
    public static class CarOwnership
    {
        public const int MaxCars = 3;

        /// <summary>Shops nearer than this make a home dense; nearer than <see cref="MixedMetres"/> mixed.</summary>
        public const int DenseMetres = 500;
        public const int MixedMetres = 1500;

        /// <summary>A household buys a car only with at least this much saved, in cents (a deposit).</summary>
        public const long BuyCashCents = 2_000_00;

        /// <summary>
        /// Each month a household that wants another car buys it with this
        /// chance in a thousand, and one with a car too many sells it with
        /// <see cref="SellPermille"/>: they do not react to one month's pay.
        /// </summary>
        public const int BuyPermille = 200;
        public const int SellPermille = 150;

        /// <summary>Each car is replaced with this chance in a thousand a month: about twelve years on average.</summary>
        public const int ReplacePermille = 7;

        /// <summary>Density from the straight-line metres between home and its shops; negative means no shops.</summary>
        public static HomeDensity DensityFrom(int shopsMetres) =>
            shopsMetres < 0 ? HomeDensity.Sparse : shopsMetres < DenseMetres ? HomeDensity.Dense : shopsMetres < MixedMetres ? HomeDensity.Mixed : HomeDensity.Sparse;

        /// <summary>A household's own seed, from its id: stable for its whole life and across saves.</summary>
        public static uint HouseholdSeed(uint householdId) => Mix(0x43415253u, householdId, 0x9E3779B9u);

        /// <summary>
        /// Expected cars per adult, in thousandths, by monthly income per adult
        /// (cents): about a third for pensions and benefits, nearly one each
        /// for good wages. Families with children need a car a bit more.
        /// </summary>
        public static int PerAdultPermille(int incomePerAdultCents, bool children, HomeDensity density)
        {
            int p = incomePerAdultCents < 600_00 ? 350
                : incomePerAdultCents < 1000_00 ? 600
                : incomePerAdultCents < 1600_00 ? 800
                : 950;
            if (children)
            {
                p += 100;
            }

            p = density switch
            {
                HomeDensity.Dense => p * 600 / 1000,
                HomeDensity.Mixed => p * 850 / 1000,
                _ => p * 1050 / 1000,
            };
            return p < 0 ? 0 : p > 1000 ? 1000 : p;
        }

        /// <summary>
        /// How many cars a household of <paramref name="adults"/> adults (and
        /// <paramref name="children"/> children) on <paramref name="monthlyIncomeCents"/>
        /// wants. The fractional part is rounded up or down by the household's seed.
        /// </summary>
        public static int Target(int monthlyIncomeCents, int adults, int children, HomeDensity density, uint householdSeed)
        {
            if (adults <= 0)
            {
                return 0;
            }

            int perAdult = PerAdultPermille(System.Math.Max(0, monthlyIncomeCents) / adults, children > 0, density);
            int expected = perAdult * adults;
            int cars = expected / 1000;
            if ((int)(Mix(householdSeed, 0x54415247u, 0) % 1000) < expected % 1000)
            {
                cars++;
            }

            int cap = adults < MaxCars ? adults : MaxCars;
            return cars > cap ? cap : cars;
        }

        /// <summary>The cars a household owns after this month, and how many of them are electric.</summary>
        public struct Fleet
        {
            public int Cars;
            public int Electric;

            public Fleet(int cars, int electric)
            {
                Cars = cars;
                Electric = electric < 0 ? 0 : electric > cars ? cars : electric;
            }
        }

        /// <summary>
        /// One month of buying, selling and replacing. Buys at most one car (only
        /// with <see cref="BuyCashCents"/> saved, and electric with the year's
        /// share of new cars), sells one at once when in debt and otherwise
        /// sometimes, combustion cars first; old cars are replaced at the
        /// year's electric share.
        /// </summary>
        public static Fleet MonthlyStep(Fleet now, int target, long cashCents, int year, uint householdSeed, long month) =>
            MonthlyStep(now, target, cashCents, year, householdSeed, month, long.MaxValue, CarCosts.DefaultCentsPerKm);

        /// <summary>
        /// As above, reading what cars cost (#575): a household buys another car
        /// only when <paramref name="spareCentsPerMonth"/> (income left after
        /// rent, living costs and the cars it has) covers that car's monthly
        /// cost (<see cref="CarCosts.MonthlyCents"/>, the cheaper kind of the
        /// year); one whose cars cost more than it has left sells one, combustion
        /// first, as one with a car too many does.
        /// </summary>
        public static Fleet MonthlyStep(Fleet now, int target, long cashCents, int year, uint householdSeed, long month, long spareCentsPerMonth, long centsPerKm)
        {
            int cars = now.Cars, electric = now.Electric;
            uint roll = Mix(householdSeed, (uint)month, (uint)((ulong)month >> 32));
            int sales = ElectricSalesPermille(year);
            bool newElectric = Mix(roll, 1, 0) % 1000 < (uint)sales;
            bool affordable = spareCentsPerMonth == long.MaxValue
                || spareCentsPerMonth >= CarCosts.MonthlyCents(new Fleet(1, newElectric ? 1 : 0), year, centsPerKm);
            bool overstretched = cars > 0 && spareCentsPerMonth < 0;

            if (target > cars && cashCents >= BuyCashCents && affordable && roll % 1000 < BuyPermille)
            {
                cars++;
                if (newElectric)
                {
                    electric++;
                }
            }
            else if ((target < cars || overstretched) && (cashCents < 0 || roll % 1000 < SellPermille))
            {
                if (electric == cars)
                {
                    electric--;
                }

                cars--;
            }

            // Replacing worn-out combustion cars brings electric ones in at the year's share of sales.
            for (int c = electric; c < cars; c++)
            {
                uint r = Mix(roll, 2, (uint)c);
                if (r % 1000 < ReplacePermille && (r / 1000) % 1000 < (uint)sales)
                {
                    electric++;
                }
            }

            return new Fleet(cars, electric);
        }

        /// <summary>Cars a household arriving (or met in an old save) in <paramref name="year"/> owns: as many as it wants, electric at the fleet's share.</summary>
        public static Fleet Arriving(int target, int year, uint householdSeed)
        {
            int fleet = ElectricFleetPermille(year);
            int electric = 0;
            for (int c = 0; c < target; c++)
            {
                if (Mix(householdSeed, 0x45560000u, (uint)c) % 1000 < (uint)fleet)
                {
                    electric++;
                }
            }

            return new Fleet(target, electric);
        }

        /// <summary>
        /// Share of new cars sold that are electric, in thousandths, by year
        /// (Portugal: about 5 % in 2020, 20 % in 2024; the EU ends new
        /// combustion cars in 2035). Straight lines between the points.
        /// </summary>
        public static int ElectricSalesPermille(int year) =>
            Lerp(year, 2015, 10, 2020, 55, 2024, 200, 2030, 550, 2035, 1000);

        /// <summary>Share of cars on the road that are electric, in thousandths, by year: the sales share years later.</summary>
        public static int ElectricFleetPermille(int year) =>
            Lerp(year, 2015, 2, 2020, 10, 2024, 40, 2030, 180, 2045, 950);

        static int Lerp(int year, int y0, int v0, int y1, int v1, int y2, int v2, int y3, int v3, int y4, int v4)
        {
            if (year <= y0) return v0;
            if (year <= y1) return v0 + (v1 - v0) * (year - y0) / (y1 - y0);
            if (year <= y2) return v1 + (v2 - v1) * (year - y1) / (y2 - y1);
            if (year <= y3) return v2 + (v3 - v2) * (year - y2) / (y3 - y2);
            if (year <= y4) return v3 + (v4 - v3) * (year - y3) / (y4 - y3);
            return v4;
        }

        /// <summary>A fixed integer hash (the same on every machine).</summary>
        static uint Mix(uint a, uint b, uint c)
        {
            uint h = a * 0x9E3779B1u ^ b * 0x85EBCA77u ^ c * 0xC2B2AE3Du;
            h ^= h >> 15;
            h *= 0x2C1B3C6Du;
            h ^= h >> 12;
            h *= 0x297A2D39u;
            h ^= h >> 15;
            return h;
        }
    }

    /// <summary>
    /// What a household's cars cost it (#575), in cents, plain integers so
    /// every machine agrees. Each month, per car: owning it (what it loses in
    /// value, or the loan; an electric car costs more to own, less each year,
    /// the same from <see cref="ElectricParityYear"/>), insurance with the
    /// road tax and inspection, upkeep, and fuel or charging for
    /// <see cref="KmPerCarPerMonth"/> km. A car bought costs a
    /// <see cref="CarOwnership.BuyCashCents"/> deposit; one sold fetches
    /// <see cref="SaleCents"/>.
    ///
    /// <para>The running cost per km is mode choice's own
    /// (<c>ModeChoiceParams.CarCostPerKmCents</c>, the car's cost a trip
    /// weighs, over the same 1.3 road detour, <see cref="TripCents"/>): a
    /// household pays a month for the kilometres at that price, an electric
    /// car <see cref="ElectricPerKmPermille"/> of it. The fixed costs are not
    /// per trip, so mode choice does not weigh them; car ownership does.</para>
    /// </summary>
    public static class CarCosts
    {
        /// <summary>Owning a combustion car a month: depreciation or a loan's instalment (Portugal, 2024: about 110 €).</summary>
        public const long OwnCombustionCents = 110_00;

        /// <summary>What owning an electric car costs more a month, in 2024; it falls to nothing by <see cref="ElectricParityYear"/>.</summary>
        public const long ElectricPremium2024Cents = 40_00;
        public const int ElectricParityYear = 2032;

        /// <summary>Insurance, road tax (IUC) and the yearly inspection, a month.</summary>
        public const long InsuranceCents = 45_00;

        /// <summary>Servicing, tyres and repairs a month: less for an electric car.</summary>
        public const long UpkeepCombustionCents = 35_00;
        public const long UpkeepElectricCents = 20_00;

        /// <summary>Kilometres each car drives a month (Portugal: about 12 000 a year).</summary>
        public const long KmPerCarPerMonth = 1_000;

        /// <summary>An electric car's running cost per km, in thousandths of a combustion car's (charging mostly at home).</summary>
        public const int ElectricPerKmPermille = 400;

        /// <summary>When mode choice's rules are not at hand: its default (<c>ModeChoiceParams</c>).</summary>
        public const long DefaultCentsPerKm = 12;

        /// <summary>What selling a car fetches.</summary>
        public const long SaleCents = 1_500_00;

        /// <summary>Road distance over straight-line distance: mode choice's 1.3.</summary>
        public const int DetourPermille = 1300;

        /// <summary>
        /// The economy's goods the bill is spent on, where the city has
        /// sellers (<c>EconomyWorld.SellToHousehold</c>): fuel at fuel stations;
        /// the car, its deposit and its repairs at car dealers; charging with
        /// whoever sells <see cref="ChargingGood"/> (none in the base game, so
        /// it leaves the city). Insurance and road tax always leave.
        /// </summary>
        public const string FuelGood = "fuel";
        public const string CarGood = "vehicles";
        public const string RepairGood = "vehicles";
        public const string ChargingGood = "electricity";

        /// <summary>Goods the households' car bills buy, which their daily shopping then leaves out.</summary>
        public static bool IsBilledGood(string goodId) => goodId == FuelGood || goodId == CarGood || goodId == RepairGood || goodId == ChargingGood;

        /// <summary>Owning one car of the kind a month in <paramref name="year"/>.</summary>
        public static long OwnCents(bool electric, int year)
        {
            if (!electric || year >= ElectricParityYear)
            {
                return OwnCombustionCents;
            }

            long premium = year <= 2024 ? ElectricPremium2024Cents : ElectricPremium2024Cents * (ElectricParityYear - year) / (ElectricParityYear - 2024);
            return OwnCombustionCents + premium;
        }

        /// <summary>Running cost of a car of the kind per km, cents, from mode choice's per-km cost.</summary>
        public static long PerKmCents(bool electric, long centsPerKm)
        {
            long perKm = centsPerKm < 0 ? 0 : centsPerKm;
            return electric ? perKm * ElectricPerKmPermille / 1000 : perKm;
        }

        /// <summary>What one car of the kind costs a month.</summary>
        public static long CarMonthlyCents(bool electric, int year, long centsPerKm) =>
            OwnCents(electric, year) + InsuranceCents + (electric ? UpkeepElectricCents : UpkeepCombustionCents) + PerKmCents(electric, centsPerKm) * KmPerCarPerMonth;

        /// <summary>What a household's cars cost it a month.</summary>
        public static long MonthlyCents(CarOwnership.Fleet fleet, int year, long centsPerKm)
        {
            int cars = fleet.Cars < 0 ? 0 : fleet.Cars;
            int electric = fleet.Electric < 0 ? 0 : fleet.Electric > cars ? cars : fleet.Electric;
            return electric * CarMonthlyCents(true, year, centsPerKm) + (cars - electric) * CarMonthlyCents(false, year, centsPerKm);
        }

        /// <summary>
        /// The month's bill: running the cars held through the month
        /// (<paramref name="before"/>), the deposit for each car bought and,
        /// less, what each car sold fetched (<paramref name="after"/>).
        /// </summary>
        public static long MonthCents(CarOwnership.Fleet before, CarOwnership.Fleet after, int year, long centsPerKm) =>
            Bill(before, after, year, centsPerKm, -1).Total;

        /// <summary>A car trip's running cost as mode choice weighs it: straight-line metres times the detour, at the per-km cost.</summary>
        public static long TripCents(float straightMetres, long centsPerKm) =>
            (long)(PerKmCents(false, centsPerKm) * (double)straightMetres * DetourPermille / 1000.0 / 1000.0);

        /// <summary>Thousandths of the household's cars that are electric (0 with no cars): which car a trip takes is not tracked, so its kilometres are shared by the fleet's mix.</summary>
        public static int ElectricPermille(CarOwnership.Fleet fleet) =>
            fleet.Cars <= 0 ? 0 : (int)((long)System.Math.Max(0, System.Math.Min(fleet.Electric, fleet.Cars)) * 1000 / fleet.Cars);

        /// <summary>
        /// Running cost per km, in thousandths of a cent, for a fleet with
        /// <paramref name="electricPermille"/> electric: what mode choice weighs
        /// a car trip at and what the household pays for each km its trips drove.
        /// </summary>
        public static long PerKmMilliCents(int electricPermille, long centsPerKm)
        {
            long perKm = centsPerKm < 0 ? 0 : centsPerKm;
            int e = electricPermille < 0 ? 0 : electricPermille > 1000 ? 1000 : electricPermille;
            return perKm * (1000_000 - (long)e * (1000 - ElectricPerKmPermille)) / 1000;
        }

        /// <summary>
        /// The month's bill (#575), part by part. <paramref name="before"/>:
        /// the cars held through the month; <paramref name="after"/>: after
        /// this month's buying and selling (the deposit for a car bought, what
        /// a car sold fetched). <paramref name="roadMetres"/>: what the
        /// household's car trips drove this month (<see cref="CarMileage"/>);
        /// negative when nobody counted, then <see cref="KmPerCarPerMonth"/> a car.
        /// </summary>
        public static CarBill Bill(CarOwnership.Fleet before, CarOwnership.Fleet after, int year, long centsPerKm, long roadMetres)
        {
            int cars = before.Cars < 0 ? 0 : before.Cars;
            int electric = before.Electric < 0 ? 0 : before.Electric > cars ? cars : before.Electric;
            int combustion = cars - electric;
            var b = new CarBill
            {
                Owning = electric * OwnCents(true, year) + combustion * OwnCents(false, year),
                Insurance = cars * InsuranceCents,
                Upkeep = electric * UpkeepElectricCents + combustion * UpkeepCombustionCents,
            };

            long perKm = centsPerKm < 0 ? 0 : centsPerKm;
            if (roadMetres < 0)
            {
                b.Fuel = combustion * perKm * KmPerCarPerMonth;
                b.Charging = electric * PerKmCents(true, perKm) * KmPerCarPerMonth;
            }
            else if (roadMetres > 0)
            {
                // The kilometres are shared by the fleet's mix; a household with no car left (sold) pays them as fuel.
                int ePermille = ElectricPermille(new CarOwnership.Fleet(cars, electric));
                long electricMetres = roadMetres * ePermille / 1000;
                b.Fuel = (roadMetres - electricMetres) * perKm / 1000;
                b.Charging = electricMetres * perKm * ElectricPerKmPermille / 1000 / 1000;
            }

            int change = after.Cars - before.Cars;
            if (change > 0)
            {
                b.Deposit = change * CarOwnership.BuyCashCents;
            }
            else if (change < 0)
            {
                b.Sale = -change * SaleCents;
            }

            return b;
        }
    }

    /// <summary>A household's car bill for a month, in cents (#575): what goes to whom.</summary>
    public struct CarBill
    {
        /// <summary>Depreciation or the loan: to car dealers.</summary>
        public long Owning;

        /// <summary>Insurance, road tax and inspection: insurers and the state, outside the city.</summary>
        public long Insurance;

        /// <summary>Servicing and repairs: to car dealers' workshops.</summary>
        public long Upkeep;

        /// <summary>Fuel for the combustion cars' kilometres: to fuel stations.</summary>
        public long Fuel;

        /// <summary>Charging for the electric cars' kilometres: to whoever sells power.</summary>
        public long Charging;

        /// <summary>The deposit on a car bought this month: to car dealers.</summary>
        public long Deposit;

        /// <summary>What a car sold this month fetched (paid to the household).</summary>
        public long Sale;

        /// <summary>The running costs (owning, insurance, upkeep, fuel and charging), without buying or selling.</summary>
        public readonly long Running => Owning + Insurance + Upkeep + Fuel + Charging;

        /// <summary>What leaves the household's savings: the running costs and any deposit, less any sale.</summary>
        public readonly long Total => Running + Deposit - Sale;
    }

    /// <summary>
    /// The road metres each household's car trips drove this month (#575),
    /// for its car bill: the straight line between the trip's ends times mode
    /// choice's detour (<see cref="CarCosts.DetourPermille"/>), plus any metres
    /// cruised for a space, times the trips a sampled one stands for. Counted
    /// as trips end, taken by the month's household step, saved with the game
    /// (<see cref="Write"/>, <see cref="Read"/>). Ordered by household id.
    /// </summary>
    public sealed class CarMileage
    {
        /// <summary>At most this many households are counted (a bound on what a save may hold).</summary>
        public const int MaxHouseholds = 4_000_000;

        /// <summary>One household's month never counts more than this (100 000 km).</summary>
        public const long MaxMetres = 100_000_000;

        readonly System.Collections.Generic.SortedDictionary<uint, long> m_Metres = new System.Collections.Generic.SortedDictionary<uint, long>();

        public int Count => m_Metres.Count;

        /// <summary>A car trip of <paramref name="straightMetres"/> between its ends (and <paramref name="extraRoadMetres"/> more, cruising) by a household, standing for <paramref name="weight"/> trips.</summary>
        public void AddTrip(uint householdId, float straightMetres, float extraRoadMetres, int weight)
        {
            if (!(straightMetres >= 0f) || !(extraRoadMetres >= 0f))
            {
                return;
            }

            long road = (long)((double)straightMetres * CarCosts.DetourPermille / 1000.0) + (long)extraRoadMetres;
            Add(householdId, road * System.Math.Max(1, weight));
        }

        public void Add(uint householdId, long roadMetres)
        {
            if (roadMetres <= 0)
            {
                return;
            }

            m_Metres.TryGetValue(householdId, out long had);
            if (had == 0 && m_Metres.Count >= MaxHouseholds)
            {
                return;
            }

            m_Metres[householdId] = System.Math.Min(MaxMetres, had + roadMetres);
        }

        /// <summary>The metres so far this month, without taking them.</summary>
        public long Of(uint householdId) => m_Metres.TryGetValue(householdId, out long m) ? m : 0;

        /// <summary>Takes the household's metres for its bill (0 when its cars drove nowhere).</summary>
        public long Take(uint householdId)
        {
            if (!m_Metres.TryGetValue(householdId, out long m))
            {
                return 0;
            }

            m_Metres.Remove(householdId);
            return m;
        }

        public void Clear() => m_Metres.Clear();

        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(m_Metres.Count);
            foreach (System.Collections.Generic.KeyValuePair<uint, long> kv in m_Metres)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }
        }

        /// <summary>Reads what <see cref="Write"/> wrote; throws <see cref="System.IO.InvalidDataException"/> for a count or metres out of range.</summary>
        public void Read(System.IO.BinaryReader r)
        {
            m_Metres.Clear();
            int count = r.ReadInt32();
            if (count < 0 || count > MaxHouseholds)
            {
                throw new System.IO.InvalidDataException("car mileage: bad household count " + count);
            }

            for (int i = 0; i < count; i++)
            {
                uint id = r.ReadUInt32();
                long metres = r.ReadInt64();
                if (metres < 0 || metres > MaxMetres)
                {
                    throw new System.IO.InvalidDataException("car mileage: bad metres " + metres);
                }

                m_Metres[id] = metres;
            }
        }
    }
}
