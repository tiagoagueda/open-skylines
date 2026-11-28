using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lua;

namespace OpenSkylines.Scripting
{
    /// <summary>A script failed: a syntax error, a runtime error, or it ran past its budget.</summary>
    public sealed class ScriptException : Exception
    {
        public ScriptException(string message, Exception inner = null) : base(message, inner)
        {
        }

        public ScriptException(string message, LuaStop stop, Exception inner = null) : base(message, inner)
        {
            Stop = stop;
        }

        /// <summary>Why the script was stopped, or <see cref="LuaStop.None"/> for an ordinary error.</summary>
        public LuaStop Stop { get; }

        /// <summary>True when it was stopped for running past a budget, not for an error of its own.</summary>
        public bool OverBudget => Stop != LuaStop.None;
    }

    /// <summary>Why <see cref="LuaBudget"/> stopped a script.</summary>
    public enum LuaStop : byte
    {
        None,

        /// <summary>It ran its instruction budget (counted, the same on every machine).</summary>
        Instructions,

        /// <summary>The strings its built-in calls built passed the entry's limit (counted, the same on every machine).</summary>
        Characters,

        /// <summary>The wall-clock watchdog: it took too long in real time (a last resort, which differs between machines).</summary>
        WallClock,

        /// <summary>It was not run: its plugin had used its budget for this tick or frame.</summary>
        Allowance,

        /// <summary>What its Lua state holds grew past the cap (<see cref="LuaMemory"/>): the state must be rebuilt.</summary>
        Memory,
    }

    /// <summary>
    /// An estimate of what a Lua state holds (issue #511): everything
    /// reachable from its globals and registry, through tables (keys,
    /// values, metatables), functions' upvalues and coroutines' stacks, at
    /// rough .NET sizes (a table 40 bytes and 32 per slot, a string 24 and 2
    /// per character, a function 64 and 16 per upvalue). Each table,
    /// function, coroutine and long string counts once. The walk visits
    /// everything in a fixed amount whatever the hash order, so the same
    /// state gives the same answer on every machine; it stops as soon as it
    /// passes the cap. Unity-free.
    /// </summary>
    public static class LuaMemory
    {
        /// <summary>What a sandbox's state may hold, estimated.</summary>
        public const long DefaultCap = 64L << 20;

        sealed class Identity : IEqualityComparer<object>
        {
            public static readonly Identity Instance = new Identity();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        /// <summary>The estimate in bytes, or a number over <paramref name="cap"/> as soon as it passes it.</summary>
        public static long Estimate(LuaState state, long cap = long.MaxValue)
        {
            var seen = new HashSet<object>(Identity.Instance);
            var work = new Stack<LuaValue>();
            work.Push(state.Environment);
            work.Push(state.Registry);
            long total = 0;
            while (work.Count > 0 && total <= cap)
            {
                LuaValue v = work.Pop();
                switch (v.Type)
                {
                    case LuaValueType.String:
                    {
                        string s = v.Read<string>();
                        if (s.Length > 64 && !seen.Add(s)) break;
                        total += 24 + 2L * s.Length;
                        break;
                    }

                    case LuaValueType.Table:
                    {
                        LuaTable t = v.Read<LuaTable>();
                        if (!seen.Add(t)) break;
                        total += 40 + 32L * (t.ArrayLength + t.HashMapCount);
                        if (total > cap) break; // before pushing what it holds: the walk's own stack stays small
                        if (t.Metatable != null) work.Push(t.Metatable);
                        foreach (KeyValuePair<LuaValue, LuaValue> pair in t)
                        {
                            work.Push(pair.Key);
                            work.Push(pair.Value);
                        }

                        break;
                    }

                    case LuaValueType.Function:
                    {
                        LuaFunction f = v.Read<LuaFunction>();
                        if (!seen.Add(f)) break;
                        total += 64;
                        if (f is Lua.Runtime.LuaClosure closure)
                        {
                            foreach (Lua.Runtime.UpValue u in closure.UpValues)
                            {
                                total += 16;
                                work.Push(u.GetValue());
                            }
                        }
                        else if (f is Lua.Runtime.CSharpClosure cs && cs.UpValues != null)
                        {
                            foreach (LuaValue u in cs.UpValues)
                            {
                                total += 16;
                                work.Push(u);
                            }
                        }

                        break;
                    }

                    case LuaValueType.Thread:
                    {
                        if (!v.TryRead(out LuaState thread) || !seen.Add(thread)) break;
                        total += 256;
                        if (thread.CoroutineFunction != null) work.Push(thread.CoroutineFunction);
                        foreach (LuaValue s in thread.GetStackValues())
                        {
                            total += 16;
                            work.Push(s);
                        }

                        break;
                    }

                    case LuaValueType.Nil:
                    case LuaValueType.Boolean:
                    case LuaValueType.Number:
                        break;

                    default:
                        total += 32;
                        break;
                }
            }

            return total;
        }
    }

