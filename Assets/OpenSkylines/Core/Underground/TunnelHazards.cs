using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>
    /// A road tunnel's category for the carriage of dangerous goods (ADR 1.9.5, issue #235):
    /// which loads may drive through it. Saved as a byte: append only.
    /// </summary>
    public enum TunnelAdr : byte
    {
        /// <summary>Left to the tunnel rules: by length and water (<see cref="TunnelDangerousGoods.Suggested"/>).</summary>
        Auto,

        /// <summary>No restrictions on dangerous goods.</summary>
        A,

        /// <summary>No goods that may cause a very large explosion.</summary>
        B,

        /// <summary>As B, and no goods that may cause a large explosion or a large toxic release.</summary>
        C,

        /// <summary>As C, and no goods that may cause a large fire.</summary>
        D,

        /// <summary>No dangerous goods at all.</summary>
        E,
    }

    /// <summary>
    /// A load's tunnel restriction code (ADR 8.6.4): the first tunnel category it may not drive
    /// through, and every stricter one. B is the most restricted load (forbidden in B to E),
    /// E the least (forbidden only in E). Saved as a byte: append only.
    /// </summary>
    public enum AdrTunnelCode : byte
    {
        /// <summary>Not dangerous goods: any tunnel.</summary>
        None,

        /// <summary>Very large explosion: LPG and natural gas in tanks.</summary>
        B,

        /// <summary>Large explosion or toxic release: many chemicals in tanks.</summary>
        C,

        /// <summary>Large fire: petrol, diesel and crude oil in tanks.</summary>
        D,

        /// <summary>Other dangerous goods.</summary>
        E,
    }

    /// <summary>What a fire in a road tunnel was (issue #235). Saved as a byte: append only.</summary>
    public enum TunnelFireKind : byte
    {
        None,

        /// <summary>A car or van on fire: put out by the tunnel's own crews and the fire brigade, the tunnel closed for a few hours.</summary>
        Car,

        /// <summary>A lorry on fire, kept small: closed for most of a day for cleaning and checks.</summary>
        Lorry,

        /// <summary>A major fire (a lorry's load, tens to hundreds of megawatts): the lining is damaged and the tunnel closed for repairs.</summary>
        Major,
    }

    /// <summary>
    /// Dangerous goods in road tunnels (ADR 1.9.5 and 8.6, issue #235; docs/TUNNELS.md "Dangerous
    /// goods"). A tunnel has a category, A (anything) to E (no dangerous goods); a load has a tunnel
    /// restriction code, B to E, from what it is (<see cref="GoodDef.Adr"/>). A load may not drive
    /// through a tunnel whose category is its code or stricter (<see cref="Forbidden"/>), so its
    /// routes go round. Pure and deterministic.
    /// </summary>
    public static class TunnelDangerousGoods
    {
        /// <summary>Codes in the order of <see cref="ClosedCodes"/>' bits: bit 0 is B, bit 3 is E.</summary>
        public const int CodeCount = 4;

        /// <summary>Whether a load with <paramref name="code"/> may not drive through a tunnel of <paramref name="category"/> (already resolved: Auto counts as A).</summary>
        public static bool Forbidden(TunnelAdr category, AdrTunnelCode code) =>
            code != AdrTunnelCode.None && code <= AdrTunnelCode.E && (int)code < (int)Clean(category);

        /// <summary>
        /// The load codes a tunnel of <paramref name="category"/> keeps out, as bits (bit 0 for B to
        /// bit 3 for E): none for A, B for B, B and C for C, B to D for D, all four for E.
        /// </summary>
        public static byte ClosedCodes(TunnelAdr category)
        {
            int c = (int)Clean(category);
            return c <= (int)TunnelAdr.A ? (byte)0 : (byte)((1 << (c - 1)) - 1);
        }

        /// <summary>A code's bit in <see cref="ClosedCodes"/> (0 for none).</summary>
        public static byte CodeBit(AdrTunnelCode code) =>
            code == AdrTunnelCode.None || code > AdrTunnelCode.E ? (byte)0 : (byte)(1 << ((int)code - 1));

        /// <summary>A category as stored: unknown values (a newer save) count as E, the strictest.</summary>
        public static TunnelAdr Clean(TunnelAdr category) => category > TunnelAdr.E ? TunnelAdr.E : category;

        /// <summary>
        /// The category the tunnel rules give a tunnel that has none of its own: under water the
        /// rules' <see cref="TunnelRules.AdrUnderWater"/>, from <see cref="TunnelRules.AdrVeryLongFrom"/>
        /// <see cref="TunnelRules.AdrVeryLong"/>, from <see cref="TunnelRules.AdrLongFrom"/>
        /// <see cref="TunnelRules.AdrLong"/>, otherwise <see cref="TunnelRules.AdrShort"/>.
        /// Never <see cref="TunnelAdr.Auto"/>.
        /// </summary>
        public static TunnelAdr Suggested(TunnelRules rules, float length, bool underWater)
        {
            rules ??= TunnelRules.Current;
            TunnelAdr adr = underWater ? rules.AdrUnderWater
                : length >= rules.AdrVeryLongFrom ? rules.AdrVeryLong
                : length >= rules.AdrLongFrom ? rules.AdrLong
                : rules.AdrShort;
            adr = Clean(adr);
            return adr == TunnelAdr.Auto ? TunnelAdr.A : adr;
        }

        /// <summary>The category in force: <paramref name="chosen"/>, or the rules' (<see cref="Suggested"/>) when left to them.</summary>
        public static TunnelAdr Resolve(TunnelAdr chosen, TunnelRules rules, float length, bool underWater) =>
            Clean(chosen) == TunnelAdr.Auto ? Suggested(rules, length, underWater) : Clean(chosen);

        /// <summary>
        /// A load's code when only its kind of cargo is known (goods handed on from a rail yard):
        /// gas in pressure tanks B, other liquids in tanks D (fuel, the commonest), nothing else.
        /// </summary>
        public static AdrTunnelCode ForCargo(CargoClass cargo) => cargo switch
        {
            CargoClass.Gas => AdrTunnelCode.B,
            CargoClass.Liquid => AdrTunnelCode.D,
            _ => AdrTunnelCode.None,
        };

        /// <summary>Reads a category: a letter A to E, or "auto".</summary>
        public static bool TryParse(string text, out TunnelAdr category)
        {
            category = TunnelAdr.Auto;
            switch (text?.Trim().ToLowerInvariant())
            {
                case "auto": return true;
                case "a": category = TunnelAdr.A; return true;
                case "b": category = TunnelAdr.B; return true;
                case "c": category = TunnelAdr.C; return true;
                case "d": category = TunnelAdr.D; return true;
                case "e": category = TunnelAdr.E; return true;
                default: return false;
            }
        }

        /// <summary>Reads a load's code: a letter B to E, or "none".</summary>
        public static bool TryParseCode(string text, out AdrTunnelCode code)
        {
            code = AdrTunnelCode.None;
            switch (text?.Trim().ToLowerInvariant())
            {
                case "none" or "-": return true;
                case "b": code = AdrTunnelCode.B; return true;
                case "c": code = AdrTunnelCode.C; return true;
                case "d": code = AdrTunnelCode.D; return true;
                case "e": code = AdrTunnelCode.E; return true;
                default: return false;
            }
        }

        /// <summary>A category's letter ("auto" when left to the rules).</summary>
        public static string Letter(TunnelAdr category) => Clean(category) switch
        {
            TunnelAdr.A => "A",
            TunnelAdr.B => "B",
            TunnelAdr.C => "C",
            TunnelAdr.D => "D",
            TunnelAdr.E => "E",
            _ => "auto",
        };

        /// <summary>A code's letter ("-" for none).</summary>
        public static string Letter(AdrTunnelCode code) => code switch
        {
            AdrTunnelCode.B => "B",
            AdrTunnelCode.C => "C",
            AdrTunnelCode.D => "D",
            AdrTunnelCode.E => "E",
            _ => "-",
        };

        /// <summary>What a category keeps out, in English for the caller to translate.</summary>
        public static string Meaning(TunnelAdr category) => Clean(category) switch
        {
            TunnelAdr.A => Translations.Mark("all dangerous goods allowed"),
            TunnelAdr.B => Translations.Mark("no goods that may explode violently"),
            TunnelAdr.C => Translations.Mark("no goods that may explode or release toxic gas"),
            TunnelAdr.D => Translations.Mark("no goods that may explode, release toxic gas or burn fiercely"),
            TunnelAdr.E => Translations.Mark("no dangerous goods"),
            _ => Translations.Mark("as the tunnel rules suggest"),
        };
    }

    /// <summary>
    /// Fires in road tunnels (issue #235; docs/TUNNELS.md "Fires"): how often they break out, by
    /// the traffic through the tunnel (vehicle-kilometres of cars and of lorries, at the rules'
    /// rates, after PIARC's statistics), how bad they are and what they close. Car fires and
    /// small lorry fires close the tunnel for hours; a major fire (a lorry's load) damages the
    /// lining over a stretch, longer without mechanical ventilation, and closes it for repairs.
    /// Tunnels that keep out the goods that burn fiercely (category D and E) see fewer major
    /// fires. Deterministic: rolls hash the world seed, the day and the tunnel.
    /// </summary>
    public static class TunnelFires
    {
        /// <summary>The vehicle-kilometres a day of traffic with <paramref name="vehiclesOnIt"/> vehicles on a stretch at a time, at <paramref name="speedKmh"/>.</summary>
        public static double VehicleKmPerDay(double vehiclesOnIt, double speedKmh) =>
            Math.Max(0.0, vehiclesOnIt) * Math.Max(0.0, speedKmh) * 24.0;

        /// <summary>Fires to expect a day in a tunnel carrying these vehicle-kilometres a day of light (cars, vans) and heavy (lorries, buses) traffic.</summary>
        public static double ExpectedPerDay(TunnelRules rules, double lightKmPerDay, double heavyKmPerDay)
        {
            rules ??= TunnelRules.Current;
            return (Math.Max(0.0, lightKmPerDay) * rules.CarFiresPer100MVehicleKm
                + Math.Max(0.0, heavyKmPerDay) * rules.LorryFiresPer100MVehicleKm) / 1e8;
        }

        /// <summary>Of lorry fires, the share that become major, by the tunnel's category: fewer where the goods that burn fiercely are kept out.</summary>
        public static double MajorShare(TunnelRules rules, TunnelAdr category)
        {
            rules ??= TunnelRules.Current;
            int bp = TunnelDangerousGoods.Clean(category) >= TunnelAdr.D ? rules.MajorFireShareRestrictedBp : rules.MajorFireShareBp;
            return Math.Clamp(bp, 0, 10_000) / 10_000.0;
        }

        /// <summary>
        /// Whether a fire breaks out in a tunnel on a day, and what kind: at most one a day,
        /// with the chance of a Poisson process at <see cref="ExpectedPerDay"/>; a car's or a
        /// lorry's by their shares of the expected fires, and a lorry's major at
        /// <see cref="MajorShare"/>. <paramref name="key"/> tells the tunnel apart (its
        /// persistent id). Scaled by <paramref name="frequency"/> (1 realistic).
        /// </summary>
        public static TunnelFireKind Roll(TunnelRules rules, uint seed, long day, ulong key, double lightKmPerDay, double heavyKmPerDay,
            TunnelAdr category, double frequency = 1.0)
        {
            rules ??= TunnelRules.Current;
            double car = Math.Max(0.0, lightKmPerDay) * rules.CarFiresPer100MVehicleKm / 1e8 * Math.Max(0.0, frequency);
            double lorry = Math.Max(0.0, heavyKmPerDay) * rules.LorryFiresPer100MVehicleKm / 1e8 * Math.Max(0.0, frequency);
            double expected = car + lorry;
            if (expected <= 0.0)
            {
                return TunnelFireKind.None;
            }

            double chance = 1.0 - Math.Exp(-expected);
            double u = Uniform(seed, day, key, 0);
            if (u >= chance)
            {
                return TunnelFireKind.None;
            }

            if (Uniform(seed, day, key, 1) * expected < car)
            {
                return TunnelFireKind.Car;
            }

            return Uniform(seed, day, key, 2) < MajorShare(rules, category) ? TunnelFireKind.Major : TunnelFireKind.Lorry;
        }

        /// <summary>How long a fire that does no lasting damage closes the tunnel, hours (0 for a major fire, which closes it for repairs).</summary>
        public static float ClosureHours(TunnelRules rules, TunnelFireKind kind)
        {
            rules ??= TunnelRules.Current;
            return kind switch
            {
                TunnelFireKind.Car => rules.CarFireClosureHours,
                TunnelFireKind.Lorry => rules.LorryFireClosureHours,
                _ => 0f,
            };
        }

        /// <summary>
        /// The length of lining a major fire damages: the rules' <see cref="TunnelRules.MajorFireDamage"/>,
        /// twice that where no fans hold the smoke back (<paramref name="ventilated"/> false), never more than the tunnel.
        /// </summary>
        public static float DamagedLength(TunnelRules rules, float tunnelLength, bool ventilated)
        {
            rules ??= TunnelRules.Current;
            float damage = rules.MajorFireDamage * (ventilated ? 1f : 2f);
            return Math.Max(0f, Math.Min(Math.Max(0f, tunnelLength), damage));
        }

        /// <summary>Days the repairs after a major fire take: a set-up, then the damaged lining metre by metre.</summary>
        public static int RepairDays(TunnelRules rules, float damagedLength)
        {
            rules ??= TunnelRules.Current;
            // A hair under a whole day is that day (float rounding must not add one).
            return Math.Max(1, rules.MajorFireRepairDays + (int)Math.Ceiling(Math.Max(0.0, (double)damagedLength * rules.MajorFireRepairDaysPerMetre) - 1e-4));
        }

        /// <summary>What the repairs after a major fire cost: the damaged lining, its equipment and the clean-up, cents.</summary>
        public static long RepairCostCents(TunnelRules rules, float damagedLength)
        {
            rules ??= TunnelRules.Current;
            return (long)Math.Ceiling(Math.Max(0f, damagedLength)) * rules.MajorFireRepairPerMetreCents;
        }

        /// <summary>A fire's name, in English for the caller to translate.</summary>
        public static string Name(TunnelFireKind kind) => kind switch
        {
            TunnelFireKind.Car => Translations.Mark("Car fire"),
            TunnelFireKind.Lorry => Translations.Mark("Lorry fire"),
            TunnelFireKind.Major => Translations.Mark("Major fire"),
            _ => Translations.Mark("No fire"),
        };

        /// <summary>A uniform number in [0, 1) from the seed, the day, the tunnel and a draw number.</summary>
        public static double Uniform(uint seed, long day, ulong key, int draw)
        {
            ulong x = seed * 0x9E3779B97F4A7C15UL ^ 0x7A11E1F12E5UL ^ (ulong)day * 0x165667B19E3779F9UL ^ key * 0xD6E8FEB86659FD93UL ^ (ulong)draw * 0xC2B2AE3D27D4EB4FUL;
            x ^= x >> 30;
            x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 27;
            x *= 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (x >> 11) * (1.0 / (1UL << 53));
        }
    }

    /// <summary>
    /// Tunnels close for maintenance (issue #235; docs/TUNNELS.md "Closing for works"): every
    /// equipped tunnel (lit, from <see cref="TunnelRules.LightingFrom"/>) is cleaned, its
    /// equipment tested and its lining inspected once every <see cref="TunnelRules.MaintenanceIntervalDays"/>,
    /// closed meanwhile for <see cref="TunnelRules.MaintenanceDaysPerKm"/> a kilometre (at least
    /// a day: the nights of a real programme, put together). Tunnels with two or more lanes each
    /// way keep half of them open (one bore at a time). The first closure of a tunnel is spread
    /// over the first interval, so a city's tunnels do not all close at once. Pure.
    /// </summary>
    public static class TunnelMaintenance
    {
        /// <summary>Whether a tunnel this long is maintained on a schedule (it has lights and equipment).</summary>
        public static bool Needs(TunnelRules rules, float length)
        {
            rules ??= TunnelRules.Current;
            return rules.MaintenanceIntervalDays > 0 && length >= rules.LightingFrom;
        }

        /// <summary>Days a tunnel this long is closed for its maintenance.</summary>
        public static int ClosureDays(TunnelRules rules, float length)
        {
            rules ??= TunnelRules.Current;
            return Math.Max(1, (int)Math.Ceiling(Math.Max(0.0, (double)length) / 1000.0 * rules.MaintenanceDaysPerKm - 1e-4));
        }

        /// <summary>The day a tunnel first seen on <paramref name="today"/> is first maintained: spread over the interval by <paramref name="key"/>.</summary>
        public static long FirstDay(TunnelRules rules, long today, ulong key)
        {
            rules ??= TunnelRules.Current;
            int interval = Math.Max(1, rules.MaintenanceIntervalDays);
            ulong x = key * 0x9E3779B97F4A7C15UL;
            x ^= x >> 31;
            return today + 1 + (long)(x % (ulong)interval);
        }

        /// <summary>The day after <paramref name="today"/>'s maintenance that the next one is due.</summary>
        public static long NextDay(TunnelRules rules, long today)
        {
            rules ??= TunnelRules.Current;
            return today + Math.Max(1, rules.MaintenanceIntervalDays);
        }

        /// <summary>Whether maintenance scheduled for <paramref name="next"/> is due on <paramref name="today"/> (0: not scheduled yet).</summary>
        public static bool Due(long next, long today) => next != 0 && today >= next;
    }
}
