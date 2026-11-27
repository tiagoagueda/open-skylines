using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSkylines.Core.Achievements
{
    /// <summary>How a statistic is compared with the number in a condition.</summary>
    public enum ComparisonOp : byte
    {
        AtLeast,
        AtMost,
        Above,
        Below,
        Equal,
        NotEqual,
    }

    /// <summary>One comparison of a condition: <c>population &gt;= 10000</c>.</summary>
    public readonly struct Comparison
    {
        public readonly string Stat;
        public readonly ComparisonOp Op;
        public readonly double Value;

        public Comparison(string stat, ComparisonOp op, double value)
        {
            Stat = stat;
            Op = op;
            Value = value;
        }

        public bool Holds(double actual)
        {
            switch (Op)
            {
                case ComparisonOp.AtLeast: return actual >= Value;
                case ComparisonOp.AtMost: return actual <= Value;
                case ComparisonOp.Above: return actual > Value;
                case ComparisonOp.Below: return actual < Value;
                case ComparisonOp.Equal: return actual == Value;
                default: return actual != Value;
            }
        }

        public override string ToString() => $"{Stat} {Symbol(Op)} {Value.ToString(CultureInfo.InvariantCulture)}";

        public static string Symbol(ComparisonOp op)
        {
            switch (op)
            {
                case ComparisonOp.AtLeast: return ">=";
                case ComparisonOp.AtMost: return "<=";
                case ComparisonOp.Above: return ">";
                case ComparisonOp.Below: return "<";
                case ComparisonOp.Equal: return "==";
                default: return "!=";
            }
        }
    }

    /// <summary>
    /// When an achievement unlocks: comparisons of game statistics joined by
    /// <c>and</c> and <c>or</c> (<c>and</c> binds tighter, no brackets), such
    /// as <c>"population &gt;= 1000 and years_played &gt;= 2"</c>. Statistic
    /// names are the snake_case names rulesets read through
    /// <c>game.stat(name)</c>, in the units scripts see (euros, fractions),
    /// plus the ones achievements add (see <see cref="AchievementStats"/>).
    /// Numbers may use <c>_</c> between digits (<c>10_000</c>).
    /// A statistic nothing provides never satisfies a comparison.
    /// </summary>
    public sealed class AchievementCondition
    {
        static readonly Regex s_Comparison = new Regex(
            @"^\s*([a-z][a-z0-9_]*)\s*(>=|<=|==|!=|>|<)\s*(-?[0-9][0-9_]*(?:\.[0-9][0-9_]*)?)\s*$",
            RegexOptions.CultureInvariant);

        static readonly Regex s_Or = new Regex(@"\s+or\s+", RegexOptions.CultureInvariant);
        static readonly Regex s_And = new Regex(@"\s+and\s+", RegexOptions.CultureInvariant);

        /// <summary>Alternatives: the condition holds when every comparison of any one group holds.</summary>
        public IReadOnlyList<IReadOnlyList<Comparison>> AnyOf { get; }

        /// <summary>The condition as written.</summary>
        public string Text { get; }

        AchievementCondition(string text, IReadOnlyList<IReadOnlyList<Comparison>> anyOf)
        {
            Text = text;
            AnyOf = anyOf;
        }

        /// <summary>Every statistic the condition reads, each once.</summary>
        public IEnumerable<string> Stats => AnyOf.SelectMany(g => g).Select(c => c.Stat).Distinct();

        /// <summary>Reads a condition, or throws <see cref="FormatException"/> saying what is wrong.</summary>
        public static AchievementCondition Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new FormatException("the condition is empty");
            }

            var groups = new List<IReadOnlyList<Comparison>>();
            foreach (string alternative in s_Or.Split(text.Trim()))
            {
                var group = new List<Comparison>();
                foreach (string part in s_And.Split(alternative))
                {
                    Match m = s_Comparison.Match(part);
                    if (!m.Success)
                    {
                        throw new FormatException($"'{part.Trim()}' is not a comparison such as \"population >= 1000\"");
                    }

                    double value = double.Parse(m.Groups[3].Value.Replace("_", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture);
                    group.Add(new Comparison(m.Groups[1].Value, OpOf(m.Groups[2].Value), value));
                }

                groups.Add(group);
            }

            return new AchievementCondition(text.Trim(), groups);
        }

        /// <summary>
        /// True when the condition holds. <paramref name="read"/> gives a
        /// statistic's value, or null when nothing provides it.
        /// </summary>
        public bool Holds(Func<string, double?> read) =>
            AnyOf.Any(group => group.All(c => read(c.Stat) is double v && c.Holds(v)));

        public override string ToString()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < AnyOf.Count; i++)
            {
                if (i > 0) sb.Append(" or ");
                sb.Append(string.Join(" and ", AnyOf[i]));
            }

            return sb.ToString();
        }

        static ComparisonOp OpOf(string symbol)
        {
            switch (symbol)
            {
                case ">=": return ComparisonOp.AtLeast;
                case "<=": return ComparisonOp.AtMost;
                case ">": return ComparisonOp.Above;
                case "<": return ComparisonOp.Below;
                case "==": return ComparisonOp.Equal;
                default: return ComparisonOp.NotEqual;
            }
        }
    }
}
