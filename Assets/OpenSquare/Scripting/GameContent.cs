using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Modding;
using OpenSquare.Simulation;
using UnityEngine;

namespace OpenSquare.Scripting
{
    /// <summary>
    /// Finds packages, resolves the set for a game and puts its ruleset in
    /// force. A game nobody chose packages for (the one at boot) uses the
    /// core packages and those switched on (latest compatible versions) and
    /// the default ruleset.
    /// </summary>
    public static class GameContent
    {
        /// <summary>The packages of the running game, in load order.</summary>
        public static ModResolution Loaded { get; private set; }

        /// <summary>Assets of the loaded packages that could not be read, with the reason.</summary>
        public static List<string> AssetErrors { get; } = new List<string>();

        /// <summary>
        /// Every package in the base and user folders, except those whose
        /// signature is broken (changed after signing, #361), which are
        /// reported in <paramref name="errors"/> instead.
        /// </summary>
        public static List<ModPackage> FindInstalled(List<string> errors)
        {
            var all = ModPackage.OpenFolder(ModPaths.BasePackagesFolder, errors);
            all.AddRange(ModPackage.OpenFolder(ModPaths.UserModsFolder, errors));
            List<ModPackage> valid = ModSigning.DropInvalid(all, ModTrust.Current, errors);
            PackageLanguages.SeeInstalled(valid); // their text is translated before they are part of a game (#821)
            return valid;
        }

        /// <summary>
        /// Resolves <paramref name="requests"/> (or, when null, the core
        /// packages and those switched on in <see cref="Core.Setup.GameSetup.Current"/>),
        /// loads their rulesets and activates the scenario's, the player's or
        /// the default one. Returns false and fills <paramref name="errors"/>
        /// when the set cannot be loaded, or while content is being installed
        /// or updated from git (#517).
        /// </summary>
        public static bool StartGame(IEnumerable<ModRequest> requests, string scenarioRulesetId, string playerRulesetId, List<string> errors)
        {
            if (GitInstaller.AnyJobRunning)
            {
                errors.Add(Core.Localization.Translations.T("Content is being installed or updated from git; start the game when it is done."));
                return false;
            }

            return StartGameNow(requests, scenarioRulesetId, playerRulesetId, errors);
        }

        static bool StartGameNow(IEnumerable<ModRequest> requests, string scenarioRulesetId, string playerRulesetId, List<string> errors)
        {
            Scenarios.Clear();
            List<ModPackage> installed = FindInstalled(errors);
            requests ??= ModRequest.Enabled(installed, Core.Setup.GameSetup.Current.EnabledMods);
            ModResolution resolution = ModResolver.Resolve(installed, requests);
            if (!resolution.Success)
            {
                errors.AddRange(resolution.Errors);
                return false;
            }

            return StartResolved(resolution, scenarioRulesetId, playerRulesetId, errors);
        }

