using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Politics.Policies;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>Who scripts in a sandbox speak for.</summary>
    public enum ScriptCaller : byte
    {
        /// <summary>A ruleset or scenario: the rules themselves, never refused by an office, no vote.</summary>
        Rules,

        /// <summary>A plugin: only what it declared, acting for a player whose offices must allow it (docs/PLUGINS.md).</summary>
        Plugin,
    }

    /// <summary>Who may issue a script command.</summary>
    public enum ScriptCommandUse : byte
    {
        /// <summary>Rulesets, scenarios and plugins.</summary>
        Everyone,

        /// <summary>Only rulesets and scenarios (unlocking a feature is the rules' to do).</summary>
        RulesOnly,
    }

    /// <summary>
    /// What a script command or query needs from the running world that the
    /// boundary cannot know alone: the permissions a command needs where it
    /// acts, and the districts it acts in. The system that enters plugins
    /// binds it to the simulation world first (<see cref="Bind"/>); unbound
    /// (tests, menus), commands whose permission depends on the world are
    /// refused and every command counts as city-wide. Main thread.
    /// </summary>
    public static class ScriptWorld
    {
        static readonly IReadOnlyList<int> s_CityWide = new[] { GovernedPlace.CityWide };

        static Func<ISimCommand, IReadOnlyList<string>> s_Permissions = Unbound;
        static Func<ISimCommand, IReadOnlyList<int>> s_Places = _ => s_CityWide;

        /// <summary>Every permission <paramref name="command"/> needs now. Throws <see cref="ArgumentException"/> when that needs a world and none is bound.</summary>
        public static IReadOnlyList<string> PermissionsOf(ISimCommand command) => s_Permissions(command);

        /// <summary>The districts <paramref name="command"/> acts in (<see cref="CommandPermissions.PlacesOf"/>), or city-wide.</summary>
        public static IReadOnlyList<int> PlacesOf(ISimCommand command) => s_Places(command);

        static EntityManager s_World;
        static bool s_Bound;

        /// <summary>
        /// The simulation world the place queries read (#587,
        /// <see cref="PluginPlaceQueries"/>); false when none is bound (tests, menus).
        /// </summary>
        public static bool TryWorld(out EntityManager em)
        {
            if (s_Bound && s_World.World != null && s_World.World.IsCreated)
            {
                em = s_World;
                return true;
            }

            // A panel or tool, outside the tick: the game's own world.
            World world = World.DefaultGameObjectInjectionWorld;
            em = world != null && world.IsCreated ? world.EntityManager : default;
            return world != null && world.IsCreated;
        }

        /// <summary>Answers from <paramref name="em"/> until the next <see cref="Bind"/> or <see cref="Reset"/>.</summary>
        public static void Bind(EntityManager em)
        {
            s_Permissions = c => CommandPermissions.AllFor(c, em).ToList();
            s_Places = c => CommandPermissions.PlacesOf(c, em);
            s_World = em;
            s_Bound = true;
        }

        public static void Reset()
        {
            s_Permissions = Unbound;
            s_Places = _ => s_CityWide;
            s_World = default;
            s_Bound = false;
        }

        static IReadOnlyList<string> Unbound(ISimCommand command)
        {
            if (command is IWorldGovernedCommand || command is IMultiGovernedCommand)
            {
                throw new ArgumentException("this command's permission depends on the world, and no game is running");
            }

            string p = CommandPermissions.For(command);
            return p == null ? Array.Empty<string>() : new[] { p };
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>A plugin's side of the plugin API (#365): the level it needs and what it declares it may do.</summary>
    public sealed partial class Plugin
    {
        /// <summary>The API level the plugin needs (<c>api_level</c>, default 1).</summary>
        public int ApiLevel { get; private set; } = 1;

        /// <summary>The permissions it declared (<c>permissions</c>): the most its commands may need.</summary>
        public PluginGrants Grants => Sandbox.Grants;

        void ReadApi(LuaTableReader reader)
        {
            long level = reader.Integer("api_level", 1, 1, int.MaxValue);
            if (level > PluginApi.Level)
            {
                throw reader.Error($"needs plugin API level {level}; this game has level {PluginApi.Level} of API {PluginApi.Version}");
            }

            ApiLevel = (int)level;
            try
            {
                Sandbox.Grants = PluginGrants.Parse(reader.Strings("permissions"));
            }
            catch (ArgumentException e)
            {
                throw reader.Error(e.Message);
            }
        }
    }

    /// <summary>One call of <c>game.query</c>: the sandbox asking and its arguments.</summary>
    public readonly struct ScriptQuery
    {
        public readonly LuaSandbox Sandbox;
        public readonly ScriptArgs Args;

        public ScriptQuery(LuaSandbox sandbox, ScriptArgs args)
        {
            Sandbox = sandbox;
            Args = args;
        }
    }

    /// <summary>
    /// The read-only queries scripts make with <c>game.query(name, args)</c>,
    /// by name (docs/PLUGINS.md lists them). Each returns plain data
    /// (<see cref="LuaData.ToLua"/>: dictionaries, lists, strings, numbers,
    /// booleans), read only from simulation state, so the same tick gives the
    /// same answer on every machine. A query never changes anything. Mods'
    /// C# may register more under their own prefix (<c>"someone.traffic"</c>).
    /// </summary>
    public static class ScriptQueries
    {
        static readonly Dictionary<string, Func<ScriptQuery, object>> s_Queries =
            new Dictionary<string, Func<ScriptQuery, object>>(StringComparer.Ordinal);

        static ScriptQueries()
        {
            Register("api", _ => PluginQueries.Api());
            Register("commands", q => ScriptCommands.NamesFor(q.Sandbox.Caller).Cast<object>().ToList());
            Register("queries", _ => Names.Cast<object>().ToList());
            Register("stats", _ => RuleStats.Names.Select(n => (object)new Dictionary<string, object>
            {
                ["name"] = n,
                ["unit"] = UnitWord(RuleStats.UnitOf(n)),
                ["meaning"] = RuleStats.Known.TryGetValue(n, out var k) ? k.meaning : string.Empty,
                ["provided"] = RuleStats.Has(n),
            }).ToList());
            Register("ruleset", _ => Rules.Current == null ? null : new Dictionary<string, object>
            {
                ["id"] = Rules.Current.FullId,
                ["name"] = Rules.Current.Name,
            });
            Register("taxes", _ => PluginQueries.Taxes(EconomySession.Current?.Budget));
            Register("fees", _ => PluginQueries.Fees(EconomySession.Current?.Budget));
            Register("loans", _ => PluginQueries.Loans(EconomySession.Current?.Budget));
            Register("policies", _ => PluginQueries.Policies(PolicySession.Book));
            Register("actor", q => PluginQueries.Actor(GovernanceSession.GovernmentOf(q.Sandbox.Actor), q.Sandbox.Actor));
            Register("permissions", q => q.Sandbox.Actor == GovernanceActors.Rules
                ? Permissions.Builtin.Cast<object>().ToList()
                : PluginQueries.PermissionsOf(GovernanceSession.GovernmentOf(q.Sandbox.Actor), q.Sandbox.Actor));
            Register("declared", q => (q.Sandbox.Grants ?? PluginGrants.None).Declared.Cast<object>().ToList());
            Register("may", q => MayAct(q.Sandbox, q.Args.String("permission")));
            // Level 2 (#587): places and lists, charged to the asking script's budget.
            PluginPlaceQueries.RegisterAll(Register);
            foreach (string name in s_Queries.Keys) s_BuiltIn.Add(name);
        }

        static readonly HashSet<string> s_BuiltIn = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>True for the game's own queries, which nothing may replace or remove.</summary>
        public static bool IsBuiltIn(string name) => name != null && s_BuiltIn.Contains(name);

        /// <summary>
        /// Removes a query a C# plugin added (#587; <see cref="TrustedPlugins"/>
        /// does it when the plugin unloads). False for an unknown name or
        /// one of the game's own.
        /// </summary>
        public static bool Unregister(string name) => name != null && !IsBuiltIn(name) && s_Queries.Remove(name);

        static string UnitWord(StatUnit unit)
        {
            switch (unit)
            {
                case StatUnit.MoneyCents: return "money";
                case StatUnit.ShareBp: return "share";
                case StatUnit.Raw: return "raw";
                default: return "count";
            }
        }

        /// <summary>True when the sandbox may act on <paramref name="permission"/> city-wide now: declared (plugins) and allowed by its actor's offices.</summary>
        public static bool MayAct(LuaSandbox sandbox, string permission)
        {
            if (sandbox.Grants != null && !sandbox.Grants.Covers(permission))
            {
                return false;
            }

            return sandbox.Actor == GovernanceActors.Rules || PluginQueries.May(GovernanceSession.GovernmentOf(sandbox.Actor), sandbox.Actor, permission);
        }

        public static IEnumerable<string> Names => s_Queries.Keys.OrderBy(n => n, StringComparer.Ordinal);

        public static bool IsKnown(string name) => name != null && s_Queries.ContainsKey(name);

        /// <summary>Adds a query. Names are snake_case nouns (<c>"taxes"</c>); a mod's start with its prefix. Never replace one of the game's.</summary>
        public static void Register(string name, Func<ScriptQuery, object> read)
        {
            if (string.IsNullOrEmpty(name) || read == null)
            {
                throw new ArgumentException("a script query needs a name and a reader");
            }

            if (IsBuiltIn(name))
            {
                throw new ArgumentException($"'{name}' is one of the game's own queries; register a mod's under its own prefix");
            }

            s_Queries[name] = read;
        }

        /// <summary>Runs a query; false with a message for an unknown name or bad arguments.</summary>
        public static bool TryRead(string name, ScriptQuery query, out LuaValue result, out string error)
        {
            result = LuaValue.Nil;
            error = null;
            if (name == null || !s_Queries.TryGetValue(name, out Func<ScriptQuery, object> read))
            {
                error = $"unknown query '{name}' (known: {string.Join(", ", Names)})";
                return false;
            }

            try
            {
                result = LuaData.ToLua(read(query));
                return true;
            }
            catch (ArgumentException e)
            {
                error = e.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// The plugin API's checks on <c>game.command</c> and <c>game.can</c>,
    /// shared by every sandbox: build the command, then (plugins) refuse one
    /// that needs a permission the plugin did not declare. Whether the
    /// actor's offices allow it is decided when it applies, like a player's
    /// (<see cref="ApplyCommandsSystem"/>); <see cref="Can"/> asks beforehand.
    /// </summary>
    public static class ScriptCommandGate
    {
        /// <summary>The command <paramref name="name"/> with <paramref name="args"/> would build, or false with why not.</summary>
        public static bool TryPrepare(LuaSandbox sandbox, string name, LuaTable args, out ISimCommand command, out string error)
        {
            if (!ScriptCommands.TryCreate(name, new ScriptArgs(args, name, sandbox.Caller), out command, out error))
            {
                return false;
            }

            if (sandbox.Grants == null)
            {
                return true;
            }

            try
            {
                string missing = sandbox.Grants.FirstUndeclared(ScriptWorld.PermissionsOf(command));
                if (missing != null)
                {
                    error = $"{name} needs the permission '{missing}', which this plugin does not declare (add it to permissions = {{ ... }})";
                    command = null;
                    return false;
                }
            }
            catch (ArgumentException e)
            {
                error = $"{name}: {e.Message}";
                command = null;
                return false;
            }

            return true;
        }

        /// <summary>
        /// True when the command would be accepted now: it builds, the
        /// plugin declared what it needs and the actor's offices allow it
        /// wherever it acts. Otherwise false and why. It may still do
        /// nothing when it applies (a vote, an empty treasury), as a player's
        /// may.
        /// </summary>
        public static bool Can(LuaSandbox sandbox, string name, LuaTable args, out string reason)
        {
            if (!TryPrepare(sandbox, name, args, out ISimCommand command, out reason))
            {
                return false;
            }

            int actor = sandbox.Actor;
            if (actor == GovernanceActors.Rules || GovernanceSession.Current == null)
            {
                return true;
            }

            try
            {
                IReadOnlyList<int> places = ScriptWorld.PlacesOf(command);
                foreach (string permission in ScriptWorld.PermissionsOf(command))
                {
                    foreach (int place in places)
                    {
                        if (!GovernanceSession.AllowsAt(actor, permission, place))
                        {
                            reason = $"{name} needs the permission '{permission}', which player {actor}'s offices do not give here";
                            return false;
                        }
                    }
                }
            }
            catch (ArgumentException e)
            {
                reason = $"{name}: {e.Message}";
                return false;
            }

            return true;
        }
    }
}
