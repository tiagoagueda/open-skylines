using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Lua;

namespace OpenSkylines.Scripting
{
    /// <summary>A plugin's panel or what its draw function returned is malformed; the message is for the plugin's author.</summary>
    public sealed class PanelContentException : Exception
    {
        public PanelContentException(string message) : base(message)
        {
        }
    }

    /// <summary>What a line of a plugin panel is (docs/MODDING.md, "Plugin panels").</summary>
    public enum PanelItemKind
    {
        /// <summary>A section heading.</summary>
        Heading,
        /// <summary>A paragraph.</summary>
        Text,
        /// <summary>A label and a value: a number, money, a share, a length...</summary>
        Value,
        /// <summary>A label and a bar filled from 0 to 1.</summary>
        Bar,
        /// <summary>A button; its on_click runs as a player action.</summary>
        Button,
        /// <summary>A thin line between groups of lines.</summary>
        Separator,
        /// <summary>An on/off switch with a label (#587); the game keeps its value.</summary>
        Toggle,
        /// <summary>A number picked on a slider between a minimum and a maximum (#587); the game keeps its value.</summary>
        Slider,
        /// <summary>A line of text the player types (#587); the game keeps its value.</summary>
        Input,
    }

    /// <summary>
    /// One line of a plugin panel, read from the table its draw function
    /// returned. Texts are English and translated when shown, through the
    /// game's and the packages' language files, with <see cref="Args"/> put
    /// into the placeholders after translation.
    /// </summary>
    public sealed class PanelItem
    {
        public PanelItemKind Kind;

        /// <summary>Heading, text and button: the English text (a format string when <see cref="Args"/> is set). Value and bar: the label.</summary>
        public string Text = string.Empty;

        /// <summary>Values for the text's placeholders ({0}, {1}...): strings and numbers (double). Never null.</summary>
        public object[] Args = Array.Empty<object>();

        /// <summary>Value: the number; bar: the fill, from 0 to 1.</summary>
        public double Value;

        /// <summary>Value with format "text": the value as given (a name, words the plugin chose), shown untranslated.</summary>
        public string ValueText;

        /// <summary>Value: how the number is written (<see cref="PluginPanelContent.Formats"/>).</summary>
        public string Format = "number";

        /// <summary>Value and bar: "good", "warning", "bad" or null.</summary>
        public string Tone;

        /// <summary>A Lucide icon name shown before the line, or null.</summary>
        public string Icon;

        /// <summary>Button: whether it can be pressed. Text: whether it is drawn dim, as a note.</summary>
        public bool Enabled = true;

        /// <summary>Button: the Lua function run when it is pressed.</summary>
        public LuaValue OnClick = LuaValue.Nil;

        /// <summary>Toggle, slider and input: the id its value is kept and handed back under (in <c>inputs</c>).</summary>
        public string InputId;

        /// <summary>Toggle, slider and input: the value it starts with (bool, double or string) until the player changes it.</summary>
        public object Default;

        /// <summary>Slider: the smallest and largest value and the step (0 for any value).</summary>
        public double Min, Max = 1, Step;

        /// <summary>Input: the most characters it takes.</summary>
        public int MaxLength = PluginPanelContent.MaxInputLength;

        /// <summary>Toggle, slider and input: run with the new value and the panel's inputs when the player changes it, or Nil. It may not issue commands.</summary>
        public LuaValue OnChange = LuaValue.Nil;

        /// <summary>True for the kinds that keep a value.</summary>
        public bool IsInput => Kind == PanelItemKind.Toggle || Kind == PanelItemKind.Slider || Kind == PanelItemKind.Input;
    }

    /// <summary>
    /// A panel a plugin declares under <c>panels</c> in its table: an id, a
    /// title and a draw function that returns the panel's lines, called again
    /// every <see cref="RefreshSeconds"/> while the panel is open.
    /// </summary>
    public sealed class PluginPanelDefinition
    {
        public string Id;

        /// <summary>The title, English, translated when shown; also the toolbar button's tooltip.</summary>
        public string Title;

        /// <summary>A Lucide icon name for the panel's header, or null.</summary>
        public string Icon;

