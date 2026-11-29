using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// Which plural form a number takes in a language, written as a gettext
    /// <c>Plural-Forms</c> rule: <c>nplurals=3; plural=(n==1 ? 0 : n%10&gt;=2 &amp;&amp; n%10&lt;=4 &amp;&amp; (n%100&lt;10 || n%100&gt;=20) ? 1 : 2);</c>.
    /// A translation file states its own rule in its header; when it does not,
    /// <see cref="ForLanguage"/> knows the usual rule of common languages.
    /// </summary>
    public sealed class PluralRule
    {
        /// <summary>English and most European languages: one, other.</summary>
        public static readonly PluralRule OneOther = Parse("nplurals=2; plural=(n != 1);");

        /// <summary>The rule text, as it would appear in a PO header.</summary>
        public string Text { get; }

        /// <summary>How many forms a translation gives (msgstr[0] to msgstr[Count - 1]).</summary>
        public int Count { get; }

        readonly Node m_Root;

        /// <summary>The longest real rules are about 150 characters.</summary>
        const int MaxExpressionChars = 1000;

        PluralRule(string text, int count, Node root)
        {
            Text = text;
            Count = count;
            m_Root = root;
        }

        /// <summary>The form for <paramref name="n"/>: 0 to <see cref="Count"/> - 1. Negative numbers use their size.</summary>
        public int FormFor(long n)
        {
            long form = m_Root.Eval(Math.Abs(n));
            return form < 0 || form >= Count ? Count - 1 : (int)form;
        }

        /// <summary>Reads a <c>Plural-Forms</c> header value. Throws <see cref="FormatException"/> on a broken rule.</summary>
        public static PluralRule Parse(string pluralForms)
        {
            if (string.IsNullOrWhiteSpace(pluralForms))
            {
                throw new FormatException("empty Plural-Forms");
            }

            int count = -1;
            string expression = null;
            foreach (string part in pluralForms.Split(';'))
            {
                int eq = part.IndexOf('=');
                if (eq < 0)
                {
                    continue;
                }

                string key = part.Substring(0, eq).Trim();
                string value = part.Substring(eq + 1).Trim();
                if (key == "nplurals")
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count < 1 || count > 6)
                    {
                        throw new FormatException($"nplurals must be 1 to 6, not '{value}'");
                    }
                }
                else if (key == "plural")
                {
                    expression = value;
                }
            }

            if (count < 1 || expression == null)
            {
                throw new FormatException($"Plural-Forms needs nplurals and plural: '{pluralForms}'");
            }

            if (expression.Length > MaxExpressionChars)
            {
                // The parser calls itself for each bracket: an endless rule would overflow the stack.
                throw new FormatException($"plural rule longer than {MaxExpressionChars} characters");
            }

            var parser = new Parser(expression);
            Node root = parser.ParseAll();
            return new PluralRule($"nplurals={count}; plural={expression};", count, root);
        }

        /// <summary>Reads a rule, or returns <paramref name="fallback"/> when it is missing or broken.</summary>
        public static PluralRule TryParse(string pluralForms, PluralRule fallback)
        {
            try
            {
                return string.IsNullOrWhiteSpace(pluralForms) ? fallback : Parse(pluralForms);
            }
            catch (FormatException)
            {
                return fallback;
            }
        }

        static readonly Dictionary<string, string> s_Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // No plural.
            ["ja"] = "nplurals=1; plural=0;",
            ["zh"] = "nplurals=1; plural=0;",
            ["ko"] = "nplurals=1; plural=0;",
            ["vi"] = "nplurals=1; plural=0;",
            ["th"] = "nplurals=1; plural=0;",
            ["id"] = "nplurals=1; plural=0;",
            ["ms"] = "nplurals=1; plural=0;",
            // 0 and 1 are singular.
            ["fr"] = "nplurals=2; plural=(n > 1);",
            ["pt-BR"] = "nplurals=2; plural=(n > 1);",
            ["tr"] = "nplurals=2; plural=(n > 1);",
            // Slavic.
            ["ru"] = "nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);",
            ["uk"] = "nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);",
            ["sr"] = "nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);",
            ["hr"] = "nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);",
            ["pl"] = "nplurals=3; plural=(n==1 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);",
            ["cs"] = "nplurals=3; plural=(n==1 ? 0 : n>=2 && n<=4 ? 1 : 2);",
            ["sk"] = "nplurals=3; plural=(n==1 ? 0 : n>=2 && n<=4 ? 1 : 2);",
            ["sl"] = "nplurals=4; plural=(n%100==1 ? 0 : n%100==2 ? 1 : n%100==3 || n%100==4 ? 2 : 3);",
            // Others.
            ["ro"] = "nplurals=3; plural=(n==1 ? 0 : (n==0 || (n%100>0 && n%100<20)) ? 1 : 2);",
            ["lt"] = "nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n%10>=2 && (n%100<10 || n%100>=20) ? 1 : 2);",
            ["lv"] = "nplurals=3; plural=(n%10==1 && n%100!=11 ? 0 : n != 0 ? 1 : 2);",
            ["ga"] = "nplurals=5; plural=(n==1 ? 0 : n==2 ? 1 : n<7 ? 2 : n<11 ? 3 : 4);",
            ["ar"] = "nplurals=6; plural=(n==0 ? 0 : n==1 ? 1 : n==2 ? 2 : n%100>=3 && n%100<=10 ? 3 : n%100>=11 ? 4 : 5);",
        };

        /// <summary>
        /// The usual rule for a language code (<c>pt-BR</c>, then <c>pt</c>),
        /// or one/other, which suits English and most European languages.
        /// </summary>
        public static PluralRule ForLanguage(string language)
        {
            foreach (string code in LanguageCode.FallbackChain(language))
            {
                if (s_Known.TryGetValue(code, out string rule))
                {
                    return Parse(rule);
                }
            }

            return OneOther;
        }

        // ---------- Expression: C syntax over n, as gettext uses ----------

        abstract class Node
        {
            public abstract long Eval(long n);
        }

        sealed class Constant : Node
        {
            readonly long m_Value;
            public Constant(long value) => m_Value = value;
            public override long Eval(long n) => m_Value;
        }

        sealed class Variable : Node
        {
            public override long Eval(long n) => n;
        }

        sealed class Unary : Node
        {
            readonly char m_Op;
            readonly Node m_A;
            public Unary(char op, Node a) { m_Op = op; m_A = a; }
            public override long Eval(long n) => m_Op == '!' ? (m_A.Eval(n) == 0 ? 1 : 0) : -m_A.Eval(n);
        }

        sealed class Binary : Node
        {
            readonly string m_Op;
            readonly Node m_A, m_B;
            public Binary(string op, Node a, Node b) { m_Op = op; m_A = a; m_B = b; }

            public override long Eval(long n)
            {
                long a = m_A.Eval(n);
                switch (m_Op)
                {
                    case "||": return a != 0 || m_B.Eval(n) != 0 ? 1 : 0;
                    case "&&": return a != 0 && m_B.Eval(n) != 0 ? 1 : 0;
                }

                long b = m_B.Eval(n);
                switch (m_Op)
                {
                    case "==": return a == b ? 1 : 0;
                    case "!=": return a != b ? 1 : 0;
                    case "<": return a < b ? 1 : 0;
                    case "<=": return a <= b ? 1 : 0;
                    case ">": return a > b ? 1 : 0;
                    case ">=": return a >= b ? 1 : 0;
                    case "+": return a + b;
                    case "-": return a - b;
                    case "*": return a * b;
                    case "/": return b == 0 ? 0 : a / b;
                    case "%": return b == 0 ? 0 : a % b;
                    default: throw new InvalidOperationException(m_Op);
                }
            }
        }

        sealed class Conditional : Node
        {
            readonly Node m_If, m_Then, m_Else;
            public Conditional(Node c, Node t, Node e) { m_If = c; m_Then = t; m_Else = e; }
            public override long Eval(long n) => m_If.Eval(n) != 0 ? m_Then.Eval(n) : m_Else.Eval(n);
        }

        sealed class Parser
        {
            readonly string m_Text;
            int m_Pos;

            public Parser(string text) => m_Text = text;

            public Node ParseAll()
            {
                Node node = ParseConditional();
                SkipSpace();
                if (m_Pos != m_Text.Length)
                {
                    throw Error("unexpected text");
                }

                return node;
            }

            FormatException Error(string what) => new FormatException($"plural rule '{m_Text}': {what} at {m_Pos}");

            void SkipSpace()
            {
                while (m_Pos < m_Text.Length && char.IsWhiteSpace(m_Text[m_Pos]))
                {
                    m_Pos++;
                }
            }

            bool Take(string op)
            {
                SkipSpace();
                if (string.CompareOrdinal(m_Text, m_Pos, op, 0, op.Length) != 0)
                {
                    return false;
                }

                // "<" must not swallow "<=", "!" must not swallow "!=".
                if (op.Length == 1 && m_Pos + 1 < m_Text.Length && m_Text[m_Pos + 1] == '=' && "<>!=".IndexOf(op[0]) >= 0)
                {
                    return false;
                }

                // "|" and "&" alone are not operators here.
                m_Pos += op.Length;
                return true;
            }

            Node ParseConditional()
            {
                Node condition = ParseBinary(0);
                if (!Take("?"))
                {
                    return condition;
                }

                Node then = ParseConditional();
                if (!Take(":"))
                {
                    throw Error("':' expected");
                }

                Node otherwise = ParseConditional();
                return new Conditional(condition, then, otherwise);
            }

            static readonly string[][] s_Levels =
            {
                new[] { "||" },
                new[] { "&&" },
                new[] { "==", "!=" },
                new[] { "<=", ">=", "<", ">" },
                new[] { "+", "-" },
                new[] { "*", "/", "%" },
            };

            Node ParseBinary(int level)
            {
                if (level == s_Levels.Length)
                {
                    return ParseUnary();
                }

                Node left = ParseBinary(level + 1);
                while (true)
                {
                    string found = null;
                    foreach (string op in s_Levels[level])
                    {
                        if (Take(op))
                        {
                            found = op;
                            break;
                        }
                    }

                    if (found == null)
                    {
                        return left;
                    }

                    left = new Binary(found, left, ParseBinary(level + 1));
                }
            }

            Node ParseUnary()
            {
                if (Take("!"))
                {
                    return new Unary('!', ParseUnary());
                }

                if (Take("-"))
                {
                    return new Unary('-', ParseUnary());
                }

                return ParsePrimary();
            }

            Node ParsePrimary()
            {
                SkipSpace();
                if (m_Pos >= m_Text.Length)
                {
                    throw Error("unexpected end");
                }

                char c = m_Text[m_Pos];
                if (c == '(')
                {
                    m_Pos++;
                    Node inner = ParseConditional();
                    if (!Take(")"))
                    {
                        throw Error("')' expected");
                    }

                    return inner;
                }

                if (c == 'n')
                {
                    m_Pos++;
                    return new Variable();
                }

                if (char.IsDigit(c))
                {
                    int start = m_Pos;
                    while (m_Pos < m_Text.Length && char.IsDigit(m_Text[m_Pos]))
                    {
                        m_Pos++;
                    }

                    if (!long.TryParse(m_Text.Substring(start, m_Pos - start), NumberStyles.None, CultureInfo.InvariantCulture, out long value))
                    {
                        throw Error("number too big");
                    }

                    return new Constant(value);
                }

                throw Error($"unexpected '{c}'");
            }
        }
    }
}
