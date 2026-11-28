using System.Collections.Generic;
using Lua;
using Lua.Standard;
using NUnit.Framework;
using OpenSkylines.Scripting;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Plugin panels (#367, docs/MODDING.md "Plugin panels"): how a plugin's
    /// <c>panels</c> and the lines a draw function returns are read. Needs
    /// only the interpreter, so it runs in Unity and in plain .NET.
    /// </summary>
    public class PluginPanelContentTests
    {
        static LuaValue Eval(string source)
        {
            LuaState state = LuaState.Create();
            state.OpenBasicLibrary();
            state.OpenStringLibrary();
            state.OpenTableLibrary();
            state.OpenMathLibrary();
            LuaValue[] returned = state.DoStringAsync(source, "test.lua").AsTask().GetAwaiter().GetResult();
            return returned.Length > 0 ? returned[0] : LuaValue.Nil;
        }

        static List<PanelItem> Items(string source) => PluginPanelContent.ReadItems(Eval(source), "p/hello: draw");

        static string ItemsError(string source) =>
            Assert.Throws<PanelContentException>(() => Items(source)).Message;

        static string PanelsError(string source) =>
            Assert.Throws<PanelContentException>(() => PluginPanelContent.ReadPanels(Eval(source), "p: plugins/hello.lua")).Message;

        [Test]
        public void NoPanelsIsAnEmptyList()
        {
            Assert.That(PluginPanelContent.ReadPanels(LuaValue.Nil, "p"), Is.Empty);
        }

        [Test]
        public void APanelIsReadWithItsDefaults()
        {
            List<PluginPanelDefinition> panels = PluginPanelContent.ReadPanels(Eval(@"return {
                { id = 'summary', title = 'City summary', icon = 'chart-column', draw = function() return {} end },
                { id = 'fast', title = 'Fast', refresh = 0.5, draw = function() end },
            }"), "p");

            Assert.That(panels.Count, Is.EqualTo(2));
            Assert.That(panels[0].Id, Is.EqualTo("summary"));
            Assert.That(panels[0].Title, Is.EqualTo("City summary"));
            Assert.That(panels[0].Icon, Is.EqualTo("chart-column"));
            Assert.That(panels[0].RefreshSeconds, Is.EqualTo(PluginPanelContent.DefaultRefreshSeconds));
            Assert.That(panels[0].Draw.Type, Is.EqualTo(LuaValueType.Function));
            Assert.That(panels[1].Icon, Is.Null);
            Assert.That(panels[1].RefreshSeconds, Is.EqualTo(0.5));
        }

        [Test]
        public void MalformedPanelsAreRefusedWithAMessageForTheAuthor()
        {
            Assert.That(PanelsError("return 'x'"), Does.Contain("'panels' must be a list"));
            Assert.That(PanelsError("return { a = { id = 'a', title = 'A', draw = function() end } }"), Does.Contain("must be a list"));
            Assert.That(PanelsError("return { { title = 'A', draw = function() end } }"), Does.Contain("panels[1]: 'id'"));
            Assert.That(PanelsError("return { { id = 'Big Id', title = 'A', draw = function() end } }"), Does.Contain("lower-case"));
            Assert.That(PanelsError("return { { id = 'a', draw = function() end } }"), Does.Contain("'title'"));
            Assert.That(PanelsError("return { { id = 'a', title = 'A' } }"), Does.Contain("'draw' must be a function"));
            Assert.That(PanelsError("return { { id = 'a', title = 'A', refresh = 0, draw = function() end } }"), Does.Contain("'refresh'"));
            Assert.That(PanelsError(@"return {
                { id = 'a', title = 'A', draw = function() end },
                { id = 'a', title = 'B', draw = function() end } }"), Does.Contain("used twice"));
        }

        [Test]
        public void EveryKindOfLineIsRead()
        {
            List<PanelItem> items = Items(@"return {
                'A plain paragraph',
                { type = 'heading', text = 'Money', icon = 'coins' },
                { type = 'text', text = '{0} homes in {1}', args = { 12, 'Lisbon' }, dim = true },
                { type = 'value', label = 'Balance', value = 1250.5, format = 'money', tone = 'good' },
                { type = 'value', label = 'Mayor', value = 'Ana', format = 'text' },
                { type = 'bar', label = 'Power', value = 1.7, tone = 'warning' },
                { type = 'separator' },
                { type = 'button', text = 'Slow down', enabled = false, on_click = function() end },
            }");

            Assert.That(items.Count, Is.EqualTo(8));
            Assert.That(items[0].Kind, Is.EqualTo(PanelItemKind.Text));
            Assert.That(items[0].Text, Is.EqualTo("A plain paragraph"));
            Assert.That(items[1].Kind, Is.EqualTo(PanelItemKind.Heading));
            Assert.That(items[1].Icon, Is.EqualTo("coins"));
            Assert.That(items[2].Args, Is.EqualTo(new object[] { 12.0, "Lisbon" }));
            Assert.That(items[2].Enabled, Is.False, "dim text");
            Assert.That(items[3].Kind, Is.EqualTo(PanelItemKind.Value));
            Assert.That(items[3].Value, Is.EqualTo(1250.5));
            Assert.That(items[3].Format, Is.EqualTo("money"));
            Assert.That(items[3].Tone, Is.EqualTo("good"));
            Assert.That(items[4].ValueText, Is.EqualTo("Ana"));
            Assert.That(items[5].Kind, Is.EqualTo(PanelItemKind.Bar));
            Assert.That(items[5].Value, Is.EqualTo(1.0), "a bar is clamped to 0..1");
            Assert.That(items[6].Kind, Is.EqualTo(PanelItemKind.Separator));
            Assert.That(items[7].Kind, Is.EqualTo(PanelItemKind.Button));
            Assert.That(items[7].Enabled, Is.False);
            Assert.That(items[7].OnClick.Type, Is.EqualTo(LuaValueType.Function));
        }

        [Test]
        public void NothingIsAnEmptyPanel()
        {
            Assert.That(PluginPanelContent.ReadItems(LuaValue.Nil, "p"), Is.Empty);
            Assert.That(Items("return {}"), Is.Empty);
        }

        [Test]
        public void MalformedLinesAreRefusedWithAMessageForTheAuthor()
        {
            Assert.That(ItemsError("return 3"), Does.Contain("must return a list"));
            Assert.That(ItemsError("return { 3 }"), Does.Contain("[1] must be a text or a table"));
            Assert.That(ItemsError("return { { type = 'chart' } }"), Does.Contain("unknown type 'chart'").And.Contain("button"));
            Assert.That(ItemsError("return { { type = 'button', text = 'Go' } }"), Does.Contain("on_click"));
            Assert.That(ItemsError("return { { type = 'value', label = 'X', value = 'many' } }"), Does.Contain("'value' must be a number"));
            Assert.That(ItemsError("return { { type = 'value', label = 'X', value = 1, format = 'furlongs' } }"), Does.Contain("unknown format"));
            Assert.That(ItemsError("return { { type = 'bar', label = 'X', value = 1, tone = 'pink' } }"), Does.Contain("unknown tone"));
            Assert.That(ItemsError("return { { type = 'text', text = 'X', args = { {} } } }"), Does.Contain("args[1]"));
            Assert.That(ItemsError("return { { type = 'text' } }"), Does.Contain("'text'"));
        }

        [Test]
        public void APanelHasALimitOfLines()
        {
            string tooMany = $"local t = {{}} for i = 1, {PluginPanelContent.MaxItems + 1} do t[i] = 'x' end return t";
            Assert.That(ItemsError(tooMany), Does.Contain("at most"));
            Assert.That(Items($"local t = {{}} for i = 1, {PluginPanelContent.MaxItems} do t[i] = 'x' end return t").Count, Is.EqualTo(PluginPanelContent.MaxItems));
        }

        [Test]
        public void LongTextsAreCut()
        {
            List<PanelItem> items = Items($"return {{ string.rep('a', {PluginPanelContent.MaxTextLength + 50}) }}");
            Assert.That(items[0].Text.Length, Is.EqualTo(PluginPanelContent.MaxTextLength));
        }

        [Test]
        public void TheSignatureFollowsWhatIsShownNotTheClickFunctions()
        {
            const string Draw = "return { 'Hello', { type = 'value', label = 'X', value = {0} }, { type = 'button', text = 'Go', on_click = function() end } }";
            string a = PluginPanelContent.Signature(Items(Draw.Replace("{0}", "1")));
            string again = PluginPanelContent.Signature(Items(Draw.Replace("{0}", "1")));
            string changed = PluginPanelContent.Signature(Items(Draw.Replace("{0}", "2")));

            Assert.That(again, Is.EqualTo(a), "a new on_click function every draw does not rebuild the panel");
            Assert.That(changed, Is.Not.EqualTo(a));
        }

        [Test]
        public void PanelIdsAreLowerCaseWords()
        {
            Assert.That(PluginPanelContent.IsId("city-summary_2"), Is.True);
            Assert.That(PluginPanelContent.IsId(""), Is.False);
            Assert.That(PluginPanelContent.IsId("Summary"), Is.False);
            Assert.That(PluginPanelContent.IsId("a/b"), Is.False);
        }
    }
}
