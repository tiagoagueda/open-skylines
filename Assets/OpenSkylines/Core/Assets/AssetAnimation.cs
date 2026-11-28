using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// What drives a living animation: a value from the simulation, 0 to 1
    /// (<see cref="AnimationInputs.Value"/>). Named in asset.toml by
    /// <see cref="AssetAnimation.DriverName"/>.
    /// </summary>
    public enum AnimationDriver : byte
    {
        /// <summary>A name the game does not know (a newer package): the part stays still, the effect stays off.</summary>
        Unknown,

        /// <summary>"clock": always on; the movement clock turns it (sails, fans, a water wheel).</summary>
        Clock,

        /// <summary>"wind": wind strength, 0 calm to 1 a gale (flags, windsocks, vanes, trees swaying).</summary>
        Wind,

        /// <summary>"use": how much the building is in use, 0 empty to 1 full or working (smoke, steam, cranes).</summary>
        Use,

        /// <summary>"time": the time of day, 0 at midnight to 1 at the next.</summary>
        Time,

        /// <summary>"hours": whether the place is open, 0 shut to 1 open, easing at opening and closing (shutters, doors, barriers, fountains).</summary>
        Hours,

        /// <summary>"season": the time of year, 0 on 1 January to 1 on the next (the southern hemisphere half a year on): leaves, snow.</summary>
        Season,

        /// <summary>
        /// "bridge": how open the movable bridge the part belongs to is, 0 shut to
        /// 1 open (#39: bascule leaves, a swing span, a lift span). Each instance's
        /// own, from the simulation's movable bridges; 0 in <see cref="AnimationInputs"/>.
        /// </summary>
        Bridge,
    }

    /// <summary>An effect drawn at a named point: <c>"smoke:chimney-1"</c> or <c>"water:basin:hours"</c>.</summary>
    public readonly struct AnimationEffect
    {
        /// <summary>What it shows (<see cref="AssetAnimation.Effects"/>): smoke, steam, water, shimmer.</summary>
        public readonly string Effect;

        /// <summary>The point it comes from, a key of [animation-points].</summary>
        public readonly string Point;

        /// <summary>What turns it up and down; the effect's default when the file names none.</summary>
        public readonly AnimationDriver Driver;

        /// <summary>The driver as the file names it; empty when it names none (the default).</summary>
        public readonly string DriverName;

        public AnimationEffect(string effect, string point, string driverName = "")
        {
            Effect = effect ?? string.Empty;
            Point = point ?? string.Empty;
            DriverName = driverName ?? string.Empty;
            Driver = DriverName.Length == 0 ? AssetAnimation.DefaultDriver(Effect) : AssetAnimation.ParseDriver(DriverName);
        }

        /// <summary>As it is written in asset.toml.</summary>
        public override string ToString() => DriverName.Length == 0 ? $"{Effect}:{Point}" : $"{Effect}:{Point}:{DriverName}";
    }

    /// <summary>A moving part of the model, the glTF node of that name, and what drives it: <c>"vane:wind"</c>.</summary>
    public readonly struct AnimatedPart
    {
        /// <summary>The node's name, matched like moving parts are (<c>vane</c> also moves <c>vane.001</c>, <c>vane_left</c>).</summary>
        public readonly string Node;
        public readonly AnimationDriver Driver;

        /// <summary>The driver as the file names it.</summary>
        public readonly string DriverName;

        public AnimatedPart(string node, string driverName)
        {
            Node = node ?? string.Empty;
            DriverName = driverName ?? string.Empty;
            Driver = AssetAnimation.ParseDriver(DriverName);
        }

        public override string ToString() => $"{Node}:{DriverName}";
    }

    /// <summary>A named anchor in the model, metres in model axes (glTF: +Y up, the front faces +Z), like [lights].</summary>
    public readonly struct AnimationPoint
    {
        public readonly string Name;
        public readonly double X, Y, Z;

        public AnimationPoint(string name, double x, double y, double z)
        {
            Name = name ?? string.Empty;
            X = x;
            Y = y;
            Z = z;
        }

        /// <summary>One line of the asset editor: <c>chimney-1 = 22.5, 38.6, -12</c>.</summary>
        public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0} = {1:0.##}, {2:0.##}, {3:0.##}", Name, X, Y, Z);
    }

    /// <summary>
    /// The values that drive living animations at one moment, each 0 to 1,
    /// plus the movement clock's seconds for a turning part's phase. Read
    /// only from simulation state (the calendar, the weather, a building's
    /// use), never from chance in the view, so every player sees the same.
    /// </summary>
    public readonly struct AnimationInputs
    {
        /// <summary>Seconds of the movement clock.</summary>
        public readonly double Seconds;
        public readonly float Wind, Use, Time, Hours, Season;

        public AnimationInputs(double seconds, float wind, float use, float time, float hours, float season)
        {
            Seconds = seconds;
            Wind = Clamp(wind);
            Use = Clamp(use);
            Time = Clamp(time);
            Hours = Clamp(hours);
            Season = Clamp(season);
        }

        /// <summary>The value of one driver, 0 to 1; 1 for the clock (always on) and 0 for one the game does not know.</summary>
        public float Value(AnimationDriver driver) => driver switch
        {
            AnimationDriver.Clock => 1f,
            AnimationDriver.Wind => Wind,
            AnimationDriver.Use => Use,
            AnimationDriver.Time => Time,
            AnimationDriver.Hours => Hours,
            AnimationDriver.Season => Season,
            _ => 0f,
        };

        /// <summary>The same moment with a building's own use (occupancy, or whether its plant is working).</summary>
        public AnimationInputs WithUse(float use) => new AnimationInputs(Seconds, Wind, use, Time, Hours, Season);

        /// <summary>The same moment with the wind's strength.</summary>
        public AnimationInputs WithWind(float wind) => new AnimationInputs(Seconds, wind, Use, Time, Hours, Season);

        /// <summary>The same moment with a building's own opening (its firm's hours, <c>SiteOpenHours</c>; issue #384).</summary>
        public AnimationInputs WithHours(float hours) => new AnimationInputs(Seconds, Wind, Use, Time, hours, Season);

        /// <summary>
        /// The inputs at a calendar moment: the time of day and of year from the
        /// calendar, opening hours as public places keep them
        /// (<see cref="ModelMotion.PlaceOpen"/>). Wind and use come from the
        /// caller: the wind's strength from the weather
        /// (<see cref="OpenSkylines.Core.Sky.WindField.Now"/>), use from the
        /// building (buildings have no occupancy yet); they default to calm
        /// and in use.
        /// </summary>
        public static AnimationInputs At(long calendarMs, double seconds, float wind = 0f, float use = 1f, bool southernHemisphere = false)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            float time = (calendarMs - day * GameCalendar.MsPerDay) / (float)GameCalendar.MsPerDay;
            return new AnimationInputs(seconds, wind, use, time, ModelMotion.PlaceOpen(calendarMs), YearFraction(calendarMs, southernHemisphere));
        }

        /// <summary>How far through the year a calendar moment is, 0 on 1 January; half a year on south of the equator, so 0.5 is midsummer's side of the year everywhere.</summary>
        public static float YearFraction(long calendarMs, bool southernHemisphere = false)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            GameCalendar.CivilFromDays(day, out int year, out _, out _);
            long start = GameCalendar.DaysFromCivil(year, 1, 1);
            long length = GameCalendar.DaysFromCivil(year + 1, 1, 1) - start;
            double f = (day - start + (calendarMs - day * GameCalendar.MsPerDay) / (double)GameCalendar.MsPerDay) / length;
            if (southernHemisphere) f = (f + 0.5) % 1.0;
            return (float)f;
        }

        static float Clamp(float v) => float.IsNaN(v) ? 0f : Math.Max(0f, Math.Min(1f, v));
    }

    /// <summary>
    /// The living animations an asset declares (docs/ASSETS.md, "Asset
    /// animations"), from its <c>[animation]</c> and <c>[animation-points]</c>
    /// tables:
    /// <code>
    /// [animation]
    /// living = ["smoke:chimney-1", "water:basin:hours"]  # effect:point[:driver]
    /// parts = ["vane:wind", "shutter:hours"]             # glTF node:driver
    /// degradation = ["fire", "ageing"]                   # leave out for all, [] for none
    ///
    /// [animation-points]
    /// chimney-1 = [22.52, 38.6, -12.0]                   # metres, model axes
    /// </code>
    /// Only the keys: each effect (smoke, a fountain, a wind vane...) is drawn
    /// by its own view, which asks this class what to draw where and reads
    /// the driver's value from <see cref="AnimationInputs"/>. Effects and
    /// drivers the game does not know are kept (and written back) so a newer
    /// package still loads; the asset checks point them out.
    /// </summary>
    public sealed class AssetAnimation
    {
        public const string Table = "animation";
        public const string PointsTable = "animation-points";

        /// <summary>The effects the game knows, emitted at a point.</summary>
        public static readonly string[] Effects = { "smoke", "steam", "water", "shimmer" };

        /// <summary>The generic damage states an asset can show (planned), all of them unless it says otherwise.</summary>
        public static readonly string[] DegradationStates = { "fire", "flood", "ageing", "neglect" };

        static readonly Regex s_PointName = new Regex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);

        public List<AnimationEffect> Living = new List<AnimationEffect>();
        public List<AnimatedPart> Parts = new List<AnimatedPart>();
        public List<AnimationPoint> Points = new List<AnimationPoint>();

        /// <summary>The damage states it shows; null (the key left out) for all of them, empty for none.</summary>
        public List<string> Degradation;

        public bool IsEmpty => Living.Count == 0 && Parts.Count == 0 && Points.Count == 0 && Degradation == null;

        /// <summary>Whether it shows a damage state: all of them unless it lists some.</summary>
        public bool Shows(string state) => Degradation == null || Degradation.Contains(state);

        public static string DriverName(AnimationDriver driver) => driver == AnimationDriver.Unknown ? string.Empty : driver.ToString().ToLowerInvariant();

        /// <summary>The drivers by name: clock, wind, use, time, hours, season.</summary>
        public static IEnumerable<string> DriverNames =>
            Enum.GetValues(typeof(AnimationDriver)).Cast<AnimationDriver>().Where(d => d != AnimationDriver.Unknown).Select(DriverName);

        public static AnimationDriver ParseDriver(string name)
        {
            foreach (AnimationDriver d in Enum.GetValues(typeof(AnimationDriver)))
            {
                if (d != AnimationDriver.Unknown && DriverName(d) == name) return d;
            }

            return AnimationDriver.Unknown;
        }

        /// <summary>What drives an effect that names no driver: a fountain runs in opening hours; smoke, steam and shimmer while the building is in use.</summary>
        public static AnimationDriver DefaultDriver(string effect) => effect == "water" ? AnimationDriver.Hours : AnimationDriver.Use;

        public static bool IsValidPointName(string name) => name != null && s_PointName.IsMatch(name);

        /// <summary>Whether a glTF node's name is this part's: the name itself, or with a suffix after '.', '_', '-' or ' ' (Blender's vane.001), ignoring case.</summary>
        public static bool NodeMatches(string nodeName, string part)
        {
            if (string.IsNullOrEmpty(nodeName) || string.IsNullOrEmpty(part)) return false;
            string n = nodeName.Trim().ToLowerInvariant(), p = part.Trim().ToLowerInvariant();
            return n == p || (n.StartsWith(p, StringComparison.Ordinal) && n.Length > p.Length && ".-_ ".IndexOf(n[p.Length]) >= 0);
        }

        /// <summary>The declared part a glTF node belongs to, if any (the first that matches).</summary>
        public bool TryGetPart(string nodeName, out AnimatedPart part)
        {
            foreach (AnimatedPart p in Parts)
            {
                if (NodeMatches(nodeName, p.Node))
                {
                    part = p;
                    return true;
                }
            }

            part = default;
            return false;
        }

        public bool TryGetPoint(string name, out AnimationPoint point)
        {
            foreach (AnimationPoint p in Points)
            {
                if (p.Name == name)
                {
                    point = p;
                    return true;
                }
            }

            point = default;
            return false;
        }

        /// <summary>Reads <c>effect:point</c> or <c>effect:point:driver</c>; false with the reason when it is not that shape.</summary>
        public static bool TryParseEffect(string text, out AnimationEffect effect, out string problem)
        {
            effect = default;
            string[] bits = (text ?? string.Empty).Trim().Split(':');
            if (bits.Length < 2 || bits.Length > 3 || bits.Any(b => b.Trim().Length == 0))
            {
                problem = $"\"{text}\" must be effect:point or effect:point:driver, such as \"smoke:chimney\"";
                return false;
            }

            effect = new AnimationEffect(bits[0].Trim(), bits[1].Trim(), bits.Length == 3 ? bits[2].Trim() : string.Empty);
            problem = null;
            return true;
        }

        /// <summary>Reads <c>node:driver</c>; the node may itself hold ':' (the last one splits).</summary>
        public static bool TryParsePart(string text, out AnimatedPart part, out string problem)
        {
            part = default;
            string t = (text ?? string.Empty).Trim();
            int colon = t.LastIndexOf(':');
            if (colon <= 0 || colon == t.Length - 1)
            {
                problem = $"\"{text}\" must be node:driver, such as \"vane:wind\" (drivers: {string.Join(", ", DriverNames)})";
                return false;
            }

            part = new AnimatedPart(t.Substring(0, colon).Trim(), t.Substring(colon + 1).Trim());
            problem = null;
            return true;
        }

        /// <summary>Reads one line of the asset editor: <c>name = x, y, z</c> (or <c>name x y z</c>).</summary>
        public static bool TryParsePoint(string line, out AnimationPoint point)
        {
            point = default;
            string[] bits = (line ?? string.Empty).Split(new[] { '=', ',', ';', ' ', '\t', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length != 4 || !IsValidPointName(bits[0])) return false;
            var xyz = new double[3];
            for (int i = 0; i < 3; i++)
            {
                if (!double.TryParse(bits[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out xyz[i]) || double.IsNaN(xyz[i]) || double.IsInfinity(xyz[i])) return false;
            }

            point = new AnimationPoint(bits[0], AssetDefinition.Round(xyz[0]), AssetDefinition.Round(xyz[1]), AssetDefinition.Round(xyz[2]));
            return true;
        }

        // ---- The asset editor edits the keys as text, one entry per line.

        static IEnumerable<string> LinesOf(string text) => (text ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

        public string LivingText => string.Join("\n", Living.Select(e => e.ToString()));
        public string PartsText => string.Join("\n", Parts.Select(p => p.ToString()));
        public string PointsText => string.Join("\n", Points.Select(p => p.ToString()));

        /// <summary>The damage states as the editor shows them: empty for all, "none" for none, else the list.</summary>
        public string DegradationText => Degradation == null ? string.Empty : Degradation.Count == 0 ? "none" : string.Join(", ", Degradation);

        /// <summary>Takes the effects from lines of <c>effect:point[:driver]</c>; false (and nothing changed) when a line is not that shape.</summary>
        public bool TrySetLiving(string text)
        {
            var list = new List<AnimationEffect>();
            foreach (string line in LinesOf(text))
            {
                if (!TryParseEffect(line, out AnimationEffect e, out _)) return false;
                list.Add(e);
            }

            Living = list;
            return true;
        }

        /// <summary>Takes the parts from lines of <c>node:driver</c>; false (and nothing changed) when a line is not that shape.</summary>
        public bool TrySetParts(string text)
        {
            var list = new List<AnimatedPart>();
            foreach (string line in LinesOf(text))
            {
                if (!TryParsePart(line, out AnimatedPart p, out _)) return false;
                list.Add(p);
            }

            Parts = list;
            return true;
        }

        /// <summary>Takes the points from lines of <c>name = x, y, z</c>; false (and nothing changed) when a line is not a point or a name repeats.</summary>
        public bool TrySetPoints(string text)
        {
            var list = new List<AnimationPoint>();
            foreach (string line in LinesOf(text))
            {
                if (!TryParsePoint(line, out AnimationPoint p) || list.Any(o => o.Name == p.Name)) return false;
                list.Add(p);
            }

            Points = list;
            return true;
        }

        /// <summary>Takes the damage states from a list split by commas or spaces: empty for all, "none" for none.</summary>
        public void SetDegradation(string text)
        {
            List<string> states = (text ?? string.Empty).Split(new[] { ',', ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().ToLowerInvariant()).Distinct().ToList();
            Degradation = states.Count == 0 ? null : states.Count == 1 && states[0] == "none" ? new List<string>() : states;
        }

        /// <summary>
        /// Reads the two tables of a parsed asset.toml; null when it has
        /// neither. Throws <see cref="ModException"/> when an entry is not the
        /// right shape.
        /// </summary>
        public static AssetAnimation Read(string id, Dictionary<string, object> toml)
        {
            bool hasAnimation = toml.TryGetValue(Table, out object anim);
            bool hasPoints = toml.TryGetValue(PointsTable, out object pts);
            if (!hasAnimation && !hasPoints) return null;
            var a = new AssetAnimation();

            if (hasAnimation)
            {
                if (!(anim is Dictionary<string, object> t)) throw new ModException($"{id}: [{Table}] must be a table");
                foreach (string text in Strings(id, t, "living"))
                {
                    if (!TryParseEffect(text, out AnimationEffect e, out string problem)) throw new ModException($"{id}: [{Table}] living: {problem}");
                    a.Living.Add(e);
                }

                foreach (string text in Strings(id, t, "parts"))
                {
                    if (!TryParsePart(text, out AnimatedPart p, out string problem)) throw new ModException($"{id}: [{Table}] parts: {problem}");
                    a.Parts.Add(p);
                }

                if (t.ContainsKey("degradation")) a.Degradation = Strings(id, t, "degradation");
            }

            if (hasPoints)
            {
                if (!(pts is Dictionary<string, object> t)) throw new ModException($"{id}: [{PointsTable}] must be a table");
                foreach (KeyValuePair<string, object> kv in t.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                {
                    if (!IsValidPointName(kv.Key) || !(kv.Value is List<object> xyz) || xyz.Count != 3 || !xyz.TrueForAll(o => o is long || o is double))
                    {
                        throw new ModException($"{id}: [{PointsTable}] {kv.Key} must be an [x, y, z] point in metres");
                    }

                    a.Points.Add(new AnimationPoint(kv.Key, Num(xyz[0]), Num(xyz[1]), Num(xyz[2])));
                }
            }

            return a;
        }

        /// <summary>Writes the two tables (nothing when <see cref="IsEmpty"/>); they read back the same.</summary>
        public void Write(TomlWriter w)
        {
            if (Living.Count > 0 || Parts.Count > 0 || Degradation != null)
            {
                w.Table(Table);
                if (Living.Count > 0) w.Set("living", Living.Select(e => e.ToString()));
                if (Parts.Count > 0) w.Set("parts", Parts.Select(p => p.ToString()));
                if (Degradation != null) w.Set("degradation", Degradation);
            }

            if (Points.Count > 0)
            {
                w.Table(PointsTable);
                foreach (AnimationPoint p in Points.OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    w.Set(p.Name, (AssetDefinition.Round(p.X), AssetDefinition.Round(p.Y), AssetDefinition.Round(p.Z)));
                }
            }
        }

        static double Num(object o) => o is long l ? l : (double)o;

        static List<string> Strings(string id, Dictionary<string, object> t, string key)
        {
            if (!t.TryGetValue(key, out object v)) return new List<string>();
            if (v is string s) return new List<string> { s };
            if (v is List<object> list && list.All(o => o is string)) return list.Cast<string>().Distinct().ToList();
            throw new ModException($"{id}: [{Table}] {key} must be a list of strings");
        }
    }
}
