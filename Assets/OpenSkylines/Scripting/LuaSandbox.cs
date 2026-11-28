using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Lua;
using Lua.Standard;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Scripting
{
    /// <summary>A script failed: a syntax error, a runtime error, or it ran past its instruction budget.</summary>
    public sealed class ScriptException : Exception
    {
        public ScriptException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// One sandboxed Lua 5.2 state (Lua-CSharp), owned by one package. This is
    /// the only class that touches the interpreter, so it can be swapped later.
    ///
    /// What a script can use: the base library without file or code loading
    /// (no dofile, loadfile, load, require, collectgarbage), string, table,
    /// math, bit32 and coroutine. No os, io, debug or package. math.random
    /// draws from the game's seeded random streams, reseeded at every entry
    /// from the world seed, the package and the tick, so the same tick gives
    /// the same numbers on every machine. There is no wall clock. A script
    /// changes the world only through <c>game.command(name, args)</c>, which
    /// queues a command for the next tick like a player action.
    ///
    /// Main thread only. Never call it from jobs or per-agent loops.
    /// </summary>
    public sealed class LuaSandbox : IDisposable
    {
        /// <summary>Instructions one entry into a script may run before it is stopped.</summary>
        public const int DefaultInstructionBudget = 5_000_000;

        const int HookInterval = 1000;

        readonly LuaState m_State;
        readonly uint m_StreamId;
        Unity.Mathematics.Random m_Random;
        int m_InstructionsLeft;
        bool m_OverBudget;
        SimClock m_Clock;

        /// <summary>Who owns the scripts, for messages and the random stream.</summary>
        public string Owner { get; }

        public int InstructionBudget { get; set; } = DefaultInstructionBudget;

        /// <summary>Where print and game.log go. Defaults to the Unity console.</summary>
        public Action<string> Log { get; set; }

        /// <summary>
        /// Where game.command sends commands. Defaults to the command queue,
        /// issued by <see cref="Actor"/>: for rulesets and scenarios the
        /// rules (<see cref="CommandQueue.EnqueueFromRules"/>, never refused by
        /// an office), for plugins the player they act for.
        /// </summary>
        public Action<ISimCommand> CommandSink { get; set; }

        /// <summary>Who these scripts speak for (plugin API, docs/PLUGINS.md). Rules unless a plugin sets it.</summary>
        public ScriptCaller Caller { get; set; } = ScriptCaller.Rules;

        /// <summary>What a plugin declared it may do; null for the rules, which are not limited.</summary>
        public Core.Modding.PluginGrants Grants { get; set; }

        /// <summary>
        /// Who issues the commands now: <see cref="Core.Politics.GovernanceActors.Rules"/>
        /// unless <see cref="ActorSource"/> says otherwise or <see cref="ActFor"/> is in effect.
        /// </summary>
        public int Actor => m_ActingFor ?? ActorSource?.Invoke() ?? Core.Politics.GovernanceActors.Rules;

        /// <summary>Where <see cref="Actor"/> comes from: a plugin sets the game's host (<see cref="Core.Modding.PluginActors.Host"/>).</summary>
        public Func<int> ActorSource { get; set; }

        int? m_ActingFor;

        /// <summary>
        /// Makes <paramref name="player"/> the actor until the handle is
        /// disposed: for callbacks a player starts (a plugin's tool or panel
        /// button), whose commands are that player's. Handles nest.
        /// </summary>
        public IDisposable ActFor(int player)
        {
            int? previous = m_ActingFor;
            m_ActingFor = player;
            return new ActingFor(this, previous);
        }

        sealed class ActingFor : IDisposable
        {
            LuaSandbox m_Sandbox;
            readonly int? m_Previous;

            public ActingFor(LuaSandbox sandbox, int? previous)
            {
                m_Sandbox = sandbox;
                m_Previous = previous;
            }

            public void Dispose()
            {
                if (m_Sandbox == null) return;
                m_Sandbox.m_ActingFor = m_Previous;
                m_Sandbox = null;
            }
        }

        public LuaTable Globals => m_State.Environment;

        public LuaSandbox(string owner)
        {
            Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            CommandSink = command => CommandQueue.Enqueue(command, Actor);
            m_StreamId = StableHash(owner);
            Log = message => UnityEngine.Debug.Log($"[{Owner}] {message}");

            m_State = LuaState.Create();
            m_State.OpenBasicLibrary();
            m_State.OpenStringLibrary();
            m_State.OpenTableLibrary();
            m_State.OpenMathLibrary();
            m_State.OpenBitwiseLibrary();
            m_State.OpenCoroutineLibrary();

            LuaTable env = m_State.Environment;
            foreach (string name in new[] { "dofile", "loadfile", "load", "loadstring", "require", "collectgarbage", "module", "package", "os", "io", "debug" })
            {
                env[name] = LuaValue.Nil;
            }

            if (env["string"].TryRead(out LuaTable stringLib))
            {
                stringLib["dump"] = LuaValue.Nil;
            }

            env["print"] = new LuaFunction("print", (context, ct) =>
            {
                var parts = new string[context.ArgumentCount];
                for (int i = 0; i < parts.Length; i++)
                {
                    parts[i] = ToDisplayString(context.GetArgument(i));
                }

                Log?.Invoke(string.Join("\t", parts));
                return new ValueTask<int>(context.Return());
            });

            InstallRandom(env);
            env["game"] = CreateGameTable();
            env["sortedpairs"] = SortedPairs();

            m_State.SetHook(new LuaFunction("budget", (context, ct) =>
            {
                m_InstructionsLeft -= HookInterval;
                if (m_InstructionsLeft < 0)
                {
                    m_OverBudget = true;
                    throw new LuaRuntimeException(context.State, "instruction budget exceeded", 0);
                }

                return new ValueTask<int>(context.Return());
            }), string.Empty, HookInterval);
        }

        /// <summary>
        /// Sets the clock scripts see (game.tick, game.date) and reseeds
        /// math.random for this entry. Call before every entry from the simulation.
        /// </summary>
        public void Enter(in SimClock clock)
        {
            m_Clock = clock;
            m_Random = SimRandom.ForTick(clock.WorldSeed, m_StreamId, clock.Tick);
        }

        /// <summary>Runs a chunk and returns what it returns.</summary>
        public LuaValue[] Run(string source, string chunkName)
        {
            return Guard(chunkName, () => m_State.DoStringAsync(source, chunkName));
        }

        /// <summary>Calls a Lua function with arguments.</summary>
        public LuaValue[] Call(LuaValue function, string what, params LuaValue[] args)
        {
            return Guard(what, () => m_State.CallAsync(function, args));
        }

        LuaValue[] Guard(string what, Func<ValueTask<LuaValue[]>> body)
        {
            m_InstructionsLeft = InstructionBudget;
            m_OverBudget = false;
            LuaValue[] result;
            try
            {
                result = body().AsTask().GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is ScriptException))
            {
                throw new ScriptException(m_OverBudget
                    ? $"{Owner}: {what} ran longer than its budget of {InstructionBudget} instructions and was stopped"
                    : $"{Owner}: {what}: {e.Message}", e);
            }

            if (m_OverBudget)
            {
                // The script caught the budget error with pcall and carried on: still a failure.
                throw new ScriptException($"{Owner}: {what} ran longer than its budget of {InstructionBudget} instructions and was stopped");
            }

            return result;
        }

        public void Dispose() => m_State.Dispose();

        // ---- game API -------------------------------------------------------

        LuaTable CreateGameTable()
        {
            var game = new LuaTable();
            game["tick"] = new LuaFunction("game.tick", (context, ct) => new ValueTask<int>(context.Return((double)m_Clock.Tick)));
            game["date"] = new LuaFunction("game.date", (context, ct) =>
            {
                CalendarDate d = m_Clock.Date;
                var t = new LuaTable();
                t["year"] = (double)d.Year;
                t["month"] = (double)d.Month;
                t["day"] = (double)d.Day;
                t["hour"] = (double)d.Hour;
                t["minute"] = (double)d.Minute;
                return new ValueTask<int>(context.Return(t));
            });
            game["log"] = new LuaFunction("game.log", (context, ct) =>
            {
                Log?.Invoke(ToDisplayString(context.GetArgument(0)));
                return new ValueTask<int>(context.Return());
            });
            game["command"] = new LuaFunction("game.command", (context, ct) =>
            {
                string name = context.GetArgument<string>(0);
                LuaTable args = context.HasArgument(1) && context.GetArgument(1).Type == LuaValueType.Table
                    ? context.GetArgument<LuaTable>(1)
                    : new LuaTable();
                if (!ScriptCommandGate.TryPrepare(this, name, args, out ISimCommand command, out string error))
                {
                    throw new LuaRuntimeException(context.State, error, 1);
                }

                CommandSink?.Invoke(command);
                return new ValueTask<int>(context.Return());
            });
            // Plugin API (docs/PLUGINS.md): its version, read-only queries, and asking before acting.
            var api = new LuaTable();
            api["version"] = Core.Modding.PluginApi.Version;
            api["level"] = (double)Core.Modding.PluginApi.Level;
            game["api"] = api;
            game["query"] = new LuaFunction("game.query", (context, ct) =>
            {
                string name = context.GetArgument<string>(0);
                LuaTable args = context.HasArgument(1) && context.GetArgument(1).Type == LuaValueType.Table
                    ? context.GetArgument<LuaTable>(1)
                    : new LuaTable();
                if (!ScriptQueries.TryRead(name, new ScriptQuery(this, new ScriptArgs(args, name, Caller)), out LuaValue result, out string error))
                {
                    throw new LuaRuntimeException(context.State, error, 1);
                }

                return new ValueTask<int>(context.Return(result));
            });
            game["can"] = new LuaFunction("game.can", (context, ct) =>
            {
                string name = context.GetArgument<string>(0);
                LuaTable args = context.HasArgument(1) && context.GetArgument(1).Type == LuaValueType.Table
                    ? context.GetArgument<LuaTable>(1)
                    : new LuaTable();
                return ScriptCommandGate.Can(this, name, args, out string reason)
                    ? new ValueTask<int>(context.Return(true))
                    : new ValueTask<int>(context.Return(false, reason));
            });
            game["stat"] = new LuaFunction("game.stat", (context, ct) =>
            {
                string name = context.GetArgument<string>(0);
                if (!RuleStats.IsKnown(name))
                {
                    throw new LuaRuntimeException(context.State, $"unknown statistic '{name}' (known: {string.Join(", ", RuleStats.Names)})", 1);
                }

                return new ValueTask<int>(context.Return(RuleStats.ReadForScript(name)));
            });
            game["has_stat"] = new LuaFunction("game.has_stat", (context, ct) =>
                new ValueTask<int>(context.Return(RuleStats.Has(context.GetArgument<string>(0)))));
            game["is_unlocked"] = new LuaFunction("game.is_unlocked", (context, ct) =>
                new ValueTask<int>(context.Return(RulesQueries.IsUnlocked(context.GetArgument<string>(0)))));
            return game;
        }

        void InstallRandom(LuaTable env)
        {
            if (!env["math"].TryRead(out LuaTable math))
            {
                return;
            }

            math["randomseed"] = new LuaFunction("math.randomseed", (context, ct) => new ValueTask<int>(context.Return()));
            math["random"] = new LuaFunction("math.random", (context, ct) =>
            {
                switch (context.ArgumentCount)
                {
                    case 0:
                        return new ValueTask<int>(context.Return(m_Random.NextDouble()));
                    case 1:
                    {
                        int upper = ToInt(context, 0);
                        if (upper < 1) throw new LuaRuntimeException(context.State, "bad argument #1 to 'random' (interval is empty)", 1);
                        return new ValueTask<int>(context.Return((double)m_Random.NextInt(1, upper + 1)));
                    }
                    default:
                    {
                        int lower = ToInt(context, 0), upper = ToInt(context, 1);
                        if (upper < lower) throw new LuaRuntimeException(context.State, "bad argument #2 to 'random' (interval is empty)", 1);
                        return new ValueTask<int>(context.Return((double)m_Random.NextInt(lower, upper + 1)));
                    }
                }
            });
        }

        /// <summary>
        /// sortedpairs(t): like pairs, in a fixed key order (numbers, then
        /// strings, each ascending), for scripts whose result must not depend
        /// on hash order.
        /// </summary>
        static LuaFunction SortedPairs() => new LuaFunction("sortedpairs", (context, ct) =>
        {
            LuaTable table = context.GetArgument<LuaTable>(0);
            var keys = new List<LuaValue>();
            foreach (KeyValuePair<LuaValue, LuaValue> pair in table)
            {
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

        static int CompareKeys(LuaValue a, LuaValue b)
        {
            bool an = a.Type == LuaValueType.Number, bn = b.Type == LuaValueType.Number;
            if (an && bn) return a.Read<double>().CompareTo(b.Read<double>());
            if (an != bn) return an ? -1 : 1;
            bool aString = a.Type == LuaValueType.String, bString = b.Type == LuaValueType.String;
            if (aString && bString) return string.CompareOrdinal(a.Read<string>(), b.Read<string>());
            if (aString != bString) return aString ? -1 : 1;
            return 0;
        }

        static int ToInt(LuaFunctionExecutionContext context, int index)
        {
            double d = context.GetArgument<double>(index);
            if (d != Math.Floor(d) || d < int.MinValue || d > int.MaxValue)
            {
                throw new LuaRuntimeException(context.State, $"bad argument #{index + 1} (number has no integer representation)", 1);
            }

            return (int)d;
        }

        internal static string ToDisplayString(LuaValue value)
        {
            switch (value.Type)
            {
                case LuaValueType.Nil: return "nil";
                case LuaValueType.Boolean: return value.Read<bool>() ? "true" : "false";
                case LuaValueType.Number: return value.Read<double>().ToString("R", CultureInfo.InvariantCulture);
                case LuaValueType.String: return value.Read<string>();
                default: return value.ToString();
            }
        }

        /// <summary>FNV-1a over the owner name: a stream id that is the same on every machine (string.GetHashCode is not).</summary>
        static uint StableHash(string s)
        {
            uint h = 2166136261u;
            foreach (char c in s)
            {
                h = (h ^ c) * 16777619u;
            }

            return h;
        }
    }
}