    /// <summary>
    /// What one entry into a Lua state may use, and how it is stopped when
    /// it uses more (issues #510, #511). An instruction hook counts the
    /// instructions; the built-ins <see cref="LuaSafeLibrary"/> wraps
    /// charge their work and the characters they build. Past a limit the
    /// entry's cancellation token is cancelled and an
    /// <see cref="OperationCanceledException"/> thrown: unlike a Lua error,
    /// pcall, xpcall and coroutine.resume cannot catch it, so a loop of
    /// pcalls stops too. A wall-clock watchdog stops whatever the counts
    /// miss. The Lua state stays usable after a stop.
    ///
    /// Unity-free: tested in .NET with the real interpreter (LuaLimitsTests).
    /// </summary>
    public sealed class LuaBudget
    {
        /// <summary>Instructions one entry into a script may run before it is stopped.</summary>
        public const int DefaultInstructionBudget = 5_000_000;

        /// <summary>The hook runs every this many instructions.</summary>
        public const int HookInterval = 1000;

        /// <summary>Real time one entry may take before the watchdog stops it, in milliseconds.</summary>
        public const int DefaultWallClockMs = 2000;

        /// <summary>The longest string a wrapped built-in may return (string.rep, table.concat, gsub, format).</summary>
        public const int MaxStringLength = 1 << 20;

        /// <summary>Characters the wrapped built-ins may build in one entry, in all.</summary>
        public const long DefaultCharacterBudget = 16L << 20;

        /// <summary>What every entry costs whatever it runs, in instructions, so many small calls add up.</summary>
        public const int EntryCost = HookInterval;

        readonly Stopwatch m_Watch = new Stopwatch();
        CancellationTokenSource m_Cancel;
        long m_Left;
        long m_Limit;
        long m_CharsLeft;
        int m_Depth;

        public int InstructionBudget { get; set; } = DefaultInstructionBudget;

        public long CharacterBudget { get; set; } = DefaultCharacterBudget;

        /// <summary>The watchdog's limit; 0 turns it off.</summary>
        public int WallClockMs { get; set; } = DefaultWallClockMs;

        /// <summary>Why the current or last entry was stopped.</summary>
        public LuaStop Stopped { get; private set; }

        /// <summary>Instructions (counted every <see cref="HookInterval"/>, plus built-ins' charges and <see cref="EntryCost"/>) the last entry used.</summary>
        public long LastUsed { get; private set; }

        /// <summary>The token of the running entry (None outside one).</summary>
        public CancellationToken Token => m_Cancel?.Token ?? CancellationToken.None;

        /// <summary>True while an entry runs.</summary>
        public bool Running => m_Depth > 0;

        /// <summary>Instructions left to the running entry.</summary>
        public long Left => m_Left;

