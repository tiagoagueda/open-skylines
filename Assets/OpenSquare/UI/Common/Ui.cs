using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using OpenSquare.Core.Localization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using OpenSquare.Presentation.Tools;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// Shared plumbing for the game UI (UI Toolkit): one panel for every
    /// screen, the stylesheet, small builders that keep screen code short, and
    /// the translation pass.
    ///
    /// Screens are built in C# and styled entirely by
    /// <c>Resources/OpenSquareUI/Common.uss</c>, so the look can be changed
    /// without touching code. Every visible string goes through
    /// <see cref="Translations.T(string)"/>, British English being the key.
    /// Parameters marked <see cref="LocalisedAttribute"/> take English and
    /// translate it themselves (docs/UI.md, "Text").
    /// </summary>
    public static class Ui
    {
        public const string ResourceFolder = "OpenSquareUI/";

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
                    s_Panel.name = "OpenSquare UI";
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

        static bool s_ShowKeyHints;

        /// <summary>
        /// Shows or hides the keyboard key beside each button that has one
        /// (an accessibility setting, off by default; the key is always in the
        /// button's tooltip). Applies to every document, open or opened later.
        /// </summary>
        public static void ApplyKeyHints(bool shown)
        {
            s_ShowKeyHints = shown;
            foreach (WeakReference<VisualElement> reference in s_Roots)
            {
                if (reference.TryGetTarget(out VisualElement root)) root.EnableInClassList("os-show-keys", shown);
            }
        }

        /// <summary>A tooltip that names the key too, "Bulldoze (3)", unless the name already says it.</summary>
        public static string WithKey(string tooltip, string key)
        {
            if (string.IsNullOrEmpty(key) || tooltip.Contains("(" + key)) return tooltip;
            return tooltip + " (" + key + ")";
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
            root.EnableInClassList("os-show-keys", s_ShowKeyHints);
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

        /// <summary>
        /// One choice out of a few, as UI Toolkit's <see cref="ToggleButtonGroup"/>:
        /// joined buttons, exactly one checked. Like <see cref="Segmented{T}"/>, but
        /// read by assistive tools and keyboard navigation as a single control;
        /// use it for short either/or choices (left or right, off or on).
        /// </summary>
        public static ToggleButtonGroup ToggleGroup<T>([Localised] IReadOnlyList<(T value, string english)> options, Func<T> get, Action<T> set)
        {
            var group = new ToggleButtonGroup { isMultipleSelection = false, allowEmptySelection = false };
            group.AddToClassList("os-toggle-group");
            foreach ((T _, string english) in options)
            {
                var button = new Button();
                Localise(button, english);
                group.Add(button);
            }

            void Show()
            {
                T current = get();
                var state = new ToggleButtonGroupState(0UL, options.Count);
                for (int i = 0; i < options.Count; i++)
                {
                    if (EqualityComparer<T>.Default.Equals(options[i].value, current)) state[i] = true;
                }

                group.SetValueWithoutNotify(state);
            }

            group.RegisterValueChangedCallback(e =>
            {
                for (int i = 0; i < options.Count; i++)
                {
                    if (e.newValue[i])
                    {
                        set(options[i].value);
                        return;
                    }
                }
            });
            Show();
            group.userData = (Action)Show;
            return group;
        }

        /// <summary>
        /// One choice out of a list some of which cannot be chosen: a field
        /// that opens Unity's <see cref="GenericDropdownMenu"/>, with those
        /// listed greyed (a <see cref="DropdownField"/> has no disabled
        /// choices). The names are shown as given. The menu's dark look is in
        /// <c>Theme.tss</c>, as for every dropdown.
        /// </summary>
        public static Button Dropdown(IReadOnlyList<(string name, bool enabled)> choices, Func<int> get, Action<int> set)
        {
            var field = new Button();
            field.AddToClassList("os-dropdown");
            var label = Raw(string.Empty, "os-grow");
            field.Add(label);
            field.Add(new Icon("chevron-down").Classes("os-icon-md"));
            void Show()
            {
                int current = get();
                label.text = current >= 0 && current < choices.Count ? choices[current].name : string.Empty;
            }

            field.clicked += () =>
            {
                var menu = new GenericDropdownMenu();
                int current = get();
                for (int i = 0; i < choices.Count; i++)
                {
                    int at = i;
                    if (choices[i].enabled)
                    {
                        menu.AddItem(choices[i].name, i == current, () =>
                        {
                            set(at);
                            Show();
                        });
                    }
                    else
                    {
                        menu.AddDisabledItem(choices[i].name, false);
                    }
                }

                menu.DropDown(field.worldBound, field, true);
            };
            Show();
            field.userData = choices;
            return field;
        }

        /// <summary>
        /// Pages behind a row of tabs, as UI Toolkit's <see cref="UnityEngine.UIElements.TabView"/>.
        /// A tab's content is built by <paramref name="fill"/> when the tab opens
        /// and dropped when another opens, so a heavy page (the place picker's map)
        /// costs nothing while hidden and always shows fresh values.
        /// <paramref name="opened"/> hears which tab is open (to remember it).
        /// </summary>
        public static TabView TabView<T>([Localised] IReadOnlyList<(T value, string english)> tabs, T selected,
            Action<T, VisualElement> fill, Action<T> opened = null)
        {
            var view = new TabView();
            view.AddToClassList("os-tab-view");
            var all = new List<Tab>();
            foreach ((T value, string english) in tabs)
            {
                var tab = new Tab(Translations.T(english)) { userData = value };
                all.Add(tab);
                view.Add(tab);
            }

            Tab open = null;
            void Open(Tab tab)
            {
                if (tab == null || tab == open) return;
                open = tab;
                foreach (Tab t in all)
                {
                    t.Clear();
                    t.tabHeader.SetSelected(t == tab);
                }

                fill((T)tab.userData, tab);
                opened?.Invoke((T)tab.userData);
            }

            view.activeTabChanged += (_, now) => Open(now);

            Tab first = all.Find(t => EqualityComparer<T>.Default.Equals((T)t.userData, selected)) ?? all[0];
            view.activeTab = first;
            Open(first);
            return view;
        }

        /// <summary>Opens the tab of <see cref="TabView{T}"/> that shows <paramref name="value"/>.</summary>
        public static void OpenTab<T>(TabView view, T value)
        {
            foreach (Tab tab in view.Query<Tab>().ToList())
            {
                if (tab.userData is T v && EqualityComparer<T>.Default.Equals(v, value))
                {
                    view.activeTab = tab;
                    return;
                }
            }
        }

        /// <summary>A native checkbox with a wrapping label, translated again on language change.</summary>
        public static Toggle Checkbox([Localised] string english = null, bool value = false)
        {
            Toggle toggle = CheckboxRaw(english, value);
            if (!string.IsNullOrEmpty(english)) Localise(toggle.Q<Label>(className: "unity-toggle__text"), english);
            return toggle;
        }

        /// <summary>A checkbox for text already translated by the caller, such as a plugin's own text.</summary>
        public static Toggle CheckboxRaw(string text = null, bool value = false)
        {
            var toggle = new Toggle { text = text, value = value };
            toggle.AddToClassList("os-checkbox");
            return toggle;
        }

        /// <summary>A label and control on one line; checkboxes own their clickable label.</summary>
        public static VisualElement Field([Localised] string englishLabel, VisualElement control)
        {
            var row = Box("os-row");
            row.AddToClassList("os-field");
            // A checkbox owns its label so clicking the words also changes it.
            if (control is Toggle toggle && string.IsNullOrEmpty(toggle.text))
            {
                toggle.text = englishLabel;
                Localise(toggle.Q<Label>(className: "unity-toggle__text"), englishLabel);
                toggle.AddToClassList("os-grow");
                row.Add(toggle);
                return row;
            }
            Label label = Text(englishLabel, "os-dim");
            label.AddToClassList("os-field-label");
            row.Add(label);
            control.AddToClassList("os-grow");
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
            s_ShowKeyHints = false;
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
