using OpenSkylines.Commands;
using OpenSkylines.Core.Naming;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The dialog a click on the city's name in the status bar opens (issue
    /// #626): a text field and Rename, which sends
    /// <see cref="SetCityNameCommand"/>; a player whose office may not is
    /// told so, as for any command.
    /// </summary>
    public static class CityRenameDialog
    {
        static VisualElement s_Open;

        public static void Open(string current)
        {
            if (s_Open != null && s_Open.panel != null) return;
            VisualElement backdrop = Ui.Box("os-modal-backdrop");
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.AddToClassList("os-modal-narrow");
            panel.Add(Ui.Text("Rename the city", "os-h2"));
            var field = new TextField { value = current ?? string.Empty, maxLength = CityNameCatalog.MaxChars };
            panel.Add(field);

            void Close()
            {
                backdrop.RemoveFromHierarchy();
                s_Open = null;
            }

            void Rename()
            {
                string name = CityNameCatalog.Clean(field.value);
                if (name.Length == 0) return;
                if (name != current) CommandQueue.Enqueue(new SetCityNameCommand(name));
                Close();
            }

            field.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) Rename();
                else if (e.keyCode == KeyCode.Escape) Close();
            }, TrickleDown.TrickleDown);
            panel.Add(Ui.Box("os-footer").With(Ui.Button("Cancel", Close, "os-quiet"), Ui.Button("Rename", Rename, "os-primary")));
            backdrop.Add(panel);
            HudLayout.ModalRoot().Add(backdrop);
            s_Open = backdrop;
            field.schedule.Execute(() => field.Focus());
        }
    }
}
