using System.Collections.Generic;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Updates a panel in place from a fresh copy of it (issue #559). A panel
    /// that shows live figures builds its rows again, detached, and
    /// <see cref="Patch"/> carries the new texts, tooltips, icons, classes,
    /// enabled states and click actions over to the rows on screen, so nothing
    /// is laid out, restyled or scrolled again; only when the rows differ in
    /// shape (a row more or less, another kind of element, another name) does
    /// it say so, and the panel swaps the fresh rows in.
    ///
    /// Made for panels of boxes, labels, icons, buttons and scroll views; any
    /// other control (a field, a slider, a toggle) counts as a change of shape.
    /// Inline styles are not compared: a builder that sets them should not use it.
    /// </summary>
    public static class UiPatch
    {
        /// <summary>True when the children of <paramref name="live"/> took <paramref name="fresh"/>'s; false (nothing changed) when their shapes differ.</summary>
        public static bool PatchChildren(VisualElement live, VisualElement fresh)
        {
            if (!SameChildren(live, fresh))
            {
                return false;
            }

            for (int i = 0; i < live.childCount; i++)
            {
                Copy(live[i], fresh[i]);
            }

            return true;
        }

        /// <summary>True when <paramref name="live"/> took <paramref name="fresh"/>'s contents; false (nothing changed) when their shapes differ.</summary>
        public static bool Patch(VisualElement live, VisualElement fresh)
        {
            if (!Same(live, fresh))
            {
                return false;
            }

            Copy(live, fresh);
            return true;
        }

        static VisualElement Content(VisualElement e) => e is ScrollView scroll ? scroll.contentContainer : e;

        static bool Same(VisualElement a, VisualElement b)
        {
            if (a.GetType() != b.GetType() || a.name != b.name)
            {
                return false;
            }

            if (a is BaseField<string> || a is BaseField<bool> || a is BaseField<float> || a is BaseField<int> || a is Slider || a is Foldout)
            {
                return false;
            }

            if (a is Icon ia && b is Icon ib && ia.LucideName != ib.LucideName)
            {
                return false;
            }

            return SameChildren(a, b);
        }

        static bool SameChildren(VisualElement a, VisualElement b)
        {
            VisualElement ca = Content(a);
            VisualElement cb = Content(b);
            if (ca.childCount != cb.childCount)
            {
                return false;
            }

            for (int i = 0; i < ca.childCount; i++)
            {
                if (!Same(ca[i], cb[i]))
                {
                    return false;
                }
            }

            return true;
        }

        static readonly List<string> s_Classes = new List<string>();

        static void Copy(VisualElement live, VisualElement fresh)
        {
            if (live is TextElement lt && fresh is TextElement ft && lt.text != ft.text)
            {
                lt.text = ft.text;
            }

            if (live.tooltip != fresh.tooltip)
            {
                live.tooltip = fresh.tooltip;
            }

            if (live.enabledSelf != fresh.enabledSelf)
            {
                live.SetEnabled(fresh.enabledSelf);
            }

            if (live is Icon li && fresh is Icon fi && li.Kind != fi.Kind)
            {
                li.Kind = fi.Kind;
            }

            if (!SameClasses(live, fresh))
            {
                live.ClearClassList();
                foreach (string c in fresh.GetClasses())
                {
                    live.AddToClassList(c);
                }
            }

            if (live is Button lb && fresh is Button fb && fb.clickable != null)
            {
                // The fresh row's action knows the figures it shows now (a rate to raise, a loan to repay).
                Clickable action = fb.clickable;
                fb.clickable = null;
                lb.clickable = action;
            }

            VisualElement cl = Content(live);
            VisualElement cf = Content(fresh);
            for (int i = 0; i < cl.childCount; i++)
            {
                Copy(cl[i], cf[i]);
            }
        }

        static bool SameClasses(VisualElement a, VisualElement b)
        {
            s_Classes.Clear();
            foreach (string c in a.GetClasses())
            {
                s_Classes.Add(c);
            }

            int count = 0;
            foreach (string c in b.GetClasses())
            {
                if (!s_Classes.Contains(c))
                {
                    return false;
                }

                count++;
            }

            return count == s_Classes.Count;
        }
    }
}
