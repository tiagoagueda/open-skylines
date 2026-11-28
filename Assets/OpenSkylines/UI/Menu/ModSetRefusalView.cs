using System;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The screen a player sees when the host refuses their join because their
    /// content differs (#377, docs/MULTIPLAYER.md "Same content for everyone"):
    /// a heading, one line per difference with what to do, in this player's
    /// language (<see cref="ModSetRefusal.TryDecode"/>), and buttons to copy the
    /// list (addresses to install from), open the Content page, and close.
    /// The multiplayer runtime calls <see cref="Show"/> when a join ends refused.
    /// </summary>
    public static class ModSetRefusalView
    {
        /// <summary>
        /// True when the refusal is about content (a mod-set refusal, or the
        /// protocol's game-version refusal), so <see cref="Show"/> has something to say.
        /// </summary>
        public static bool IsContentRefusal(string refusalText) =>
            ModSetRefusal.TryDecode(refusalText, out _) || (refusalText ?? string.Empty).StartsWith("GameVersionMismatch", StringComparison.Ordinal);

        /// <summary>
        /// Adds the refusal screen on top of <paramref name="root"/> (a UI document's root) and returns it.
        /// </summary>
        /// <param name="refusalText">The session's end text for a refused join (the refusal's reason and text).</param>
        /// <param name="openContent">Opens the Content page (the main menu's); the button is left out when null.</param>
        /// <param name="closed">Runs after the screen is closed.</param>
        public static VisualElement Show(VisualElement root, string refusalText, Action openContent = null, Action closed = null)
        {
            VisualElement view = Build(refusalText, openContent, closed);
            root.Add(view);
            return view;
        }

        /// <summary>The screen as an element (a modal backdrop), for a caller that places it itself.</summary>
        public static VisualElement Build(string refusalText, Action openContent = null, Action closed = null)
        {
            var backdrop = Ui.Box("os-modal-backdrop");
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.AddToClassList("os-modal-wide");
            panel.Add(Ui.Text("Could not join the game", "os-h2"));

            string heading;
            System.Collections.Generic.IReadOnlyList<string> lines;
            if (ModSetRefusal.TryDecode(refusalText, out ModSetComparison comparison))
            {
                heading = comparison.Heading;
                lines = comparison.Lines;
            }
            else if ((refusalText ?? string.Empty).StartsWith("GameVersionMismatch", StringComparison.Ordinal))
            {
                heading = Translations.T("You cannot join: the host runs another version of the game.");
                lines = new[] { Translations.T("Install the same version of the game as the host, then try again.") };
            }
            else
            {
                heading = Translations.T("The host refused the join.");
                lines = new[] { refusalText ?? string.Empty };
            }

            panel.Add(Ui.Raw(heading, "os-note"));
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            scroll.style.flexGrow = 1;
            foreach (string line in lines)
            {
                Label label = Ui.Raw("• " + line, "os-note");
                label.selection.isSelectable = true; // addresses can be selected and copied
                scroll.Add(label);
            }

            panel.Add(scroll);

            void Close()
            {
                backdrop.RemoveFromHierarchy();
                closed?.Invoke();
            }

            var footer = Ui.Box("os-footer");
            footer.Add(Ui.Button("Copy the list", () => GUIUtility.systemCopyBuffer = heading + "\n" + string.Join("\n", lines)));
            if (openContent != null)
            {
                footer.Add(Ui.Button("Open the Content page", () =>
                {
                    Close();
                    openContent();
                }));
            }

            footer.Add(Ui.Button("Close", Close, "os-primary"));
            panel.Add(footer);
            backdrop.Add(panel);
            return backdrop;
        }
    }
}
