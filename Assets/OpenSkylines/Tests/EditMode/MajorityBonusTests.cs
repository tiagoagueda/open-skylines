using System.IO;
using Lua;
using Lua.Standard;
using NUnit.Framework;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The French prime majoritaire (Code électoral, L262) on its own, and the
    /// French ruleset's files read with the real interpreter (no Unity).
    /// </summary>
    public class MajorityBonusTests
    {
        /// <summary>D'Hondt with a threshold in basis points, enough to stand in for SeatAllocation here.</summary>
        static System.Func<long[], int, int[]> DHondt(int thresholdBp) => (votes, seats) =>
        {
            long total = 0;
            foreach (long v in votes) total += v;
            var result = new int[votes.Length];
            for (int s = 0; s < seats; s++)
            {
                int best = -1;
                for (int i = 0; i < votes.Length; i++)
                {
                    if (votes[i] <= 0 || votes[i] * 10_000 < (long)thresholdBp * total) continue;
                    if (best < 0 || votes[i] * (result[best] + 1) > votes[best] * (result[i] + 1)) best = i;
                }

                if (best < 0) break;
                result[best]++;
            }

            return result;
        };

        [Test]
        public void HalfIsRoundedUpAboveFourSeatsAndDownBelow()
        {
            Assert.That(MajorityBonus.BonusSeats(11, 5000), Is.EqualTo(6));
            Assert.That(MajorityBonus.BonusSeats(29, 5000), Is.EqualTo(15));
            Assert.That(MajorityBonus.BonusSeats(4, 5000), Is.EqualTo(2));
            Assert.That(MajorityBonus.BonusSeats(3, 5000), Is.EqualTo(1));
            Assert.That(MajorityBonus.BonusSeats(10, 0), Is.EqualTo(0));
        }

        [Test]
        public void WinnerTakesHalfAndSharesTheRest()
        {
            // 29 seats: 15 to the first list, 14 by D'Hondt among lists with 5 % or more.
            long[] votes = { 4500, 3000, 2100, 400 };   // the last has 4 %
            int[] seats = MajorityBonus.Allocate(votes, 29, 5000, 1, DHondt(500));
            Assert.That(seats, Is.EqualTo(new[] { 15 + 7, 4, 3, 0 }));
            Assert.That(seats[0] + seats[1] + seats[2] + seats[3], Is.EqualTo(29));
        }

        [Test]
        public void ThePublishedExampleOfElevenSeats()
        {
            // A list with 60 % in an 11-seat council: 6 bonus seats, then 5 by D'Hondt (3 and 2).
            int[] seats = MajorityBonus.Allocate(new long[] { 60, 40 }, 11, 5000, 1, DHondt(500));
            Assert.That(seats, Is.EqualTo(new[] { 9, 2 }));
        }

        [Test]
        public void LevelLeadersAreSettledBySeedAndNoVotesGiveNoBonus()
        {
            long[] level = { 100, 100, 50 };
            int a = MajorityBonus.Winner(level, 0), b = MajorityBonus.Winner(level, 1);
            Assert.That(new[] { a, b }, Is.EquivalentTo(new[] { 0, 1 }));
            Assert.That(MajorityBonus.Winner(level, 0), Is.EqualTo(a));
            Assert.That(MajorityBonus.Winner(new long[] { 0, 0 }, 3), Is.EqualTo(-1));
            Assert.That(MajorityBonus.Allocate(new long[] { 0, 0 }, 7, 5000, 3, DHondt(500)), Is.EqualTo(new[] { 0, 0 }));
        }

        // ---- the shipped French files -------------------------------------

        static LuaTable Run(string package, string file)
        {
            string dir = Directory.GetCurrentDirectory(), folder = null;
            for (int i = 0; i < 8 && dir != null && folder == null; i++, dir = Path.GetDirectoryName(dir))
            {
                string candidate = Path.Combine(dir, "Assets", "StreamingAssets", "Packages");
                if (Directory.Exists(candidate)) folder = candidate;
            }

            Assert.That(folder, Is.Not.Null, "Assets/StreamingAssets/Packages not found");
            LuaState state = LuaState.Create();
            state.OpenBasicLibrary();
            state.OpenStringLibrary();
            state.OpenTableLibrary();
            state.OpenMathLibrary();
            LuaValue[] returned = state.DoStringAsync(File.ReadAllText(Path.Combine(folder, package, file)), file).AsTask().GetAwaiter().GetResult();
            LuaTable result = null;
            Assert.That(returned.Length > 0 && returned[0].TryRead(out result), Is.True, $"{package}/{file} must return a table");
            return result;
        }

        static LuaTable Child(LuaTable t, string key) => t[key].Read<LuaTable>();

        [Test]
        public void TheFrenchCouncilGivesHalfTheSeatsToTheFirstList()
        {
            LuaTable fr = Run("core.rules-france", "rulesets/france.lua");
            LuaTable council = Child(Child(fr, "elections"), "bodies")[1].Read<LuaTable>();
            Assert.That(council["majority_bonus"].Read<double>(), Is.EqualTo(0.5));
            Assert.That(council["threshold"].Read<double>(), Is.EqualTo(0.05));
            Assert.That(council["tie_break"].Read<string>(), Is.EqualTo("more_votes"));

            // A commune of 12 000 (29 seats): 52 %, 30 %, 14 % and 4 %.
            int[] seats = MajorityBonus.Allocate(new long[] { 5200, 3000, 1400, 400 }, 29, 5000, 1, DHondt(500));
            Assert.That(seats, Is.EqualTo(new[] { 15 + 8, 4, 2, 0 }));
        }

        [Test]
        public void TheFrenchRulesetWritesItsRoadCodeZonesCostsAndFiscalProfile()
        {
            LuaTable fr = Run("core.rules-france", "rulesets/france.lua");
            LuaTable classes = Child(Child(fr, "traffic"), "road_classes");
            var limits = new System.Collections.Generic.Dictionary<string, double>();
            for (int i = 1; i <= classes.ArrayLength; i++)
            {
                LuaTable c = classes[i].Read<LuaTable>();
                limits[c["id"].Read<string>()] = c["speed_limit"].Read<double>();
            }

            Assert.That(limits["autoroute"], Is.EqualTo(130));
            Assert.That(limits["voie_express"], Is.EqualTo(110));
            Assert.That(limits["rd"], Is.EqualTo(80));
            Assert.That(limits["rue"], Is.EqualTo(50));
            Assert.That(limits["zone_rencontre"], Is.EqualTo(20));

            LuaTable zones = Child(fr, "land_use_classes");
            var ids = new System.Collections.Generic.List<string>();
            for (int i = 1; i <= zones.ArrayLength; i++) ids.Add(zones[i].Read<LuaTable>()["id"].Read<string>());
            Assert.That(ids, Is.SupersetOf(new[] { "ua", "ub", "uc", "1au", "2au", "a", "n" }));

            Assert.That(Child(fr, "debt")["revenue_multiple"].Read<double>(), Is.EqualTo(1.8));
            Assert.That(fr["road_costs"].Type, Is.EqualTo(LuaValueType.Table));
            Assert.That(fr["tunnels"].Type, Is.EqualTo(LuaValueType.Table));

            LuaTable profile = Run("core.rules-france", "economy/fiscal.lua")[1].Read<LuaTable>();
            Assert.That(profile["ruleset"].Read<string>(), Is.EqualTo("core.rules-france/france"));
            Assert.That(profile["minimum_wage_month"].Read<double>(), Is.EqualTo(1867), "SMIC from 1 June 2026");
        }
    }
}
