using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The pause menu's "Export scenario" page in the scenario editor: the
    /// package id, name and description, whether the city is the starting
    /// state, and Export (<see cref="ScenarioExporter"/>).
    /// </summary>
    static class ScenarioExportPage
    {
        public static VisualElement Build(Action back)
        {
            ScenarioExport export = ScenarioExporter.Defaults();
            var panel = Ui.Box("os-panel", "os-modal", "os-col");
            panel.AddToClassList("os-modal-medium");
            panel.Add(Ui.Text("Export scenario", "os-h2"));
            panel.Add(Ui.Text("Writes a package to the content folder with the map as it is now (terraforming and painted layers) and, if chosen, the city as the scenario's starting state. A packed copy for sharing goes to the exports folder.", "os-note"));

            var name = new TextField { value = export.Name };
            var id = new TextField { value = export.PackageId };
            var version = new TextField { value = export.Version };
            var description = new TextField { value = export.Description, multiline = true };
            var city = new Toggle { value = true, text = Translations.T("Start from this city") };
            panel.Add(Ui.Field("Name", name));
            panel.Add(Ui.Field("Package id", id));
            panel.Add(Ui.Field("Version", version));
            panel.Add(Ui.Field("Description", description));
            panel.Add(city);

            var result = Ui.Raw(string.Empty, "os-note");
            var error = Ui.Raw(string.Empty, "os-error");
            Button go = null;
            go = Ui.Button("Export", () =>
            {
                error.text = result.text = string.Empty;
                export.Name = name.value;
                export.PackageId = id.value.Trim();
                export.Description = description.value;
                export.Version = version.value.Trim();
                string target = ScenarioExporter.TargetFolder(export);
                bool replace = go.ClassListContains("os-danger");
                if (!replace && System.IO.Directory.Exists(target))
                {
                    // Two presses to replace a package already there.
                    go.AddToClassList("os-danger");
                    Ui.Localise(go, "Replace it?");
                    return;
                }

                var errors = new List<string>();
                string folder = ScenarioExporter.Export(export, city.value, replace, errors);
                go.RemoveFromClassList("os-danger");
                Ui.Localise(go, "Export");
                if (folder == null)
                {
                    error.text = string.Join(" ", errors);
                    return;
                }

                result.text = Translations.T("Exported to {0}. It is listed with the scenarios of the new-game screen.", folder);
            }, "os-primary");
            void Rearm(ChangeEvent<string> _)
            {
                go.RemoveFromClassList("os-danger");
                Ui.Localise(go, "Export");
            }

            id.RegisterValueChangedCallback(Rearm);
            version.RegisterValueChangedCallback(Rearm);

            panel.Add(result);
            panel.Add(error);
            panel.Add(Ui.Box("os-footer").With(Ui.Button("Back", back), Ui.Box("os-grow"), go));
            return panel;
        }
    }
}