        /// <summary>
        /// Puts an already resolved set in force, as a game start does: its
        /// rulesets, assets, presets, catalogues, policies and plugins. For
        /// <see cref="PackageSimulationCheck"/> (#409), which checks a package
        /// that need not be installed; games go through <see cref="StartGame"/>.
        /// </summary>
        /// <param name="loadCSharp">False leaves trusted C# plugins out (the package check).</param>
        public static bool StartResolved(ModResolution resolution, string scenarioRulesetId, string playerRulesetId, List<string> errors, bool loadCSharp = true)
        {
            // This game's content errors, attributed to their packages for the Content page (#406).
            ModRuntimeErrors.Clear();
            List<string> loadedIds = resolution.LoadOrder.Select(p => p.Id).ToList();
            int firstLoadError = errors.Count;

            // Rulesets read the clock only for seeded random numbers while loading.
            SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
            List<Ruleset> rulesets = Ruleset.LoadAll(resolution.LoadOrder, clock, errors);
            Ruleset chosen;
            bool imposed;
            try
            {
                chosen = Rules.Choose(rulesets, scenarioRulesetId, playerRulesetId, out imposed);
            }
            catch (ScriptException e)
            {
                errors.Add(e.Message);
                ModRuntimeErrors.RecordAll("rules", errors.Skip(firstLoadError), loadedIds);
                rulesets.ForEach(r => r.Dispose());
                return false;
            }

            rulesets.Where(r => r != chosen).ToList().ForEach(r => r.Dispose());
            Rules.Activate(chosen, imposed);
            Loaded = resolution;
            PackageLanguages.Use(resolution.LoadOrder);

            // Buildings, props and vehicles from every package. A broken asset is left out, not the game.
            AssetErrors.Clear();
            Core.Assets.AssetCatalog.Use(Core.Assets.AssetCatalog.Build(resolution.LoadOrder, AssetErrors));
            // A fresh set of date rules for this game: the last game's go, the packages' [asset_dates] come in.
            Core.Assets.AssetDateOverrides.BeginGame(resolution.LoadOrder, AssetErrors);
            foreach (string e in AssetErrors) Debug.LogWarning("OpenSquare: " + e);

            // Road and railway presets from every package (core.roads has the base game's), after the
            // ruleset so railway presets are checked against its rules. A broken preset is left out and reported.
            var presetErrors = new List<string>();
            Core.Roads.Lanes.RoadPresetLoader.Load(resolution.LoadOrder, presetErrors);
            foreach (string e in presetErrors) Debug.LogWarning("OpenSquare: " + e);

            // Transport types and tunnel profiles from every package (issue #79; core.transport has the base
            // game's, always loaded first). A broken file or type is left out and reported.
            var transportErrors = new List<string>();
            Core.Transport.TransportContent.Current = Core.Transport.TransportContent.Load(resolution.LoadOrder, transportErrors);
            foreach (string e in transportErrors) Debug.LogWarning("OpenSquare: " + e);

            // City names by country (issue #626, docs/MAPS.md "City names"). A broken file is left out and reported.
            var nameErrors = new List<string>();
            Core.Naming.CityNameCatalog.Current = Core.Naming.CityNameCatalog.Load(resolution.LoadOrder, nameErrors);
            // Street names by country (issue #627, docs/MAPS.md "Street names"), the same way.
            Core.Naming.StreetNameCatalog.Current = Core.Naming.StreetNameCatalog.Load(resolution.LoadOrder, nameErrors);
            foreach (string e in nameErrors) Debug.LogWarning("OpenSquare: " + e);

            // Achievements from every package (docs/ACHIEVEMENTS.md). A broken file is left out and reported.
            var achievementErrors = new List<string>();
            Core.Achievements.AchievementCatalog.Current = Core.Achievements.AchievementCatalog.Build(resolution.LoadOrder, achievementErrors);
            foreach (string e in achievementErrors) Debug.LogWarning("OpenSquare: " + e);

            // Goods and industries from every package, and the economy's rules from the ruleset.
            int before = errors.Count;
            GoodsCatalog catalog = EconomyContent.LoadCatalog(resolution.LoadOrder, clock, errors);
            List<FiscalProfile> profiles = EconomyContent.LoadFiscalProfiles(resolution.LoadOrder, clock, errors);
            EconomySession.Reset();
            EconomySession.Prepare(errors.Count == before ? catalog : null,
                new RulesetFiscalRules(chosen, FiscalProfile.For(profiles, chosen.FullId), clock));
            EconomyContent.RegisterStats();

            // Public service types from every package (docs/design/SERVICES.md). A broken file is left out and reported.
            var serviceErrors = new List<string>();
            Core.Services.ServiceRegistry.Current = ServiceContent.LoadRegistry(resolution.LoadOrder, clock, serviceErrors);
            foreach (string e in serviceErrors) Debug.LogWarning("OpenSquare: " + e);

            // Utility line and facility types from every package (issue #78; core.utilities has the base game's).
            // A broken file is left out and reported; with none at all the built-in table stays.
            var utilityErrors = new List<string>();
            Core.Utilities.UtilityCatalog.Use(UtilityContent.Load(resolution.LoadOrder, clock, utilityErrors));
            foreach (string e in utilityErrors) Debug.LogWarning("OpenSquare: " + e);

            // Policies, built in and from every package (docs/POLITICS.md "Policies"); none in force until enacted
            // or read from the save. A broken file is left out and reported.
            var policyErrors = new List<string>();
            Core.Politics.Policies.PolicySession.BeginGame(PolicyContent.Load(resolution.LoadOrder, policyErrors));
            foreach (string e in policyErrors) Debug.LogWarning("OpenSquare: " + e);

            // General Lua plugins, in load order. A broken plugin is left out and reported, not the game.
            Plugins.Load(resolution.LoadOrder, clock);
            foreach (string e in Plugins.Errors) Debug.LogWarning("OpenSquare: " + e);

            // Trusted C# plugins (#368): only code signed by a key the player trusts, and allowed by them.
            // Anything else is reported on the Content page, never loaded quietly.
            if (loadCSharp)
            {
                TrustedPlugins.Load(resolution.LoadOrder);
                foreach (string e in TrustedPlugins.Errors) Debug.LogWarning("OpenSquare: " + e);
            }
            else
            {
                TrustedPlugins.Clear(); // the package check (#409) never runs C#: its references are checked from metadata
            }

            ModRuntimeErrors.RecordAll("rules", errors.Skip(firstLoadError), loadedIds); // rulesets, goods, fiscal profiles
            ModRuntimeErrors.RecordAll("assets", AssetErrors, loadedIds);
            ModRuntimeErrors.RecordAll("road presets", presetErrors, loadedIds);
            ModRuntimeErrors.RecordAll("transport types", transportErrors, loadedIds);
            ModRuntimeErrors.RecordAll("city names", nameErrors, loadedIds);
            ModRuntimeErrors.RecordAll("achievements", achievementErrors, loadedIds);
            ModRuntimeErrors.RecordAll("services", serviceErrors, loadedIds);
            ModRuntimeErrors.RecordAll("utilities", utilityErrors, loadedIds);
            ModRuntimeErrors.RecordAll("policies", policyErrors, loadedIds);
            ModRuntimeErrors.RecordAll("plugins", Plugins.Errors, loadedIds);
            ModRuntimeErrors.RecordAll("plugins", TrustedPlugins.Errors, loadedIds);

            // Assets an achievement unlocks stay out of the pickers, growth and purchases until the
            // game has it (docs/ACHIEVEMENTS.md "Unlocks"). Last, after anything that resets the date
            // rules for the new game, and after them in deciding order: a date override speaks first.
            Core.Assets.AssetAvailability.AddRule(Core.Achievements.AchievementAssetRule.Instance);
            Core.Assets.AssetAvailability.RulesChanged();
            return true;
        }

