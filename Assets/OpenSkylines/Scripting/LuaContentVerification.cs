using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Simulation;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The Lua half of verified compatibility (#409, <see cref="ModVerification"/>):
    /// reads a package's rulesets, scenarios, governance hierarchies and
    /// policies the way a game start does, each in its own sandbox with
    /// game.command refused (the loaders keep it closed, #509), with the
    /// packages it depends on, and reports what fails to load. Nothing is
    /// kept: the rulesets and scenarios read are disposed and the loaded
    /// hierarchies are put back as they were (<see cref="GovernanceCatalog.Isolate"/>).
    /// </summary>
    public static class LuaContentVerification
    {
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Install() => ModVerification.Register("Lua content", Check);

        public static IEnumerable<string> Check(ModPackage package, IReadOnlyCollection<ModPackage> installed, List<string> log)
        {
            ModManifest m = package.Manifest;
            int files = m.Rulesets.Count + m.Scenarios.Count + m.Governance.Count + m.Policies.Count;
            if (files == 0) return Array.Empty<string>();

            // With what it needs, as a game would load it; alone when that does not resolve (the manifest check says why).
            IReadOnlyList<ModPackage> loadOrder = new[] { package };
            if (installed != null)
            {
                ModResolution resolution = ModResolver.Resolve(installed, new[] { ModRequest.Exactly(package.Id, package.Version) });
                if (resolution.Success) loadOrder = resolution.LoadOrder;
            }

            var errors = new List<string>();
            SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
            using (GovernanceCatalog.Isolate())
            {
                List<Ruleset> rulesets = Ruleset.LoadAll(loadOrder, clock, errors);
                rulesets.ForEach(r => r.Dispose());
                List<Scenario> scenarios = Scenario.LoadAll(loadOrder, clock, errors);
                scenarios.ForEach(s => s.Dispose());
                PolicyContent.Load(loadOrder, errors);
            }

            // Only what this package's own files say; its dependencies are checked on their own.
            List<string> ids = loadOrder.Select(p => p.Id).ToList();
            List<string> own = errors.Where(e => ModRuntimeErrors.Attribute(e, ids) == package.Id || ModRuntimeErrors.Attribute(e, ids) == null).Distinct().ToList();
            log.Add($"Lua: {m.Rulesets.Count} rulesets, {m.Scenarios.Count} scenarios, {m.Governance.Count} governance and {m.Policies.Count} policy files read in a sandbox, game.command refused");
            return own;
        }
    }
}