        /// <summary>Installs the instruction hook on <paramref name="state"/>.</summary>
        public void Attach(LuaState state)
        {
            state.SetHook(new LuaFunction("budget", (context, ct) =>
            {
                m_Left -= HookInterval;
                if (m_Left < 0) Stop(LuaStop.Instructions);
                if (WallClockMs > 0 && m_Watch.ElapsedMilliseconds > WallClockMs) Stop(LuaStop.WallClock);
                return new ValueTask<int>(context.Return());
            }), string.Empty, HookInterval);
        }

        /// <summary>Spends instructions on a built-in's work; stops the entry when they run out.</summary>
        public void Charge(long instructions)
        {
            if (m_Depth == 0) return;
            m_Left -= instructions;
            if (m_Left < 0) Stop(LuaStop.Instructions);
        }

        /// <summary>Spends characters a built-in is about to build; stops the entry when they run out.</summary>
        public void ChargeCharacters(long characters)
        {
            if (m_Depth == 0) return;
            m_CharsLeft -= characters;
            if (m_CharsLeft < 0) Stop(LuaStop.Characters);
            // Building them is work too: about one instruction per 16 characters.
            Charge(characters >> 4);
        }

        /// <summary>Checks the watchdog from a long built-in.</summary>
        public void CheckClock()
        {
            if (m_Depth > 0 && WallClockMs > 0 && m_Watch.ElapsedMilliseconds > WallClockMs) Stop(LuaStop.WallClock);
        }

        void Stop(LuaStop why)
        {
            if (Stopped == LuaStop.None) Stopped = why;
            m_Cancel?.Cancel();
            throw new OperationCanceledException(Token);
        }

        /// <summary>
        /// Runs one entry with at most <paramref name="limit"/> instructions
        /// (at most <see cref="InstructionBudget"/>). Throws
        /// <see cref="ScriptException"/> when it fails or is stopped, with
        /// <see cref="ScriptException.Stop"/> saying why. An entry made from
        /// inside another (a built-in calling back into Lua) shares the
        /// outer one's budget.
        /// </summary>
        public LuaValue[] Run(string owner, string what, Func<CancellationToken, ValueTask<LuaValue[]>> body, long limit = long.MaxValue)
        {
            if (m_Depth > 0)
            {
                return body(Token).AsTask().GetAwaiter().GetResult();
            }

            m_Limit = Math.Max(0, Math.Min(InstructionBudget, limit));
            m_Left = m_Limit - EntryCost;
            m_CharsLeft = CharacterBudget;
            Stopped = LuaStop.None;
            m_Cancel = new CancellationTokenSource();
            m_Watch.Restart();
            m_Depth++;
            try
            {
                if (m_Left < 0) Stop(LuaStop.Instructions);
                LuaValue[] result = body(m_Cancel.Token).AsTask().GetAwaiter().GetResult();
                if (Stopped != LuaStop.None)
                {
                    // Something caught the stop after all: still a failure.
                    throw new ScriptException(StopMessage(owner, what), Stopped);
                }

                return result;
            }
            catch (Exception e) when (!(e is ScriptException))
            {
                throw Stopped != LuaStop.None
                    ? new ScriptException(StopMessage(owner, what), Stopped, e)
                    : new ScriptException($"{owner}: {what}: {e.Message}", e);
            }
            finally
            {
                m_Depth--;
                m_Watch.Stop();
                LastUsed = Math.Min(m_Limit, m_Limit - m_Left);
                m_Cancel.Dispose();
                m_Cancel = null;
            }
        }

        string StopMessage(string owner, string what)
        {
            switch (Stopped)
            {
                case LuaStop.Characters:
                    return $"{owner}: {what} built more than {CharacterBudget} characters of strings and was stopped";
                case LuaStop.WallClock:
                    return $"{owner}: {what} ran longer than {WallClockMs} ms and was stopped";
                default:
                    return m_Limit < InstructionBudget
                        ? $"{owner}: {what} ran past the {m_Limit} instructions it had left for this tick or frame and was stopped"
                        : $"{owner}: {what} ran longer than its budget of {InstructionBudget} instructions and was stopped";
            }
        }
    }

