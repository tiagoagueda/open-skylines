using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Setup
{
    /// <summary>Where a new game's ground comes from, as the loading tips tell them apart.</summary>
    public enum TipMap : byte
    {
        /// <summary>Invented from a seed.</summary>
        Generated,

        /// <summary>Built from real map data.</summary>
        RealPlace,

        /// <summary>An invented map kept in a folder or a package.</summary>
        SavedMap,
    }

    /// <summary>
    /// What a loaded ruleset says that a tip is worth giving about. Read from
    /// the ruleset's data, so a region's tips follow its rules and no region
    /// is written into the code.
    /// </summary>
    public sealed class TipRuleset
    {
        /// <summary>The ruleset's name and description, in English (translated when shown).</summary>
        public string Name = string.Empty, Description = string.Empty;

        /// <summary>Years between elections; 0 when unknown.</summary>
        public int ElectionTermYears;

        /// <summary>Whether a tax rate needs the assembly's vote.</summary>
        public bool TaxNeedsAssembly;

        /// <summary>Whether heavy rail, and the transmission grid, are the state's.</summary>
        public bool StateOwnsHeavyRail, StateOwnsPowerGrid;

        /// <summary>Debt may reach this multiple of a year's revenue, in thousandths; 0 for no limit.</summary>
        public int DebtMultipleMilli;
    }

    /// <summary>What the player chose, for <see cref="LoadingTips.For"/>.</summary>
    public sealed class TipChoices
    {
        public TipMap Map;

        public GameSetup Setup = new GameSetup();

        /// <summary>A scenario is being played (not edited).</summary>
        public bool Scenario;

        /// <summary>A generated map got its road to the outside.</summary>
        public bool OutsideRoad;

        /// <summary>The loaded ruleset; null while it is not loaded yet (a real place being built).</summary>
        public TipRuleset Ruleset;
    }

    /// <summary>
    /// The tips shown while a new game's map is built and as its city opens
    /// (issue #646, docs/UI.md "Loading tips"): about the kind of map and the
    /// rules just chosen. Unity-free.
    /// </summary>
    public static class LoadingTips
    {
        /// <summary>Seconds each tip stays.</summary>
        public const float SecondsEach = 9f;

        /// <summary>The tips for these choices, translated: the map's first, then the rules', then the game's settings.</summary>
        public static List<string> For(TipChoices c)
        {
            if (c == null) throw new ArgumentNullException(nameof(c));
            var tips = new List<string>();
            MapTips(c, tips);
            RulesetTips(c.Ruleset, tips);
            SetupTips(c, tips);
            return tips;
        }

        /// <summary>Which of <paramref name="count"/> tips shows after <paramref name="seconds"/>: round and round.</summary>
        public static int IndexAt(float seconds, int count) =>
            count <= 0 ? -1 : (int)(Math.Max(0f, seconds) / SecondsEach) % count;

        static void MapTips(TipChoices c, List<string> tips)
        {
            switch (c.Map)
            {
                case TipMap.RealPlace:
                    tips.Add(Translations.T("This land and water come from real map data: hills, rivers and coast are where they are in reality."));
                    tips.Add(c.Setup.ImportExistingCity
                        ? Translations.T("The existing city arrives in batches after the map opens. Let its progress panel finish before judging traffic or services.")
                        : Translations.T("A real place starts empty: only the ground is real, and the city is yours to lay out."));
                    break;
                case TipMap.Generated:
                    tips.Add(c.OutsideRoad
                        ? Translations.T("A main road leaves this generated map. Start your streets from it: cables and water mains under joined streets are fed.")
                        : Translations.T("This generated map has no road to the outside yet: build one to the edge, so people and goods can arrive."));
                    tips.Add(Translations.T("The seed makes the landscape: the same seed and size give the same map again."));
                    break;
                default:
                    tips.Add(Translations.T("This map is played as it was made. Look round it and at its map modes before you build."));
                    break;
            }
        }

        static void RulesetTips(TipRuleset r, List<string> tips)
        {
            if (r == null) return;
            if (!string.IsNullOrEmpty(r.Description))
            {
                tips.Add(Translations.T("{0}: {1}", Translations.T(r.Name), Translations.T(r.Description)));
            }

            if (r.ElectionTermYears > 0)
            {
                tips.Add(Translations.N(r.ElectionTermYears, "Under these rules there is a local election every year.",
                    "Under these rules there is a local election every {0} years."));
            }

            if (r.TaxNeedsAssembly) tips.Add(Translations.T("Under these rules a new tax rate needs the assembly's vote."));

            if (r.StateOwnsHeavyRail && r.StateOwnsPowerGrid)
            {
                tips.Add(Translations.T("Under these rules heavy rail and the national power grid belong to the state: you ask for them rather than build them."));
            }
            else if (r.StateOwnsHeavyRail)
            {
                tips.Add(Translations.T("Under these rules heavy rail belongs to the state: you ask for it rather than build it."));
            }
            else if (r.StateOwnsPowerGrid)
            {
                tips.Add(Translations.T("Under these rules the national power grid belongs to the state: you ask for it rather than build it."));
            }

            if (r.DebtMultipleMilli > 0)
            {
                tips.Add(Translations.T("Borrowing is limited to {0:0.##} times a year's revenue.", r.DebtMultipleMilli / 1000.0));
            }
        }

        static void SetupTips(TipChoices c, List<string> tips)
        {
            GameSetup s = c.Setup;
            if (c.Scenario) tips.Add(Translations.T("A scenario locks some tools: they stay greyed on the toolbar until you earn them."));
            if (s.TrafficSides.Road == TrafficSide.Left) tips.Add(Translations.T("Traffic drives on the left in this city: junctions and bus stops follow it."));
            if (s.Disasters == DisasterSetting.On) tips.Add(Translations.T("Disasters are on: fire and warning services are worth having early."));
            if (s.ClimateChange) tips.Add(Translations.T("Climate change is on: summers grow hotter and drier and storms heavier as the years pass."));
            if (s.ConstructionSpeed == ConstructionSpeed.Realistic) tips.Add(Translations.T("Building takes its realistic time: a house takes months. The pause menu can speed it up."));
            if (s.Has(Cheats.UnlimitedMoney)) tips.Add(Translations.T("Money is unlimited in this game, so the budget will not warn you off anything."));
        }
    }
}
