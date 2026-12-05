using System.Collections;
using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace OpenSquare.Tests
{
    public class UiLayoutTests
    {
        GameObject host;
        GameObject navigationHost;
        PanelSettings panel;
        RenderTexture target;

        [UnityTest] public IEnumerator English100() => Check(1f, "en-GB");
        [UnityTest] public IEnumerator English160() => Check(1.6f, "en-GB");
        [UnityTest] public IEnumerator Portuguese100() => Check(1f, "pt-PT");
        [UnityTest] public IEnumerator Portuguese160() => Check(1.6f, "pt-PT");

        IEnumerator Check(float scale, string language)
        {
            Translations.Use(language, language == "en-GB" ? null : PoFile.Parse(File.ReadAllText(
                Path.Combine(Application.streamingAssetsPath, "Languages", language + ".po"))).Entries);
            panel = ScriptableObject.CreateInstance<PanelSettings>();
            panel.themeStyleSheet = Resources.Load<ThemeStyleSheet>(Ui.ResourceFolder + "Theme");
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panel.match = 1f;
            panel.referenceResolution = new Vector2Int(Mathf.RoundToInt(1920 / scale), Mathf.RoundToInt(1080 / scale));
            target = new RenderTexture(1366, 768, 0);
            target.Create();
            panel.targetTexture = target;
            host = new GameObject("UI layout test");
            var document = host.AddComponent<UIDocument>();
            document.panelSettings = panel;
            var root = document.rootVisualElement;
            root.AddToClassList("os-root");
            root.styleSheets.Add(Ui.Style);
            var column = Ui.Box("os-col");
            column.style.width = 300;
            root.Add(column);
            column.Add(Ui.Checkbox("Import the existing city: streets, buildings and people"));
            column.Add(Ui.Field("Check the repositories for updates when the game starts", Ui.Checkbox()));
            column.Add(Ui.Field("Branch or tag (empty: the default branch)", new TextField()));
            for (int i = 0; i < 10; i++)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }
            Assert.That(root.worldBound.width, Is.GreaterThan(0), "The offscreen panel must have laid out.");
            foreach (var label in column.Query<Label>().ToList())
            {
                if (string.IsNullOrEmpty(label.text)) continue;
                Vector2 preferred = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined);
                Assert.That(label.resolvedStyle.whiteSpace == WhiteSpace.Normal ||
                    label.resolvedStyle.textOverflow == TextOverflow.Ellipsis || preferred.x <= label.contentRect.width + 1,
                    Is.True, $"{language}/{scale}: '{label.text}' overflows {label.worldBound}; preferred width {preferred.x}.");
            }
            Assert.That(UiLayoutAudit.Fields(column), Is.Empty, $"Checkbox gallery {language}/{scale}");

            var submitted = column.Q<Toggle>();
            int changes = 0;
            submitted.RegisterValueChangedCallback(_ => changes++);
            using (var submit = NavigationSubmitEvent.GetPooled())
            {
                submit.target = submitted;
                submitted.SendEvent(submit);
            }
            Assert.That(submitted.value, Is.True, "Keyboard submit must toggle the native checkbox.");
            Assert.That(changes, Is.EqualTo(1));

            // Prove the audit detects a broken layout, rather than only testing the styles.
            var broken = column.Q<Toggle>();
            broken.Q<Label>(className: "unity-toggle__text").style.marginLeft = -30;
            for (int i = 0; i < 5; i++) { EditorApplication.QueuePlayerLoopUpdate(); yield return null; }
            Assert.That(UiLayoutAudit.Fields(column), Is.Not.Empty, "A label moved onto its checkbox must fail the audit.");
            root.Clear();

            // Mutation controls prove each general check can fail independently of
            // production CSS. Empty decorative containers are intentionally allowed.
            var probe = new VisualElement { name = "audit-probe" };
            probe.style.width = 300;
            probe.style.height = 200;
            probe.style.paddingLeft = 20;
            root.Add(probe);
            var first = new Button { text = "First", name = "overlap-first" };
            var second = new Button { text = "Second", name = "overlap-second" };
            foreach (var button in new[] { first, second })
            {
                button.style.position = Position.Absolute;
                button.style.left = 30;
                button.style.top = 10;
                button.style.width = 100;
                button.style.height = 40;
                probe.Add(button);
            }
            var outside = new VisualElement { name = "inside-border-outside-content" };
            outside.style.position = Position.Absolute;
            outside.style.left = 0;
            outside.style.top = 80;
            outside.style.width = 10;
            outside.style.height = 10;
            probe.Add(outside);
            var clipped = new Label("A long label that cannot fit") { name = "clipped-text" };
            clipped.style.position = Position.Absolute;
            clipped.style.left = 30;
            clipped.style.top = 100;
            clipped.style.width = 30;
            clipped.style.height = 20;
            clipped.style.whiteSpace = WhiteSpace.NoWrap;
            probe.Add(clipped);
            var zero = new Image { name = "zero-image" };
            zero.style.width = 0;
            zero.style.height = 0;
            probe.Add(zero);
            for (int i = 0; i < 5; i++) { EditorApplication.QueuePlayerLoopUpdate(); yield return null; }
            var detected = UiLayoutAudit.Tree(probe);
            Assert.That(detected.Exists(f => f.StartsWith("Overlap:") && f.Contains(first.name) && f.Contains(second.name)), Is.True);
            Assert.That(detected.Exists(f => f.StartsWith("Outside parent content") && f.Contains(outside.name)), Is.True);
            Assert.That(detected.Exists(f => f.StartsWith("Clipped text") && f.Contains(clipped.name)), Is.True);
            Assert.That(detected.Exists(f => f.StartsWith("Zero or invalid size") && f.Contains(zero.name)), Is.True);
            // A sibling marked as an overlay may sit over the others.
            second.AddToClassList(UiLayoutAudit.OverlayClass);
            Assert.That(UiLayoutAudit.Tree(probe).Exists(f => f.StartsWith("Overlap:") && f.Contains(first.name)), Is.False,
                "An element marked as an overlay must not count as overlapping its siblings.");
            probe.style.display = DisplayStyle.None;
            Assert.That(UiLayoutAudit.Tree(probe), Is.Empty, "Hidden descendants must not cause failures.");
            root.Clear();

            var nativeTabs = new TabView();
            var nativeTab = new Tab("Header clipping probe");
            nativeTabs.Add(nativeTab);
            root.Add(nativeTabs);
            var nativeFoldout = new Foldout { text = "Closed foldout clipping probe", value = false };
            root.Add(nativeFoldout);
            for (int i = 0; i < 5; i++) { EditorApplication.QueuePlayerLoopUpdate(); yield return null; }
            Assert.That(UiLayoutAudit.Tree(root), Is.Empty, "Native header probes start with valid layout.");
            foreach (var label in new[] { nativeTab.tabHeader.Q<Label>(), nativeFoldout.Q<Label>(className: "unity-toggle__text") })
            {
                Assert.That(label, Is.Not.Null);
                label.style.width = 5;
                label.style.flexGrow = 0;
                label.style.flexShrink = 0;
                label.style.whiteSpace = WhiteSpace.NoWrap;
                label.style.textOverflow = TextOverflow.Clip;
            }
            for (int i = 0; i < 5; i++) { EditorApplication.QueuePlayerLoopUpdate(); yield return null; }
            var headerFailures = UiLayoutAudit.Tree(root);
            Assert.That(headerFailures.Exists(f => f.StartsWith("Clipped text") && f.Contains(nativeTab.label)), Is.True);
            Assert.That(headerFailures.Exists(f => f.StartsWith("Clipped text") && f.Contains(nativeFoldout.text)), Is.True);
            root.Clear();

            var menu = Ui.Box("os-fill", "os-menu");
            // An inactive host builds the real navigation without Awake's network
            // update checks, scene wiring or reads of the player's latest save.
            navigationHost = new GameObject("Menu navigation layout test");
            navigationHost.SetActive(false);
            var navigation = navigationHost.AddComponent<MainMenu>();
            var sidebar = (VisualElement)typeof(MainMenu).GetMethod("BuildSidebar",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(navigation, null);
            menu.Add(sidebar);
            var content = Ui.Box("os-content", "os-col");
            menu.Add(content);
            root.Add(menu);
            var pages = new List<(string name, Func<VisualElement> build)>();
            foreach (SettingsPage.Tab tab in Enum.GetValues(typeof(SettingsPage.Tab)))
            {
                SettingsPage.Tab selected = tab;
                pages.Add(("Settings/" + tab, () => SettingsPage.Build(() => { }, selected)));
            }
            pages.Add(("Multiplayer", () => MultiplayerPage.Build(() => { })));
            pages.Add(("Content/Git", () => GitContentPanel.Build(() => { })));
            pages.Add(("Content/Repositories", () => RepositoryPanel.Build(() => { })));
            pages.Add(("New game", () => new NewGamePage(() => root, NewGamePage.Source.Generated).Root));
            pages.Add(("New game/Existing", () => new NewGamePage(() => root, NewGamePage.Source.Existing).Root));
            pages.Add(("Scenario editor", () => new NewGamePage(() => root, NewGamePage.Source.Generated, editor: true).Root));
            foreach (ModsPage.Section section in Enum.GetValues(typeof(ModsPage.Section)))
            {
                ModsPage.Section selected = section;
                pages.Add(("Content/" + section, () =>
                {
                    var page = ModsPage.Build();
                    Ui.OpenTab(page.Q<TabView>(), selected);
                    return page;
                }));
            }
            pages.Add(("Load", () => LoadPage.Build()));
            pages.Add(("Achievements", () => AchievementsPage.Build()));
            pages.Add(("Tutorials", () => TutorialsPage.Build(_ => { })));
            foreach (CreditsPage.Tab tab in Enum.GetValues(typeof(CreditsPage.Tab)))
            {
                CreditsPage.Tab selected = tab;
                pages.Add(("Credits/" + tab, () => CreditsPage.Build(selected)));
            }
            var failures = new List<string>();
            var continueBox = sidebar.Q(className: "os-continue");
            foreach (bool hasSave in new[] { false, true })
            {
                continueBox.SetShown(hasSave);
                continueBox.Q<Label>(className: "os-note").text = hasSave
                    ? "A city with a long name beside the river\n2 December 2026 · 123,456 people" : string.Empty;
                continueBox.Q<Label>(className: "os-error").text = hasSave
                    ? "The saved city could not be opened. Check the installed content and try again." : string.Empty;
                for (int i = 0; i < 10; i++) { EditorApplication.QueuePlayerLoopUpdate(); yield return null; }
                foreach (string failure in UiLayoutAudit.Tree(sidebar)) failures.Add($"Sidebar/save={hasSave} {language}/{scale}: {failure}");
                var sidebarScroll = sidebar.Q<ScrollView>();
                var quit = sidebar.Q<Button>(className: "os-quiet");
                sidebarScroll.ScrollTo(quit);
                for (int i = 0; i < 5; i++) { EditorApplication.QueuePlayerLoopUpdate(); yield return null; }
                Rect viewport = sidebarScroll.contentViewport.worldBound;
                Assert.That(quit.worldBound.yMin, Is.GreaterThanOrEqualTo(viewport.yMin - 1), "Quit must be reachable by scrolling.");
                Assert.That(quit.worldBound.yMax, Is.LessThanOrEqualTo(viewport.yMax + 1), "Quit must fit in the scroll viewport.");
                sidebarScroll.scrollOffset = Vector2.zero;
            }
            foreach (var page in pages)
            {
                content.Clear();
                VisualElement view = page.build();
                content.Add(view);
                // Audit advanced controls too, rather than the zero bounds of closed foldouts.
                view.Query<Foldout>().ForEach(f => f.value = true);
                for (int i = 0; i < 10; i++) { EditorApplication.QueuePlayerLoopUpdate(); yield return null; }
                foreach (string failure in UiLayoutAudit.Tree(content)) failures.Add($"{page.name} {language}/{scale}: {failure}");
                CheckExceptionsNameRealElements(page.name, content, failures);
            }

            // Dialogs that need no running city: each in a modal backdrop over the
            // whole screen, as the modal layer shows them.
            var dialogs = new List<(string name, Func<VisualElement> build)>
            {
                ("Dialog/Export scenario", () => Ui.Box("os-modal-backdrop").With(ExportScenarioPage())),
                ("Dialog/Refused join: content", () => ModSetRefusalView.Build(ModSetRefusal.Encode(new ModSetComparison(new[]
                {
                    new ModSetDifference(ModSetDifferenceKind.Unreadable),
                })), () => { }, () => { })),
                ("Dialog/Refused join: version", () => ModSetRefusalView.Build("GameVersionMismatch 0.1.0", () => { }, () => { })),
                ("Dialog/Refused join: other", () => ModSetRefusalView.Build("The host is full: it has room for 8 players and 8 are playing.", null, () => { })),
            };
            menu.SetShown(false);
            foreach (var dialog in dialogs)
            {
                VisualElement view = dialog.build();
                root.Add(view);
                for (int i = 0; i < 10; i++) { EditorApplication.QueuePlayerLoopUpdate(); yield return null; }
                foreach (string failure in UiLayoutAudit.Tree(view)) failures.Add($"{dialog.name} {language}/{scale}: {failure}");
                CheckExceptionsNameRealElements(dialog.name, view, failures);
                view.RemoveFromHierarchy();
            }

            failures.RemoveAll(Known);
            Assert.That(failures, Is.Empty, string.Join("\n", failures));
        }

        /// <summary>The scenario editor's export page; its class is internal to the UI assembly.</summary>
        static VisualElement ExportScenarioPage()
        {
            Type page = typeof(Ui).Assembly.GetType("OpenSquare.UI.ScenarioExportPage", true);
            return (VisualElement)page.GetMethod("Build", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)
                .Invoke(null, new object[] { (Action)(() => { }) });
        }

        /// <summary>
        /// Layout failures accepted for now, each with its reason: the screen
        /// (as named above, a prefix), the element (its name or one of its
        /// classes) and why. Kept empty; an entry must name an element its
        /// screen really has, or the test fails.
        /// </summary>
        static readonly (string Screen, string Element, string Reason)[] KnownExceptions =
        {
        };

        static bool Known(string failure)
        {
            foreach (var known in KnownExceptions)
                if (failure.StartsWith(known.Screen, StringComparison.Ordinal) && failure.Contains(known.Element)) return true;
            return false;
        }

        static void CheckExceptionsNameRealElements(string screen, VisualElement tree, List<string> failures)
        {
            foreach (var known in KnownExceptions)
            {
                if (!screen.StartsWith(known.Screen, StringComparison.Ordinal)) continue;
                if (tree.Q(known.Element) == null && tree.Q(className: known.Element) == null)
                    failures.Add($"{screen}: the known exception '{known.Element}' ({known.Reason}) names no element of this screen.");
            }
        }

        [TearDown]
        public void TearDown()
        {
            if (host != null) Object.DestroyImmediate(host);
            if (navigationHost != null) Object.DestroyImmediate(navigationHost);
            if (panel != null) Object.DestroyImmediate(panel);
            if (target != null) { target.Release(); Object.DestroyImmediate(target); }
            Translations.Use(Translations.English, null);
        }
    }
}