        /// <summary>How often the open panel is drawn again, in real seconds.</summary>
        public double RefreshSeconds = PluginPanelContent.DefaultRefreshSeconds;

        public LuaValue Draw = LuaValue.Nil;
    }

    /// <summary>
    /// Reads plugin panels and what their draw functions return. Uses nothing
    /// but the interpreter, so it is tested in plain .NET too.
    /// </summary>
    public static class PluginPanelContent
    {
        public const double DefaultRefreshSeconds = 1;
        public const double MinRefreshSeconds = 0.25;
        public const double MaxRefreshSeconds = 60;

        /// <summary>A panel shows at most this many lines.</summary>
        public const int MaxItems = 200;

        /// <summary>A plugin declares at most this many panels.</summary>
        public const int MaxPanels = 16;

        /// <summary>A text is cut to this many characters.</summary>
        public const int MaxTextLength = 1000;

        /// <summary>An input takes at most this many characters.</summary>
        public const int MaxInputLength = 200;

        /// <summary>The formats a value line understands.</summary>
        public static readonly IReadOnlyList<string> Formats = new[]
        {
            "number", "integer", "money", "percent", "length", "area", "speed", "temperature", "text",
        };

        static readonly string[] s_Types = { "heading", "text", "value", "bar", "button", "separator", "toggle", "slider", "input" };
        static readonly string[] s_Tones = { "good", "warning", "bad" };

        /// <summary>
        /// Reads a plugin's <c>panels</c> entry: nil (no panels) or a list of
        /// tables. <paramref name="where"/> names the plugin in messages.
        /// </summary>
        public static List<PluginPanelDefinition> ReadPanels(LuaValue panels, string where)
        {
            var result = new List<PluginPanelDefinition>();
            if (panels.Type == LuaValueType.Nil)
            {
                return result;
            }

            if (!panels.TryRead(out LuaTable list))
            {
                throw new PanelContentException($"{where}: 'panels' must be a list of tables");
            }

            int count = CheckList(list, $"{where}: panels");
            if (count > MaxPanels)
            {
                throw new PanelContentException($"{where}: at most {MaxPanels} panels, not {count}");
            }

            for (int i = 1; i <= count; i++)
            {
                string at = $"{where}: panels[{i}]";
                if (!list[(double)i].TryRead(out LuaTable t))
                {
                    throw new PanelContentException($"{at} must be a table");
                }

                var panel = new PluginPanelDefinition
                {
                    Id = RequiredString(t, "id", at),
                    Title = RequiredString(t, "title", at),
                    Icon = OptionalString(t, "icon", at),
                };
                if (!IsId(panel.Id))
                {
                    throw new PanelContentException($"{at}: 'id' may hold only lower-case letters, digits, '-' and '_'");
                }

                if (result.Exists(p => p.Id == panel.Id))
                {
                    throw new PanelContentException($"{at}: panel id '{panel.Id}' is used twice");
                }

                LuaValue refresh = t["refresh"];
                if (refresh.Type != LuaValueType.Nil)
                {
                    if (!refresh.TryRead(out double seconds) || double.IsNaN(seconds) || seconds < MinRefreshSeconds || seconds > MaxRefreshSeconds)
                    {
                        throw new PanelContentException($"{at}: 'refresh' must be a number of seconds from {MinRefreshSeconds.ToString(CultureInfo.InvariantCulture)} to {MaxRefreshSeconds.ToString(CultureInfo.InvariantCulture)}");
                    }

                    panel.RefreshSeconds = seconds;
                }

                panel.Draw = t["draw"];
                if (panel.Draw.Type != LuaValueType.Function)
                {
                    throw new PanelContentException($"{at}: 'draw' must be a function that returns the panel's lines");
                }

                result.Add(panel);
            }

            return result;
        }

