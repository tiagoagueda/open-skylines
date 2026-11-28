using System;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Modding;
using OpenSkylines.Scripting;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Trusted C# plugins on the Content page (#368): each C# package's item
    /// says whether its code will load (allowed, needs your permission,
    /// blocked), who signed it and which code it is, and asks for the
    /// player's explicit permission in two steps, with what not sandboxed
    /// means spelled out. A permission covers exactly that code from that
    /// signing key (<see cref="TrustedCode"/>); it can be taken back on the
    /// item. Code not signed by a key the player trusts cannot be allowed at
    /// all: the item's signature badge and "Trust this signer" (#361) come first.
    /// </summary>
    public static class TrustedPluginPanel
    {
        /// <summary>Adds the C# state, signer, code and permission buttons to a package's item. Nothing for packages without C#.</summary>
        public static void Decorate(PackageListItem item, Action refresh)
        {
            ModPackage package = item.Newest;
            if ((package.Manifest.Kind & ModKind.CSharp) == 0)
            {
                return;
            }

            TrustedCodeCheck check = TrustedCode.Check(package, TrustedPlugins.Consents);
            Label badge;
            switch (check.Verdict)
            {
                case TrustedCodeVerdict.Allowed:
                    badge = Ui.Text("C# allowed", "os-badge", "os-badge--compatible");
                    break;
                case TrustedCodeVerdict.NeedsConsent:
                    badge = Ui.Text("C# needs your permission", "os-badge", "os-badge--untested");
                    break;
                case TrustedCodeVerdict.Blocked:
                    badge = Ui.Text("C# blocked", "os-badge", "os-badge--incompatible");
                    break;
                default:
                    badge = Ui.Text("No C# code", "os-badge");
                    break;
            }

            badge.tooltip = check.Reasons.Count > 0 ? string.Join("\n", check.Reasons) : Translations.T("You allowed this code. It loads when a game starts.");
            item.Badges.Add(badge);

            if (check.Verdict == TrustedCodeVerdict.NoCode)
            {
                foreach (string reason in check.Reasons) item.Details.Add(Ui.Raw(reason, "os-tiny", "os-package-reason"));
                return;
            }

            // The signature itself is the item's own badge (#361).
            if (!string.IsNullOrEmpty(check.CodeHash))
            {
                item.Details.Add(Ui.Raw(Translations.T("C# code {0}: {1}", TrustedCode.Short(check.CodeHash), string.Join(", ", check.Assemblies.Select(a => a.Path))), "os-tiny", "os-faint"));
            }

            if (check.Verdict != TrustedCodeVerdict.Allowed)
            {
                foreach (string reason in check.Reasons) item.Details.Add(Ui.Raw(reason, "os-tiny", "os-package-reason"));
            }

            if (!TrustedPlugins.Supported)
            {
                item.Details.Add(Ui.Text("This build of the game cannot load C# plugins.", "os-tiny", "os-package-reason"));
            }

            if (check.Verdict == TrustedCodeVerdict.NeedsConsent)
            {
                // Two steps: the first only shows what allowing means.
                var confirm = Ui.Box("os-col", "os-card");
                confirm.style.display = DisplayStyle.None;
                confirm.Add(Ui.Text("This package runs C# code outside the sandbox. It can do anything your user account can: read and change your files, use the network and run other programs. Allow it only if you trust whoever made and signed it.", "os-note"));
                confirm.Add(Ui.Raw(Translations.T("Signed by {0}, key {1}.", check.Signature.SignerName, ModPublicKey.ShortFingerprint(check.Signature.KeyId)), "os-tiny"));
                confirm.Add(Ui.Raw(Translations.T("Your permission covers exactly this code ({0}) from this signer. An update, or another signer, asks again. It takes effect when the next game starts.", TrustedCode.Short(check.CodeHash)), "os-tiny"));
                confirm.Add(Ui.Box("os-row").With(
                    Ui.Button("Allow and load it", () =>
                    {
                        // Checked again now: the files may have changed since the page was drawn.
                        TrustedCodeCheck now = TrustedCode.Check(package, TrustedPlugins.Consents);
                        if (now.CodeHash == check.CodeHash && TrustedPlugins.Consents.Grant(now))
                        {
                            TrustedPlugins.SaveConsents();
                        }

                        refresh?.Invoke();
                    }),
                    Ui.Button("Cancel", () => confirm.style.display = DisplayStyle.None)));
                item.Details.Add(confirm);
                item.Actions.Add(Ui.Button("Allow its C# code...", () => confirm.style.display = DisplayStyle.Flex));
            }
            else if (check.Consent != null)
            {
                item.Actions.Add(Ui.Button("Revoke C# permission", () =>
                {
                    TrustedPlugins.Consents.Revoke(package.Id);
                    TrustedPlugins.SaveConsents();
                    refresh?.Invoke();
                }));
            }
        }
    }

    /// <summary>
    /// A package's Lua plugins on the Content page (#587): each one's name
    /// and the permissions it declares, read before the package is switched
    /// on (<see cref="Plugin.Declarations"/>), so the player sees what it may
    /// ask to do. Nothing for packages without Lua plugins.
    /// </summary>
    public static class LuaPluginPermissionsPanel
    {
        public static void Decorate(PackageListItem item)
        {
            ModPackage package = item.Newest;
            if (package.Manifest.Plugins.Count == 0)
            {
                return;
            }

            foreach (Plugin.Declaration d in Plugin.Declarations(package))
            {
                string line = d.Error != null
                    ? Translations.T("Lua plugin {0} could not be read: {1}", d.Name, d.Error)
                    : d.Permissions.Count == 0
                        ? Translations.T("Lua plugin {0} asks for no permissions: it can only read the city and post notifications.", d.Name)
                        : Translations.T("Lua plugin {0} may ask to: {1}", d.Name, string.Join(", ", d.Permissions));
                item.Details.Add(Ui.Raw(line, "os-tiny", d.Error != null ? "os-package-reason" : "os-faint"));
            }
        }
    }
}
