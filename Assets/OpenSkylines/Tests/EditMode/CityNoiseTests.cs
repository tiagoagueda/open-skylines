using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Presentation.Audio;

namespace OpenSkylines.Tests
{
    /// <summary>The city's noise from the real traffic (#791, #793) and a sound for every build action (#792).</summary>
    public class CityNoiseTests
    {
        // ------------------------------------------------------------------ crowds and traffic

        [Test]
        public void EmptyStreetsAreSilentAndAJamIsLoud()
        {
            var grid = new ActivityGrid();
            Assert.That(grid.People(10f, 10f), Is.EqualTo(0f));
            Assert.That(grid.Vehicles(10f, 10f), Is.EqualTo(0f));

            grid.AddVehicles(10f, 10f, 1f);
            float one = grid.Vehicles(10f, 10f);
            Assert.That(one, Is.GreaterThan(0f).And.LessThan(0.5f));
            Assert.That(grid.People(10f, 10f), Is.EqualTo(0f), "a car is no crowd");
            Assert.That(grid.Vehicles(10f + ActivityGrid.CellSize, 10f), Is.GreaterThan(0f).And.LessThan(one), "fainter next door");
            Assert.That(grid.Vehicles(10f + 3f * ActivityGrid.CellSize, 10f), Is.EqualTo(0f));

            for (int i = 0; i < 20; i++) grid.AddVehicles(10f, 10f, 1f);
            Assert.That(grid.Vehicles(10f, 10f), Is.EqualTo(1f));

            grid.AddPeople(-100f, -100f, ActivityGrid.FullPeople);
            Assert.That(grid.People(-100f, -100f), Is.EqualTo(1f), "west and south of the origin too");
            grid.Clear();
            Assert.That(grid.Vehicles(10f, 10f), Is.EqualTo(0f));
        }

        [Test]
        public void VehiclesCountByWhatTheyAreAndWhetherTheyDrive()
        {
            Assert.That(ActivityGrid.VehicleWeight(true, false, false, true), Is.EqualTo(0f), "bicycles are quiet");
            float car = ActivityGrid.VehicleWeight(false, false, false, true);
            Assert.That(ActivityGrid.VehicleWeight(false, false, false, false), Is.LessThan(car));
            Assert.That(ActivityGrid.VehicleWeight(false, false, true, true), Is.GreaterThan(car));
            Assert.That(ActivityGrid.VehicleWeight(false, true, true, true), Is.GreaterThan(ActivityGrid.VehicleWeight(false, false, true, true)));
        }

        [Test]
        public void ABigCrowdIsSampled()
        {
            Assert.That(ActivityGrid.Stride(0), Is.EqualTo(1));
            Assert.That(ActivityGrid.Stride(ActivityGrid.MostSampled), Is.EqualTo(1));
            Assert.That(ActivityGrid.Stride(ActivityGrid.MostSampled + 1), Is.EqualTo(2));
            Assert.That(ActivityGrid.Stride(ActivityGrid.MostSampled * 10), Is.EqualTo(10));
        }

        // ------------------------------------------------------------------ sirens, bells, horns

        [Test]
        public void AKindOfVehicleMayHaveItsOwnSiren()
        {
            var defined = new HashSet<string> { "alert.siren", "alert.siren.police" };
            Assert.That(AlertSoundRules.SirenId("police", defined.Contains), Is.EqualTo("alert.siren.police"));
            Assert.That(AlertSoundRules.SirenId("fire", defined.Contains), Is.EqualTo(AlertSoundRules.Siren));
            Assert.That(AlertSoundRules.SirenId(null, defined.Contains), Is.EqualTo(AlertSoundRules.Siren));
        }

        [Test]
        public void AlertsFadeWithDistance()
        {
            Assert.That(AlertSoundRules.Attenuation(1f, 30f, 600f), Is.GreaterThan(0.98f));
            Assert.That(AlertSoundRules.Attenuation(300f, 30f, 600f), Is.LessThan(AlertSoundRules.Attenuation(100f, 30f, 600f)));
            Assert.That(AlertSoundRules.Attenuation(600f, 30f, 600f), Is.EqualTo(0f));
        }

        [Test]
        public void StandingIsTimedUntilTheVehicleMovesOrLeaves()
        {
            var horns = new JamHorns();
            horns.BeginPass();
            Assert.That(horns.See(7, 0f, 100.0), Is.EqualTo(0.0));
            horns.EndPass();
            horns.BeginPass();
            Assert.That(horns.See(7, 0.2f, 140.0), Is.EqualTo(40.0));
            horns.EndPass();
            horns.BeginPass();
            Assert.That(horns.See(7, 5f, 141.0), Is.EqualTo(0.0), "it moved");
            Assert.That(horns.See(7, 0f, 142.0), Is.EqualTo(0.0));
            horns.EndPass();
            horns.BeginPass();
            horns.EndPass();
            Assert.That(horns.Watched, Is.EqualTo(0), "out of earshot, forgotten");

            horns.BeginPass();
            horns.See(7, 0f, 500.0);
            Assert.That(horns.See(7, 0f, 20.0), Is.EqualTo(0.0), "the clock went back: a loaded game");
        }

