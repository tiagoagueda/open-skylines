using System;
using System.Collections.Generic;
using System.Linq;
using Lua;
using Lua.Standard;
using NUnit.Framework;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The Unity-free half of plugin API level 2 (#587, docs/PLUGINS.md):
    /// the place queries' limits and order, and panel inputs (toggle,
    /// slider, input) as read from a draw function and kept by the game.
    /// Runs in Unity and in plain .NET.
    /// </summary>
    public class PluginApiLevel2PureTests
    {
        static PlaceRecord At(ulong id, double x, double z) => new PlaceRecord { Id = id, X = x, Z = z };

        [Test]
        public void PlacesComeNearestFirstThenById()
        {
            var found = new[] { At(9, 10, 0), At(3, 0, 10), At(5, 3, 4), At(1, 100, 0), At(2, -5, 0) };
            List<PlaceRecord> near = PluginPlaceRules.Nearest(found, 0, 0, 20, 10);
            Assert.That(near.Select(r => r.Id), Is.EqualTo(new ulong[] { 2, 5, 3, 9 }), "5 m, 5 m (id 2 before 5), then 10 m by id; 100 m is out");

            List<PlaceRecord> shuffled = PluginPlaceRules.Nearest(found.Reverse(), 0, 0, 20, 10);
            Assert.That(shuffled.Select(r => r.Id), Is.EqualTo(near.Select(r => r.Id)), "whatever order the simulation keeps them in");
            Assert.That(PluginPlaceRules.Nearest(found, 0, 0, 20, 2).Select(r => r.Id), Is.EqualTo(new ulong[] { 2, 5 }), "the limit keeps the nearest");
        }

        [TestCase(-1)]
        [TestCase(2001)]
        [TestCase(double.NaN)]
        public void ASearchReachesAtMostTwoKilometres(double radius)
        {
            var e = Assert.Throws<ArgumentException>(() => PluginPlaceRules.Radius(radius, "buildings"));
            Assert.That(e.Message, Does.Contain("radius"));
        }

        [TestCase(0)]
        [TestCase(501)]
        public void AQueryReturnsAtMostFiveHundredRecords(long limit)
        {
            Assert.Throws<ArgumentException>(() => PluginPlaceRules.Limit(limit, "buildings"));
            Assert.That(PluginPlaceRules.Limit(PluginPlaceRules.MaxLimit, "buildings"), Is.EqualTo(PluginPlaceRules.MaxLimit));
        }

        [Test]
        public void TheGridGivesWhatAFullScanGives()
        {
            var random = new Random(587);
            var all = new List<PlaceRecord>();
            var grid = new PlaceGrid();
            for (int i = 0; i < 3000; i++)
            {
                // Clustered and spread, on and off cell edges, negative too.
                double x = i % 3 == 0 ? random.Next(-20, 20) * PlaceGrid.CellSize : random.NextDouble() * 6000 - 3000;
                double z = i % 5 == 0 ? random.Next(-20, 20) * PlaceGrid.CellSize : random.NextDouble() * 6000 - 3000;
                PlaceRecord r = At((ulong)(i * 7 + 1), x, z);
                r.Tag = random.NextDouble() * 40; // its reach
                all.Add(r);
                grid.Add(r, (double)r.Tag);
            }

            for (int k = 0; k < 300; k++)
            {
                double x = random.NextDouble() * 7000 - 3500, z = random.NextDouble() * 7000 - 3500;
                double radius = k % 10 == 0 ? 0 : random.NextDouble() * PluginPlaceRules.MaxRadius;
                int limit = 1 + random.Next(PluginPlaceRules.MaxLimit);
                List<PlaceRecord> full = PluginPlaceRules.Nearest(all, x, z, radius, limit);
                List<PlaceRecord> fast = grid.Nearest(x, z, radius, limit, out int scanned);
                Assert.That(fast.Select(r => r.Id), Is.EqualTo(full.Select(r => r.Id)), $"around {x}, {z}, {radius} m");
                Assert.That(scanned, Is.LessThanOrEqualTo(all.Count));

                // Everything whose reach covers the point is among the point's own candidates.
                var covering = all.Where(r => PluginPlaceRules.Within(x, z, (double)r.Tag, r.X, r.Z)).Select(r => r.Id).OrderBy(id => id);
                Assert.That(grid.Candidates(x, z, 0).Select(r => r.Id).Intersect(covering), Is.EqualTo(covering), "a point query misses nothing that covers it");
            }

            Assert.That(grid.Find(8).X, Is.EqualTo(all[1].X));
            Assert.That(grid.Find(2), Is.Null);
            Assert.That(grid.Candidates(0, 0, 100).Count, Is.LessThan(all.Count / 4), "a small search looks at a small part");
        }

        [Test]
        public void ARecordIsPlainData()
        {
            var r = At(7, 1.5, -2);
            r.Fields["zone"] = "residential";
            Dictionary<string, object> data = PluginPlaceRules.ToData(r);
            Assert.That(data["id"], Is.EqualTo(7d));
            Assert.That(data["x"], Is.EqualTo(1.5));
            Assert.That(data["zone"], Is.EqualTo("residential"));
        }

        // ---- panel inputs ----

        static List<PanelItem> Items(string source)
        {
            LuaState state = LuaState.Create();
            state.OpenBasicLibrary();
            state.OpenStringLibrary();
            state.OpenTableLibrary();
            state.OpenMathLibrary();
            LuaValue[] returned = state.DoStringAsync(source, "test.lua").AsTask().GetAwaiter().GetResult();
            return PluginPanelContent.ReadItems(returned.Length > 0 ? returned[0] : LuaValue.Nil, "p/x: draw");
        }

        [Test]
        public void InputsAreReadWithTheirDefaults()
        {
            List<PanelItem> items = Items(@"return {
                { type = 'toggle', id = 'mine', label = 'Only mine', value = true },
                { type = 'slider', id = 'radius', label = 'Radius', min = 50, max = 2000, step = 50, value = 512 },
                { type = 'input', id = 'name', label = 'Name', value = 'Rua', max_length = 10, on_change = function() end },
            }");
            Assert.That(items.Select(i => i.Kind), Is.EqualTo(new[] { PanelItemKind.Toggle, PanelItemKind.Slider, PanelItemKind.Input }));
            Assert.That(items.All(i => i.IsInput), Is.True);
            Assert.That(items[0].Default, Is.EqualTo(true));
            Assert.That(items[1].Default, Is.EqualTo(500d), "on the step");
            Assert.That(items[2].Default, Is.EqualTo("Rua"));
            Assert.That(items[2].OnChange.Type, Is.EqualTo(LuaValueType.Function));
            Assert.That(PluginPanelContent.Signature(items), Does.Contain("radius"));
        }

        [Test]
        public void WhatThePlayerSendsIsCheckedBeforeThePluginSeesIt()
        {
            List<PanelItem> items = Items(@"return {
                { type = 'toggle', id = 't', label = 'T' },
                { type = 'slider', id = 's', label = 'S', min = 0, max = 10, step = 2.5 },
                { type = 'input', id = 'i', label = 'I', max_length = 5 },
            }");
            Assert.That(PluginPanelContent.Normalise(items[0], "yes"), Is.EqualTo(false), "the wrong type gives the default");
            Assert.That(PluginPanelContent.Normalise(items[1], 99d), Is.EqualTo(10d));
            Assert.That(PluginPanelContent.Normalise(items[1], 3.9d), Is.EqualTo(5d));
            Assert.That(PluginPanelContent.Normalise(items[1], double.NaN), Is.EqualTo(0d));
            Assert.That(PluginPanelContent.Normalise(items[2], "ab\ncdefgh"), Is.EqualTo("abcde"), "no control characters, cut to its length");
            Assert.That(PluginPanelContent.Normalise(items[2], 12d), Is.EqualTo(string.Empty));
        }

        [TestCase("{ type = 'toggle', label = 'T' }", "'id'")]
        [TestCase("{ type = 'slider', id = 's', label = 'S', min = 5, max = 5 }", "greater than 'min'")]
        [TestCase("{ type = 'slider', id = 's', label = 'S', min = 0, max = 1, step = 2 }", "'step'")]
        [TestCase("{ type = 'input', id = 'i', label = 'I', max_length = 500 }", "'max_length'")]
        [TestCase("{ type = 'input', id = 'i', label = 'I', on_change = 3 }", "'on_change'")]
        [TestCase("{ type = 'toggle', id = 'a', label = 'A' }, { type = 'input', id = 'a', label = 'B' }", "used twice")]
        public void BrokenInputsSayWhatIsWrong(string lines, string expected)
        {
            var e = Assert.Throws<PanelContentException>(() => Items("return { " + lines + " }"));
            Assert.That(e.Message, Does.Contain(expected));
        }
    }
}
