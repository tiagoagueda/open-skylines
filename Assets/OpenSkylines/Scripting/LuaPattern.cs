using System;

namespace OpenSkylines.Scripting
{
    /// <summary>A Lua pattern is malformed or used wrongly: a normal script error, with Lua's message.</summary>
    public sealed class LuaPatternException : Exception
    {
        public LuaPatternException(string message) : base(message)
        {
        }
    }

    /// <summary>A pattern match ran past the steps it was given (issue #511).</summary>
    public sealed class LuaPatternBudgetException : Exception
    {
        public LuaPatternBudgetException() : base("pattern matching ran past its budget")
        {
        }
    }

    /// <summary>
    /// Lua 5.2's pattern matcher (lstrlib.c's match, ported), with a step
    /// count, so string.find, match, gmatch and gsub can be budgeted like
    /// the script around them (issue #511): the interpreter's own matcher
    /// backtracks without limit, and one call such as
    /// <c>string.find(string.rep("a", 40), string.rep("a*", 40) .. "b")</c>
    /// would run for hours. Each step (a call of match, a character tried by
    /// a repetition, a character of a back reference or a balance) counts
    /// one; past <see cref="StepLimit"/> it throws
    /// <see cref="LuaPatternBudgetException"/>.
    ///
    /// Character classes (%a, %d, %s...) are ASCII, as in the C locale, so
    /// a pattern means the same on every machine whatever its Unicode tables.
    /// Unity-free: it is tested in .NET (LuaLimitsTests).
    /// </summary>
    public sealed class LuaPattern
    {
        /// <summary>How deep match may recurse (Lua's MAXCCALLS).</summary>
        public const int MaxDepth = 200;

        /// <summary>Captures one pattern may have (LUA_MAXCAPTURES).</summary>
        public const int MaxCaptures = 32;

        const int CapUnfinished = -1;
        const int CapPosition = -2;
        const char Esc = '%';

        readonly string m_Source;
        readonly string m_Pattern;
        readonly int[] m_CaptureInit = new int[MaxCaptures];
        readonly int[] m_CaptureLen = new int[MaxCaptures];
        int m_Depth;

        /// <summary>Captures open or closed in the last match.</summary>
        public int Level { get; private set; }

        /// <summary>Steps taken so far, over every match made with this matcher.</summary>
        public long Steps { get; private set; }

        /// <summary>Steps allowed in all; past them a match throws <see cref="LuaPatternBudgetException"/>.</summary>
        public long StepLimit { get; set; } = long.MaxValue;

        /// <summary>Where the pattern starts (after a '^' anchor, which the caller handles).</summary>
        public int PatternStart { get; }

        public LuaPattern(string source, string pattern, int patternStart = 0)
        {
            m_Source = source ?? throw new ArgumentNullException(nameof(source));
            m_Pattern = pattern ?? throw new ArgumentNullException(nameof(pattern));
            PatternStart = patternStart;
        }

        public string Source => m_Source;

        /// <summary>True when <paramref name="pattern"/> has none of the magic characters, so a plain search finds the same.</summary>
        public static bool NoSpecials(string pattern) => pattern.IndexOfAny(s_Specials) < 0;

        static readonly char[] s_Specials = { '^', '$', '*', '+', '?', '.', '(', ')', '[', ']', '%', '-' };

        /// <summary>
        /// Tries the pattern at <paramref name="start"/> (0-based); the end of
        /// the match (exclusive), or -1. Captures are left in <see cref="Level"/>
        /// and <see cref="Capture"/>.
        /// </summary>
        public int MatchAt(int start)
        {
            Level = 0;
            m_Depth = MaxDepth;
            return Match(start, PatternStart);
        }

        /// <summary>
        /// Plain search for <paramref name="needle"/> from <paramref name="start"/>,
        /// counting a step per character compared; the 0-based index or -1.
        /// </summary>
        public int PlainFind(string needle, int start)
        {
            int last = m_Source.Length - needle.Length;
            for (int i = start; i <= last; i++)
            {
                int k = 0;
                while (k < needle.Length)
                {
                    Step();
                    if (m_Source[i + k] != needle[k]) break;
                    k++;
                }

                if (k == needle.Length)
                {
                    return i;
                }

                Step();
            }

            return -1;
        }

        /// <summary>
        /// Capture <paramref name="i"/> of the last match from <paramref name="s"/>
        /// to <paramref name="e"/>: a string, or a 1-based position (a
        /// <c>()</c> capture) as a double. With no captures, capture 0 is the whole match.
        /// </summary>
        public object Capture(int i, int s, int e)
        {
            if (i >= Level)
            {
                if (i == 0)
                {
                    return m_Source.Substring(s, e - s);
                }

                throw new LuaPatternException("invalid capture index");
            }

