using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.Tests
{
    /// <summary>Measured field bounds, including controls below a scroll viewport.</summary>
    static class UiLayoutAudit
    {
        const float Tolerance = 1f;

        public static List<string> Tree(VisualElement root)
        {
            var failures = Fields(root);
            Walk(root, failures);
            return failures;
        }

        static void Walk(VisualElement parent, List<string> failures)
        {
            if (!Shown(parent)) return;
            // Inspect application content, not the theme's implementation of sliders,
            // scrollers and tab headers (whose handles deliberately overlap tracks).
            if (parent is ScrollView scroll)
            {
                Walk(scroll.contentContainer, failures);
                return;
            }
            if (parent is TabView tabs)
            {
                // Headers may scroll outside their viewport, but each label must
                // fit its own header and adjacent headers must stay separate.
                var headers = tabs.Query(className: "unity-tab__header").ToList();
                headers.RemoveAll(h => h.GetFirstAncestorOfType<TabView>() != tabs);
                for (int i = 0; i < headers.Count; i++)
                {
                    Header(headers[i], failures);
                    for (int j = i + 1; j < headers.Count; j++)
                        if (Shown(headers[i]) && Shown(headers[j])) Separate(headers[i], headers[j], failures);
                }
                if (tabs.activeTab != null)
                {
                    InsideContent(tabs.activeTab.contentContainer, tabs, failures);
                    Walk(tabs.activeTab.contentContainer, failures);
                }
                return;
            }
            if (parent is Foldout foldout)
            {
                Header(foldout.Q<Toggle>(), failures);
                if (foldout.value) Walk(foldout.contentContainer, failures);
                return;
            }
            if (parent.ClassListContains("unity-base-field")) return;

            var children = new List<VisualElement>();
            foreach (var child in parent.Children())
            {
                if (!Shown(child)) continue;
                children.Add(child);
                InsideContent(child, parent, failures);
                if (child is TextElement text && !string.IsNullOrEmpty(text.text))
                {
                    Size(child, failures);
                    Text(text, failures);
                }
                if (child is Button || child is Image || child.ClassListContains("unity-base-field")) Size(child, failures);
                Walk(child, failures);
            }
            for (int i = 0; i < children.Count; i++)
                for (int j = i + 1; j < children.Count; j++)
                    if (!Overlay(children[i]) && !Overlay(children[j])) Separate(children[i], children[j], failures);
        }

        /// <summary>The class that marks an element drawn over its siblings on purpose (a badge, a marker).</summary>
        public const string OverlayClass = "os-overlay";

        static bool Overlay(VisualElement e) => e.ClassListContains(OverlayClass);

        static void Header(VisualElement header, List<string> failures)
        {
            if (header == null) { failures.Add("Missing native header."); return; }
            if (!Shown(header)) return;
            Size(header, failures);
            foreach (var label in header.Query<TextElement>().ToList())
            {
                if (!Shown(label) || string.IsNullOrEmpty(label.text)) continue;
                Size(label, failures);
                Inside(label, header, failures);
                Text(label, failures);
            }
        }

        static void InsideContent(VisualElement child, VisualElement parent, List<string> failures)
        {
            Rect c = child.worldBound, p = parent.LocalToWorld(parent.contentRect);
            if (c.xMin < p.xMin - Tolerance || c.xMax > p.xMax + Tolerance ||
                c.yMin < p.yMin - Tolerance || c.yMax > p.yMax + Tolerance)
                failures.Add($"Outside parent content {p}: {Describe(child)} in {Describe(parent)}");
        }

        public static List<string> Fields(VisualElement root)
        {
            var failures = new List<string>();
            foreach (var toggle in root.Query<Toggle>().ToList())
            {
                if (!Shown(toggle)) continue;
                var check = toggle.Q(className: "unity-toggle__checkmark");
                var text = toggle.Q<Label>(className: "unity-toggle__text");
                Size(check, failures);
                Inside(check, toggle, failures);
                if (text != null && !string.IsNullOrEmpty(text.text))
                {
                    Size(text, failures);
                    Separate(check, text, failures);
                    Inside(text, toggle, failures);
                    Text(text, failures);
                }
            }
            foreach (var field in root.Query(className: "os-field").ToList())
            {
                if (!Shown(field)) continue;
                var label = field.Q<Label>(className: "os-field-label");
                if (label == null) continue; // Checkbox fields own their label.
                Text(label, failures);
                foreach (var control in field.Children())
                {
                    if (control == label || !Shown(control)) continue;
                    Size(control, failures);
                    Separate(label, control, failures);
                    Inside(control, field, failures);
                }
            }
            return failures;
        }

        static bool Shown(VisualElement e)
        {
            for (; e != null; e = e.parent)
                if (e.resolvedStyle.display == DisplayStyle.None || e.resolvedStyle.visibility == Visibility.Hidden) return false;
            return true;
        }

        static string Describe(VisualElement e) => $"{e.GetType().Name} '{e.name}' [{string.Join(" ", e.GetClasses())}] {e.worldBound}";

        static void Size(VisualElement e, List<string> failures)
        {
            if (e == null) { failures.Add("Missing checkbox input."); return; }
            if (!(e.worldBound.width > 0) || !(e.worldBound.height > 0)) failures.Add("Zero or invalid size: " + Describe(e));
        }

        static void Separate(VisualElement a, VisualElement b, List<string> failures)
        {
            if (a == null || b == null) return;
            Rect x = a.worldBound, y = b.worldBound;
            if (Mathf.Min(x.xMax, y.xMax) - Mathf.Max(x.xMin, y.xMin) > Tolerance &&
                Mathf.Min(x.yMax, y.yMax) - Mathf.Max(x.yMin, y.yMin) > Tolerance)
                failures.Add($"Overlap: {Describe(a)} and {Describe(b)}");
        }

        static void Inside(VisualElement child, VisualElement parent, List<string> failures)
        {
            if (child == null) return;
            Rect c = child.worldBound, p = parent.worldBound;
            if (c.xMin < p.xMin - Tolerance || c.xMax > p.xMax + Tolerance ||
                c.yMin < p.yMin - Tolerance || c.yMax > p.yMax + Tolerance)
                failures.Add($"Outside parent: {Describe(child)} in {Describe(parent)}");
        }

        static void Text(TextElement label, List<string> failures)
        {
            Vector2 size = label.MeasureTextSize(label.text, label.contentRect.width,
                label.resolvedStyle.whiteSpace == WhiteSpace.Normal ? VisualElement.MeasureMode.AtMost : VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined);
            if (label.resolvedStyle.textOverflow != TextOverflow.Ellipsis &&
                (size.x > label.contentRect.width + Tolerance || size.y > label.contentRect.height + Tolerance))
                failures.Add($"Clipped text '{label.text}': {Describe(label)} needs {size}");
        }
    }
}