        /// <summary>
        /// Starts a scenario: resolves the packages, finds the scenario
        /// (<c>package/id</c>), imposes its ruleset and queues the command that
        /// locks its features. Returns false and fills <paramref name="errors"/>
        /// when it cannot. The UI also applies <see cref="Scenario.StartCalendarMs"/>
        /// to the game setup.
        /// </summary>
        public static bool StartScenario(IEnumerable<ModRequest> requests, string scenarioId, List<string> errors)
        {
            if (GitInstaller.AnyJobRunning)
            {
                errors.Add(Core.Localization.Translations.T("Content is being installed or updated from git; start the game when it is done."));
                return false;
            }

            List<ModPackage> installed = FindInstalled(errors);
            requests ??= ModRequest.Enabled(installed, Core.Setup.GameSetup.Current.EnabledMods);
            ModResolution resolution = ModResolver.Resolve(installed, requests);
            if (!resolution.Success)
            {
                errors.AddRange(resolution.Errors);
                return false;
            }

            SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
            List<Scenario> scenarios = Scenario.LoadAll(resolution.LoadOrder, clock, errors);
            Scenario chosen = scenarios.FirstOrDefault(s => s.FullId == scenarioId);
            scenarios.Where(s => s != chosen).ToList().ForEach(s => s.Dispose());
            if (chosen == null)
            {
                errors.Add($"scenario '{scenarioId}' is not loaded (loaded: {(scenarios.Count == 0 ? "none" : string.Join(", ", scenarios.Select(s => s.FullId)))})");
                return false;
            }

            if (!StartGame(resolution.LoadOrder.Select(p => new ModRequest(p.Id)), chosen.RulesetId, null, errors))
            {
                chosen.Dispose();
                return false;
            }

            Scenarios.Activate(chosen);
            // The scenario's asset_dates, in force from the first day (saved with the game from then on).
            Core.Assets.AssetDateOverrides.Game.Set(Core.Assets.AssetDateSource.Scenario, chosen.FullId, chosen.AssetDates);
            OpenSquare.Commands.CommandQueue.EnqueueFromRules(chosen.BeginCommand());
            return true;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void StartDefaultGame()
        {
            if (Rules.Current != null)
            {
                return;
            }

            // Only the core packages and those switched on (#514): a package just installed from git or a
            // repository, still off, does not run. Not held back by a git job (the main menu may start its
            // update at the same moment): the game must have rules from the first frame. Signed folder
            // packages are read into memory by their signature check, so an update cannot change them under it.
            var errors = new List<string>();
            if (StartGameNow(null, null, null, errors))
            {
                Core.Setup.GameSetup.Current.Achievements = GameAchievements.ForNewGame(false);
                Debug.Log($"OpenSquare: packages {string.Join(", ", Loaded.LoadOrder)}; rules {Rules.Current.FullId}");
            }

            foreach (string e in errors)
            {
                Debug.LogWarning("OpenSquare: " + e);
            }
        }
    }
}