            int len = m_CaptureLen[i];
            if (len == CapUnfinished) throw new LuaPatternException("unfinished capture");
            if (len == CapPosition) return (double)(m_CaptureInit[i] + 1);
            return m_Source.Substring(m_CaptureInit[i], len);
        }

        /// <summary>How many values a match gives: its captures, or 1 for the whole match when it has none (and <paramref name="whole"/>).</summary>
        public int CaptureCount(bool whole) => Level == 0 && whole ? 1 : Level;

        void Step()
        {
            if (++Steps > StepLimit)
            {
                throw new LuaPatternBudgetException();
            }
        }

        char P(int p) => p < m_Pattern.Length ? m_Pattern[p] : '\0';

        char S(int s) => s < m_Source.Length ? m_Source[s] : '\0';

        int CheckCapture(char l)
        {
            int i = l - '1';
            if (i < 0 || i >= Level || m_CaptureLen[i] == CapUnfinished)
            {
                throw new LuaPatternException($"invalid capture index %{i + 1}");
            }

            return i;
        }

        int CaptureToClose()
        {
            for (int level = Level - 1; level >= 0; level--)
            {
                if (m_CaptureLen[level] == CapUnfinished) return level;
            }

            throw new LuaPatternException("invalid pattern capture");
        }

        int ClassEnd(int p)
        {
            int end = m_Pattern.Length;
            char c = m_Pattern[p++];
            if (c == Esc)
            {
                if (p >= end) throw new LuaPatternException("malformed pattern (ends with '%')");
                return p + 1;
            }

            if (c == '[')
            {
                if (P(p) == '^') p++;
                do
                {
                    // look for a ']'; the first character is always part of the set ("[]]")
                    if (p >= end) throw new LuaPatternException("malformed pattern (missing ']')");
                    char x = m_Pattern[p++];
                    if (x == Esc && p < end) p++; // skip escapes (e.g. '%]')
                }
                while (p >= end || m_Pattern[p] != ']');

                return p + 1;
            }

            return p;
        }

