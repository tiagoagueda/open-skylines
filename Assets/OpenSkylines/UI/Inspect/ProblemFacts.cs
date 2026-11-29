using System;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.UI
{
    /// <summary>What can be wrong with a finished building, one bit each: the problem icons over the city (issue #662).</summary>
    [Flags]
    public enum BuildingProblem : ushort
    {
        None = 0,
        Abandoned = 1,
        NoRoadAccess = 2,
        NoPower = 4,
        NoWater = 8,
        NoSewage = 16,
        NoWorkers = 32,
        NoCustomers = 64,
        Crime = 128,
        All = 255,
    }

    /// <summary>What is known about a finished building when its problems are worked out. Default: nothing known, so nothing wrong.</summary>
    public struct ProblemInput
    {
        public bool Abandoned;

        /// <summary>Whether <see cref="ReachesRoad"/> was worked out.</summary>
        public bool RoadChecked;
        public bool ReachesRoad;

        /// <summary>The utility networks have been solved and the building is one of their consumers.</summary>
        public bool UtilitiesKnown;

        public PowerService Power;
        public WaterService Water;
        public DrainService Sewage;

        /// <summary>
        /// Never-connected networks (<c>UtilityHookup.Missing</c>): those the
        /// city has that have not reached it <see cref="Hookup.GraceMs"/> after it was finished.
        /// </summary>
        public HookupNetworks Missing;

        /// <summary>Networks that have reached it at least once (<see cref="HookupState.Ever"/>).</summary>
        public HookupNetworks Ever;

        /// <summary>A firm that is trading uses its premises.</summary>
        public bool HasFirm;
        public IndustryKind FirmKind;
        public int FirmAgeDays;
        public int Workers;
        public int TargetWorkers;

        /// <summary>Last month's takings and sales, cents, and the sales under which a shop is losing its trade (<see cref="Firm.WeakSalesCents"/>).</summary>
        public long LastRevenueCents;
        public long LastSalesCents;
        public long WeakSalesCents;

        /// <summary>The crime index where it stands, 0 to 100.</summary>
        public float CrimeIndex;
    }

    /// <summary>
    /// What is wrong with a building, the one set of rules for the problem
    /// icons, the hover card (issues #662, #663) and the city problems list
    /// (#665, <see cref="CityProblemTally.AddBuilding"/>), Unity-free so it is
    /// tested in .NET: which problems it has, which matters most, and what to
    /// say about each, in the words of the inspect panel
    /// (<see cref="BuildingFacts"/>). A utility is in trouble when the panel's
    /// line about it is a warning or bad; not being connected counts only once
    /// the building is "never connected" by the game's rule, or after the
    /// network had reached it. Every text is English marked for translation.
    /// </summary>
    public static class ProblemFacts
    {
        /// <summary>How long a firm must have been trading before too few workers is a problem (a new one is still hiring), days.</summary>
        public const int HiringDays = 7;

        /// <summary>How long before no customers is a problem: two month ends, so last month's accounts cover a whole month.</summary>
        public const int TradingDays = 62;

        static readonly BuildingProblem[] s_ByUrgency =
        {
            BuildingProblem.Abandoned, BuildingProblem.NoRoadAccess, BuildingProblem.NoPower, BuildingProblem.NoWater,
            BuildingProblem.NoSewage, BuildingProblem.NoWorkers, BuildingProblem.NoCustomers, BuildingProblem.Crime,
        };

        /// <summary>Every single problem, the most urgent first.</summary>
        public static System.Collections.Generic.IReadOnlyList<BuildingProblem> ByUrgency => s_ByUrgency;

        /// <summary>The problems a finished building has. An abandoned one has only that: nobody is there to miss anything else.</summary>
        public static BuildingProblem Detect(in ProblemInput i)
        {
            if (i.Abandoned) return BuildingProblem.Abandoned;
            BuildingProblem found = BuildingProblem.None;
            if (i.RoadChecked && !i.ReachesRoad) found |= BuildingProblem.NoRoadAccess;
            if (UtilityInTrouble(BuildingProblem.NoPower, i)) found |= BuildingProblem.NoPower;
            if (UtilityInTrouble(BuildingProblem.NoWater, i)) found |= BuildingProblem.NoWater;
            if (UtilityInTrouble(BuildingProblem.NoSewage, i)) found |= BuildingProblem.NoSewage;

            if (i.HasFirm)
            {
                // Under half the workers it wants.
                if (i.FirmAgeDays >= HiringDays && i.TargetWorkers > 0 && i.Workers * 2 < i.TargetWorkers) found |= BuildingProblem.NoWorkers;

                if (i.FirmAgeDays >= TradingDays && i.Workers > 0
                    && (i.FirmKind == IndustryKind.Retail && i.LastSalesCents < i.WeakSalesCents
                        || i.FirmKind == IndustryKind.Service && i.LastRevenueCents <= 0))
                {
                    found |= BuildingProblem.NoCustomers;
                }
            }

            if (Core.People.Crime.LevelOf(i.CrimeIndex) >= CrimeLevel.High) found |= BuildingProblem.Crime;
            return found;
        }

        static bool UtilityInTrouble(BuildingProblem utility, in ProblemInput i)
        {
            if (!i.UtilitiesKnown) return false;
            // A city without the network, or a building just finished: nothing is missing yet.
            if (NotConnected(utility, i) && ((i.Missing | i.Ever) & NetworkOf(utility)) == 0) return false;
            FactTone tone = Describe(utility, i).Tone;
            return tone == FactTone.Warning || tone == FactTone.Bad;
        }

        /// <summary>Whether a utility problem is that the network has never reached the building.</summary>
        public static bool NeverConnected(BuildingProblem utility, in ProblemInput i) =>
            NotConnected(utility, i) && (i.Missing & NetworkOf(utility)) != 0;

        static bool NotConnected(BuildingProblem utility, in ProblemInput i) => utility switch
        {
            BuildingProblem.NoPower => i.Power == PowerService.NotConnected,
            BuildingProblem.NoWater => i.Water == WaterService.NotConnected,
            BuildingProblem.NoSewage => i.Sewage == DrainService.NotConnected,
            _ => false,
        };

        static HookupNetworks NetworkOf(BuildingProblem utility) => utility switch
        {
            BuildingProblem.NoPower => HookupNetworks.Power,
            BuildingProblem.NoWater => HookupNetworks.Water,
            BuildingProblem.NoSewage => HookupNetworks.Sewage,
            _ => HookupNetworks.None,
        };

        /// <summary>Those of <paramref name="problems"/> whose line is only a warning, not bad (the icon is amber, not red).</summary>
        public static BuildingProblem Warnings(BuildingProblem problems, in ProblemInput i)
        {
            BuildingProblem mild = BuildingProblem.None;
            foreach (BuildingProblem p in s_ByUrgency)
            {
                if ((problems & p) != 0 && Describe(p, i).Tone == FactTone.Warning) mild |= p;
            }

            return mild;
        }

        /// <summary>The most urgent of <paramref name="problems"/>, or none.</summary>
        public static BuildingProblem Top(BuildingProblem problems)
        {
            foreach (BuildingProblem p in s_ByUrgency)
            {
                if ((problems & p) != 0) return p;
            }

            return BuildingProblem.None;
        }

        /// <summary>How many problems are set.</summary>
        public static int Count(BuildingProblem problems)
        {
            int n = 0;
            foreach (BuildingProblem p in s_ByUrgency)
            {
                if ((problems & p) != 0) n++;
            }

            return n;
        }

        /// <summary>What road works are doing to a road, for the hover card.</summary>
        public static string RoadWorks(RoadWorksKind kind) => kind switch
        {
            RoadWorksKind.Construction => Translations.Mark("Road being built"),
            RoadWorksKind.Rebuild => Translations.Mark("Road being rebuilt"),
            RoadWorksKind.Repair => Translations.Mark("Road being repaired"),
            RoadWorksKind.BridgeInspection => Translations.Mark("Bridge inspection"),
            RoadWorksKind.BridgeRepair => Translations.Mark("Bridge repairs"),
            RoadWorksKind.TunnelMaintenance => Translations.Mark("Tunnel maintenance"),
            RoadWorksKind.TunnelFireRepair => Translations.Mark("Tunnel repairs after a fire"),
            RoadWorksKind.DamageRepair => Translations.Mark("Damaged road being repaired"),
            RoadWorksKind.DebrisClearance => Translations.Mark("Blocked road being cleared"),
            _ => Translations.Mark("Road works"),
        };

        /// <summary>The short name of one kind of problem, for the filter.</summary>
        public static string Name(BuildingProblem problem) => problem switch
        {
            BuildingProblem.Abandoned => Translations.Mark("Abandoned"),
            BuildingProblem.NoRoadAccess => Translations.Mark("No road access"),
            BuildingProblem.NoPower => Translations.Mark("No power"),
            BuildingProblem.NoWater => Translations.Mark("Water problems"),
            BuildingProblem.NoSewage => Translations.Mark("Sewage problems"),
            BuildingProblem.NoWorkers => Translations.Mark("Not enough workers"),
            BuildingProblem.NoCustomers => Translations.Mark("Too few customers"),
            BuildingProblem.Crime => Translations.Mark("Crime"),
            _ => Translations.Mark("No problems"),
        };

        /// <summary>What to say about one of a building's problems: the cause, as the inspect panel words it.</summary>
        public static Fact Describe(BuildingProblem problem, in ProblemInput i) => problem switch
        {
            BuildingProblem.Abandoned => new Fact(Translations.Mark("Abandoned: nobody lives or works in it"), FactTone.Bad),
            BuildingProblem.NoRoadAccess => new Fact(Translations.Mark("No road access: no road reaches its plot"), FactTone.Bad),
            BuildingProblem.NoPower => BuildingFacts.Power(i.Power, (i.Missing & HookupNetworks.Power) != 0),
            BuildingProblem.NoWater => BuildingFacts.Water(i.Water, (i.Missing & HookupNetworks.Water) != 0),
            BuildingProblem.NoSewage => BuildingFacts.Sewage(i.Sewage, (i.Missing & HookupNetworks.Sewage) != 0),
            BuildingProblem.NoWorkers => new Fact(Translations.Mark("Short of workers: under half its jobs are filled"), FactTone.Warning),
            BuildingProblem.NoCustomers => new Fact(Translations.Mark("Too few customers: it sold little last month"), FactTone.Warning),
            BuildingProblem.Crime => new Fact(Translations.Mark("High crime in this area"), FactTone.Warning),
            _ => new Fact(Translations.Mark("No problems"), FactTone.Good),
        };
    }
}
