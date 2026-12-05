using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSquare.Core.Localization;
using OpenSquare.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.Tests
{
    public class CheckboxTests
    {
        [TearDown] public void ResetLanguage() => Translations.Use(Translations.English, null);

        [Test]
        public void CheckboxAndFieldLabelsFollowLanguageChangesButPluginTextStaysLiteral()
        {
            var root = new VisualElement();
            var checkbox = Ui.Checkbox("Full screen", value: true);
            var field = Ui.Checkbox();
            var plugin = Ui.CheckboxRaw("Full screen");
            root.Add(checkbox);
            root.Add(Ui.Field("Reduced motion", field));
            root.Add(plugin);
            Translations.Use("pt-PT", new Dictionary<string, string>
            {
                ["Full screen"] = "Ecrã inteiro", ["Reduced motion"] = "Movimento reduzido",
            });
            Ui.Retranslate(root);
            Assert.That(checkbox.Q<Label>(className: "unity-toggle__text").text, Is.EqualTo("Ecrã inteiro"));
            Assert.That(field.Q<Label>(className: "unity-toggle__text").text, Is.EqualTo("Movimento reduzido"));
            Assert.That(plugin.Q<Label>(className: "unity-toggle__text").text, Is.EqualTo("Full screen"));
            Assert.That(checkbox.value, Is.True);
            Assert.That(field.value, Is.False);
        }

        [Test]
        public void ProductionCheckboxesUseTheSharedBuilder()
        {
            var exceptions = new List<string>();
            foreach (string file in Directory.GetFiles(Path.Combine(Application.dataPath, "OpenSquare"), "*.cs", SearchOption.AllDirectories))
            {
                string path = file.Replace('\\', '/');
                if (path.Contains("/Tests/") || path.EndsWith("/UI/Common/Ui.cs")) continue;
                if (Regex.IsMatch(File.ReadAllText(file), @"new\s+(?:UnityEngine\.UIElements\.)?Toggle\s*[({]")) exceptions.Add(path);
            }
            Assert.That(exceptions, Is.Empty, "Use Ui.Checkbox / Ui.CheckboxRaw so labels wrap and stay beside the input.");
        }
    }
}
