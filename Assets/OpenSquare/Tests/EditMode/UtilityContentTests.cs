using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Lua;
using Lua.Standard;
using NUnit.Framework;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Utilities;
using OpenSquare.Scripting;

namespace OpenSquare.Tests
{
    /// <summary>
    /// Utility types as package data (issue #78): the shipped
    /// <c>core.utilities</c> files give exactly the built-in table, mods add
    /// and retune types, and bad data is refused with a clear message. Needs
    /// only the interpreter, so it runs in Unity and with
    /// <c>dotnet test DotNet/OpenSquare.Pure.sln</c>.
    /// </summary>
    public class UtilityContentTests
    {
        static string PackagesFolder
        {
            get
            {
                // Tests run from the project root in Unity and from the test binary folder in .NET.
                string dir = Directory.GetCurrentDirectory();
                for (int i = 0; i < 8 && dir != null; i++, dir = Path.GetDirectoryName(dir))
                {
                    string candidate = Path.Combine(dir, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }

                Assert.Fail("Assets/StreamingAssets/Packages not found");
                return null;
            }
        }

        static IDictionary<string, object> Tree(string source, string name)
        {
            LuaState state = LuaState.Create();
            state.OpenBasicLibrary();
            state.OpenStringLibrary();
            state.OpenTableLibrary();
            state.OpenMathLibrary();
            LuaValue[] returned = state.DoStringAsync(source, name).AsTask().GetAwaiter().GetResult();
            Assert.That(returned.Length, Is.GreaterThan(0), $"{name} returns nothing");
            Assert.That(returned[0].TryRead(out LuaTable table), Is.True, $"{name} must return a table");
            var data = LuaData.ToTable(table, name);
            return data.Keys.ToDictionary(k => k, k => data.Raw(k));
        }

        static UtilityTypeSet LoadBase()
        {
            string folder = Path.Combine(PackagesFolder, "core.utilities");
            ModManifest manifest = ModManifest.Parse(File.ReadAllText(Path.Combine(folder, "manifest.toml")));
            Assert.That(manifest.Raw.TryGetValue("utilities", out object files), Is.True, "core.utilities lists no utilities files");
            var set = new UtilityTypeSet();
            foreach (string file in ((IList<object>)files).Cast<string>())
            {
                UtilityContentReader.Read(set, Tree(File.ReadAllText(Path.Combine(folder, file)), file), $"core.utilities: {file}");
            }

            return set;
        }

        static UtilityTypeSet Read(string source)
        {
            var set = new UtilityTypeSet();
            UtilityContentReader.Read(set, Tree(source, "test.lua"), "test: test.lua");
            return set;
        }

        static void AssertSame(object expected, object actual, string what)
        {
            foreach (FieldInfo field in expected.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object e = field.GetValue(expected), a = field.GetValue(actual);
                if (e is IEnumerable list && !(e is string))
                {
                    Assert.That(((IEnumerable)a).Cast<object>().ToList(), Is.EqualTo(list.Cast<object>().ToList()), $"{what}: {field.Name}");
                }
                else
                {
                    Assert.That(a, Is.EqualTo(e), $"{what}: {field.Name}");
                }
            }
        }

        [Test]
        public void TheShippedPackageGivesTheBuiltInTypes()
        {
            UtilityTypeSet set = LoadBase();
            Assert.That(set.Lines.Select(l => l.Id).ToList(), Is.EqualTo(UtilityCatalog.BuiltInLines.Select(l => l.Id).ToList()), "line ids and order");
            Assert.That(set.Facilities.Select(f => f.Id).ToList(), Is.EqualTo(UtilityCatalog.BuiltInFacilities.Select(f => f.Id).ToList()), "facility ids and order");
            for (int i = 0; i < set.Lines.Count; i++)
            {
                AssertSame(UtilityCatalog.BuiltInLines[i], set.Lines[i], set.Lines[i].Id);
            }

            for (int i = 0; i < set.Facilities.Count; i++)
            {
                AssertSame(UtilityCatalog.BuiltInFacilities[i], set.Facilities[i], set.Facilities[i].Id);
            }
        }

        [Test]
        public void UseSwapsTheTypesInPlayAndFallsBackOnTheBuiltInTable()
        {
            try
            {
                int version = UtilityCatalog.Version;
                UtilityTypeSet set = LoadBase();
                set.Add(new LineType { Id = "mod.cable", Name = "Mod cable", Kind = UtilityKind.Power, Layer = UtilityLayer.PowerLowVoltage, Rating = 4, Capacity = 1 });
                UtilityCatalog.Use(set);
                Assert.That(UtilityCatalog.FromPackages, Is.True);
                Assert.That(UtilityCatalog.Version, Is.GreaterThan(version));
                Assert.That(UtilityCatalog.Line("mod.cable"), Is.Not.Null);
                Assert.That(UtilityCatalog.Facility("power.substation").Capacity, Is.EqualTo(40_000_000));

                UtilityCatalog.Use(new UtilityTypeSet());
                Assert.That(UtilityCatalog.FromPackages, Is.False, "no types at all: the built-in table stays");
                Assert.That(UtilityCatalog.Line("mod.cable"), Is.Null);
                Assert.That(UtilityCatalog.Lines, Is.SameAs(UtilityCatalog.BuiltInLines));
            }
            finally
            {
                UtilityCatalog.UseBuiltIn();
            }
        }

        [Test]
        public void TheShippedPackageGivesTheBuiltInModuleSizesAndGalleries()
        {
            UtilityTypeSet set = LoadBase();
            foreach (KeyValuePair<UtilityKind, ushort[]> built in UtilityCatalog.BuiltInModuleSizes)
            {
                Assert.That(set.ModuleSizes.ContainsKey(built.Key), Is.True, built.Key + " has module sizes");
                Assert.That(set.ModuleSizes[built.Key], Is.EqualTo(built.Value), built.Key + " module sizes");
            }

            Assert.That(set.ModuleSizes.Count, Is.EqualTo(UtilityCatalog.BuiltInModuleSizes.Count));
            Assert.That(set.Galleries.Select(g => g.Id).ToList(), Is.EqualTo(Core.Underground.UtilityGalleries.BuiltInTypes.Select(g => g.Id).ToList()));
            for (int i = 0; i < set.Galleries.Count; i++)
            {
                AssertSame(Core.Underground.UtilityGalleries.BuiltInTypes[i], set.Galleries[i], set.Galleries[i].Id);
            }
        }

        [Test]
        public void AModAddsModuleSizesAndGalleriesAndUseSwapsThem()
        {
            try
            {
                UtilityTypeSet set = LoadBase();
                UtilityContentReader.Read(set, Tree(
                    "return { module_sizes = { water = { 150, 400 } }, galleries = { " +
                    "{ id = 'mod.deep', name = 'Deep gallery', inner_width = 3, inner_height = 3, space = 30, cost_per_metre = 9000, order = 40 }, " +
                    "{ id = 'gallery.compact', name = 'Compact utility gallery', inner_width = 1.8, inner_height = 2.1, space = 9, cost_per_metre = 3500, order = 20 } } }",
                    "mod.lua"), "mod: mod.lua");
                Assert.That(set.ModuleSizes[UtilityKind.Water], Is.EqualTo(new List<ushort> { 100, 150, 200, 300, 400 }), "a size is added once, after the others");
                Assert.That(set.Galleries.Count, Is.EqualTo(4));
                Assert.That(set.Galleries.First(g => g.Id == "gallery.compact").Space, Is.EqualTo(9), "a known id is retuned in place");

                UtilityCatalog.Use(set);
                Assert.That(UtilityCatalog.ModuleSizes(UtilityKind.Water), Is.EqualTo(new ushort[] { 100, 150, 200, 300, 400 }));
                Assert.That(UtilityCatalog.ModuleSizes(UtilityKind.Power), Is.EqualTo(new ushort[] { 4, 150 }));
                Assert.That(Core.Underground.UtilityGalleries.Type("mod.deep").CostCentsPerMetre, Is.EqualTo(900_000));
                Assert.That(Core.Underground.UtilityGalleries.MenuOrder(), Is.EqualTo(new List<string> { "gallery.standard", "gallery.compact", "gallery.twin", "mod.deep" }));

                UtilityCatalog.UseBuiltIn();
                Assert.That(UtilityCatalog.ModuleSizes(UtilityKind.Water), Is.EqualTo(new ushort[] { 100, 150, 200, 300 }));
                Assert.That(Core.Underground.UtilityGalleries.Type("mod.deep"), Is.Null);
            }
            finally
            {
                UtilityCatalog.UseBuiltIn();
            }
        }

        [Test]
        public void BadModuleSizesAndGalleriesAreRefused()
        {
            Assert.Throws<UtilityContentReader.ContentException>(() => Read("return { module_sizes = { radio = { 5 } } }"));
            Assert.Throws<UtilityContentReader.ContentException>(() => Read("return { module_sizes = { water = { 0 } } }"));
            Assert.Throws<UtilityContentReader.ContentException>(() => Read("return { module_sizes = { water = { 1.5 } } }"));
            Assert.Throws<UtilityContentReader.ContentException>(() => Read("return { galleries = { { id = 'x', name = 'X', space = 4 } } }"));
            Assert.Throws<UtilityContentReader.ContentException>(() => Read("return { galleries = { { id = 'x', name = 'X', inner_width = 2, inner_height = 2, space = 0 } } }"));
        }

        [Test]
        public void AModAddsTypesAndRetunesBaseOnesInPlace()
        {
            UtilityTypeSet set = LoadBase();
            int lines = set.Lines.Count, at = set.Facilities.ToList().FindIndex(f => f.Id == "power.substation");
            UtilityContentReader.Read(set, Tree(@"return {
                lines = {
                  { id = 'mod.power.mv_cable_20', name = 'Medium-voltage cable, 20 kV', kind = 'power', layer = 'power_medium_voltage',
                    rating = 200, capacity = 9000000, cost_per_km = 170000 },
                  { id = 'mod.water.pipe_250', name = 'Water main, {0} mm', kind = 'water', layer = 'water_distribution', rating = 250, cost_per_km = 300000 },
                },
                facilities = {
                  { id = 'power.substation', name = 'Substation, 60/15 kV, 2 × 31.5 MVA', kind = 'power', layer = 'power_high_voltage',
                    role = 'transformer', rating = 600, low_rating = 150, capacity = 63000000, size = 55, cost = 5500000.5 },
                  { id = 'mod.radio.mast', name = 'Rooftop mast', kind = 'radio', layer = 'telecom_radio', role = 'transmitter',
                    size = 3, technologies = { 'lte' }, power_watts = 800, model = 'mod.cables/rooftop-mast' },
                },
              }", "mod.lua"), "mod.cables: mod.lua");

            Assert.That(set.Lines.Count, Is.EqualTo(lines + 2));
            LineType mv = set.Lines.Single(l => l.Id == "mod.power.mv_cable_20");
            Assert.That(mv.LossMmPerKmAtCapacity, Is.EqualTo(Transmission.LossPpmPerKm(200)), "power losses follow the voltage");
            Assert.That(mv.CostCentsPerKm, Is.EqualTo(17_000_000));
            Assert.That(mv.NameArgument, Is.EqualTo(0));
            LineType pipe = set.Lines.Single(l => l.Id == "mod.water.pipe_250");
            Assert.That(pipe.Capacity, Is.EqualTo(UtilityCatalog.PipeCapacityMlPerS(250)), "a pipe's capacity comes from its diameter");
            Assert.That(pipe.LossMmPerKmAtCapacity, Is.EqualTo(UtilityCatalog.PipeLossMmPerKm(250)));
            Assert.That(pipe.NameArgument, Is.EqualTo(250));

            FacilityType sub = set.Facilities[at];
            Assert.That(sub.Id, Is.EqualTo("power.substation"), "a base type retuned stays where it stood");
            Assert.That(sub.Capacity, Is.EqualTo(63_000_000));
            Assert.That(sub.CostCents, Is.EqualTo(550_000_050));
            FacilityType mast = set.Facilities.Last();
            Assert.That(mast.Id, Is.EqualTo("mod.radio.mast"));
            Assert.That(mast.Technologies, Is.EqualTo(new[] { TelecomTechnology.Lte }));
            Assert.That(mast.Model, Is.EqualTo("mod.cables/rooftop-mast"));
            Assert.That(mast.Boreholes, Is.EqualTo(1), "defaults as in the code");
        }

        [Test]
        public void BadDataIsRefusedAndAddsNothing()
        {
            void Refused(string body, string message)
            {
                var set = new UtilityTypeSet();
                var e = Assert.Throws<UtilityContentReader.ContentException>(() =>
                    UtilityContentReader.Read(set, Tree("return { " + body + " }", "bad.lua"), "bad: bad.lua"));
                Assert.That(e.Message, Does.Contain(message));
                Assert.That(set.IsEmpty, Is.True, "a broken file adds nothing");
            }

            const string Line = "id = 'x.cable', name = 'X', kind = 'power', layer = 'power_low_voltage', rating = 4";
            Refused("lines = { { " + Line + " } }", "'capacity' is needed");
            Refused("lines = { { " + Line + ", capacity = 1 }, { id = 'x.y', name = 'Y', kind = 'power', layer = 'low', capacity = 1 } }", "'layer' must be one of");
            Refused("lines = { { " + Line + ", capacity = 1, colour = 'red' } }", "'colour' is not known");
            Refused("lines = { { " + Line + ", capacity = 1, kind = 'radio' } }", "kind cannot be radio");
            Refused("lines = { { " + Line + ", capacity = 1, id = 'X.Cable' } }", "may hold only");
            Refused("lines = { { " + Line + ", capacity = 1, id = '" + new string('a', 62) + "' } }", "longer than 61");
            Refused("facilities = { { id = 'x.sub', name = 'S', kind = 'power', layer = 'power_high_voltage', role = 'transformer', rating = 600, size = 10 } }", "'low_rating'");
            Refused("facilities = { { id = 'x.f', name = 'F', kind = 'water', layer = 'water_sources', role = 'producer' } }", "'size' is needed");
            Refused("facilities = { { id = 'x.m', name = 'M', kind = 'radio', layer = 'telecom_radio', role = 'transmitter', size = 2, technologies = { 'smoke' } } }", "not a telecom technology");
            Refused("pipes = { }", "'pipes' is not known");
        }

        [Test]
        public void EnumerationsAreWrittenInSnakeCase()
        {
            Assert.That(UtilityContentReader.Snake(nameof(UtilityLayer.PowerLowVoltage)), Is.EqualTo("power_low_voltage"));
            Assert.That(UtilityContentReader.Snake(nameof(TelecomTechnology.CableTv)), Is.EqualTo("cable_tv"));
            Assert.That(UtilityContentReader.Snake(nameof(FacilityRole.OutsideConnection)), Is.EqualTo("outside_connection"));
        }
    }
}
