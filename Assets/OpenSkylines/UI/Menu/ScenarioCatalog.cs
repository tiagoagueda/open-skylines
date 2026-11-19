using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;
using OpenSkylines.Simulation;

namespace OpenSkylines.UI
{
    /// <summary>What the menus show about a scenario, read once from its package.</summary>
    public sealed class ScenarioInfo
    {
        /// <summary>"package/id", what <see cref="GameContent.StartScenario"/> takes.</summary>
        public string FullId;
        public string Name;
        public string Description;
        public string RulesetId;
        public long? StartCalendarMs;
        public long? StartMoneyCents;
        public List<(string Text, bool Optional)> Objectives = new List<(string, bool)>();
        public int LockedFeatures;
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
                        Objectives = s.Objectives.Select(o => (o.Text, o.Optional)).ToList(),
                        LockedFeatures = s.LockedFeatures.Count,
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
    }
}
