using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenSkylines.Core.Localization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using OpenSkylines.Presentation.Tools;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Shared plumbing for the game UI (UI Toolkit): one panel for every
    /// screen, the stylesheet, small builders that keep screen code short, and
    /// the translation pass.
    ///
    /// Screens are built in C# and styled entirely by
    /// <c>Resources/OpenSkylinesUI/Common.uss</c>, so the look can be changed
    /// without touching code. Every visible string goes through
    /// <see cref="Translations.T(string)"/>, British English being the key.
    /// Parameters marked <see cref="LocalisedAttribute"/> take English and
    /// translate it themselves (docs/UI.md, "Text").
    /// </summary>
    public static class Ui
    {
        public const string ResourceFolder = "OpenSkylinesUI/";

        static PanelSettings s_Panel;
        static StyleSheet s_Style;

        /// <summary>Reference resolution the layout is designed for; the UI scales with the screen from it.</summary>
        public static readonly Vector2Int ReferenceResolution = new Vector2Int(1920, 1080);

        /// <summary>The one panel all game UI documents share, created on first use.</summary>
        public static PanelSettings Panel
        {
            get
            {
                if (s_Panel == null)
                {
                    s_Panel = ScriptableObject.CreateInstance<PanelSettings>();
                    s_Panel.name = "OpenSkylines UI";
                    s_Panel.themeStyleSheet = Resources.Load<ThemeStyleSheet>(ResourceFolder + "Theme");
                    s_Panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
                    s_Panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
                    s_Panel.match = 1f;
                    s_Panel.clearColor = false;
                    ApplyScale(UserSettings.Current.UiScale);
                }

                return s_Panel;
            }
        }

        public static StyleSheet Style => s_Style != null ? s_Style : s_Style = Resources.Load<StyleSheet>(ResourceFolder + "Common");

        /// <summary>Makes everything bigger or smaller (1 = designed size).</summary>
        public static void ApplyScale(float scale)
        {
            if (s_Panel == null)
            {
                return;
            }

            scale = Mathf.Clamp(scale, 0.6f, 2f);
            s_Panel.referenceResolution = new Vector2Int(
                Mathf.RoundToInt(ReferenceResolution.x / scale), Mathf.RoundToInt(ReferenceResolution.y / scale));
        }

        /// <summary>
        /// Creates a UI document on <paramref name="host"/> with the shared
        /// panel and stylesheet, and returns its root, ready for content.
        /// Clicks on empty parts of the root fall through to the world.
        /// </summary>
        public static VisualElement CreateDocument(GameObject host, int sortingOrder = 0)
        {
            EnsureEventSystem();
            var document = host.AddComponent<UIDocument>();
            document.panelSettings = Panel;
            document.sortingOrder = sortingOrder;
            VisualElement root = document.rootVisualElement;
            root.styleSheets.Add(Style);
            root.AddToClassList("os-root");
            root.pickingMode = PickingMode.Ignore;
            UiSounds.Attach(root);

            // While a text field has the focus, game shortcuts and camera keys stay quiet.
            root.RegisterCallback<FocusInEvent>(e => ToolCoordinator.TextInputActive = IsTextInput(e.target as VisualElement), TrickleDown.TrickleDown);
            root.RegisterCallback<FocusOutEvent>(e =>
            {
                if (IsTextInput(e.target as VisualElement)) ToolCoordinator.TextInputActive = false;
            }, TrickleDown.TrickleDown);
            TrackForRetranslation(root);
            return root;
        }

        static bool IsTextInput(VisualElement element)
        {
            for (VisualElement e = element; e != null; e = e.parent)
            {
                if (e.ClassListContains(TextField.ussClassName) || e.ClassListContains("unity-base-text-field"))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// UI Toolkit reads the mouse and keyboard through an event system with
        /// the Input System module (the project uses the Input System only).
        /// </summary>
        static void EnsureEventSystem()
        {
            if (UnityEngine.Object.FindAnyObjectByType<EventSystem>() != null)
            {
                return;
            }

            var go = new GameObject("Event System");
            go.AddComponent<EventSystem>();
            var module = go.AddComponent<InputSystemUIInputModule>();
            module.AssignDefaultActions();
        }

        /// <summary>
        /// Whether a screen position (origin bottom left, as the Input System
        /// reports it) is over a pickable element of <paramref name="root"/>'s panel.
        /// </summary>
        public static bool IsPointerOver(VisualElement root, Vector2 screen)
        {
            if (root?.panel == null)
            {
                return false;
            }

            Vector2 panelPoint = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y));
            VisualElement picked = root.panel.Pick(panelPoint);
            return picked != null && picked != root && picked.pickingMode == PickingMode.Position && IsInside(picked, root);
        }

        static bool IsInside(VisualElement element, VisualElement root)
        {
            for (VisualElement e = element; e != null; e = e.parent)
            {
                if (e == root)
                {
                    return true;
                }
            }

            return false;
        }

        // ---------- Builders ----------

        public static VisualElement Box(params string[] classes)
        {
            var e = new VisualElement();
            foreach (string c in classes)
            {
                e.AddToClassList(c);
            }

            return e;
        }

        /// <summary>A label; <paramref name="english"/> is translated now and on language change.</summary>
        public static Label Text([Localised] string english, params string[] classes)
        {
            var label = new Label();
            Localise(label, english);
            foreach (string c in classes)
            {
                label.AddToClassList(c);
            }

            return label;
        }

        /// <summary>A label shown exactly as given (names, numbers): never translated.</summary>
        public static Label Raw(string text, params string[] classes)
        {
            var label = new Label(text);
            foreach (string c in classes)
            {
                label.AddToClassList(c);
            }

            return label;
        }

        public static Button Button([Localised] string english, Action clicked, params string[] classes)
        {
            var button = new Button(clicked);
            Localise(button, english);
            foreach (string c in classes)
            {
                button.AddToClassList(c);
            }

            return button;
        }

        public static Button IconButton(IconKind icon, [Localised] string englishTooltip, Action clicked, params string[] classes)
        {
            var button = new Button(clicked);
            button.AddToClassList("os-icon-button");
            foreach (string c in classes)
            {
                button.AddToClassList(c);
            }

            button.Add(new Icon(icon));
            if (!string.IsNullOrEmpty(englishTooltip))
            {
                LocaliseTooltip(button, englishTooltip);
            }

            return button;
        }

        public static T With<T>(this T element, params VisualElement[] children) where T : VisualElement
        {
            foreach (VisualElement child in children)
            {
                if (child != null)
                {
                    element.Add(child);
                }
            }

            return element;
        }

        public static T Classes<T>(this T element, params string[] classes) where T : VisualElement
        {
            foreach (string c in classes)
            {
                element.AddToClassList(c);
            }

            return element;
        }

        public static void SetShown(this VisualElement element, bool shown) => element.EnableInClassList("os-hidden", !shown);

        public static void SetSelected(this VisualElement element, bool selected) => element.EnableInClassList("os-selected", selected);

        /// <summary>A row of buttons where exactly one is selected.</summary>
        public static VisualElement Segmented<T>([Localised] IReadOnlyList<(T value, string english)> options, Func<T> get, Action<T> set)
        {
            var row = Box("os-segmented");
            var buttons = new List<(Button, T)>();
            void Refresh()
            {
                T current = get();
                foreach ((Button b, T v) in buttons)
                {
                    b.SetSelected(EqualityComparer<T>.Default.Equals(v, current));
                }
            }

            foreach ((T value, string english) in options)
            {
                T v = value;
                Button b = Button(english, () => { set(v); Refresh(); });
                buttons.Add((b, v));
                row.Add(b);
            }

            Refresh();
            row.userData = (Action)Refresh;
            return row;
        }

        /// <summary>A label and a control on one line.</summary>
        public static VisualElement Field([Localised] string englishLabel, VisualElement control)
        {
            var row = Box("os-row");
            row.style.marginTop = 3;
            row.style.marginBottom = 3;
            Label label = Text(englishLabel, "os-dim");
            label.style.minWidth = 150;
            label.style.width = 150;
            row.Add(label);
            control.style.flexGrow = 1;
            row.Add(control);
            return row;
        }

        // ---------- Translation ----------

        static readonly List<WeakReference<VisualElement>> s_Roots = new List<WeakReference<VisualElement>>();
        static bool s_Listening;

        /// <summary>
        /// Every document made by <see cref="CreateDocument"/> re-translates
        /// its builder-made text when the language changes, so screens need
        /// no code of their own for it.
        /// </summary>
        static void TrackForRetranslation(VisualElement root)
        {
            s_Roots.Add(new WeakReference<VisualElement>(root));
            if (!s_Listening)
            {
                s_Listening = true;
                Translations.Changed += RetranslateAll;
            }
        }

        static void RetranslateAll()
        {
            for (int i = s_Roots.Count - 1; i >= 0; i--)
            {
                if (s_Roots[i].TryGetTarget(out VisualElement root) && root.panel != null)
                {
                    Retranslate(root);
                }
                else if (root == null)
                {
                    s_Roots.RemoveAt(i);
                }
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Roots.Clear();
            s_Listening = false; // Translations clears its own event
        }

        sealed class Original
        {
            public string Text;
            public string Tooltip;
        }

        static readonly ConditionalWeakTable<VisualElement, Original> s_Originals = new ConditionalWeakTable<VisualElement, Original>();

        /// <summary>Sets an element's text from English and remembers it, so <see cref="Retranslate"/> can redo it.</summary>
        public static void Localise(TextElement element, [Localised] string english)
        {
            s_Originals.GetOrCreateValue(element).Text = english;
            element.text = Translations.T(english);
        }

        public static void LocaliseTooltip(VisualElement element, [Localised] string english)
        {
            s_Originals.GetOrCreateValue(element).Tooltip = english;
            element.tooltip = Translations.T(english);
        }

        /// <summary>Re-translates every element under <paramref name="root"/> made with these builders.</summary>
        public static void Retranslate(VisualElement root)
        {
            root.Query<VisualElement>().ForEach(e =>
            {
                if (!s_Originals.TryGetValue(e, out Original o))
                {
                    return;
                }

                if (o.Text != null && e is TextElement t)
                {
                    t.text = Translations.T(o.Text);
                }

                if (o.Tooltip != null)
                {
                    e.tooltip = Translations.T(o.Tooltip);
                }
            });
        }
    }
}
