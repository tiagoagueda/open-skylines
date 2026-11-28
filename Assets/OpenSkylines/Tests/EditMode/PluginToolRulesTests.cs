using NUnit.Framework;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Tests
{
    /// <summary>The Lua-free rules of plugins' tools (#366) and the permissions run-time tools register.</summary>
    public class PluginToolRulesTests
    {
        [TearDown]
        public void TearDown() => ToolPermissions.ClearRegistered();

        [TestCase("survey", true)]
        [TestCase("mark-area_2", true)]
        [TestCase("a", true)]
        [TestCase("", false)]
        [TestCase(null, false)]
        [TestCase("2fast", false)]
        [TestCase("_x", false)]
        [TestCase("Survey", false)]
        [TestCase("has space", false)]
        [TestCase("dotted.id", false)]
        [TestCase("slash/id", false)]
        public void ToolIds(string id, bool valid)
        {
            Assert.That(PluginToolRules.IsValidId(id), Is.EqualTo(valid));
        }

        [Test]
        public void ToolIdsHaveALimit()
        {
            Assert.That(PluginToolRules.IsValidId(new string('a', PluginToolRules.MaxIdLength)));
            Assert.That(PluginToolRules.IsValidId(new string('a', PluginToolRules.MaxIdLength + 1)), Is.False);
        }

        [Test]
        public void HudIdsNameThePackagePluginAndTool()
        {
            string id = PluginToolRules.HudId("someone.mod/survey", "spot");
            Assert.That(id, Is.EqualTo("plugin.someone.mod/survey/spot"));
            Assert.That(PluginToolRules.IsPluginTool(id));
            Assert.That(PluginToolRules.IsPluginTool("road.straight"), Is.False);
            Assert.That(PluginToolRules.IsPluginTool(null), Is.False);
        }

        [Test]
        public void ShapesAndTheirCallbacks()
        {
            Assert.That(PluginToolRules.TryParseShape("point", out PluginToolShape s) && s == PluginToolShape.Point);
            Assert.That(PluginToolRules.TryParseShape("line", out s) && s == PluginToolShape.Line);
            Assert.That(PluginToolRules.TryParseShape("area", out s) && s == PluginToolShape.Area);
            Assert.That(PluginToolRules.TryParseShape("Area", out _), Is.False, "lower case, like every word in a script");
            Assert.That(PluginToolRules.TryParseShape(null, out _), Is.False);
            Assert.That(PluginToolRules.Callback(PluginToolShape.Point), Is.EqualTo("on_click"));
            Assert.That(PluginToolRules.Callback(PluginToolShape.Line), Is.EqualTo("on_line"));
            Assert.That(PluginToolRules.Callback(PluginToolShape.Area), Is.EqualTo("on_area"));
        }

        [Test]
        public void AreasComeSquareToTheMapWhicheverWayTheyAreDragged()
        {
            PluginToolRules.AreaBounds(8, -2, 4, 6, out double minX, out double minZ, out double maxX, out double maxZ);
            Assert.That(new[] { minX, minZ, maxX, maxZ }, Is.EqualTo(new[] { 4.0, -2.0, 8.0, 6.0 }));
            PluginToolRules.AreaBounds(4, 6, 8, -2, out minX, out minZ, out maxX, out maxZ);
            Assert.That(new[] { minX, minZ, maxX, maxZ }, Is.EqualTo(new[] { 4.0, -2.0, 8.0, 6.0 }));
        }

        [Test]
        public void HoverIsAskedAgainOnlyAfterAMetre()
        {
            Assert.That(PluginToolRules.HoverMoved(0, 0, 0.5, 0.5), Is.False);
            Assert.That(PluginToolRules.HoverMoved(0, 0, 1, 0), Is.True, "exactly a metre");
            Assert.That(PluginToolRules.HoverMoved(10, 10, 10, 12), Is.True);
        }

        [Test]
        public void RunTimeToolsNameTheirOwnPermission()
        {
            const string id = "plugin.a.mod/p/zoner";
            Assert.That(ToolPermissions.For(id), Is.Null, "unknown tools need none");

            ToolPermissions.Register(id, Permissions.PlanningZone);
            Assert.That(ToolPermissions.For(id), Is.EqualTo(Permissions.PlanningZone));

            ToolPermissions.Register(id, "");
            Assert.That(ToolPermissions.For(id), Is.Null, "an empty permission needs none");

            // An exact registration wins over the game's prefixes.
            ToolPermissions.Register("road.mod-thing", null);
            Assert.That(ToolPermissions.For("road.mod-thing"), Is.Null);
            Assert.That(ToolPermissions.For("road.straight"), Is.EqualTo(Permissions.RoadsBuild));

            ToolPermissions.Unregister("road.mod-thing");
            Assert.That(ToolPermissions.For("road.mod-thing"), Is.EqualTo(Permissions.RoadsBuild));
            Assert.Throws<System.ArgumentException>(() => ToolPermissions.Register("", "x.y"));
        }
    }
}
