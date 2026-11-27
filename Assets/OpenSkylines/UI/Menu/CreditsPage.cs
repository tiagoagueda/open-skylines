using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Licences;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The game's licence, the credits (Assets/ThirdParty/CREDITS.md) and every
    /// third-party licence and notice, one tab each. A player build reads them
    /// from StreamingAssets/Licences, copied there after the build by the
    /// editor's BuildLicences; the editor reads the repository's own files.
    /// The texts are legal documents and are shown as written, untranslated.
    /// </summary>
    public static class CreditsPage
    {
        public enum Tab
        {
            Licence,
            Credits,
            ThirdParty,
        }

        static Tab s_LastTab = Tab.Licence;

        /// <summary>The licence files this copy of the game can read, in reading order.</summary>
        public static List<LicenceFiles.Entry> Files() => Application.isEditor
            ? LicenceFiles.InRepository(Path.GetDirectoryName(Application.dataPath))
            : LicenceFiles.InFolder(Path.Combine(Application.streamingAssetsPath, LicenceFiles.FolderName));

        public static VisualElement Build(Tab? tab = null)
        {
            List<LicenceFiles.Entry> files = Files();
            var page = Ui.Box("os-col", "os-grow");
            page.Add(Ui.Text("Credits", "os-h2"));
            page.Add(Ui.Text("OpenSkylines is free software under the MIT licence. It is built on the work of others, named here with their licences.", "os-note"));
            page.Add(Ui.TabView(new List<(Tab, string)>
                {
                    (Tab.Licence, "Licence"),
                    (Tab.Credits, "Credits"),
                    (Tab.ThirdParty, "Third-party notices"),
                },
                tab ?? s_LastTab,
                (t, body) =>
                {
                    var scroll = new ScrollView(ScrollViewMode.Vertical);
                    bool any = false;
                    foreach (LicenceFiles.Entry file in files)
                    {
                        bool show = t == Tab.Licence ? file.Name == LicenceFiles.GameLicence
                            : t == Tab.Credits ? file.Name == LicenceFiles.Credits
                            : file.IsThirdParty;
                        if (!show)
                        {
                            continue;
                        }

                        if (t == Tab.ThirdParty)
                        {
                            scroll.Add(Ui.Raw(file.Name, "os-h3"));
                        }
                        AddText(scroll, file.Path);
                        any = true;
                    }

                    if (!any)
                    {
                        scroll.Add(Ui.Box("os-empty").With(Ui.Text("The licence files are missing from this copy of the game. They come with every build, in the Licences folder next to the game.")));
                    }
                    body.Add(scroll);
                },
                t => s_LastTab = t));
            return page;
        }

        /// <summary>A file's text, one label per paragraph, without rich text so a '&lt;' in it shows as written.</summary>
        static void AddText(VisualElement parent, string path)
        {
            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (IOException e)
            {
                parent.Add(Ui.Raw(e.Message, "os-error"));
                return;
            }

            foreach (string paragraph in LicenceFiles.Paragraphs(text))
            {
                Label label = Ui.Raw(paragraph, "os-note", "os-mt-s");
                label.enableRichText = false;
                parent.Add(label);
            }
        }
    }
}