    /// <summary>
    /// Instructions a plugin may use per period (a simulation tick, or a
    /// rendered frame for its UI), over all its entries (issue #512).
    /// </summary>
    public sealed class LuaAllowance
    {
        long m_Period = long.MinValue;
        long m_Left;

        public LuaAllowance(long perPeriod, Func<long> period)
        {
            PerPeriod = perPeriod;
            Period = period ?? throw new ArgumentNullException(nameof(period));
        }

        public long PerPeriod { get; }

        /// <summary>The current period's number (the tick, the frame).</summary>
        public Func<long> Period { get; }

        /// <summary>"tick" or "frame", for messages.</summary>
        public string PeriodName { get; set; } = "tick";

        /// <summary>What is left in the current period.</summary>
        public long Left
        {
            get
            {
                long now = Period();
                if (now != m_Period)
                {
                    m_Period = now;
                    m_Left = PerPeriod;
                }

                return m_Left;
            }
        }

        public void Spend(long instructions)
        {
            long left = Left;
            m_Left = Math.Max(0, left - Math.Max(0, instructions));
        }
    }

    /// <summary>
    /// The built-ins whose work the instruction hook cannot see, replaced by
    /// budgeted ones (issue #511): string.rep, table.concat and
    /// string.format refuse results longer than
    /// <see cref="LuaBudget.MaxStringLength"/> and charge what they build;
    /// string.find, match, gmatch and gsub run on <see cref="LuaPattern"/>,
    /// which counts its steps against the entry's instructions. Also
    /// <c>sortedpairs</c>, in a fixed key order. Unity-free.
    /// </summary>
    public static class LuaSafeLibrary
    {
        /// <summary>Replaces the string and table functions in <paramref name="env"/> (after the standard libraries are open).</summary>
        public static void Install(LuaTable env, LuaBudget budget)
        {
            if (env["string"].TryRead(out LuaTable str))
            {
                LuaFunction rep = str["rep"].Read<LuaFunction>();
                str["rep"] = new LuaFunction("rep", (context, ct) =>
                {
                    string s = CheckString(context, 0, "rep");
                    double n = CheckNumber(context, 1, "rep");
                    string sep = context.HasArgument(2) && context.GetArgument(2).Type != LuaValueType.Nil ? CheckString(context, 2, "rep") : string.Empty;
                    if (n >= 1)
                    {
                        double length = s.Length * n + sep.Length * (n - 1);
                        CheckLength(context, length, "rep");
                        budget.ChargeCharacters((long)length);
                    }

                    return Forward(context, rep, ct);
                });

                LuaFunction format = str["format"].Read<LuaFunction>();
                str["format"] = new LuaFunction("format", (context, ct) =>
                {
                    // The result is at most the format, each string twice over (%q escapes) and, per
                    // item, a width or precision of at most 99 and a number's digits.
                    string f = CheckString(context, 0, "format");
                    double length = f.Length;
                    for (int i = 1; i < context.ArgumentCount; i++)
                    {
                        LuaValue v = context.GetArgument(i);
                        length += (v.Type == LuaValueType.String ? 2.0 * v.Read<string>().Length : 32) + 100;
                    }

                    if (length > LuaBudget.MaxStringLength)
                    {
                        CheckLength(context, length, "format");
                    }

                    budget.ChargeCharacters((long)length);
                    return Forward(context, format, ct);
                });

                str["find"] = new LuaFunction("find", (context, ct) => new ValueTask<int>(Find(context, budget, true)));
                str["match"] = new LuaFunction("match", (context, ct) => new ValueTask<int>(Find(context, budget, false)));
                str["gmatch"] = new LuaFunction("gmatch", (context, ct) => new ValueTask<int>(GMatch(context, budget)));
                str["gsub"] = new LuaFunction("gsub", (context, ct) => GSub(context, budget, ct));
            }

            if (env["table"].TryRead(out LuaTable table))
            {
                LuaFunction concat = table["concat"].Read<LuaFunction>();
                table["concat"] = new LuaFunction("concat", (context, ct) =>
                {
                    LuaTable t = context.GetArgument<LuaTable>(0);
                    string sep = context.HasArgument(1) && context.GetArgument(1).Type != LuaValueType.Nil ? CheckString(context, 1, "concat") : string.Empty;
                    double first = context.HasArgument(2) && context.GetArgument(2).Type != LuaValueType.Nil ? CheckNumber(context, 2, "concat") : 1;
                    // Without a last index: up to the first missing element, as far as #t can reach.
                    double last = context.HasArgument(3) && context.GetArgument(3).Type != LuaValueType.Nil ? CheckNumber(context, 3, "concat") : double.MaxValue;
                    double length = 0;
                    for (double i = first; i <= last; i++)
                    {
                        budget.Charge(1);
                        LuaValue v = t[i];
                        if (v.Type == LuaValueType.String) length += v.Read<string>().Length;
                        else if (v.Type == LuaValueType.Number) length += 24;
                        else break; // the interpreter's own error says which
                        if (i < last) length += sep.Length;
                        if (length > LuaBudget.MaxStringLength) break;
                    }

                    CheckLength(context, length, "concat");
                    budget.ChargeCharacters((long)length);
                    return Forward(context, concat, ct);
                });
            }

            env["sortedpairs"] = SortedPairs();
        }