        [Test]
        public void OnlyDriversStuckInAQueueAreImpatient()
        {
            int queue = JamHorns.QueueOfAtLeast;
            Assert.That(JamHorns.Impatient(JamHorns.Patience + 1, queue, false, false), Is.True);
            Assert.That(JamHorns.Impatient(JamHorns.Patience - 1, queue, false, false), Is.False);
            Assert.That(JamHorns.Impatient(JamHorns.Patience + 1, queue - 1, false, false), Is.False, "no queue, no jam");
            Assert.That(JamHorns.Impatient(JamHorns.Patience + 1, queue, true, false), Is.False, "a red light is no jam");
            Assert.That(JamHorns.Impatient(JamHorns.PatienceAtRed + 1, queue, true, false), Is.True, "not through after a whole cycle is");
            Assert.That(JamHorns.Impatient(1000, 20, false, true), Is.False, "nobody honks at a level crossing's barriers");
        }

        [Test]
        public void HornsAreBounded()
        {
            var horns = new JamHorns();
            var crowd = Enumerable.Range(0, 100).ToList();
            Assert.That(horns.TryHonk(new List<int>(), 0.0, 1.0, 0.0, 0.0, out _), Is.False);
            Assert.That(horns.TryHonk(crowd, 10.0, 0.2, 0.99, 0.5, out _), Is.False, "by chance only");
            Assert.That(horns.TryHonk(crowd, 10.0, 0.2, 0.0, 0.5, out int first), Is.True);
            Assert.That(first, Is.EqualTo(50));
            Assert.That(horns.TryHonk(crowd, 10.0 + JamHorns.MinGap * 0.5, 0.2, 0.0, 0.5, out _), Is.False, "not on top of each other");
            Assert.That(horns.TryHonk(crowd, 10.0 + JamHorns.MinGap, 0.2, 0.0, 0.5, out int second), Is.True);
            Assert.That(second, Is.Not.EqualTo(first));
            var alone = new List<int> { first };
            Assert.That(horns.TryHonk(alone, 15.0, 5.0, 0.0, 0.0, out _), Is.False, "one driver does not keep honking");
            Assert.That(horns.TryHonk(alone, 10.0 + JamHorns.AgainAfter, 5.0, 0.0, 0.0, out _), Is.True);

            // However big the jam, no more than MostRate horns a second on average.
            Assert.That(new JamHorns().TryHonk(crowd, 0.0, 1.0, JamHorns.MostRate + 0.01, 0.0, out _), Is.False);
        }

        // ------------------------------------------------------------------ build actions

        /// <summary>Commands that build or remove by their names but are heard by nobody.</summary>
        static readonly string[] Silent = { "RemoveAssetDateOverridesCommand" };

        static string Root()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    if (Directory.Exists(Path.Combine(d, "Assets", "StreamingAssets", "Packages")) && Directory.Exists(Path.Combine(d, "Assets", "OpenSkylines")))
                    {
                        return d;
                    }
                }
            }

            return null;
        }

        static Dictionary<string, object> Table(Dictionary<string, object> toml, string name) => (Dictionary<string, object>)toml[name];

        [Test]
        public void EveryBuildActionHasASound()
        {
            string root = Root();
            Assert.That(root, Is.Not.Null, "the repository");
            string package = Path.Combine(root, "Assets", "StreamingAssets", "Packages", "core.audio");
            Dictionary<string, object> toml = TomlLite.Parse(File.ReadAllText(Path.Combine(package, "audio.toml")));
            Dictionary<string, object> sounds = Table(toml, "sounds"), commands = Table(toml, "commands");
            string source = string.Join("\n", Directory.GetFiles(Path.Combine(root, "Assets", "OpenSkylines", "Commands"), "*.cs").Select(File.ReadAllText));
            var classes = new HashSet<string>(Regex.Matches(source, @"\bclass (\w+Command)\b").Cast<Match>().Select(m => m.Groups[1].Value));

            foreach (KeyValuePair<string, object> pair in commands)
            {
                Assert.That(classes, Has.Member(pair.Key), "[commands] names a command that does not exist");
                Assert.That(sounds.ContainsKey((string)pair.Value), Is.True, $"{pair.Key} plays the unknown sound {pair.Value}");
            }

            string[] unheard = classes.Where(c => Regex.IsMatch(c, "^(Build|Place|Paint|Remove|Demolish|Bulldoze|Dig|Lay)[A-Z]"))
                .Where(c => !commands.ContainsKey(c) && !Silent.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToArray();
            Assert.That(unheard, Is.Empty, "give these a sound in core.audio's [commands], or list them as silent here: " + string.Join(", ", unheard));

            // Zoning, services, utilities, transit and demolition each sound their own way.
            Assert.That(new[] { "PaintZoneCommand", "PlaceServiceBuildingCommand", "BuildUtilityLineCommand", "AddBusLineCommand", "DemolishBuildingCommand" }
                .Select(c => (string)commands[c]).Distinct().Count(), Is.EqualTo(5));

            foreach (KeyValuePair<string, object> pair in sounds)
            {
                IEnumerable<string> files = pair.Value is string one ? new[] { one } : ((List<object>)pair.Value).Cast<string>();
                foreach (string file in files)
                {
                    Assert.That(File.Exists(Path.Combine(package, file)), Is.True, $"{pair.Key}: no file {file}");
                }
            }

            foreach (string id in new[] { AlertSoundRules.Siren, AlertSoundRules.CrossingBell, AlertSoundRules.Horn })
            {
                Assert.That(sounds.ContainsKey(id), Is.True, id);
            }
        }
    }
}
