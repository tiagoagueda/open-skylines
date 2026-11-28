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
    /// queues a command for the next tick like a player action, and only
    /// while <see cref="CommandsOpen"/> (issue #509).
    ///
    /// Every entry has a budget (<see cref="LuaBudget"/>, issues #510 and
    /// #511): instructions, which pcall and coroutines cannot get around,
    /// the work and strings of the built-ins (string.rep, format, find,
    /// match, gmatch, gsub, table.concat, <see cref="LuaSafeLibrary"/>), and
    /// a wall-clock watchdog; and, when <see cref="Allowance"/> is set, what
    /// is left of its owner's allowance for the tick or frame (#512).
    /// Strings built with <c>..</c> are bounded (<see cref="LuaConcatGuard"/>),
    /// and what the state holds is estimated every
    /// <see cref="MemoryCheckEvery"/> entries (<see cref="LuaMemory"/>):
    /// past <see cref="MemoryCap"/> the entry fails with
    /// <see cref="LuaStop.Memory"/>, and its owner rebuilds the state
    /// (<see cref="Rebuild"/>).
    ///
    /// Main thread only. Never call it from jobs or per-agent loops.
    /// </summary>
    public sealed class LuaSandbox : IDisposable
    {
        /// <summary>Instructions one entry into a script may run before it is stopped.</summary>
        public const int DefaultInstructionBudget = LuaBudget.DefaultInstructionBudget;

        /// <summary>The state is measured after every this many entries, after reading a file, and after any entry of <see cref="MemoryCheckAfter"/> instructions or more.</summary>
        public const int MemoryCheckEvery = 16;

        /// <summary>An entry this long is measured after it, whatever the count: it may have grown the state by a few MB.</summary>
        public const long MemoryCheckAfter = 250_000;

        LuaState m_State;
        int m_EntriesSinceCheck;

        /// <summary>What the state may hold, estimated (<see cref="LuaMemory"/>).</summary>
        public long MemoryCap { get; set; } = LuaMemory.DefaultCap;

        /// <summary>
        /// Charges work done for the script (a query's scan, #587) to the
        /// running entry's instructions; past them the entry is stopped as
        /// for its own instructions. Nothing outside an entry.
        /// </summary>
        public void ChargeInstructions(long instructions) => m_Budget.Charge(instructions);

        /// <summary>What the state holds now, estimated in bytes (<see cref="LuaMemory.Estimate"/>).</summary>
        public long EstimateMemory() => LuaMemory.Estimate(m_State);
        readonly LuaBudget m_Budget = new LuaBudget();
        readonly uint m_StreamId;
        Unity.Mathematics.Random m_Random;
        SimClock m_Clock;
        bool m_CommandRefused;

        /// <summary>Who owns the scripts, for messages and the random stream.</summary>
        public string Owner { get; }

        public int InstructionBudget
        {
            get => m_Budget.InstructionBudget;
            set => m_Budget.InstructionBudget = value;
        }

        /// <summary>Real time one entry may take, in milliseconds (0: no watchdog). A last resort: it differs between machines.</summary>
        public int WallClockMs
        {
            get => m_Budget.WallClockMs;
            set => m_Budget.WallClockMs = value;
        }

        /// <summary>Instructions the last entry used (in steps of the hook interval, plus the built-ins' work).</summary>
        public long LastInstructionsUsed => m_Budget.LastUsed;

        /// <summary>Entries (runs and calls) that finished without an error or a stop.</summary>
        public long CompletedEntries { get; private set; }

        /// <summary>The tick of the last <see cref="Enter"/>.</summary>
        public ulong Tick => m_Clock.Tick;

        /// <summary>
        /// What its owner may still run this tick or frame, over all entries
        /// (a plugin's, issue #512); null for no limit beyond each entry's
        /// own budget. An entry gets at most what is left, and when nothing
        /// is left it is not run (<see cref="LuaStop.Allowance"/>).
        /// </summary>
        public LuaAllowance Allowance { get; set; }

        /// <summary>
        /// False while game.command is refused (issue #509): a content file
        /// being read, a ruleset or scenario outside its calendar hooks, a
        /// ruleset's tax or seat functions. A refused call is a Lua error,
        /// and <see cref="RunWithoutCommands"/> fails the chunk even when the
        /// script caught it. True by default; the loaders close it.
        /// </summary>
        public bool CommandsOpen { get; set; } = true;

        /// <summary>Opens game.command until the handle is disposed (a ruleset's or scenario's calendar hooks).</summary>
        public IDisposable OpenCommands()
        {
            bool previous = CommandsOpen;
            CommandsOpen = true;
            return new Restore(() => CommandsOpen = previous);
        }

        sealed class Restore : IDisposable
        {
            Action m_Undo;

            public Restore(Action undo) => m_Undo = undo;

            public void Dispose()
            {
                m_Undo?.Invoke();
                m_Undo = null;
            }
        }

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
            m_State = NewState();
        }

        /// <summary>
        /// Throws the state away for a fresh one with nothing loaded (#511):
        /// what a script grew past <see cref="MemoryCap"/> is let go. Every
        /// function read from the old state stops working; its owner stops
        /// calling them (a plugin turns itself off).
        /// </summary>
        public void Rebuild()
        {
            LuaState old = m_State;
            m_State = NewState();
            m_EntriesSinceCheck = 0;
            old.Dispose();
        }

        LuaState NewState()
        {
            LuaState state = LuaState.Create();
            state.OpenBasicLibrary();
            state.OpenStringLibrary();
            state.OpenTableLibrary();
            state.OpenMathLibrary();
            state.OpenBitwiseLibrary();
            state.OpenCoroutineLibrary();

            LuaTable env = state.Environment;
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
            // Budgeted string.rep, format, find, match, gmatch, gsub and table.concat, and sortedpairs (#511, #513).
            LuaSafeLibrary.Install(env, m_Budget);
            if (stringLib != null)
            {
                // A probe after every '..' (#511); chunks are compiled with it in Run.
                LuaConcatGuard.Install(state, stringLib, m_Budget);
            }

            m_Budget.Attach(state);
            return state;
        }

        /// <summary>
        /// Measures the state after an entry when it is due (#511): every
        /// <see cref="MemoryCheckEvery"/> entries, after a file, after a
        /// long entry. Throws <see cref="ScriptException"/> with
        /// <see cref="LuaStop.Memory"/> when it holds more than <see cref="MemoryCap"/>.
        /// </summary>
        void CheckMemory(string what, bool due)
        {
            if (!due && ++m_EntriesSinceCheck < MemoryCheckEvery && m_Budget.LastUsed < MemoryCheckAfter)
            {
                return;
            }

            m_EntriesSinceCheck = 0;
            long held = LuaMemory.Estimate(m_State, MemoryCap);
            if (held > MemoryCap)
            {
                throw new ScriptException($"{Owner}: after {what}, its Lua state holds more than {MemoryCap / (1 << 20)} MB and must be rebuilt", LuaStop.Memory);
            }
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
            // Compiled with a probe after each '..' (#511); a file is always measured after (#511).
            return Guard(chunkName, ct => LuaConcatGuard.DoStringAsync(m_State, source, chunkName, ct), file: true);
        }

        /// <summary>
        /// Runs a chunk with game.command refused (issue #509): reading a
        /// content file, a ruleset or a scenario, which also happens at every
        /// load, so a command there would act without a vote, again and again.
        /// Throws <see cref="ScriptException"/> when the chunk called it, even
        /// if it caught the error.
        /// </summary>
        public LuaValue[] RunWithoutCommands(string source, string chunkName)
        {
            bool open = CommandsOpen;
            CommandsOpen = false;
            m_CommandRefused = false;
            LuaValue[] returned;
            try
            {
                returned = Run(source, chunkName);
            }
            catch (ScriptException) when (m_CommandRefused)
            {
                throw Refused(chunkName);
            }
            finally
            {
                CommandsOpen = open;
            }

            if (m_CommandRefused)
            {
                throw Refused(chunkName);
            }

            return returned;
        }

        ScriptException Refused(string chunkName) =>
            new ScriptException($"{Owner}: {chunkName} may not call game.command while it is read (it is read at every start and load); change the world from a calendar hook");

        /// <summary>Calls a Lua function with arguments.</summary>
        public LuaValue[] Call(LuaValue function, string what, params LuaValue[] args)
        {
            return Guard(what, ct => m_State.CallAsync(function, args, ct));
        }

        LuaValue[] Guard(string what, Func<CancellationToken, ValueTask<LuaValue[]>> body, bool file = false)
        {
            LuaAllowance allowance = Allowance;
            if (m_Budget.Running)
            {
                return m_Budget.Run(Owner, what, body);
            }

            if (allowance == null)
            {
                LuaValue[] result = m_Budget.Run(Owner, what, body);
                CheckMemory(what, file);
                CompletedEntries++;
                return result;
            }

            long left = allowance.Left;
            if (left <= LuaBudget.EntryCost)
            {
                throw new ScriptException($"{Owner}: {what} was not run: it had used its {allowance.PerPeriod} instructions for this {allowance.PeriodName}", LuaStop.Allowance);
            }

            try
            {
                LuaValue[] result = m_Budget.Run(Owner, what, body, left);
                CheckMemory(what, file);
                CompletedEntries++;
                return result;
            }
            finally
            {
                allowance.Spend(m_Budget.LastUsed);
            }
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
                if (!CommandsOpen)
                {
                    // Reading a file, or a ruleset outside its calendar hooks (#509).
                    m_CommandRefused = true;
                    throw new LuaRuntimeException(context.State, "game.command is not allowed here (only in calendar hooks and, for plugins, event handlers, tools and buttons)", 1);
                }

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
