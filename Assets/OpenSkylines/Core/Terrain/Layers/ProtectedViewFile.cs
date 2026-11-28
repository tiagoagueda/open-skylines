using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// The protected views a map or a scenario ships with (issue #573),
    /// kept in the map's folder as <see cref="FileName"/>, so a new game on
    /// the map starts with them; a saved game keeps its own
    /// (<c>core.height-limits</c>). Heights are given above the ground, so the
    /// file survives terraforming the map it came with:
    ///
    /// <code>
    /// { "views": [ { "name": "St Paul's from King Henry's Mound",
    ///   "eye": [-4200, 1800], "target": [3100, 900],
    ///   "targetHeight": 111, "targetHalfWidth": 30, "eyeHalfWidth": 5 } ] }
    /// </code>
    ///
    /// Positions are map metres (x east, z north from the map's middle).
    /// The eye is <see cref="HeightLimits.EyeHeight"/> above its ground.
    /// </summary>
    public static class ProtectedViewFile
    {
        public const string FileName = "protected-views.json";

        /// <summary>Most views a file may declare; more are ignored (a map's file is untrusted content).</summary>
        public const int MaxViews = 256;

        /// <summary>Longest view name kept, characters.</summary>
        public const int MaxNameLength = 120;

        /// <summary>One view as a file states it.</summary>
        public readonly struct Entry
        {
            public readonly string Name;
            public readonly float EyeX, EyeZ, TargetX, TargetZ;
            public readonly float TargetHeight, TargetHalfWidth, EyeHalfWidth;

            public Entry(string name, float eyeX, float eyeZ, float targetX, float targetZ, float targetHeight, float targetHalfWidth, float eyeHalfWidth)
            {
                Name = name ?? string.Empty;
                EyeX = eyeX;
                EyeZ = eyeZ;
                TargetX = targetX;
                TargetZ = targetZ;
                TargetHeight = targetHeight;
                TargetHalfWidth = targetHalfWidth;
                EyeHalfWidth = eyeHalfWidth;
            }
        }

        /// <summary>
        /// The views in a file's text. Entries that are not whole (no eye or
        /// target, numbers that are not finite, a target height below 0) are
        /// skipped; widths are clamped to 0.5 m to 2 km; at most <see cref="MaxViews"/>.
        /// Text that is not JSON gives none.
        /// </summary>
        public static List<Entry> Read(string text)
        {
            var entries = new List<Entry>();
            object root;
            try
            {
                root = JsonLite.Parse(text ?? string.Empty);
            }
            catch (JsonLite.ParseException)
            {
                return entries;
            }

            List<object> views = JsonLite.Arr(root, "views");
            if (views == null) return entries;
            foreach (object view in views)
            {
                if (entries.Count >= MaxViews) break;
                double[] eye = JsonLite.Numbers(view, "eye"), target = JsonLite.Numbers(view, "target");
                if (eye == null || target == null || eye.Length != 2 || target.Length != 2) continue;
                double height = JsonLite.Num(view, "targetHeight") ?? 0.0;
                double targetHalf = JsonLite.Num(view, "targetHalfWidth") ?? HeightLimits.DefaultEyeHalfWidth;
                double eyeHalf = JsonLite.Num(view, "eyeHalfWidth") ?? HeightLimits.DefaultEyeHalfWidth;
                if (!Finite(eye[0], eye[1], target[0], target[1], height, targetHalf, eyeHalf) || height < 0.0) continue;
                string name = JsonLite.Str(view, "name") ?? string.Empty;
                if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength);
                entries.Add(new Entry(name, (float)eye[0], (float)eye[1], (float)target[0], (float)target[1], (float)Math.Min(height, 2000.0),
                    Clamp((float)targetHalf), Clamp((float)eyeHalf)));
            }

            return entries;
        }

        /// <summary>Adds a file's views to a map's limits, with the ground under each end from <paramref name="ground"/>. Returns how many.</summary>
        public static int Apply(HeightLimitSet limits, IEnumerable<Entry> entries, Func<float, float, float> ground)
        {
            int added = 0;
            foreach (Entry e in entries)
            {
                limits.AddView(e.Name, e.EyeX, e.EyeZ, ground(e.EyeX, e.EyeZ) + HeightLimits.EyeHeight,
                    e.TargetX, e.TargetZ, ground(e.TargetX, e.TargetZ) + e.TargetHeight, e.EyeHalfWidth, e.TargetHalfWidth);
                added++;
            }

            return added;
        }

        /// <summary>The file's text for a map's views, heights taken above <paramref name="ground"/>; null when there are none.</summary>
        public static string Write(HeightLimitSet limits, Func<float, float, float> ground)
        {
            if (limits == null || limits.Views.Count == 0) return null;
            var s = new StringBuilder("{\n  \"views\": [\n");
            for (int i = 0; i < limits.Views.Count; i++)
            {
                ProtectedView v = limits.Views[i];
                float height = Math.Max(0f, v.TargetElevation - ground(v.TargetX, v.TargetZ));
                s.Append("    { \"name\": \"").Append(Escape(v.Name)).Append("\", ")
                    .Append("\"eye\": [").Append(N(v.EyeX)).Append(", ").Append(N(v.EyeZ)).Append("], ")
                    .Append("\"target\": [").Append(N(v.TargetX)).Append(", ").Append(N(v.TargetZ)).Append("], ")
                    .Append("\"targetHeight\": ").Append(N(height)).Append(", ")
                    .Append("\"targetHalfWidth\": ").Append(N(v.TargetHalfWidth)).Append(", ")
                    .Append("\"eyeHalfWidth\": ").Append(N(v.EyeHalfWidth)).Append(" }")
                    .Append(i + 1 < limits.Views.Count ? ",\n" : "\n");
            }

            return s.Append("  ]\n}\n").ToString();
        }

        static string N(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        static float Clamp(float halfWidth) => Math.Max(0.5f, Math.Min(2000f, halfWidth));

        static bool Finite(params double[] values)
        {
            foreach (double v in values)
            {
                if (double.IsNaN(v) || double.IsInfinity(v)) return false;
            }

            return true;
        }

        static string Escape(string text)
        {
            var s = new StringBuilder();
            foreach (char c in text ?? string.Empty)
            {
                if (c == '"' || c == '\\') s.Append('\\').Append(c);
                else if (c < 32) s.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else s.Append(c);
            }

            return s.ToString();
        }
    }
}