        /// <summary>
        /// Reads what a draw function returned: a list whose entries are
        /// strings (a paragraph) or tables with a <c>type</c>. Nothing (nil)
        /// is an empty panel.
        /// </summary>
        public static List<PanelItem> ReadItems(LuaValue drawn, string where)
        {
            var items = new List<PanelItem>();
            if (drawn.Type == LuaValueType.Nil)
            {
                return items;
            }

            if (!drawn.TryRead(out LuaTable list))
            {
                throw new PanelContentException($"{where}: draw must return a list of lines");
            }

            int count = CheckList(list, where);
            if (count > MaxItems)
            {
                throw new PanelContentException($"{where}: a panel shows at most {MaxItems} lines, not {count}");
            }

            var inputIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 1; i <= count; i++)
            {
                PanelItem item = ReadItem(list[(double)i], $"{where}[{i}]");
                if (item.IsInput && !inputIds.Add(item.InputId))
                {
                    throw new PanelContentException($"{where}[{i}]: input id '{item.InputId}' is used twice in the panel");
                }

                items.Add(item);
            }

            return items;
        }

        static PanelItem ReadItem(LuaValue v, string at)
        {
            if (v.Type == LuaValueType.String && v.TryRead(out string plain))
            {
                return new PanelItem { Kind = PanelItemKind.Text, Text = Cut(plain) };
            }

            if (!v.TryRead(out LuaTable t))
            {
                throw new PanelContentException($"{at} must be a text or a table");
            }

            string type = RequiredString(t, "type", at);
            int kind = Array.IndexOf(s_Types, type);
            if (kind < 0)
            {
                throw new PanelContentException($"{at}: unknown type '{type}' (known: {string.Join(", ", s_Types)})");
            }

            var item = new PanelItem { Kind = (PanelItemKind)kind, Icon = OptionalString(t, "icon", at) };
            switch (item.Kind)
            {
                case PanelItemKind.Heading:
                case PanelItemKind.Text:
                    item.Text = Cut(RequiredString(t, "text", at));
                    item.Args = ReadArgs(t, at);
                    item.Enabled = !OptionalBool(t, "dim", at, false);
                    break;
                case PanelItemKind.Value:
                    item.Text = Cut(RequiredString(t, "label", at));
                    item.Args = ReadArgs(t, at);
                    item.Format = OptionalString(t, "format", at) ?? "number";
                    if (!Contains(Formats, item.Format))
                    {
                        throw new PanelContentException($"{at}: unknown format '{item.Format}' (known: {string.Join(", ", Formats)})");
                    }

                    if (item.Format == "text")
                    {
                        // A value that is already words or a name: shown as given.
                        LuaValue value = t["value"];
                        item.ValueText = value.Type == LuaValueType.String && value.TryRead(out string s)
                            ? Cut(s)
                            : throw new PanelContentException($"{at}: 'value' must be a text with format 'text'");
                    }
                    else
                    {
                        item.Value = RequiredNumber(t, "value", at);
                    }

                    item.Tone = ReadTone(t, at);
                    break;
                case PanelItemKind.Bar:
                    item.Text = Cut(RequiredString(t, "label", at));
                    item.Args = ReadArgs(t, at);
                    item.Value = Math.Max(0, Math.Min(1, RequiredNumber(t, "value", at)));
                    item.Tone = ReadTone(t, at);
                    break;
                case PanelItemKind.Button:
                    item.Text = Cut(RequiredString(t, "text", at));
                    item.Args = ReadArgs(t, at);
                    item.Enabled = OptionalBool(t, "enabled", at, true);
                    item.OnClick = t["on_click"];
                    if (item.OnClick.Type != LuaValueType.Function)
                    {
                        throw new PanelContentException($"{at}: a button needs 'on_click', a function");
                    }

                    break;
                case PanelItemKind.Separator:
                    break;
                case PanelItemKind.Toggle:
                case PanelItemKind.Slider:
                case PanelItemKind.Input:
                    ReadInput(item, t, at);
                    break;
            }

            return item;
        }

