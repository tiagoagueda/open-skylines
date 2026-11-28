using System.Collections.Generic;
using System.IO;
using System.Linq;
using Lua;
using Lua.Standard;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #577: a grant's <c>requires</c> must name a project tag something
    /// the game builds reports (<see cref="ProjectTags"/>), or it can never be
    /// met and is always clawed back. Plain .NET: the shipped fiscal profiles
    /// are run with the Lua interpreter alone. (EconomyContentTests checks the
    /// same in Unity with the service buildings' categories too.)
    /// </summary>
    public class GrantTagsTests
    {
        static string Packages()
        {
            string dir = Directory.GetCurrentDirectory();
            for (int i = 0; i < 8 && dir != null; i++, dir = Path.GetDirectoryName(dir))
            {
                string candidate = Path.Combine(dir, "Assets", "StreamingAssets", "Packages");
                if (Directory.Exists(candidate)) return candidate;
            }

            Assert.Fail("Assets/StreamingAssets/Packages not found");
            return null;
        }

        /// <summary>(package, grant id, requires) of every grant in every shipped fiscal.lua.</summary>
        static List<(string package, string id, string requires)> ShippedGrants()
        {
            var grants = new List<(string, string, string)>();
            string folder = Packages();
            foreach (string package in Directory.GetDirectories(folder).Select(Path.GetFileName).OrderBy(p => p, System.StringComparer.Ordinal))
            {
                string path = Path.Combine(folder, package, "economy", "fiscal.lua");
                if (!File.Exists(path)) continue;
                LuaState state = LuaState.Create();
                state.OpenBasicLibrary();
                state.OpenStringLibrary();
                state.OpenTableLibrary();
                state.OpenMathLibrary();
                LuaValue[] returned = state.DoStringAsync(File.ReadAllText(path), "economy/fiscal.lua").AsTask().GetAwaiter().GetResult();
                Assert.That(returned.Length > 0 && returned[0].TryRead(out LuaTable _), Is.True, $"{package}: fiscal.lua returns its profiles");
                LuaTable profiles = returned[0].Read<LuaTable>();
                for (int p = 1; p <= profiles.ArrayLength; p++)
                {
                    LuaTable profile = profiles[p].Read<LuaTable>();
                    if (!profile["grants"].TryRead(out LuaTable list)) continue;
                    for (int g = 1; g <= list.ArrayLength; g++)
                    {
                        LuaTable grant = list[g].Read<LuaTable>();
                        grants.Add((package, grant["id"].Read<string>(), grant["requires"].Read<string>()));
                    }
                }
            }

            return grants;
        }

        [Test]
        public void EveryShippedGrantNamesATagSomethingReports()
        {
            List<(string package, string id, string requires)> grants = ShippedGrants();
            Assert.That(grants.Count, Is.GreaterThan(5), "the shipped grants were read");
            Assert.That(grants.Select(g => g.id), Has.Member("school_building"));
            foreach ((string package, string id, string requires) in grants)
            {
                Assert.That(ProjectTags.All, Has.Member(requires), $"{package}: grant {id} requires '{requires}', which nothing the game builds reports");
            }
        }

        [Test]
        public void SchoolsReportSchoolAndOtherServicesTheirCategory()
        {
            Assert.That(ProjectTags.ForService("education.primary"), Is.EqualTo(new[] { ProjectTags.Services, "education.primary", ProjectTags.School }));
            Assert.That(ProjectTags.ForService("education.secondary"), Has.Member(ProjectTags.School));
            Assert.That(ProjectTags.ForService("education.daycare"), Has.No.Member(ProjectTags.School), "day care is no school");
            Assert.That(ProjectTags.ForService("education.higher"), Has.No.Member(ProjectTags.School), "nor a university");
            Assert.That(ProjectTags.ForService("parks"), Is.EqualTo(new[] { ProjectTags.Services, "parks" }));
            Assert.That(ProjectTags.ForService(null), Is.EqualTo(new[] { ProjectTags.Services }));
        }

        /// <summary>The audit's case: before #577 a school reported "services" and "education.primary", never "school".</summary>
        [Test]
        public void BuildingASchoolMeetsTheSchoolGrant()
        {
            (string _, string id, string requires) = ShippedGrants().First(g => g.id == "school_building");
            var rules = new FixedFiscalRules();
            rules.GrantList.Add(new GrantRule { Id = id, Name = "School building programme", AmountCents = 1_500_000_00, CoFundingBp = 3000, DeadlineMonths = 30, Requires = requires });
            long now = GameCalendar.DefaultStartMs;
            var b = new MunicipalBudget(rules, now);
            Assert.That(b.ApplyForGrant(id, 10_000, now), Is.Null);
            b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            b.CloseMonth(now += 31 * EconomyMath.MsPerDay, 10_000, _ => true);
            Grant g = b.Grants.Single(x => x.Rule.Id == id);
            Assert.That(g.Status, Is.EqualTo(GrantStatus.Approved));

            b.ReportProject(g.RequiredSpendCents, ProjectTags.ForService("education.daycare"));
            Assert.That(g.SpentCents, Is.Zero, "a day care centre does not count");
            b.ReportProject(g.RequiredSpendCents, ProjectTags.ForService("education.primary"));
            Assert.That(g.Status, Is.EqualTo(GrantStatus.Completed));
        }
    }
}
