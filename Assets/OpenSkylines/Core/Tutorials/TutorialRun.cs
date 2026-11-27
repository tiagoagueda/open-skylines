using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Tutorials
{
    /// <summary>
    /// The statistics tutorials add to the rule statistics
    /// (<c>game.stat</c>) their conditions read. The counts are of what the
    /// player did since the tutorial started (restarting it sets them back to
    /// zero); the others are the city as it is now.
    /// </summary>
    public static class TutorialStats
    {
        /// <summary>Roads built (each road drawn, roundabout or grid counts once).</summary>
        public const string RoadsBuilt = "roads_built";

        /// <summary>Cells given a zone (removing zoning does not count).</summary>
        public const string ZoneCellsPainted = "zone_cells_painted";

        /// <summary>Cells given a zone for homes: the ruleset's residential and mixed groups.</summary>
        public const string HomeZoneCells = "home_zone_cells";

        /// <summary>Cells given a zone for jobs: the ruleset's commercial, industrial and mixed groups.</summary>
        public const string JobZoneCells = "job_zone_cells";

        /// <summary>Electricity facilities placed: grid connections, plants, transformers.</summary>
        public const string PowerFacilities = "power_facilities";

        /// <summary>Power lines and cables built, under roads too.</summary>
        public const string PowerLines = "power_lines";

        /// <summary>Water facilities placed: sources, reservoirs, pumps.</summary>
        public const string WaterFacilities = "water_facilities";

        /// <summary>Water mains built, under roads too.</summary>
        public const string WaterMains = "water_mains";

        /// <summary>Buildings with electricity now, at the last check of the networks.</summary>
        public const string PoweredBuildings = "powered_buildings";

        /// <summary>Buildings with drinking water now, at the last check of the networks.</summary>
        public const string WateredBuildings = "watered_buildings";

        /// <summary>The counts kept by <see cref="TutorialRun.Count"/>.</summary>
        public static readonly IReadOnlyList<string> Counted = new[]
        {
            RoadsBuilt, ZoneCellsPainted, HomeZoneCells, JobZoneCells, PowerFacilities, PowerLines, WaterFacilities, WaterMains,
        };

        public static readonly IReadOnlyList<string> Names = new[]
        {
            RoadsBuilt, ZoneCellsPainted, HomeZoneCells, JobZoneCells, PowerFacilities, PowerLines, WaterFacilities, WaterMains, PoweredBuildings, WateredBuildings,
        };

        /// <summary>True when a zone of this ruleset group gives homes (residential, mixed).</summary>
        public static bool ZoneGivesHomes(string group) => group == "residential" || group == "mixed";

        /// <summary>True when a zone of this ruleset group gives jobs (commercial, industrial, mixed).</summary>
        public static bool ZoneGivesJobs(string group) => group == "commercial" || group == "industrial" || group == "mixed";
    }

    /// <summary>
    /// What a step's <c>highlight</c> entries match. An entry is a HUD id
    /// (a toolbar tool such as <c>road.straight</c>, a submenu option, a panel,
    /// or <c>overlays</c> and <c>speed</c> for those buttons); one ending in
    /// <c>*</c> matches every id it begins (<c>power.*</c>); <c>zone:group</c>
    /// matches the zoning tools of the ruleset's zones in that group
    /// (<c>zone:residential</c>), whatever the ruleset calls them.
    /// </summary>
    public static class TutorialHighlight
    {
        public const string ZoneToolPrefix = "zoning.zone.";
        public const string ZoneGroupPrefix = "zone:";

        /// <summary>
        /// True when <paramref name="pattern"/> matches the HUD id
        /// <paramref name="id"/>. <paramref name="zoneGroup"/> gives a zone
        /// id's group (null when unknown).
        /// </summary>
        public static bool Matches(string pattern, string id, Func<string, string> zoneGroup = null)
        {
            if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(id))
            {
                return false;
            }

            if (pattern == id)
            {
                return true;
            }

            if (pattern.EndsWith("*", StringComparison.Ordinal))
            {
                return id.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.Ordinal);
            }

            if (pattern.StartsWith(ZoneGroupPrefix, StringComparison.Ordinal) && id.StartsWith(ZoneToolPrefix, StringComparison.Ordinal) && zoneGroup != null)
            {
                return zoneGroup(id.Substring(ZoneToolPrefix.Length)) == pattern.Substring(ZoneGroupPrefix.Length);
            }

            return false;
        }

        /// <summary>True when any of a step's highlight entries matches <paramref name="id"/>.</summary>
        public static bool Any(TutorialStep step, string id, Func<string, string> zoneGroup = null)
        {
            if (step == null)
            {
                return false;
            }

            foreach (string pattern in step.Highlight)
            {
                if (Matches(pattern, id, zoneGroup))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// A tutorial being played: which step is showing, what the player has
    /// done since it started, and when a step is done. The UI feeds it the
    /// player's actions (<see cref="Count"/>, <see cref="ToolTurnedOn"/>) and
    /// calls <see cref="Check"/>; it never changes the simulation. Progress
    /// is reported to <see cref="Changed"/> for the player's profile.
    /// </summary>
    public sealed class TutorialRun
    {
        readonly Dictionary<string, long> m_Counts = new Dictionary<string, long>(StringComparer.Ordinal);
        bool m_ToolSeen;

        public Tutorial Tutorial { get; }

        /// <summary>The step showing, 0 based; equals the number of steps once finished.</summary>
        public int StepIndex { get; private set; }

        /// <summary>True once every step is done (or skipped one by one).</summary>
        public bool Finished => StepIndex >= Tutorial.Steps.Count;

        /// <summary>True once the player ended the tutorial early.</summary>
        public bool Abandoned { get; private set; }

        /// <summary>True while a step is showing.</summary>
        public bool Running => !Finished && !Abandoned;

        public TutorialStep Current => Running ? Tutorial.Steps[StepIndex] : null;

        /// <summary>Raised after the step changes, the tutorial finishes, restarts or is ended.</summary>
        public event Action<TutorialRun> Changed;

        public TutorialRun(Tutorial tutorial, int startStep = 0)
        {
            Tutorial = tutorial ?? throw new ArgumentNullException(nameof(tutorial));
            StepIndex = Math.Max(0, Math.Min(startStep, tutorial.Steps.Count));
        }

        /// <summary>How many of <paramref name="stat"/> the player has done since the tutorial started.</summary>
        public long CountOf(string stat) => m_Counts.TryGetValue(stat, out long n) ? n : 0;

        /// <summary>Adds to one of the counted statistics (<see cref="TutorialStats.Counted"/>).</summary>
        public void Count(string stat, long by = 1)
        {
            if (string.IsNullOrEmpty(stat) || by <= 0)
            {
                return;
            }

            m_Counts[stat] = CountOf(stat) + by;
        }

        /// <summary>Tells the run a toolbar tool is on; a step waiting for that tool notes it.</summary>
        public void ToolTurnedOn(string toolId)
        {
            if (Current?.Tool != null && Current.Tool == toolId)
            {
                m_ToolSeen = true;
            }
        }

        /// <summary>
        /// A statistic as a step's condition reads it: the tutorial's counts,
        /// then <paramref name="read"/> (the city's statistics), null when
        /// nothing provides it.
        /// </summary>
        public double? Read(string name, Func<string, double?> read)
        {
            if (m_Counts.TryGetValue(name, out long n))
            {
                return n;
            }

            foreach (string counted in TutorialStats.Counted)
            {
                if (counted == name)
                {
                    return 0;
                }
            }

            return read?.Invoke(name);
        }

        /// <summary>True when the showing step's tool and condition (those it has) are met.</summary>
        public bool StepDone(Func<string, double?> read)
        {
            TutorialStep step = Current;
            if (step == null || step.Manual)
            {
                return false;
            }

            return (step.Tool == null || m_ToolSeen) && (step.Condition == null || step.Condition.Holds(name => Read(name, read)));
        }

        /// <summary>
        /// Moves past every step that is done, so a player ahead of the
        /// tutorial is not held back. Returns how many steps were passed.
        /// </summary>
        public int Check(Func<string, double?> read)
        {
            int passed = 0;
            while (StepDone(read))
            {
                Advance();
                passed++;
            }

            if (passed > 0)
            {
                Changed?.Invoke(this);
            }

            return passed;
        }

        /// <summary>Next on a step the player reads and moves on from, or Skip on any other: on to the next step.</summary>
        public void Next()
        {
            if (!Running)
            {
                return;
            }

            Advance();
            Changed?.Invoke(this);
        }

        /// <summary>Back to the first step, the counts at zero.</summary>
        public void Restart()
        {
            StepIndex = 0;
            Abandoned = false;
            m_ToolSeen = false;
            m_Counts.Clear();
            Changed?.Invoke(this);
        }

        /// <summary>Ends the tutorial where it is.</summary>
        public void Abandon()
        {
            if (!Running)
            {
                return;
            }

            Abandoned = true;
            Changed?.Invoke(this);
        }

        void Advance()
        {
            StepIndex++;
            m_ToolSeen = false;
        }
    }
}
