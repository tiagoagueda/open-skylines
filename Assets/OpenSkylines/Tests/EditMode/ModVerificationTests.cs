using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>Verified compatibility (#409): checking a package against this build, keeping the result, and the badge's evidence.</summary>
    public class ModVerificationTests
    {
        static readonly SemVersion Game = new SemVersion(0, 2, 3);
        static readonly string[] Apis = { "1" };
        static readonly DateTime When = new DateTime(2026, 11, 28, 10, 30, 0, DateTimeKind.Utc);

        static ModPackage Package(string id, string version, string extra = "", Dictionary<string, string> files = null) =>
            ModPackage.FromMemory($"id = \"{id}\"\nversion = \"{version}\"\n{extra}\n", files);

        static ModVerificationResult Verify(ModPackage p, params ModPackage[] installed) =>
            ModVerification.Verify(p, installed.Length == 0 ? null : installed.ToList(), Game, Apis, When);

        [Test]
        public void ASoundPackagePasses()
        {
            ModPackage p = Package("a.props", "1.0.0", "plugins = [\"plugins/hello.lua\"]", new Dictionary<string, string>
            {
                ["plugins/hello.lua"] = "return { on = { day = function() game.log(\"day \" .. game.tick()) end } }",
                ["assets/bench/asset.toml"] = "id = \"bench\"\nname = \"Bench\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 2\ndepth_m = 1\nheight_m = 1\n",
                ["assets/bench/model.glb"] = "glb",
            });
            ModVerificationResult r = Verify(p, p);
            Assert.That(r.Failures, Is.Empty);
            Assert.That(r.Passed, Is.True);
            Assert.That(r.ContentHash.Length, Is.EqualTo(64));
            Assert.That(r.Evidence, Is.EqualTo(ModCompatibilityEvidence.Verified));
        }

        [Test]
        public void ManifestThatDeclaresTheRightVersionStillFailsWhenItsContentIsBroken()
        {
            // The manifest is fine for this game; what it holds is not.
            ModPackage p = Package("a.broken", "1.0.0", "game = \">=0.2\"\nplugins = [\"plugins/x.lua\", \"plugins/gone.lua\"]", new Dictionary<string, string>
            {
                ["plugins/x.lua"] = "-- game.secret() in a comment does not count\nlocal s = \"game.nothing()\"\ngame.teleport_city()\n",
                ["assets/bench/asset.toml"] = "name = \"no id\"\n",
                ["assets/lamp/asset.toml"] = "id = \"lamp\"\nname = \"Lamp\"\ntype = \"prop\"\nmodel = \"lamp.glb\"\nwidth_m = 1\ndepth_m = 1\nheight_m = 4\n",
            });
            Assert.That(ModCompatibility.Check(p, new[] { p }, Game, Apis).State, Is.EqualTo(ModCompatibilityState.Compatible), "declared compatible");
            ModVerificationResult r = Verify(p, p);
            Assert.That(r.Passed, Is.False);
            Assert.That(r.Failures.Any(f => f.Contains("game.teleport_city")), Is.True, string.Join("\n", r.Failures));
            Assert.That(r.Failures.Any(f => f.Contains("game.secret") || f.Contains("game.nothing")), Is.False, "comments and strings do not count");
            Assert.That(r.Failures.Any(f => f.Contains("plugins/gone.lua")), Is.True, "a listed file that is missing");
            Assert.That(r.Failures.Any(f => f.Contains("assets/bench/asset.toml")), Is.True, "an asset that does not parse");
            Assert.That(r.Failures.Any(f => f.Contains("lamp.glb")), Is.True, "an asset without its model");
            Assert.That(r.Evidence, Is.EqualTo(ModCompatibilityEvidence.FailedCheck));
        }

        [Test]
        public void WithoutInstalledPackagesOnlyTheManifestIsChecked()
        {
            ModPackage p = Package("a.metro", "1.0.0", "[dependencies]\n\"b.rail\" = \">=2.0\"");
            Assert.That(Verify(p).Passed, Is.True, "a CI run on one package does not need its dependencies");
            Assert.That(Verify(p, p).Passed, Is.False, "the player's game does");
            Assert.That(Verify(Package("a.old", "1.0.0", "game = \"^0.1\"")).Passed, Is.False);
        }

        [Test]
        public void TheStoreKeepsResultsForTheSameFilesAndGameOnly()
        {
            ModPackage p = Package("a.props", "1.0.0");
            ModVerificationResult r = Verify(p, p);
            var store = new ModVerificationStore();
            store.Record(r);
            ModVerificationStore read = ModVerificationStore.Parse(store.ToToml());
            ModVerificationResult found = read.Find(p, null, Game);
            Assert.That(found, Is.Not.Null);
            Assert.That(found.Passed, Is.True);
            Assert.That(found.CheckedUtc, Is.EqualTo(When));
            Assert.That(found.Log, Is.EqualTo(r.Log));

            Assert.That(read.Find(p, null, new SemVersion(0, 3, 0)), Is.Null, "another game version: check again");
            ModPackage changed = Package("a.props", "1.0.0", "description = \"changed\"");
            Assert.That(read.Find(changed, null, Game), Is.Null, "other files: check again");
        }

        [Test]
        public void TheBadgeSaysWhereItsClaimComesFrom()
        {
            ModPackage p = Package("a.props", "1.0.0");
            ModCompatibilityReport report = ModCompatibility.Check(p, new[] { p }, Game, Apis);
            Assert.That(ModVerification.EvidenceFor(report, null, Game), Is.EqualTo(ModCompatibilityEvidence.Declared));
            ModVerificationResult r = Verify(p, p);
            Assert.That(ModVerification.EvidenceFor(report, r, Game), Is.EqualTo(ModCompatibilityEvidence.Verified));
            r.Passed = false;
            Assert.That(ModVerification.EvidenceFor(report, r, Game), Is.EqualTo(ModCompatibilityEvidence.FailedCheck));
            Assert.That(ModVerification.EvidenceFor(report, r, new SemVersion(9, 0, 0)), Is.EqualTo(ModCompatibilityEvidence.Declared));
        }

        /// <summary>This test assembly: it uses the game's types (ModPackage.FromMemory among them), so it stands for a C# plugin.</summary>
        static byte[] ThisAssembly() => System.IO.File.ReadAllBytes(typeof(ModVerificationTests).Assembly.Location);

        static string GameAssemblyOf<T>() => typeof(T).Assembly.GetName().Name;

        [Test]
        public void ReadsWhatAnAssemblyUsesFromItsMetadata()
        {
            List<AssemblyTypeReference> refs = AssemblyReferences.Read(ThisAssembly());
            AssemblyTypeReference package = refs.Single(t => t.FullName == typeof(ModPackage).FullName);
            Assert.That(package.Assembly, Is.EqualTo(GameAssemblyOf<ModPackage>()));
            Assert.That(package.Members, Has.Member("FromMemory"));
            Assert.That(refs.Any(t => t.FullName == "NUnit.Framework.Assert"), Is.True);
        }

        [Test]
        public void ReadsMembersUsedOnGenericInstantiations()
        {
            // new List<ModPackage>().Add(...) reaches List`1 through a TypeSpec (GENERICINST): its members count too.
            var list = new List<ModPackage>();
            list.Add(Package("a.x", "1.0.0"));
            List<string> members = AssemblyReferences.Read(ThisAssembly()).Where(t => t.FullName == "System.Collections.Generic.List`1").SelectMany(t => t.Members).ToList();
            Assert.That(members, Has.Member("Add"));
            Assert.That(members, Has.Member(".ctor"));
        }

        [Test]
        public void AnAssemblyUsingOnlyWhatTheGameHasPasses()
        {
            Assert.That(AssemblyReferences.Missing(ThisAssembly(), new AssemblyReferences.ReflectionGameTypes()), Is.Empty);
        }

        /// <summary>A game that lacks one member: what an assembly built against another version would meet.</summary>
        sealed class GameWithout : AssemblyReferences.IGameTypes
        {
            readonly string m_Type, m_Member;
            readonly AssemblyReferences.ReflectionGameTypes m_Real = new AssemblyReferences.ReflectionGameTypes();

            public GameWithout(string type, string member)
            {
                m_Type = type;
                m_Member = member;
            }

            public bool? HasType(string assembly, string fullName) => m_Member == null && fullName == m_Type ? false : m_Real.HasType(assembly, fullName);

            public bool? HasMember(string assembly, string fullName, string member) =>
                fullName == m_Type && member == m_Member ? false : m_Real.HasMember(assembly, fullName, member);
        }

        [Test]
        [Timeout(TestTimeouts.Slow)]
        public void AnAssemblyUsingWhatTheGameLacksFails()
        {
            List<string> missing = AssemblyReferences.Missing(ThisAssembly(), new GameWithout(typeof(ModPackage).FullName, "FromMemory"));
            Assert.That(missing.Single(), Does.Contain("ModPackage.FromMemory"));
            List<string> noType = AssemblyReferences.Missing(ThisAssembly(), new GameWithout(typeof(ModVerificationStore).FullName, null));
            Assert.That(noType.Any(l => l.Contains("ModVerificationStore")), Is.True);

            ModVerification.GameTypes = new GameWithout(typeof(ModPackage).FullName, "FromMemory");
            try
            {
                ModPackage plugin = ModPackage.FromMemoryBinary("id = \"a.code\"\nversion = \"1.0.0\"\nassemblies = [\"code/plugin.dll\"]\n",
                    new Dictionary<string, byte[]> { ["code/plugin.dll"] = ThisAssembly() });
                ModVerificationResult r = Verify(plugin, plugin);
                Assert.That(r.Passed, Is.False);
                Assert.That(r.Failures.Any(f => f.Contains("FromMemory")), Is.True, string.Join("\n", r.Failures));
            }
            finally
            {
                ModVerification.GameTypes = new AssemblyReferences.ReflectionGameTypes();
            }
        }

        [Test]
        public void ABrokenOrHostileAssemblyIsRefusedNotTrusted()
        {
            byte[] real = ThisAssembly();
            var random = new Random(7);
            for (int i = 0; i < 60; i++)
            {
                byte[] bad = (byte[])real.Clone();
                // Damage the headers and tables, where the reader looks.
                for (int k = 0; k < 20; k++) bad[random.Next(0, Math.Min(bad.Length, 4096))] = (byte)random.Next(256);
                try
                {
                    AssemblyReferences.Read(bad);
                }
                catch (BadImageFormatException)
                {
                    // refused: fine
                }
            }

            Assert.Throws<BadImageFormatException>(() => AssemblyReferences.Read(new byte[10]));
            Assert.Throws<BadImageFormatException>(() => AssemblyReferences.Read(real.Take(600).ToArray()));
            Assert.Throws<BadImageFormatException>(() => AssemblyReferences.Read(Enumerable.Repeat((byte)0xff, 4096).ToArray()));

            ModPackage plugin = ModPackage.FromMemoryBinary("id = \"a.code\"\nversion = \"1.0.0\"\nassemblies = [\"code/plugin.dll\"]\n",
                new Dictionary<string, byte[]> { ["code/plugin.dll"] = System.Text.Encoding.UTF8.GetBytes("not a dll") });
            Assert.That(Verify(plugin, plugin).Failures.Any(f => f.Contains("not a .NET assembly")), Is.True);
        }

        [Test]
        public void AHandEditedStoreIsReadSafely()
        {
            var errors = new List<string>();
            ModVerificationStore s = ModVerificationStore.Parse("[\"../evil 1.0.0\"]\nhash = \"x\"\ngame = \"0.2.3\"\npassed = true\n[\"a.ok 1.0.0\"]\npassed = \"yes\"\n", errors);
            Assert.That(s.Count, Is.EqualTo(0));
            Assert.That(errors.Count, Is.EqualTo(2));
            Assert.That(ModVerificationStore.Parse("not toml [[[").Count, Is.EqualTo(0));
        }
    }
}