        static void ReadInput(PanelItem item, LuaTable t, string at)
        {
            item.InputId = RequiredString(t, "id", at);
            if (!IsId(item.InputId))
            {
                throw new PanelContentException($"{at}: 'id' may hold only lower-case letters, digits, '-' and '_'");
            }

            item.Text = Cut(RequiredString(t, "label", at));
            item.Args = ReadArgs(t, at);
            item.Enabled = OptionalBool(t, "enabled", at, true);
            item.OnChange = t["on_change"];
            if (item.OnChange.Type != LuaValueType.Nil && item.OnChange.Type != LuaValueType.Function)
            {
                throw new PanelContentException($"{at}: 'on_change' must be a function");
            }

            switch (item.Kind)
            {
                case PanelItemKind.Toggle:
                    item.Default = OptionalBool(t, "value", at, false);
                    break;
                case PanelItemKind.Slider:
                    item.Min = RequiredNumber(t, "min", at);
                    item.Max = RequiredNumber(t, "max", at);
                    if (!(item.Max > item.Min))
                    {
                        throw new PanelContentException($"{at}: 'max' must be greater than 'min'");
                    }

                    item.Step = t["step"].Type == LuaValueType.Nil ? 0 : RequiredNumber(t, "step", at);
                    if (item.Step < 0 || item.Step > item.Max - item.Min)
                    {
                        throw new PanelContentException($"{at}: 'step' must be from 0 to max - min");
                    }

                    item.Default = Normalise(item, t["value"].Type == LuaValueType.Nil ? item.Min : RequiredNumber(t, "value", at));
                    break;
                default:
                    LuaValue max = t["max_length"];
                    if (max.Type != LuaValueType.Nil)
                    {
                        double m = RequiredNumber(t, "max_length", at);
                        if (m < 1 || m > MaxInputLength || m != Math.Floor(m))
                        {
                            throw new PanelContentException($"{at}: 'max_length' must be a whole number from 1 to {MaxInputLength}");
                        }

                        item.MaxLength = (int)m;
                    }

                    item.Default = Normalise(item, OptionalString(t, "value", at) ?? string.Empty);
                    break;
            }
        }

        /// <summary>
        /// A value for an input as the game keeps it: a toggle's a bool, a
        /// slider's a double clamped to its range and snapped to its step, an
        /// input's a string cut to its length. Anything else, or the wrong
        /// type, gives the input's default. The player's UI sends what it
        /// likes; this is what reaches the plugin.
        /// </summary>
        public static object Normalise(PanelItem item, object value)
        {
            switch (item.Kind)
            {
                case PanelItemKind.Toggle:
                    return value is bool b ? b : item.Default ?? false;
                case PanelItemKind.Slider:
                {
                    if (!(value is double d) || double.IsNaN(d) || double.IsInfinity(d)) return item.Default ?? item.Min;
                    if (item.Step > 0) d = item.Min + Math.Round((d - item.Min) / item.Step, MidpointRounding.AwayFromZero) * item.Step;
                    return Math.Max(item.Min, Math.Min(item.Max, d));
                }
                case PanelItemKind.Input:
                {
                    if (!(value is string s)) return item.Default ?? string.Empty;
                    var clean = new StringBuilder(Math.Min(s.Length, item.MaxLength));
                    foreach (char c in s)
                    {
                        if (clean.Length >= item.MaxLength) break;
                        if (!char.IsControl(c)) clean.Append(c);
                    }

                    return clean.ToString();
                }
                default:
                    return null;
            }
        }

        /// <summary>
        /// A text that changes exactly when what the lines show changes (not
        /// their on_click functions, which are new every draw), so the panel
        /// is rebuilt only then.
        /// </summary>
        public static string Signature(IReadOnlyList<PanelItem> items)
        {
            var b = new StringBuilder();
            foreach (PanelItem item in items)
            {
                b.Append((int)item.Kind).Append('\u001f').Append(item.Text).Append('\u001f')
                    .Append(item.Value.ToString("R", CultureInfo.InvariantCulture)).Append('\u001f')
                    .Append(item.Format).Append('\u001f').Append(item.Tone).Append('\u001f')
                    .Append(item.Icon).Append('\u001f').Append(item.ValueText).Append('\u001f').Append(item.Enabled ? '1' : '0')
                    .Append('\u001f').Append(item.InputId).Append('\u001f').Append(Show(item.Default)).Append('\u001f')
                    .Append(item.Min.ToString("R", CultureInfo.InvariantCulture)).Append('\u001f').Append(item.Max.ToString("R", CultureInfo.InvariantCulture))
                    .Append('\u001f').Append(item.Step.ToString("R", CultureInfo.InvariantCulture)).Append('\u001f').Append(item.MaxLength);
                foreach (object arg in item.Args)
                {
                    b.Append('\u001f').Append(arg is double d ? d.ToString("R", CultureInfo.InvariantCulture) : arg as string);
                }

                b.Append('\u001e');
            }

            return b.ToString();
        }

