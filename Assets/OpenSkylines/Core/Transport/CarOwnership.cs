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
        public static Fleet MonthlyStep(Fleet now, int target, long cashCents, int year, uint householdSeed, long month)
        {
            int cars = now.Cars, electric = now.Electric;
            uint roll = Mix(householdSeed, (uint)month, (uint)((ulong)month >> 32));
            int sales = ElectricSalesPermille(year);

            if (target > cars && cashCents >= BuyCashCents && roll % 1000 < BuyPermille)
            {
                cars++;
                if (Mix(roll, 1, 0) % 1000 < (uint)sales)
                {
                    electric++;
                }
            }
            else if (target < cars && (cashCents < 0 || roll % 1000 < SellPermille))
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
}
