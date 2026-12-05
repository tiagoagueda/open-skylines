using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Rules;
using OpenSquare.Scripting;
using OpenSquare.Simulation;

namespace OpenSquare.UI
{
    /// <summary>What the menus show about a scenario, read once from its package.</summary>
    public sealed class ScenarioInfo
    {
        /// <summary>"package/id", what <see cref="GameContent.StartScenario"/> takes.</summary>
        public string FullId;
        /// <summary>The package it comes from, whose translations its text uses first (#821).</summary>
        public string PackageId => FullId == null || FullId.IndexOf('/') < 0 ? FullId : FullId.Substring(0, FullId.IndexOf('/'));
        public string Name;
        public string Description;
        public string RulesetId;
        public long? StartCalendarMs;
        public long? StartMoneyCents;
        /// <summary>The calendar pace and construction speed it sets (#653), or null to keep the player's.</summary>
        public CalendarPace? Pace;
        public Core.Setup.ConstructionSpeed? ConstructionSpeed;
        public List<(string Text, bool Optional)> Objectives = new List<(string, bool)>();
        public int LockedFeatures;
        /// <summary>True when the scenario brings its own map (<c>map</c>): the new-game screen's map choice is not used.</summary>
        public bool HasMap;
        /// <summary>True when it starts from a pre-built city (<c>city</c>).</summary>
        public bool HasCity;
    }

    /// <summary>
    /// The scenarios of the installed packages (the game's own and the
    /// community ones), loaded briefly to read their name, start and
    /// objectives, then disposed. Starting one is
    /// <see cref="GameContent.StartScenario"/>'s job.
    /// </summary>
    public static class ScenarioCatalog
    {
        public static List<ScenarioInfo> List(List<string> errors = null)
        {
            errors ??= new List<string>();
            var result = new List<ScenarioInfo>();
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            try
            {
                // Every installed package, so a scenario's dependencies resolve.
                ModResolution resolution = ModResolver.Resolve(installed, installed.Select(p => p.Id).Distinct().Select(id => new ModRequest(id)));
                IEnumerable<ModPackage> packages = resolution.Success ? resolution.LoadOrder : installed;
                errors.AddRange(resolution.Errors);
                SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
                foreach (Scenario s in Scenario.LoadAll(packages, clock, errors))
                {
                    result.Add(new ScenarioInfo
                    {
                        FullId = s.FullId,
                        Name = string.IsNullOrEmpty(s.Name) ? s.Id : s.Name,
                        Description = s.Description,
                        RulesetId = s.RulesetId,
                        StartCalendarMs = s.StartCalendarMs,
                        StartMoneyCents = s.StartMoneyCents,
                        Pace = s.Pace,
                        ConstructionSpeed = s.ConstructionSpeed,
                        Objectives = s.Objectives.Select(o => (o.Text, o.Optional)).ToList(),
                        LockedFeatures = s.LockedFeatures.Count,
                        HasMap = s.MapPath != null,
                        HasCity = s.CityPath != null,
                    });
                    s.Dispose();
                }
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }

            return result.OrderBy(s => s.Name).ToList();
        }

        /// <summary>
        /// The scenario <paramref name="fullId"/> ("package/id") as the
        /// scenario editor edits it (<see cref="Scenario.ToDraft"/>), or null
        /// with the reasons in <paramref name="errors"/> when no installed
        /// package has it or it does not load.
        /// </summary>
        public static ScenarioDraft Draft(string fullId, List<string> errors)
        {
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            try
            {
                ModResolution resolution = ModResolver.Resolve(installed, installed.Select(p => p.Id).Distinct().Select(id => new ModRequest(id)));
                IEnumerable<ModPackage> packages = resolution.Success ? resolution.LoadOrder : installed;
                SimClock clock = SimClock.Create(SimClockSystem.DefaultWorldSeed, GameCalendar.DefaultStartMs);
                ScenarioDraft found = null;
                foreach (Scenario s in Scenario.LoadAll(packages, clock, errors))
                {
                    if (found == null && s.FullId == fullId)
                    {
                        found = s.ToDraft();
                    }

                    s.Dispose();
                }

                return found;
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
        }
    }
}