        static bool IsAlpha(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        static bool IsDigit(char c) => c >= '0' && c <= '9';
        static bool IsLower(char c) => c >= 'a' && c <= 'z';
        static bool IsUpper(char c) => c >= 'A' && c <= 'Z';
        static bool IsSpace(char c) => c == ' ' || (c >= '\t' && c <= '\r');
        static bool IsControl(char c) => c < 32 || c == 127;
        static bool IsPunct(char c) => c > 32 && c < 127 && !IsAlpha(c) && !IsDigit(c);
        static bool IsHex(char c) => IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        static bool MatchClass(char c, char cl)
        {
            bool res;
            switch (char.ToLowerInvariant(cl))
            {
                case 'a': res = IsAlpha(c); break;
                case 'c': res = IsControl(c); break;
                case 'd': res = IsDigit(c); break;
                case 'g': res = c > 32 && c < 127; break;
                case 'l': res = IsLower(c); break;
                case 'p': res = IsPunct(c); break;
                case 's': res = IsSpace(c); break;
                case 'u': res = IsUpper(c); break;
                case 'w': res = IsAlpha(c) || IsDigit(c); break;
                case 'x': res = IsHex(c); break;
                case 'z': res = c == '\0'; break;
                default: return cl == c;
            }

            return IsUpper(cl) ? !res : res;
        }

        /// <summary><paramref name="p"/> is at '[', <paramref name="ec"/> at its ']'.</summary>
        bool MatchBracketClass(char c, int p, int ec)
        {
            bool sig = true;
            if (P(p + 1) == '^')
            {
                sig = false;
                p++;
            }

            while (++p < ec)
            {
                if (m_Pattern[p] == Esc)
                {
                    p++;
                    if (MatchClass(c, P(p))) return sig;
                }
                else if (P(p + 1) == '-' && p + 2 < ec)
                {
                    p += 2;
                    if (m_Pattern[p - 2] <= c && c <= m_Pattern[p]) return sig;
                }
                else if (m_Pattern[p] == c)
                {
                    return sig;
                }
            }

            return !sig;
        }

        bool SingleMatch(int s, int p, int ep)
        {
            if (s >= m_Source.Length) return false;
            char c = m_Source[s];
            switch (m_Pattern[p])
            {
                case '.': return true;
                case Esc: return MatchClass(c, P(p + 1));
                case '[': return MatchBracketClass(c, p, ep - 1);
                default: return m_Pattern[p] == c;
            }
        }

        int MatchBalance(int s, int p)
        {
            if (p + 1 >= m_Pattern.Length) throw new LuaPatternException("malformed pattern (missing arguments to '%b')");
            if (s >= m_Source.Length || m_Source[s] != m_Pattern[p]) return -1;
            char b = m_Pattern[p], e = m_Pattern[p + 1];
            int cont = 1;
            while (++s < m_Source.Length)
            {
                Step();
                char x = m_Source[s];
                if (x == e)
                {
                    if (--cont == 0) return s + 1;
                }
                else if (x == b)
                {
                    cont++;
                }
            }

            return -1;
        }

        int MaxExpand(int s, int p, int ep)
        {
            int i = 0;
            while (SingleMatch(s + i, p, ep))
            {
                Step();
                i++;
            }

            while (i >= 0)
            {
                int res = Match(s + i, ep + 1);
                if (res >= 0) return res;
                i--;
            }

            return -1;
        }

        int MinExpand(int s, int p, int ep)
        {
            for (;;)
            {
                int res = Match(s, ep + 1);
                if (res >= 0) return res;
                if (!SingleMatch(s, p, ep)) return -1;
                Step();
                s++;
            }
        }

        int StartCapture(int s, int p, int what)
        {
            if (Level >= MaxCaptures) throw new LuaPatternException("too many captures");
            m_CaptureInit[Level] = s;
            m_CaptureLen[Level] = what;
            Level++;
            int res = Match(s, p);
            if (res < 0) Level--;
            return res;
        }

        int EndCapture(int s, int p)
        {
            int l = CaptureToClose();
            m_CaptureLen[l] = s - m_CaptureInit[l];
            int res = Match(s, p);
            if (res < 0) m_CaptureLen[l] = CapUnfinished;
            return res;
        }

        int MatchCapture(int s, char l)
        {
            int i = CheckCapture(l);
            int len = m_CaptureLen[i];
            if (m_Source.Length - s < len) return -1;
            for (int k = 0; k < len; k++)
            {
                Step();
                if (m_Source[m_CaptureInit[i] + k] != m_Source[s + k]) return -1;
            }

            return s + len;
        }

        int Match(int s, int p)
        {
            Step();
            if (m_Depth-- == 0) throw new LuaPatternException("pattern too complex");
            int end = m_Pattern.Length;
            for (;;)
            {
                if (p == end) break;
                char pc = m_Pattern[p];
                if (pc == '(')
                {
                    s = P(p + 1) == ')' ? StartCapture(s, p + 2, CapPosition) : StartCapture(s, p + 1, CapUnfinished);
                    break;
                }

                if (pc == ')')
                {
                    s = EndCapture(s, p + 1);
                    break;
                }

                if (pc == '$' && p + 1 == end)
                {
                    s = s == m_Source.Length ? s : -1;
                    break;
                }

                if (pc == Esc)
                {
                    char next = P(p + 1);
                    if (next == 'b')
                    {
                        s = MatchBalance(s, p + 2);
                        if (s >= 0)
                        {
                            p += 4;
                            continue;
                        }

                        break;
                    }

                    if (next == 'f')
                    {
                        p += 2;
                        if (P(p) != '[') throw new LuaPatternException("missing '[' after '%f' in pattern");
                        int ep = ClassEnd(p);
                        char previous = s == 0 ? '\0' : m_Source[s - 1];
                        if (!MatchBracketClass(previous, p, ep - 1) && MatchBracketClass(S(s), p, ep - 1))
                        {
                            p = ep;
                            continue;
                        }

                        s = -1;
                        break;
                    }

                    if (next >= '0' && next <= '9')
                    {
                        s = MatchCapture(s, next);
                        if (s >= 0)
                        {
                            p += 2;
                            continue;
                        }

                        break;
                    }
                }

                // default: a single character class, maybe with a repetition after it
                int epd = ClassEnd(p);
                char rep = P(epd);
                if (!SingleMatch(s, p, epd))
                {
                    if (rep == '*' || rep == '?' || rep == '-')
                    {
                        p = epd + 1;
                        continue;
                    }

                    s = -1;
                    break;
                }

                if (rep == '?')
                {
                    int res = Match(s + 1, epd + 1);
                    if (res >= 0)
                    {
                        s = res;
                        break;
                    }

                    p = epd + 1;
                    continue;
                }

                if (rep == '+')
                {
                    s = MaxExpand(s + 1, p, epd);
                    break;
                }

                if (rep == '*')
                {
                    s = MaxExpand(s, p, epd);
                    break;
                }

                if (rep == '-')
                {
                    s = MinExpand(s, p, epd);
                    break;
                }

                s++;
                p = epd;
            }

            m_Depth++;
            return s;
        }
    }
}
