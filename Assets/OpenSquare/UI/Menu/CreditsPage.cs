using System.Collections.Generic;
using System.IO;
using OpenSquare.Core.Licences;
using OpenSquare.Core.Localization;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The game's licence, the credits (Assets/ThirdParty/CREDITS.md) and every
    /// third-party licence and notice, one tab each. A player build reads them
    /// from StreamingAssets/Licences, copied there after the build by the
    /// editor's BuildLicences; the editor reads the repository's own files.
    /// The texts are legal documents and are shown as written, untranslated.
    /// Above the tabs are buttons to the source code and to report an issue
    /// (issue #831). The notice that the project is not affiliated with any
    /// other city-building game (issue #621) is at the top of CREDITS.md, so it
    /// travels with every build.
    /// A last tab, "Support the project", shows how to donate (issues #407,
    /// #623): Buy Me a Coffee, the Bitcoin address, its QR code and a button
    /// that copies the address, and a link to FUNDING.md.
    /// </summary>
    public static class CreditsPage
    {
        public enum Tab
        {
            Licence,
            Credits,
            ThirdParty,
            Support,
        }

        /// <summary>The repository, and its page for opening an issue (it asks to sign in).</summary>
        public const string SourceCodeUrl = "https://source.tiagoagueda.com/tiagoagueda/opensquare";
        public const string ReportIssueUrl = SourceCodeUrl + "/issues/new/choose";

        /// <summary>Screen pixels per QR module, and the clear margin around the code in modules.</summary>
        const int QrModulePixels = 6;
        const int QrQuietModules = 4;

        static Texture2D s_QrTexture;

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
            var project = Ui.Box("os-row", "os-mt-s", "os-project-links");
            project.Add(ProjectLink("source-code", "Source code", SourceCodeUrl));
            project.Add(ProjectLink("report-issue", "Report an issue", ReportIssueUrl));
            page.Add(project);
            page.Add(Ui.TabView(new List<(Tab, string)>
                {
                    (Tab.Licence, "Licence"),
                    (Tab.Credits, "Credits"),
                    (Tab.ThirdParty, "Third-party notices"),
                    (Tab.Support, "Support the project"),
                },
                tab ?? s_LastTab,
                (t, body) =>
                {
                    var scroll = new ScrollView(ScrollViewMode.Vertical);
                    if (t == Tab.Support)
                    {
                        AddSupport(scroll);
                        body.Add(scroll);
                        return;
                    }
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

        /// <summary>A button that opens a page of the project in the browser; its tooltip shows the address.</summary>
        static Button ProjectLink(string name, [Localised] string text, string url)
        {
            Button button = Ui.Button(text, () => Application.OpenURL(url));
            button.name = name;
            button.tooltip = url;
            return button;
        }

        /// <summary>Buy Me a Coffee, the donation address with its QR code and a button that copies it, and the page with both.</summary>
        static void AddSupport(VisualElement parent)
        {
            parent.Add(Ui.Text("Support the project", "os-h3"));
            parent.Add(Ui.Text("If you like OpenSquare but can't contribute code, art or testing, you can help with a donation: through Buy Me a Coffee, or in Bitcoin.", "os-note", "os-mt-s"));

            Label coffee = Ui.Raw(Donations.BuyMeACoffeeUrl, "os-mt-s");
            coffee.enableRichText = false;
            coffee.selection.isSelectable = true;
            parent.Add(coffee);
            var links = Ui.Box("os-row", "os-mt-s");
            links.Add(Ui.Button("Open Buy Me a Coffee", () => Application.OpenURL(Donations.BuyMeACoffeeUrl)));
            links.Add(Ui.Button("All the ways to give", () => Application.OpenURL(Donations.FundingPageUrl)));
            parent.Add(links);

            parent.Add(Ui.Text("The project accepts Bitcoin at this address.", "os-note", "os-mt-s"));

            int side = (Donations.BitcoinQr.Length + 2 * QrQuietModules) * QrModulePixels;
            var qr = new VisualElement { name = "donation-qr" };
            qr.style.width = side;
            qr.style.height = side;
            qr.style.flexShrink = 0;
            qr.style.marginTop = 8;
            qr.style.backgroundImage = new StyleBackground(QrTexture());
            parent.Add(qr);

            Label address = Ui.Raw(Donations.BitcoinAddress, "os-mt-s");
            address.enableRichText = false;
            address.selection.isSelectable = true;
            parent.Add(address);

            Label copied = Ui.Raw("", "os-note");
            var row = Ui.Box("os-row", "os-mt-s");
            row.Add(Ui.Button("Copy address", () =>
            {
                GUIUtility.systemCopyBuffer = Donations.BitcoinAddress;
                copied.text = Translations.T("The address is on the clipboard.");
            }));
            parent.Add(row);
            parent.Add(copied);
            parent.Add(Ui.Text("Scan the code with a wallet, or paste the address. Before sending, check that the address your wallet shows matches this one character for character.", "os-note", "os-mt-s"));
        }

        /// <summary>
        /// The QR code as a small texture, one pixel per module with the clear
        /// margin, drawn with point filtering so it stays sharp when scaled.
        /// Dark modules are white and light ones and the margin transparent, so
        /// the code sits on the dark content panel instead of a white square
        /// (issue #865). That makes it an inverted code (light on dark): most
        /// wallets read it, some readers do not, so the address is shown as text
        /// too.
        /// </summary>
        static Texture2D QrTexture()
        {
            if (s_QrTexture != null)
            {
                return s_QrTexture;
            }

            int size = Donations.BitcoinQr.Length + 2 * QrQuietModules;
            s_QrTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                name = "Donation QR code",
                hideFlags = HideFlags.DontSave,
            };
            s_QrTexture.SetPixels32(QrPixels());
            s_QrTexture.Apply(false, true);
            return s_QrTexture;
        }

        /// <summary>The texture's pixels, bottom row first, as Texture2D wants them.</summary>
        static Color32[] QrPixels()
        {
            int n = Donations.BitcoinQr.Length;
            int size = n + 2 * QrQuietModules;
            var pixels = new Color32[size * size];
            var light = new Color32(255, 255, 255, 0);   // transparent: the panel shows through
            var dark = new Color32(255, 255, 255, 255);  // white on the dark panel
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int mx = x - QrQuietModules, my = y - QrQuietModules;
                    bool isDark = mx >= 0 && my >= 0 && mx < n && my < n && Donations.IsDark(mx, my);
                    // Texture rows run bottom to top; the code's rows top to bottom.
                    pixels[(size - 1 - y) * size + x] = isDark ? dark : light;
                }
            }

            return pixels;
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
