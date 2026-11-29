using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Loads goods and industries from the <c>economy</c> files packages list
    /// in their manifest (<c>economy = ["economy/goods.lua"]</c>), in load
    /// order, into one <see cref="GoodsCatalog"/>. Each file runs in its own
    /// sandbox and returns a table (format in <see cref="GoodsContentReader"/>).
    /// </summary>
    public static class EconomyContent
    {
        public const string ManifestKey = "economy";
        public const string FiscalKey = "fiscal";

        public static GoodsCatalog LoadCatalog(IEnumerable<ModPackage> loadOrder, in SimClock clock, List<string> errors = null)
        {
            var catalog = new GoodsCatalog();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in Files(package.Manifest, ManifestKey))
                {
                    try
                    {
                        AddSource(catalog, package.Id, package.ReadText(path), path, clock);
                    }
                    catch (Exception e) when (e is ScriptException || e is ModException || e is GoodsContentReader.ContentException)
                    {
                        if (errors == null) throw;
                        errors.Add(e.Message);
                    }
                }
            }

            return catalog;
        }

        /// <summary>Every fiscal profile the packages declare, in load order.</summary>
        public static List<FiscalProfile> LoadFiscalProfiles(IEnumerable<ModPackage> loadOrder, in SimClock clock, List<string> errors = null)
        {
            var profiles = new List<FiscalProfile>();
            foreach (ModPackage package in loadOrder)
            {
                foreach (string path in Files(package.Manifest, FiscalKey))
                {
                    try
                    {
                        profiles.AddRange(FiscalFromSource(package.Id, package.ReadText(path), path, clock));
                    }
                    catch (Exception e) when (e is ScriptException || e is ModException || e is GoodsContentReader.ContentException)
                    {
                        if (errors == null) throw;
                        errors.Add(e.Message);
                    }
                }
            }

            return profiles;
        }

        public static List<FiscalProfile> FiscalFromSource(string packageId, string source, string chunkName, in SimClock clock)
        {
            using var sandbox = new LuaSandbox(packageId);
            sandbox.Enter(clock);
            // Content is read at every start and load: it may not act on the world (#509).
            LuaValue[] returned = sandbox.RunWithoutCommands(source, chunkName);
            if (returned.Length == 0) throw new ScriptException($"{packageId}: {chunkName} must return a list of profiles");
            return GoodsContentReader.ReadFiscal(ToTree(returned[0], 0), $"{packageId}: {chunkName}");
        }

        /// <summary>Files a manifest lists under <paramref name="key"/>.</summary>
        public static IEnumerable<string> Files(ModManifest manifest, string key)
        {
            if (manifest.Raw == null || !manifest.Raw.TryGetValue(key, out object v)) return Array.Empty<string>();
            if (v is IList<object> list && list.All(x => x is string)) return list.Cast<string>();
            throw new ModException($"{manifest.Id}: '{key}' must be a list of file names");
        }

        /// <summary>The economy's figures for rulesets and scenarios (money, debt, monthly income and spending, jobs).</summary>
        public static void RegisterStats()
        {
            RuleStats.Register("money", () => EconomySession.Current?.Budget.BalanceCents ?? 0);
            RuleStats.Register("debt", () => EconomySession.Current?.Budget.DebtCents ?? 0);
            RuleStats.Register("monthly_income", () => LastMonth()?.TotalIncome ?? 0);
            RuleStats.Register("monthly_spending", () => LastMonth()?.TotalExpenses ?? 0);
            RuleStats.Register("jobs", () => EconomySession.Current?.ActiveFirms.Sum(f => (long)Math.Max(f.Workers, f.TargetWorkers)) ?? 0);
        }

        static BudgetMonth LastMonth()
        {
            IReadOnlyList<BudgetMonth> h = EconomySession.Current?.Budget.History;
            return h == null || h.Count == 0 ? null : h[h.Count - 1];
        }

        /// <summary>Runs one content file and adds what it returns.</summary>
        public static void AddSource(GoodsCatalog catalog, string packageId, string source, string chunkName, in SimClock clock)
        {
            using var sandbox = new LuaSandbox(packageId);
            sandbox.Enter(clock);
            LuaValue[] returned = sandbox.RunWithoutCommands(source, chunkName); // no commands while content is read (#509)
            if (returned.Length == 0 || !(ToTree(returned[0], 0) is IDictionary<string, object> root))
            {
                throw new ScriptException($"{packageId}: {chunkName} must return a table");
            }

            GoodsContentReader.Read(catalog, root, $"{packageId}: {chunkName}");
        }

        /// <summary>A Lua value as plain data: tables with a list part become lists, others dictionaries.</summary>
        public static object ToTree(LuaValue v, int depth)
        {
            if (depth > 32) throw new ScriptException("content tables are nested too deep");
            switch (v.Type)
            {
                case LuaValueType.Nil: return null;
                case LuaValueType.Boolean: return v.Read<bool>();
                case LuaValueType.Number: return v.Read<double>();
                case LuaValueType.String: return v.Read<string>();
                case LuaValueType.Table:
                {
                    LuaTable t = v.Read<LuaTable>();
                    if (t.ArrayLength > 0)
                    {
                        var list = new List<object>(t.ArrayLength);
                        for (int i = 1; i <= t.ArrayLength; i++) list.Add(ToTree(t[(double)i], depth + 1));
                        return list;
                    }

                    var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (KeyValuePair<LuaValue, LuaValue> pair in t)
                    {
                        if (!pair.Key.TryRead(out string key)) throw new ScriptException("content tables use names as keys");
                        dict[key] = ToTree(pair.Value, depth + 1);
                    }

                    return dict;
                }
                default:
                    throw new ScriptException($"content cannot hold a {v.Type}");
            }
        }
    }

    /// <summary>
    /// The economy's fiscal rules: taxes and the debt limit from the ruleset in
    /// force, the rest from the fiscal profile for it, starting money from the
    /// scenario when it gives one.
    /// </summary>
    public sealed class RulesetFiscalRules : IFiscalRules, IPropertyTransferRules, OpenSkylines.Core.Disasters.IRecoveryRules
    {
        readonly Ruleset m_Ruleset;
        readonly FiscalProfile m_Profile;
        readonly List<TaxRate> m_Taxes = new List<TaxRate>();
        SimClock m_Clock;

        public RulesetFiscalRules(Ruleset ruleset, FiscalProfile profile, in SimClock clock)
        {
            m_Ruleset = ruleset ?? throw new ArgumentNullException(nameof(ruleset));
            m_Profile = profile ?? new FiscalProfile();
            m_Clock = clock;
            foreach (TaxRule t in ruleset.Taxes)
            {
                if (!TryMapBase(t, out TaxBase taxBase)) continue;
                m_Taxes.Add(new TaxRate
                {
                    Id = t.Id,
                    Name = t.Name,
                    Base = taxBase,
                    Scope = ScopeOf(t.Id),
                    RateBp = t.DefaultRateBp,
                    MinRateBp = t.MinRateBp,
                    MaxRateBp = t.MaxRateBp,
                    MunicipalShareBp = t.MunicipalShareBp,
                    SetByState = !t.MunicipalitySetsRate,
                });
            }
        }

        /// <summary>
        /// The economy's reading of a tax's base. Property transfer taxes
        /// (sale_price on property: an id with "transfer" or "mutation", or
        /// Portugal's "imt") are charged on home sales (issue #275).
        /// </summary>
        public static bool TryMapBase(TaxRule t, out TaxBase taxBase)
        {
            taxBase = default;
            string id = t.Id ?? string.Empty;
            switch (t.Base)
            {
                case "assessed_value": taxBase = TaxBase.Property; return true;
                case "taxable_income": taxBase = TaxBase.Income; return true;
                case "income_tax_collected": taxBase = TaxBase.IncomeTaxCollected; return true;
                case "taxable_profit": taxBase = TaxBase.BusinessProfit; return true;
                case "sale_price":
                    taxBase = id.Contains("transfer") || id.Contains("mutation") || id == "imt" ? TaxBase.PropertyTransfer : TaxBase.Sales;
                    return true;
                case "room_price": taxBase = TaxBase.RoomPrice; return true; // the tourist tax on hotel rooms (issue #307)
                default: return false;
            }
        }

        public static PropertyScope ScopeOf(string taxId)
        {
            string id = taxId ?? string.Empty;
            if (id.Contains("residential") || id.Contains("home")) return PropertyScope.Homes;
            if (id.Contains("business") || id.Contains("commercial") || id.Contains("industrial")) return PropertyScope.Business;
            if (id.Contains("rural")) return PropertyScope.Rural;
            if (id.Contains("urban")) return PropertyScope.Urban;
            return PropertyScope.All;
        }

        public string Id => m_Ruleset.FullId;
        public IReadOnlyList<TaxRate> Taxes => m_Taxes;
        public IReadOnlyList<FeeRule> Fees => m_Profile.Fees;
        public IReadOnlyList<TransferRule> Transfers => m_Profile.Transfers;
        public IReadOnlyList<GrantRule> Grants => m_Profile.Grants;
        public DebtRule Debt => m_Profile.Bank;
        public long MinimumWageMonthCents => m_Profile.MinimumWageMonthCents;
        // A scenario's own sum, else the ruleset's at the difficulty's percentage (#645).
        public long StartingCashCents => Scenarios.Current?.StartMoneyCents
            ?? Core.Setup.Difficulty.Scale(m_Profile.StartingCashCents, Core.Setup.GameSetup.Current.StartMoneyPercent);
        public int StateIncomeTaxBp => m_Profile.StateIncomeTaxBp;

        /// <summary>The state's recovery fund after a calamity (issue #360), from the fiscal profile.</summary>
        public OpenSkylines.Core.Disasters.RecoveryRule Recovery => m_Profile.Recovery;

        public long DebtLimitCents(IReadOnlyList<long> yearlyRevenueCents) =>
            m_Ruleset.Debt == null ? long.MaxValue : m_Ruleset.Debt.LimitCents(yearlyRevenueCents);

        /// <summary>The clock the tax hook sees (seeded random numbers).</summary>
        public void SetClock(in SimClock clock) => m_Clock = clock;

        public long TaxDue(string taxId, long baseCents, int rateBp)
        {
            try
            {
                return m_Ruleset.TaxDue(taxId, baseCents, rateBp, m_Clock);
            }
            catch (ScriptException e)
            {
                // A broken hook must not stop the city: report it and charge the plain rate.
                UnityEngine.Debug.LogError(e.Message);
                return Math.Max(0, EconomyMath.ApplyBp(baseCents, rateBp));
            }
        }

        /// <summary>
        /// The property transfer tax on a sale (issue #275): the ruleset's
        /// tax_due hook sees the price and details.use ("own_home" for a home
        /// bought to live in, else "other_urban") and details.own_home.
        /// </summary>
        public long TransferTaxDue(string taxId, long priceCents, int rateBp, bool ownHome)
        {
            var details = new Dictionary<string, object> { ["use"] = ownHome ? "own_home" : "other_urban", ["own_home"] = ownHome };
            try
            {
                return m_Ruleset.TaxDue(taxId, priceCents, rateBp, m_Clock, details);
            }
            catch (ScriptException e)
            {
                UnityEngine.Debug.LogError(e.Message);
                return Math.Max(0, EconomyMath.ApplyBp(priceCents, rateBp));
            }
        }
    }
}
