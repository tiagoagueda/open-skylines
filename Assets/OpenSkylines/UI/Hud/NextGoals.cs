using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.UI
{
    /// <summary>Buildings missing something, and where they are: their number, their middle, and that middle from the city's.</summary>
    public struct CityBlock
    {
        public int Count;
        public float X, Z;

        /// <summary>From the middle of the city's buildings, metres: X east, Z north.</summary>
        public float East, North;
    }

    /// <summary>What the next-goal card reads of the city. Shares are 1 when there is nothing to supply.</summary>
    public struct CityFacts
    {
        public double RoadMetres;
        public int Residents;
        public int Buildings;
        public int TransitLines;
        public int Districts;

        /// <summary>Unemployed as a share of the labour force, 0 to 1.</summary>
        public double Unemployment;

        public double PowerSupplied, WaterSupplied, SewageCollected;

        /// <summary>Buildings never connected to a network the city has.</summary>
        public CityBlock NoPower, NoWater, NoSewer;

        /// <summary>Whether any building at all has the network.</summary>
        public bool HasPower, HasWater;

        public bool HasFire, HasPolice, HasHealth, HasParks;

        public static CityFacts Empty => new CityFacts { PowerSupplied = 1, WaterSupplied = 1, SewageCollected = 1 };
    }

    /// <summary>One suggestion of the card, translated.</summary>
    public readonly struct NextGoal
    {
        /// <summary>What dismissing it remembers; a new target ("population.1000") is a new suggestion.</summary>
        public readonly string Id;

        public readonly string Text;

        /// <summary>A Lucide icon name.</summary>
        public readonly string Icon;

        /// <summary>The place it is about, when there is one.</summary>
        public readonly CityBlock? Place;

        public NextGoal(string id, string icon, string text, CityBlock? place = null)
        {
            Id = id;
            Icon = icon;
            Text = text;
            Place = place;
        }
    }

    /// <summary>
    /// The sandbox's soft suggestions (docs/UI.md "Next-goal card"): up to
    /// <see cref="Shown"/> of them from the city's state, the most pressing
    /// first, with the next population to reach always among them. Nothing is
    /// ever required or rewarded; a dismissed one is not offered again while
    /// the city is open. Unity-free, tested in .NET (<c>NextGoalsTests</c>).
    /// </summary>
    public static class NextGoals
    {
        public const int Shown = 3;

        static readonly int[] s_Populations = { 100, 500, 1_000, 2_500, 5_000, 10_000, 25_000, 50_000, 100_000, 250_000, 500_000, 1_000_000 };

        /// <summary>A share of demand below this is worth saying.</summary>
        const double Enough = 0.98;

        public static List<NextGoal> Suggest(in CityFacts city, ICollection<string> dismissed = null)
        {
            var all = new List<NextGoal>();
            void Add(NextGoal goal)
            {
                if (dismissed == null || !dismissed.Contains(goal.Id)) all.Add(goal);
            }

            if (city.RoadMetres < 100)
            {
                Add(new NextGoal("roads", "route", Translations.T("Draw your first road")));
            }
            else if (city.Buildings == 0)
            {
                Add(new NextGoal("zones", "house", Translations.T("Zone land beside a road so buildings can rise")));
            }

            if (city.Buildings > 0)
            {
                if (!city.HasPower) Add(new NextGoal("power.first", "zap", Translations.T("Bring electricity to the first buildings")));
                if (!city.HasWater) Add(new NextGoal("water.first", "droplet", Translations.T("Bring water to the first buildings")));
            }

            if (city.NoPower.Count > 0)
                Add(new NextGoal("power", "zap", Translations.T("Connect electricity to {0}", Where(city.NoPower)), city.NoPower));
            if (city.NoWater.Count > 0)
                Add(new NextGoal("water", "droplet", Translations.T("Connect water to {0}", Where(city.NoWater)), city.NoWater));
            if (city.NoSewer.Count > 0)
                Add(new NextGoal("sewers", "waves", Translations.T("Connect sewers to {0}", Where(city.NoSewer)), city.NoSewer));

            if (city.PowerSupplied < Enough)
                Add(new NextGoal("power.more", "zap", Translations.T("Make more electricity: {0}% of demand is met", Percent(city.PowerSupplied))));
            if (city.WaterSupplied < Enough)
                Add(new NextGoal("water.more", "droplet", Translations.T("Supply more water: {0}% of demand is met", Percent(city.WaterSupplied))));
            if (city.SewageCollected < Enough)
                Add(new NextGoal("sewers.more", "waves", Translations.T("Improve the sewers: {0}% of wastewater is carried away", Percent(city.SewageCollected))));

            if (city.Residents >= 200 && city.Unemployment > 0.1)
                Add(new NextGoal("jobs", "briefcase", Translations.T("Make room for jobs: {0}% are looking for work", Percent(city.Unemployment))));

            if (city.Residents >= 300 && !city.HasFire) Add(new NextGoal("fire", "flame", Translations.T("Build a fire station")));
            if (city.Residents >= 500 && !city.HasHealth) Add(new NextGoal("health", "heart-pulse", Translations.T("Give residents a place to see a doctor")));
            if (city.Residents >= 500 && city.TransitLines == 0) Add(new NextGoal("transit", "bus", Translations.T("Start a first transit line")));
            if (city.Residents >= 500 && !city.HasParks) Add(new NextGoal("parks", "trees", Translations.T("Lay out a park")));
            if (city.Residents >= 1_000 && !city.HasPolice) Add(new NextGoal("police", "shield", Translations.T("Build a police station")));
            if (city.Residents >= 2_000 && city.Districts == 0) Add(new NextGoal("district", "map", Translations.T("Draw a district to give a neighbourhood its name")));

            // The next population keeps one place on the card, so there is always something to grow towards.
            NextGoal? population = null;
            if (city.Buildings > 0)
            {
                foreach (int target in s_Populations)
                {
                    if (city.Residents >= target) continue;
                    var goal = new NextGoal("population." + target, "users", Translations.T("Reach {0} residents", DisplayUnits.Count(target)));
                    if (dismissed == null || !dismissed.Contains(goal.Id)) population = goal;
                    break;
                }
            }

            int room = population.HasValue ? Shown - 1 : Shown;
            if (all.Count > room) all.RemoveRange(room, all.Count - room);
            if (population.HasValue) all.Add(population.Value);
            return all;
        }

        /// <summary>"the north block": which side of the city the buildings are on.</summary>
        public static string Where(in CityBlock block)
        {
            // Near the middle (or a city too small to have sides) is just "the buildings without it".
            if (Math.Sqrt(block.East * (double)block.East + block.North * (double)block.North) < 150.0)
            {
                return Translations.T("the central block");
            }

            double degrees = Math.Atan2(block.East, block.North) * 180.0 / Math.PI;
            int octant = ((int)Math.Round(degrees / 45.0) + 8) % 8;
            switch (octant)
            {
                case 0: return Translations.T("the north block");
                case 1: return Translations.T("the north-east block");
                case 2: return Translations.T("the east block");
                case 3: return Translations.T("the south-east block");
                case 4: return Translations.T("the south block");
                case 5: return Translations.T("the south-west block");
                case 6: return Translations.T("the west block");
                default: return Translations.T("the north-west block");
            }
        }

        // Rounded down, so "98%" is never said of a share that falls short of 98.
        static int Percent(double share) => (int)Math.Floor(Math.Max(0, Math.Min(1, share)) * 100.0);
    }
}
