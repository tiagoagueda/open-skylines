using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// Reads goods and industries from content data into a <see cref="GoodsCatalog"/>.
    /// The data is a plain tree, as a Lua content file returns it: tables with
    /// string keys are <see cref="IDictionary{TKey,TValue}"/> of string to
    /// object, lists are <see cref="IList{T}"/> of object, numbers are double.
    /// Decimal numbers become fixed point here, once. File format:
    /// <code>
    /// return {
    ///   goods = {
    ///     { id = "grain", name = "Grain", unit = "t", sector = "primary", cargo = "bulk",
    ///       price = 230, mass = 1000, icon = "wheat" },            -- price per unit, mass in kg per unit
    ///     { id = "food", ..., household = 0.0012,                   -- units a person buys a day
    ///       elasticity = 0.3, necessity = 10 },                     -- demand vs income; lower = given up last
    ///     { id = "crude_oil", ..., cargo = "liquid", pipeline = "crude" }, -- oil pipelines that carry it (issue #255)
    ///     { id = "fuel", ..., adr = "D" },                          -- dangerous goods: tunnel restriction code B to E (issue #235)
    ///   },
    ///   industries = {
    ///     { id = "arable_farm", name = "Arable farm", kind = "producer", land_use = "agricultural",
    ///       pollution = 0, floor_area_per_worker = 400, resource = nil,      -- a deposit the site needs
    ///       skills = { basic = 0.6, skilled = 0.35, professional = 0.05 },
    ///       inputs = { fuel = 0.01 }, outputs = { grain = 1.5 },   -- units per worker per day
    ///       workers = { min = 1, max = 30, start = 2 } },
    ///     { id = "supermarket", kind = "retail", land_use = "commercial", sells = { "food", "beverages" },
    ///       sales_per_worker_day = 600, markup = 0.25, ...,
    ///       hours = { open = 8, close = 21, days = "daily" } },        -- optional; close at or before open: after midnight
    ///     { id = "builder", kind = "office", outputs = { construction = 8 }, inputs = { building_materials = 1 },
    ///       inputs_on_sale = true },                                -- inputs used as the work is sold (issue #276)
    ///     { id = "haulier", kind = "office", outputs = { haulage = 2 },  -- thousand tonne-km a worker sells a day
    ///       fleet = { van = 0.25, rigid_lorry = 0.3, articulated_lorry = 0.25 } }, -- vehicles per worker (issue #301)
    ///   },
    /// }
    /// </code>
    /// </summary>
    public static class GoodsContentReader
    {
        public sealed class ContentException : Exception
        {
            public ContentException(string message) : base(message)
            {
            }
        }

        /// <summary>Adds the goods and industries of one content file to <paramref name="catalog"/>.</summary>
        public static void Read(GoodsCatalog catalog, IDictionary<string, object> root, string where)
        {
            try
            {
                foreach (Table g in List(root, "goods", where)) ReadGood(catalog, g);
                foreach (Table i in List(root, "industries", where)) ReadIndustry(catalog, i);
            }
            catch (ArgumentException e)
            {
                throw new ContentException($"{where}: {e.Message}");
            }
        }

        /// <summary>Reads a fiscal file: a list of profiles (format in <c>core.economy/economy/fiscal.lua</c>).</summary>
        public static List<FiscalProfile> ReadFiscal(object root, string where)
        {
            if (!(root is IList<object> list)) throw new ContentException($"{where}: a fiscal file returns a list of profiles");
            var profiles = new List<FiscalProfile>();
            for (int n = 0; n < list.Count; n++)
            {
                if (!(list[n] is IDictionary<string, object> d)) throw new ContentException($"{where}: profile {n + 1} must be a table");
                var t = new Table(d, $"{where}: profile {n + 1}");
                var p = new FiscalProfile
                {
                    Ruleset = t.String("ruleset", FiscalProfile.AnyRuleset),
                    MinimumWageMonthCents = t.Fixed("minimum_wage_month", 100, 0, 0, 100_000_00),
                    StartingCashCents = t.Fixed("starting_cash", 100, 5_000_000_00, 0, 1_000_000_000_000_00),
                    StateIncomeTaxBp = (int)t.Fixed("state_income_tax", 10_000, 0, 0, 9_000),
                };
                foreach (Table f in List(d, "fees", t.Where))
                {
                    var fee = new FeeRule
                    {
                        Id = f.String("id"),
                        MinCents = f.Fixed("min_amount", 100, 0, 0, 1_000_000_00),
                        MaxCents = f.Fixed("max_amount", 100, 1_000_000_00, 0, 1_000_000_00),
                    };
                    fee.Name = f.String("name", fee.Id);
                    fee.AmountCents = f.Fixed("default_amount", 100, fee.MinCents, fee.MinCents, fee.MaxCents);
                    p.Fees.Add(fee);
                }

                foreach (Table tr in List(d, "transfers", t.Where))
                {
                    string id = tr.String("id");
                    p.Transfers.Add(new TransferRule
                    {
                        Id = id,
                        Name = tr.String("name", id),
                        BasePerYearCents = tr.Fixed("base_per_year", 100, 0, 0, 10_000_000_000_00),
                        PerResidentPerYearCents = tr.Fixed("per_resident_per_year", 100, 0, 0, 100_000_00),
                    });
                }

                foreach (Table g in List(d, "grants", t.Where))
                {
                    string id = g.String("id");
                    p.Grants.Add(new GrantRule
                    {
                        Id = id,
                        Name = g.String("name", id),
                        AmountCents = g.Fixed("amount", 100, 0, 1, 10_000_000_000_00),
                        CoFundingBp = (int)g.Fixed("co_funding", 10_000, 0, 0, 9_900),
                        DeadlineMonths = (int)g.Fixed("deadline_months", 1, 36, 1, 240),
                        Requires = g.String("requires"),
                        MinPopulation = (int)g.Fixed("min_population", 1, 0, 0, 100_000_000),
                    });
                }

                Table bank = t.Child("bank");
                if (bank != null)
                {
                    p.Bank = new DebtRule
                    {
                        BaseInterestBp = (int)bank.Fixed("base_interest", 10_000, 300, 0, 5_000),
                        RiskPremiumBp = (int)bank.Fixed("risk_premium", 10_000, 400, 0, 5_000),
                        MaxYears = (int)bank.Fixed("max_years", 1, 30, 1, 100),
                        OverdraftInterestBp = (int)bank.Fixed("overdraft_interest", 10_000, 1_200, 0, 10_000),
                    };
                }

                // The state's recovery fund after a calamity (issue #360).
                Table recovery = t.Child("recovery");
                if (recovery != null)
                {
                    Disasters.RecoveryRule fallback = Disasters.RecoveryRule.Default;
                    string id = recovery.String("id", fallback.Id);
                    p.Recovery = new Disasters.RecoveryRule
                    {
                        Id = id,
                        Name = recovery.String("name", id),
                        MinLossCents = recovery.Fixed("min_loss", 100, fallback.MinLossCents, 0, 1_000_000_000_000_00),
                        PublicShareBp = (int)recovery.Fixed("public_share", 10_000, fallback.PublicShareBp, 0, 10_000),
                        PrivateAidBp = (int)recovery.Fixed("private_aid", 10_000, fallback.PrivateAidBp, 0, 10_000),
                        DelayDays = (int)recovery.Fixed("delay_days", 1, fallback.DelayDays, 0, 3_650),
                    };
                }

                Unique(p.Fees.ConvertAll(x => x.Id), "fee", t.Where);
                Unique(p.Transfers.ConvertAll(x => x.Id), "transfer", t.Where);
                Unique(p.Grants.ConvertAll(x => x.Id), "grant", t.Where);
                profiles.Add(p);
            }

            return profiles;
        }

        static void Unique(List<string> ids, string what, string where)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                if (!seen.Add(id)) throw new ContentException($"{where}: {what} '{id}' is defined twice");
            }
        }

        static void ReadGood(GoodsCatalog catalog, Table t)
        {
            var g = new GoodDef
            {
                Id = t.String("id"),
                Unit = t.String("unit", "t"),
                Sector = t.Enum("sector", GoodSector.Manufactured),
                Cargo = t.Enum("cargo", CargoClass.General),
                WorldPriceCents = t.Fixed("price", 100, 0, 1, 100_000_000_00L),
                MassKgPerUnit = t.Fixed("mass", 1, 1000, 0, 1_000_000),
                HouseholdMicroPerPersonDay = t.Fixed("household", 1_000_000, 0, 0, 1_000_000_000L),
                IncomeElasticityMilli = (int)t.Fixed("elasticity", 1000, 1000, 0, 5000),
                Necessity = (int)t.Fixed("necessity", 1, 50, 0, 100),
                Icon = t.String("icon", "package"),
                Pipeline = t.String("pipeline", null),
            };
            g.Name = t.String("name", g.Id);
            if (g.Sector == GoodSector.Service) g.Cargo = CargoClass.None;
            else if (g.Cargo == CargoClass.None) throw new ContentException($"{t.Where}: only services have cargo 'none'");
            if (g.Pipeline != null && g.Cargo != CargoClass.Liquid && g.Cargo != CargoClass.Gas)
                throw new ContentException($"{t.Where}: only liquids and gases go by pipeline");

            // Dangerous goods by road (issue #235): the load's tunnel restriction code, a letter B to E.
            string adr = t.String("adr", null);
            if (adr != null)
            {
                if (!Underground.TunnelDangerousGoods.TryParseCode(adr, out Underground.AdrTunnelCode code))
                    throw new ContentException($"{t.Where}: adr must be a tunnel restriction code B, C, D or E, not '{adr}'");
                if (code != Underground.AdrTunnelCode.None && g.Cargo == CargoClass.None)
                    throw new ContentException($"{t.Where}: a service carries no dangerous goods");
                g.Adr = code;
            }

            // A private alternative to a public service (issue #298): households subscribe by income.
            Table p = t.Child("private");
            if (p != null)
            {
                if (g.Sector != GoodSector.Service) throw new ContentException($"{p.Where}: only services can be private alternatives");
                string effect = p.String("effect");
                if (Array.IndexOf(PrivateServices.Effects, effect) < 0)
                    throw new ContentException($"{p.Where}: 'effect' must be one of {string.Join(", ", PrivateServices.Effects)}");
                g.Private = new PrivateServiceDef
                {
                    Effect = effect,
                    Points = (int)p.Fixed("points", 1, 70, 0, 100),
                    Clients = p.Enum("clients", PrivateClients.Persons),
                    MuPerClientDay = p.Fixed("use", 1000, 1000, 1, 1_000_000_000L),
                    FromIncomeMilli = (int)p.Fixed("income", 1000, 1500, 0, 4000),
                    FullIncomeMilli = (int)p.Fixed("full_income", 1000, 3000, 0, 4000),
                    MaxSharePermille = (int)p.Fixed("share", 1000, 1000, 0, 1000),
                };
                if (g.Private.FullIncomeMilli <= g.Private.FromIncomeMilli)
                    throw new ContentException($"{p.Where}: 'full_income' must be above 'income'");
            }

            catalog.Add(g);
        }

        static void ReadIndustry(GoodsCatalog catalog, Table t)
        {
            var i = new IndustryDef
            {
                Id = t.String("id"),
                Kind = t.Enum("kind", IndustryKind.Producer),
                LandUse = t.String("land_use", "industrial"),
                Resource = t.String("resource", null),
                PollutionClass = (int)t.Fixed("pollution", 1, 0, 0, 3),
                FloorAreaPerWorkerM2 = (int)t.Fixed("floor_area_per_worker", 1, 30, 1, 100_000),
                SalesCentsPerWorkerDay = t.Fixed("sales_per_worker_day", 100, 0, 0, 100_000_000),
                MarkupBp = (int)t.Fixed("markup", 10_000, 2500, 0, 50_000),
            };
            i.Name = t.String("name", i.Id);

            var mix = new int[GoodDef.SkillCount];
            Table skills = t.Child("skills");
            if (skills == null) mix[0] = 1000;
            else
            {
                foreach (string key in skills.Keys)
                {
                    if (!Enum.TryParse(key, true, out SkillLevel level) || key.Any(char.IsDigit))
                        throw new ContentException($"{skills.Where}: '{key}' is not a skill level (basic, skilled, professional, expert)");
                    mix[(int)level] = (int)skills.Fixed(key, 1000, 0, 0, 1000);
                }
            }

            i.SkillMixMilli = mix;
            i.InputsOnSale = t.Bool("inputs_on_sale", false);
            AddRates(catalog, t.Child("inputs"), i.Inputs);
            AddRates(catalog, t.Child("outputs"), i.Outputs);
            foreach (object o in t.Strings("sells")) i.Sells.Add(catalog.GoodIndex((string)o, t.Where));

            // Hauliers (issue #301): vehicles per worker by kind.
            Table fleet = t.Child("fleet");
            if (fleet != null)
            {
                var perWorker = new int[3];
                foreach (string key in fleet.Keys)
                {
                    int kind = key switch
                    {
                        "van" => (int)Transport.DeliveryVehicle.Van,
                        "rigid_lorry" => (int)Transport.DeliveryVehicle.RigidLorry,
                        "articulated_lorry" => (int)Transport.DeliveryVehicle.ArticulatedLorry,
                        _ => throw new ContentException($"{fleet.Where}: '{key}' is not a vehicle (van, rigid_lorry, articulated_lorry)"),
                    };
                    perWorker[kind] = (int)fleet.Fixed(key, 1000, 0, 0, 10_000);
                }

                if (perWorker[0] + perWorker[1] + perWorker[2] == 0)
                    throw new ContentException($"{fleet.Where}: a haulier needs some vehicles");
                i.FleetPerWorkerMilli = perWorker;
            }

            Table workers = t.Child("workers");
            if (workers != null)
            {
                i.MinWorkers = (int)workers.Fixed("min", 1, 1, 1, 100_000);
                i.MaxWorkers = (int)workers.Fixed("max", 1, 500, 1, 100_000);
                i.StartWorkers = (int)workers.Fixed("start", 1, i.MinWorkers, 1, 100_000);
            }

            Table hours = t.Child("hours");
            if (hours != null)
            {
                // Hours of the day, decimals for minutes (8.5 is 08:30); a close at or before the open is after midnight.
                int open = (int)hours.Fixed("open", 60, 0, 0, OpeningHours.MinutesPerDay - 1);
                int close = (int)hours.Fixed("close", 60, OpeningHours.MinutesPerDay, 0, OpeningHours.MinutesPerDay);
                string dayText = hours.String("days", "daily");
                if (!OpeningHours.TryParseDays(dayText, out byte days))
                    throw new ContentException($"{hours.Where}: 'days' must be like \"daily\", \"weekdays\", \"mon-sat\" or \"fri,sat\", not \"{dayText}\"");
                if ((close == 0 ? OpeningHours.MinutesPerDay : close) == open)
                    throw new ContentException($"{hours.Where}: it cannot close when it opens");
                i.Hours = new OpeningHours(open, close, days);
            }

            catalog.Add(i);
        }

        static void AddRates(GoodsCatalog catalog, Table table, List<GoodRate> into)
        {
            if (table == null) return;
            foreach (string key in table.Keys)
            {
                into.Add(new GoodRate(catalog.GoodIndex(key, table.Where), table.Fixed(key, 1000, 0, 0, 1_000_000_000L)));
            }

            // Lua tables have no order; the simulation needs one.
            into.Sort((a, b) => a.Good.CompareTo(b.Good));
        }

        static IEnumerable<Table> List(IDictionary<string, object> root, string key, string where)
        {
            if (!root.TryGetValue(key, out object v) || v == null) yield break;
            if (!(v is IList<object> list)) throw new ContentException($"{where}: '{key}' must be a list of tables");
            for (int n = 0; n < list.Count; n++)
            {
                if (!(list[n] is IDictionary<string, object> d)) throw new ContentException($"{where}: {key}[{n + 1}] must be a table");
                yield return new Table(d, $"{where}: {key}[{n + 1}]");
            }
        }

        sealed class Table
        {
            readonly IDictionary<string, object> m_Data;
            public readonly string Where;

            public Table(IDictionary<string, object> data, string where)
            {
                m_Data = data;
                Where = where;
            }

            /// <summary>Keys in ordinal order, so reading never depends on how the table was stored.</summary>
            public IEnumerable<string> Keys => m_Data.Keys.OrderBy(k => k, StringComparer.Ordinal);

            public string String(string key)
            {
                if (!m_Data.TryGetValue(key, out object v) || !(v is string s) || s.Length == 0)
                    throw new ContentException($"{Where}: '{key}' must be a non-empty string");
                return s;
            }

            public string String(string key, string fallback) => m_Data.TryGetValue(key, out object v) && v != null ? String(key) : fallback;

            public bool Bool(string key, bool fallback)
            {
                if (!m_Data.TryGetValue(key, out object v) || v == null) return fallback;
                return v is bool b ? b : throw new ContentException($"{Where}: '{key}' must be true or false");
            }

            public long Fixed(string key, long scale, long fallback, long min, long max)
            {
                if (!m_Data.TryGetValue(key, out object v) || v == null) return fallback;
                if (!(v is double d) || double.IsNaN(d) || double.IsInfinity(d))
                    throw new ContentException($"{Where}: '{key}' must be a number");
                double scaled = Math.Round(d * scale, MidpointRounding.ToEven);
                if (scaled < min || scaled > max)
                    throw new ContentException($"{Where}: '{key}' must be from {min / (double)scale} to {max / (double)scale}");
                return (long)scaled;
            }

            public T Enum<T>(string key, T fallback) where T : struct
            {
                string s = String(key, null);
                if (s == null) return fallback;
                if (!System.Enum.TryParse(s, true, out T value) || s.Any(char.IsDigit))
                    throw new ContentException($"{Where}: '{key}' must be one of {string.Join(", ", System.Enum.GetNames(typeof(T)).Select(n => n.ToLowerInvariant()))}");
                return value;
            }

            public Table Child(string key)
            {
                if (!m_Data.TryGetValue(key, out object v) || v == null) return null;
                if (v is IDictionary<string, object> d) return new Table(d, $"{Where}.{key}");
                if (v is IList<object> l && l.Count == 0) return new Table(new Dictionary<string, object>(), $"{Where}.{key}");
                throw new ContentException($"{Where}: '{key}' must be a table of names and numbers");
            }

            public IEnumerable<object> Strings(string key)
            {
                if (!m_Data.TryGetValue(key, out object v) || v == null) return Array.Empty<object>();
                if (v is IList<object> l && l.All(x => x is string)) return l;
                if (v is IDictionary<string, object> d && d.Count == 0) return Array.Empty<object>();
                throw new ContentException($"{Where}: '{key}' must be a list of names");
            }
        }
    }
}
