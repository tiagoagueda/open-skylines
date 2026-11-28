using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Commands.Net;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// This machine's content for a multiplayer handshake (#377,
    /// docs/MULTIPLAYER.md "Same content for everyone"): the digest of the
    /// set a multiplayer game loads here (the game's own packages and the
    /// enabled community ones), with this build's command layouts, and the
    /// check the coordinator runs on a joiner's.
    /// </summary>
    public static class MultiplayerContent
    {
        /// <summary>
        /// The requests a multiplayer game starts with on this machine: every
        /// core.* package and the enabled community ones. Start the game with
        /// these (<see cref="GameContent.StartGame"/>), so what loads is what was compared.
        /// </summary>
        public static List<ModRequest> Requests(IEnumerable<ModPackage> installed, IEnumerable<string> enabledMods)
        {
            var enabled = new HashSet<string>(enabledMods ?? Enumerable.Empty<string>());
            return installed.Where(p => p.Manifest.IsCore || enabled.Contains(p.Id)).Select(p => p.Id).Distinct().OrderBy(id => id, System.StringComparer.Ordinal)
                .Select(id => new ModRequest(id)).ToList();
        }

        /// <summary>
        /// The digest of the set that would load here, or null (with the
        /// reasons in <paramref name="errors"/>) when it cannot be resolved.
        /// <paramref name="enabledMods"/> is the Content page's choice
        /// (<c>UserSettings.LastSetup.EnabledMods</c>).
        /// </summary>
        public static ModSetDigest Digest(IEnumerable<string> enabledMods, List<string> errors)
        {
            List<ModPackage> installed = GameContent.FindInstalled(errors);
            try
            {
                ModResolution resolution = ModResolver.Resolve(installed, Requests(installed, enabledMods));
                if (!resolution.Success)
                {
                    errors?.AddRange(resolution.Errors);
                    return null;
                }

                return Digest(resolution.LoadOrder);
            }
            finally
            {
                installed.ForEach(p => p.Dispose());
            }
        }

        /// <summary>The digest of a given load order (a running game's <see cref="GameContent.Loaded"/>).</summary>
        public static ModSetDigest Digest(IEnumerable<ModPackage> loadOrder)
        {
            string mods = ModPaths.UserModsFolder;
            var sources = ModSetSources.Lookup(RepositoryRegistry.Load(mods), GitSourceRegistry.Load(mods));
            TrustedCodeConsents consents = TrustedPlugins.Consents;
            bool supported = TrustedPlugins.Supported;
            return ModSetDigest.Build(loadOrder,
                p => supported ? TrustedCode.Check(p, consents) : TrustedCode.Check(p, null, CodeSignature.None), // the hash either way; "runs" only when it would load
                sources,
                commandSchema: CommandCodec.Schema.Fingerprint());
        }

        /// <summary>
        /// Fills a session identity: game version, the digest's bytes and the
        /// check (<see cref="ModSetHandshake.Check"/>). False, with reasons,
        /// when this machine's own set cannot be resolved; do not host or join then.
        /// </summary>
        public static bool Fill(LocalIdentity me, IEnumerable<string> enabledMods, List<string> errors)
        {
            ModSetDigest digest = Digest(enabledMods, errors);
            return digest != null && Fill(me, digest, errors);
        }

        /// <summary>As above with a digest already made; false when it is too large for the handshake.</summary>
        public static bool Fill(LocalIdentity me, ModSetDigest digest, List<string> errors)
        {
            byte[] bytes = digest.ToBytes();
            if (bytes.Length > NetLimits.MaxDigestBytes)
            {
                errors?.Add(Core.Localization.Translations.T("Too many packages are switched on for a multiplayer game ({0}). Switch some off on the Content page.", digest.Entries.Count));
                return false;
            }

            me.GameVersion = GameVersion.Current.ToString();
            me.ModSetDigest = bytes;
            me.CheckModSet = ModSetHandshake.Check;
            return true;
        }
    }
}
