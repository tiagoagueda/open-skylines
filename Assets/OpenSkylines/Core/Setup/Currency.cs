using System;

namespace OpenSkylines.Core.Setup
{
    /// <summary>
    /// The money the ruleset in force shows (issue #772, the <c>currency</c>
    /// table, docs/RULESETS.md "Currency"): its symbol, where the symbol goes
    /// and how many of it one unit of the simulation's money is. Display only:
    /// every amount the simulation, the saves, the content files and the
    /// console's arguments hold stays in the base unit (the euro the game's
    /// prices are in), whatever is shown.
    /// </summary>
    public sealed class Currency
    {
        public const string AmountSlot = "{amount}";
        public const string SymbolSlot = "{symbol}";
        public const int MaxSymbolChars = 8;
        public const int MaxFormatChars = 32;
        public const double MaxPriceScale = 1_000_000;

        /// <summary>What a ruleset without a <c>currency</c> table shows: bare amounts, as they are.</summary>
        public static readonly Currency None = new Currency(string.Empty, string.Empty, AmountSlot, 1);

        /// <summary>The currency of the ruleset in force.</summary>
        public static Currency Current { get; set; } = None;

        /// <summary>The ISO 4217 code ("EUR"), or empty.</summary>
        public string Code { get; }

        public string Symbol { get; }

        /// <summary>Where the number and the symbol go: "{amount} {symbol}", "{symbol}{amount}".</summary>
        public string Format { get; }

        /// <summary>How many units of this currency are shown for one of the simulation's.</summary>
        public double PriceScale { get; }

        Currency(string code, string symbol, string format, double priceScale)
        {
            Code = code;
            Symbol = symbol;
            Format = format;
            PriceScale = priceScale;
        }

        /// <summary>A currency from a ruleset's values. Throws <see cref="ArgumentException"/> with the reason when they are not sound.</summary>
        public static Currency Create(string code, string symbol, string format = null, double priceScale = 1)
        {
            code ??= string.Empty;
            symbol ??= string.Empty;
            format = string.IsNullOrEmpty(format) ? SymbolSlot + AmountSlot : format;
            if (symbol.Length == 0 || symbol.Length > MaxSymbolChars) throw new ArgumentException($"'symbol' must be 1 to {MaxSymbolChars} characters");
            if (code.Length > 3) throw new ArgumentException("'code' must be an ISO 4217 code such as \"EUR\"");
            int amount = format.IndexOf(AmountSlot, StringComparison.Ordinal);
            if (format.Length > MaxFormatChars || amount < 0 || format.IndexOf(AmountSlot, amount + 1, StringComparison.Ordinal) >= 0)
            {
                throw new ArgumentException($"'format' must be at most {MaxFormatChars} characters with one {AmountSlot}, such as \"{AmountSlot} {SymbolSlot}\"");
            }

            if (!(priceScale > 0 && priceScale <= MaxPriceScale)) throw new ArgumentException($"'price_scale' must be above 0 and at most {MaxPriceScale}");
            return new Currency(code, symbol, format, priceScale);
        }

        /// <summary>An amount of the simulation's money in this currency's units.</summary>
        public double Convert(double amount) => amount * PriceScale;

        /// <summary>
        /// A number already written (of an amount already converted, without
        /// its sign) with the symbol in its place; a negative one's sign goes
        /// before both. Spaces do not break, so the symbol stays by its number.
        /// </summary>
        public string Wrap(string number, bool negative, string negativeSign = "-")
        {
            string text = Symbol.Length == 0
                ? number
                : Format.Replace(' ', ' ').Replace(SymbolSlot, Symbol).Replace(AmountSlot, number);
            return negative ? negativeSign + text : text;
        }
    }
}
