using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Which ruleset governs the current game. A scenario can impose one (the
    /// player cannot change it); otherwise the player picks one when starting
    /// a game; otherwise the game's default applies.
    /// </summary>
    public static class Rules
    {
        /// <summary>The ruleset the base game ships, in package core.rules.</summary>
        public const string DefaultRulesetId = "core.rules/default";

        /// <summary>The ruleset in force, or null before a game starts.</summary>
        public static Ruleset Current { get; private set; }

        /// <summary>True when a scenario imposed the ruleset, so the UI must not offer to change it.</summary>
        public static bool ImposedByScenario { get; private set; }

        /// <summary>
        /// Picks the ruleset to play with. A scenario's choice wins over the
        /// player's; a ruleset that is not loaded is an error, never a silent
        /// fallback, because the rules change the game.
        /// </summary>
        public static Ruleset Choose(IReadOnlyList<Ruleset> available, string scenarioRulesetId, string playerRulesetId, out bool imposed)
        {
            imposed = !string.IsNullOrEmpty(scenarioRulesetId);
            string wanted = imposed ? scenarioRulesetId : string.IsNullOrEmpty(playerRulesetId) ? DefaultRulesetId : playerRulesetId;
            Ruleset found = available.FirstOrDefault(r => r.FullId == wanted);
            if (found == null)
            {
                string have = available.Count == 0 ? "none" : string.Join(", ", available.Select(r => r.FullId));
                throw new ScriptException($"ruleset '{wanted}' is not loaded (loaded: {have})");
            }

            return found;
        }

        /// <summary>Makes a ruleset the one in force. Disposes the previous one.</summary>
        public static void Activate(Ruleset ruleset, bool imposedByScenario)
        {
            if (Current != null && Current != ruleset)
            {
                Current.Dispose();
            }

            Current = ruleset;
            ImposedByScenario = imposedByScenario;
        }

        public static void Clear()
        {
            Current?.Dispose();
            Current = null;
            ImposedByScenario = false;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Clear();
    }

    /// <summary>
    /// Runs the ruleset's calendar hooks (on_new_day, on_new_month) on the main
    /// thread, at a fixed point in the tick: after player commands, before the
    /// clock advances. Commands a hook issues apply at the start of the next
    /// tick, like a player's.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class RulesetHookSystem : SystemBase
    {
        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            Ruleset rules = Rules.Current;
            if (rules == null)
            {
                return;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            try
            {
                rules.RunCalendarHooks(clock);
            }
            catch (ScriptException e)
            {
                // A broken hook must not stop the city; report it and carry on.
                UnityEngine.Debug.LogError(e.Message);
            }
        }
    }
}