        static string Show(object v) => v is double d ? d.ToString("R", CultureInfo.InvariantCulture) : v is bool b ? (b ? "true" : "false") : v as string;

        /// <summary>Whether <paramref name="id"/> is a valid panel id: lower-case letters, digits, '-' and '_'.</summary>
        public static bool IsId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64)
            {
                return false;
            }

            foreach (char c in id)
            {
                if (!(c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || c == '-' || c == '_'))
                {
                    return false;
                }
            }

            return true;
        }

        static object[] ReadArgs(LuaTable t, string at)
        {
            LuaValue v = t["args"];
            if (v.Type == LuaValueType.Nil)
            {
                return Array.Empty<object>();
            }

            if (!v.TryRead(out LuaTable list))
            {
                throw new PanelContentException($"{at}: 'args' must be a list of texts and numbers");
            }

            int count = CheckList(list, $"{at}: args");
            var args = new object[count];
            for (int i = 1; i <= count; i++)
            {
                LuaValue a = list[(double)i];
                if (a.Type == LuaValueType.String && a.TryRead(out string s))
                {
                    args[i - 1] = Cut(s);
                }
                else if (a.Type == LuaValueType.Number && a.TryRead(out double d) && !double.IsNaN(d) && !double.IsInfinity(d))
                {
                    args[i - 1] = d;
                }
                else
                {
                    throw new PanelContentException($"{at}: args[{i}] must be a text or a number");
                }
            }

            return args;
        }

        static string ReadTone(LuaTable t, string at)
        {
            string tone = OptionalString(t, "tone", at);
            if (tone != null && Array.IndexOf(s_Tones, tone) < 0)
            {
                throw new PanelContentException($"{at}: unknown tone '{tone}' (known: {string.Join(", ", s_Tones)})");
            }

            return tone;
        }

        /// <summary>Checks that a table is a plain list (keys 1..n) and returns its length.</summary>
        static int CheckList(LuaTable list, string at)
        {
            int length = list.ArrayLength;
            foreach (KeyValuePair<LuaValue, LuaValue> pair in list)
            {
                if (!(pair.Key.TryRead(out double index) && index >= 1 && index <= length && index == Math.Floor(index)))
                {
                    throw new PanelContentException($"{at} must be a list (entries 1, 2, 3...), not a table with names");
                }
            }

            return length;
        }

        static string RequiredString(LuaTable t, string key, string at)
        {
            LuaValue v = t[key];
            if (v.Type != LuaValueType.String || !v.TryRead(out string s) || s.Length == 0)
            {
                throw new PanelContentException($"{at}: '{key}' must be a non-empty text");
            }

            return s;
        }

        static string OptionalString(LuaTable t, string key, string at)
        {
            LuaValue v = t[key];
            if (v.Type == LuaValueType.Nil)
            {
                return null;
            }

            return v.Type == LuaValueType.String && v.TryRead(out string s) && s.Length > 0
                ? s
                : throw new PanelContentException($"{at}: '{key}' must be a non-empty text");
        }

        static double RequiredNumber(LuaTable t, string key, string at)
        {
            LuaValue v = t[key];
            return v.Type == LuaValueType.Number && v.TryRead(out double d) && !double.IsNaN(d) && !double.IsInfinity(d)
                ? d
                : throw new PanelContentException($"{at}: '{key}' must be a number");
        }

        static bool OptionalBool(LuaTable t, string key, string at, bool fallback)
        {
            LuaValue v = t[key];
            if (v.Type == LuaValueType.Nil)
            {
                return fallback;
            }

            return v.TryRead(out bool b) ? b : throw new PanelContentException($"{at}: '{key}' must be true or false");
        }

        static string Cut(string s) => s.Length <= MaxTextLength ? s : s.Substring(0, MaxTextLength);

        static bool Contains(IReadOnlyList<string> list, string value)
        {
            foreach (string s in list)
            {
                if (s == value) return true;
            }

            return false;
        }
    }
}