        /// <summary>Calls the interpreter's own function with the same arguments, once the wrapper has checked them.</summary>
        static ValueTask<int> Forward(LuaFunctionExecutionContext context, LuaFunction original, CancellationToken ct) =>
            ForwardAsync(context, original, context.ArgumentsMemory.ToArray(), ct);

        static async ValueTask<int> ForwardAsync(LuaFunctionExecutionContext context, LuaFunction original, LuaValue[] args, CancellationToken ct)
        {
            LuaValue[] returned = await context.State.CallAsync(original, args, ct);
            return context.Return(returned);
        }

        static void CheckLength(LuaFunctionExecutionContext context, double length, string function)
        {
            if (length > LuaBudget.MaxStringLength)
            {
                throw new LuaRuntimeException(context.State,
                    $"bad argument to '{function}' (the result would be {length:0} characters; at most {LuaBudget.MaxStringLength})", 1);
            }
        }

        static string CheckString(LuaFunctionExecutionContext context, int i, string function)
        {
            LuaValue v = context.HasArgument(i) ? context.GetArgument(i) : LuaValue.Nil;
            if (v.Type == LuaValueType.String) return v.Read<string>();
            throw new LuaRuntimeException(context.State, $"bad argument #{i + 1} to '{function}' (string expected, got {TypeName(v)})", 1);
        }

        static double CheckNumber(LuaFunctionExecutionContext context, int i, string function)
        {
            LuaValue v = context.HasArgument(i) ? context.GetArgument(i) : LuaValue.Nil;
            if (v.Type == LuaValueType.Number) return v.Read<double>();
            if (v.Type == LuaValueType.String && double.TryParse(v.Read<string>(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d)) return d;
            throw new LuaRuntimeException(context.State, $"bad argument #{i + 1} to '{function}' (number expected, got {TypeName(v)})", 1);
        }

        static int OptInteger(LuaFunctionExecutionContext context, int i, string function, int fallback)
        {
            if (!context.HasArgument(i) || context.GetArgument(i).Type == LuaValueType.Nil) return fallback;
            double d = Math.Floor(CheckNumber(context, i, function));
            return d > int.MaxValue ? int.MaxValue : d < int.MinValue ? int.MinValue : (int)d;
        }

        static string TypeName(LuaValue v)
        {
            switch (v.Type)
            {
                case LuaValueType.Nil: return "no value";
                case LuaValueType.Boolean: return "boolean";
                case LuaValueType.Number: return "number";
                case LuaValueType.String: return "string";
                case LuaValueType.Table: return "table";
                case LuaValueType.Function: return "function";
                case LuaValueType.Thread: return "thread";
                default: return "userdata";
            }
        }

        /// <summary>Runs <paramref name="match"/> with the steps the entry has left, then charges the steps it took.</summary>
        static T Budgeted<T>(LuaFunctionExecutionContext context, LuaBudget budget, LuaPattern pattern, Func<T> match)
        {
            long before = pattern.Steps;
            pattern.StepLimit = budget.Running ? before + Math.Max(0, budget.Left) + 1 : long.MaxValue;
            try
            {
                return match();
            }
            catch (LuaPatternException e)
            {
                throw new LuaRuntimeException(context.State, e.Message, 1);
            }
            finally
            {
                // A match that ran out of steps takes the entry past its budget here, which stops it
                // in a way pcall cannot catch (LuaBudget.Stop).
                pattern.StepLimit = long.MaxValue;
                budget.Charge(pattern.Steps - before);
            }
        }

        /// <summary>Lua's posrelat then clamped: a 0-based start, or -1 past the end.</summary>
        static int StartIndex(int init, int length)
        {
            if (init < 0) init = -init > length ? 0 : length + init + 1;
            if (init < 1) init = 1;
            return init > length + 1 ? -1 : init - 1;
        }

        static int PushCaptures(LuaFunctionExecutionContext context, LuaPattern m, int s, int e, bool whole, int offset, LuaValue[] head)
        {
            int n = m.CaptureCount(whole);
            var values = new LuaValue[offset + n];
            for (int i = 0; i < offset; i++) values[i] = head[i];
            for (int i = 0; i < n; i++) values[offset + i] = ToLua(m.Capture(i, s, e));
            return context.Return(values);
        }

        static LuaValue ToLua(object capture) => capture is double d ? new LuaValue(d) : new LuaValue((string)capture);

        static int Find(LuaFunctionExecutionContext context, LuaBudget budget, bool find)
        {
            string name = find ? "find" : "match";
            string s = CheckString(context, 0, name);
            string p = CheckString(context, 1, name);
            int start = StartIndex(OptInteger(context, 2, name, 1), s.Length);
            if (start < 0) return context.Return(LuaValue.Nil);
            bool plain = find && ((context.HasArgument(3) && context.GetArgument(3).ToBoolean()) || LuaPattern.NoSpecials(p));
            if (plain)
            {
                var searcher = new LuaPattern(s, p);
                int at = Budgeted(context, budget, searcher, () => searcher.PlainFind(p, start));
                return at < 0 ? context.Return(LuaValue.Nil) : context.Return((double)(at + 1), (double)(at + p.Length));
            }

            bool anchor = p.Length > 0 && p[0] == '^';
            var m = new LuaPattern(s, p, anchor ? 1 : 0);
            int found = -1, end = -1;
            Budgeted(context, budget, m, () =>
            {
                int s1 = start;
                do
                {
                    int e = m.MatchAt(s1);
                    if (e >= 0)
                    {
                        found = s1;
                        end = e;
                        return 0;
                    }
                }
                while (s1++ < s.Length && !anchor);

                return 0;
            });

            if (found < 0) return context.Return(LuaValue.Nil);
            return find
                ? PushCaptures(context, m, -1, -1, false, 2, new[] { new LuaValue((double)(found + 1)), new LuaValue((double)end) })
                : Capture(context, m, found, end);
        }

        static int Capture(LuaFunctionExecutionContext context, LuaPattern m, int s, int e)
        {
            try
            {
                return PushCaptures(context, m, s, e, true, 0, Array.Empty<LuaValue>());
            }
            catch (LuaPatternException x)
            {
                throw new LuaRuntimeException(context.State, x.Message, 1);
            }
        }

        static int GMatch(LuaFunctionExecutionContext context, LuaBudget budget)
        {
            string s = CheckString(context, 0, "gmatch");
            string p = CheckString(context, 1, "gmatch");
            // As the interpreter's own gmatch: a leading '^' anchors it to the start.
            bool anchor = p.Length > 0 && p[0] == '^';
            var m = new LuaPattern(s, p, anchor ? 1 : 0);
            int position = 0;
            bool done = false;
            var iterator = new LuaFunction("gmatch_iterator", (c, ct) =>
            {
                if (done) return new ValueTask<int>(c.Return(LuaValue.Nil));
                int from = -1, to = -1;
                Budgeted(c, budget, m, () =>
                {
                    for (int src = position; src <= s.Length; src++)
                    {
                        int e = m.MatchAt(src);
                        if (e >= 0)
                        {
                            from = src;
                            to = e;
                            position = e == src ? e + 1 : e;
                            return 0;
                        }

                        if (anchor) break;
                    }

                    return 0;
                });

                if (from < 0 || anchor) done = true;
                if (from < 0) return new ValueTask<int>(c.Return(LuaValue.Nil));
                return new ValueTask<int>(Capture(c, m, from, to));
            });
            return context.Return(iterator);
        }

        static async ValueTask<int> GSub(LuaFunctionExecutionContext context, LuaBudget budget, CancellationToken ct)
        {
            string src = CheckString(context, 0, "gsub");
            string p = CheckString(context, 1, "gsub");
            LuaValue repl = context.HasArgument(2) ? context.GetArgument(2) : LuaValue.Nil;
            LuaValueType tr = repl.Type;
            if (tr != LuaValueType.Number && tr != LuaValueType.String && tr != LuaValueType.Function && tr != LuaValueType.Table)
            {
                throw new LuaRuntimeException(context.State, $"bad argument #3 to 'gsub' (string/function/table expected, got {TypeName(repl)})", 1);
            }

            int maxN = OptInteger(context, 3, "gsub", src.Length + 1);
            bool anchor = p.Length > 0 && p[0] == '^';
            var m = new LuaPattern(src, p, anchor ? 1 : 0);
            string replString = tr == LuaValueType.String ? repl.Read<string>() : tr == LuaValueType.Number ? repl.ToString() : null;
            var b = new StringBuilder();
            int at = 0, n = 0;
            LuaState state = context.State;
            while (n < maxN)
            {
                int e = Budgeted(context, budget, m, () => m.MatchAt(at));
                if (e >= 0)
                {
                    n++;
                    string whole = src.Substring(at, e - at);
                    LuaValue value;
                    if (replString != null)
                    {
                        AddString(context, b, replString, m, at, e);
                        value = LuaValue.Nil;
                        CheckLength(context, b.Length, "gsub");
                    }
                    else
                    {
                        if (tr == LuaValueType.Function)
                        {
                            int count = m.CaptureCount(true);
                            var args = new LuaValue[count];
                            for (int i = 0; i < count; i++) args[i] = ToLua(Captured(context, m, i, at, e));
                            LuaValue[] r = await state.CallAsync(repl, args, ct);
                            value = r.Length > 0 ? r[0] : LuaValue.Nil;
                        }
                        else
                        {
                            value = await state.GetTableAsync(repl, ToLua(Captured(context, m, 0, at, e)), ct);
                        }

                        if (!value.ToBoolean())
                        {
                            b.Append(whole);
                        }
                        else if (value.Type == LuaValueType.String || value.Type == LuaValueType.Number)
                        {
                            b.Append(value.Type == LuaValueType.String ? value.Read<string>() : value.ToString());
                        }
                        else
                        {
                            throw new LuaRuntimeException(state, $"invalid replacement value (a {TypeName(value)})", 1);
                        }

                        CheckLength(context, b.Length, "gsub");
                    }
                }

                if (e >= 0 && e > at)
                {
                    at = e;
                }
                else if (at < src.Length)
                {
                    b.Append(src[at++]);
                }
                else
                {
                    break;
                }

                if (anchor) break;
            }

            if (at < src.Length) b.Append(src, at, src.Length - at);
            CheckLength(context, b.Length, "gsub");
            budget.ChargeCharacters(b.Length);
            return context.Return(b.ToString(), (double)n);
        }

        static object Captured(LuaFunctionExecutionContext context, LuaPattern m, int i, int s, int e)
        {
            try
            {
                return m.Capture(i, s, e);
            }
            catch (LuaPatternException x)
            {
                throw new LuaRuntimeException(context.State, x.Message, 1);
            }
        }

        static void AddString(LuaFunctionExecutionContext context, StringBuilder b, string news, LuaPattern m, int s, int e)
        {
            for (int i = 0; i < news.Length; i++)
            {
                char c = news[i];
                if (c != '%')
                {
                    b.Append(c);
                    continue;
                }

                i++;
                char d = i < news.Length ? news[i] : '\0';
                if (d < '0' || d > '9')
                {
                    if (d != '%') throw new LuaRuntimeException(context.State, "invalid use of '%' in replacement string", 1);
                    b.Append('%');
                }
                else if (d == '0')
                {
                    b.Append(m.Source, s, e - s);
                }
                else
                {
                    object v = Captured(context, m, d - '1', s, e);
                    b.Append(v is double pos ? new LuaValue(pos).ToString() : (string)v);
                }

                if (b.Length > LuaBudget.MaxStringLength) CheckLength(context, b.Length, "gsub");
            }
        }

        /// <summary>
        /// sortedpairs(t): like pairs, in a fixed key order: numbers
        /// ascending, then strings (ordinal), then false before true. A
        /// table, function or other key has no order that is the same on
        /// every machine, so it is an error (issue #513).
        /// </summary>
        public static LuaFunction SortedPairs() => new LuaFunction("sortedpairs", (context, ct) =>
        {
            LuaTable table = context.GetArgument<LuaTable>(0);
            var keys = new List<LuaValue>();
            foreach (KeyValuePair<LuaValue, LuaValue> pair in table)
            {
                if (KeyRank(pair.Key) < 0)
                {
                    throw new LuaRuntimeException(context.State,
                        $"sortedpairs: a {TypeName(pair.Key)} key has no fixed order; use numbers, strings or booleans as keys", 1);
                }

                keys.Add(pair.Key);
            }

            keys.Sort(CompareKeys);
            int index = 0;
            var iterator = new LuaFunction("sortedpairs.next", (c, t) =>
            {
                while (index < keys.Count)
                {
                    LuaValue key = keys[index++];
                    LuaValue value = table[key];
                    if (value.Type != LuaValueType.Nil)
                    {
                        return new ValueTask<int>(c.Return(key, value));
                    }
                }

                return new ValueTask<int>(c.Return(LuaValue.Nil));
            });
            return new ValueTask<int>(context.Return(iterator, table, LuaValue.Nil));
        });

        static int KeyRank(LuaValue v)
        {
            switch (v.Type)
            {
                case LuaValueType.Number: return 0;
                case LuaValueType.String: return 1;
                case LuaValueType.Boolean: return 2;
                default: return -1;
            }
        }

        /// <summary>The order sortedpairs gives: numbers ascending, then strings by ordinal, then false, then true.</summary>
        public static int CompareKeys(LuaValue a, LuaValue b)
        {
            int ra = KeyRank(a), rb = KeyRank(b);
            if (ra != rb) return ra.CompareTo(rb);
            switch (ra)
            {
                case 0: return a.Read<double>().CompareTo(b.Read<double>());
                case 1: return string.CompareOrdinal(a.Read<string>(), b.Read<string>());
                case 2: return a.Read<bool>().CompareTo(b.Read<bool>());
                default: return 0;
            }
        }
    }
}
