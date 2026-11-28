using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>How a joining player's content differs from the host's.</summary>
    public enum ModSetDifferenceKind
    {
        /// <summary>Another game version.</summary>
        GameVersion,
        /// <summary>The same game version number with other plugin APIs (another build).</summary>
        PluginApi,
        /// <summary>The same game version number, but another set of commands (another build).</summary>
        CommandSchema,
        /// <summary>The other side's list could not be read: another game version, or a broken message.</summary>
        Unreadable,
        /// <summary>The host has the package; the joiner does not have it on.</summary>
        Missing,
        /// <summary>The joiner has a package on that the host does not.</summary>
        Extra,
        /// <summary>Both have it, at other versions.</summary>
        OtherVersion,
        /// <summary>Same version, but the files differ (edited locally, another git commit, another build of the package).</summary>
        OtherContent,
        /// <summary>Same version, but its C# assemblies differ.</summary>
        CodeDiffers,
        /// <summary>The same C# code, run by one side and not by the other (not allowed, or not signed by a trusted key).</summary>
        CodeAllowed,
    }

    /// <summary>
    /// One difference. Holds the facts, not the sentence: <see cref="Message"/>
    /// is made when read, in the language of the machine that shows it, so the
    /// host can send the facts (<see cref="ModSetRefusal"/>) and the joiner reads
    /// them in its own language.
    /// </summary>
    public sealed class ModSetDifference
    {
        public ModSetDifferenceKind Kind { get; }
        /// <summary>The package; empty for game-wide differences.</summary>
        public string Id { get; }
        /// <summary>The host's version of the package (or game); null when the host has none.</summary>
        public SemVersion? HostVersion { get; }
        /// <summary>The joiner's version of the package (or game); null when the joiner has none.</summary>
        public SemVersion? JoinerVersion { get; }
        /// <summary>Where the host's copy came from.</summary>
        public ModSetSource Source { get; }
        /// <summary>For <see cref="ModSetDifferenceKind.CodeAllowed"/>: true when the host runs the code and the joiner does not.</summary>
        public bool HostRunsCode { get; }
        /// <summary>For <see cref="ModSetDifferenceKind.PluginApi"/>: each side's APIs, comma separated.</summary>
        public string HostApis { get; }
        public string JoinerApis { get; }

        /// <summary>The entries compared, when compared here (null when read from a refusal).</summary>
        public ModSetEntry Host { get; }
        public ModSetEntry Joiner { get; }

        public ModSetDifference(ModSetDifferenceKind kind, string id = null, SemVersion? hostVersion = null, SemVersion? joinerVersion = null,
            ModSetSource source = default, bool hostRunsCode = false, string hostApis = null, string joinerApis = null,
            ModSetEntry host = null, ModSetEntry joiner = null)
        {
            Kind = kind;
            Id = id ?? string.Empty;
            HostVersion = hostVersion;
            JoinerVersion = joinerVersion;
            Source = source;
            HostRunsCode = hostRunsCode;
            HostApis = hostApis ?? string.Empty;
            JoinerApis = joinerApis ?? string.Empty;
            Host = host;
            Joiner = joiner;
        }

        public bool IsCore => Id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal);

        /// <summary>What differs and what to do, translated now, addressed to the joining player.</summary>
        public string Message => ModSetMatch.Describe(this);

        public override string ToString() => Message;
    }

    /// <summary>The outcome of <see cref="ModSetMatch.Compare"/>.</summary>
    public sealed class ModSetComparison
    {
        public IReadOnlyList<ModSetDifference> Differences { get; }
        /// <summary>Differences known to exist but not listed (a refusal message has room for only so many).</summary>
        public int NotListed { get; }
        public bool IsMatch => Differences.Count == 0 && NotListed == 0;

        /// <summary>One line per difference, for the refusal screen.</summary>
        public IReadOnlyList<string> Lines
        {
            get
            {
                var lines = Differences.Select(d => d.Message).ToList();
                if (NotListed > 0) lines.Add(Translations.T("...and {0} more differences. Compare your Content page with the host's.", NotListed));
                return lines;
            }
        }

        public ModSetComparison(IReadOnlyList<ModSetDifference> differences, int notListed = 0)
        {
            Differences = differences ?? Array.Empty<ModSetDifference>();
            NotListed = Math.Max(0, notListed);
        }

        /// <summary>The refusal screen's heading.</summary>
        public string Heading => IsMatch
            ? string.Empty
            : Translations.T("You cannot join: everyone in a game needs the same game version, packages and plugins as the host. To change:");
    }

    /// <summary>
    /// Compares a joining player's content with the host's (#377). A game
    /// starts, and a join is accepted, only when they match exactly: the
    /// game version, plugin APIs and command layouts, and every package by
    /// id, version and content hash, with the same C# code run on both
    /// sides. The host's set is the reference: the joiner installs or
    /// switches off to match it.
    /// </summary>
    public static class ModSetMatch
    {
        /// <summary>
        /// The differences, game first, then packages by id. Each package
        /// gives at most one difference, the one the player must fix first.
        /// </summary>
        public static ModSetComparison Compare(ModSetDigest host, ModSetDigest joiner)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (joiner == null) throw new ArgumentNullException(nameof(joiner));
            var list = new List<ModSetDifference>();

            if (host.GameVersion != joiner.GameVersion)
            {
                list.Add(new ModSetDifference(ModSetDifferenceKind.GameVersion, hostVersion: host.GameVersion, joinerVersion: joiner.GameVersion));
            }
            else if (!host.Apis.SequenceEqual(joiner.Apis, StringComparer.Ordinal))
            {
                list.Add(new ModSetDifference(ModSetDifferenceKind.PluginApi, hostApis: string.Join(",", host.Apis), joinerApis: string.Join(",", joiner.Apis)));
            }
            else if (host.CommandSchema.Length > 0 && joiner.CommandSchema.Length > 0 && host.CommandSchema != joiner.CommandSchema)
            {
                list.Add(new ModSetDifference(ModSetDifferenceKind.CommandSchema));
            }

            IEnumerable<string> ids = host.Entries.Select(e => e.Id).Union(joiner.Entries.Select(e => e.Id), StringComparer.Ordinal).OrderBy(i => i, StringComparer.Ordinal);
            foreach (string id in ids)
            {
                ModSetDifference d = ComparePackage(id, host.Find(id), joiner.Find(id));
                if (d != null) list.Add(d);
            }

            return new ModSetComparison(list);
        }

        static ModSetDifference ComparePackage(string id, ModSetEntry h, ModSetEntry j)
        {
            if (h != null && j == null) return new ModSetDifference(ModSetDifferenceKind.Missing, id, h.Version, null, h.Source, host: h);
            if (h == null) return new ModSetDifference(ModSetDifferenceKind.Extra, id, null, j.Version, joiner: j);
            ModSetDifferenceKind? kind = null;
            if (h.Version != j.Version) kind = ModSetDifferenceKind.OtherVersion;
            else if (h.CodeHash != j.CodeHash) kind = ModSetDifferenceKind.CodeDiffers;
            else if (!h.ContentHash.SequenceEqual(j.ContentHash)) kind = ModSetDifferenceKind.OtherContent;
            else if (h.CodeLoads != j.CodeLoads) kind = ModSetDifferenceKind.CodeAllowed;
            return kind == null ? null : new ModSetDifference(kind.Value, id, h.Version, j.Version, h.Source, h.CodeLoads, host: h, joiner: j);
        }

        /// <summary>The translated sentence for a difference (see <see cref="ModSetDifference.Message"/>).</summary>
        public static string Describe(ModSetDifference d)
        {
            string id = d.Id;
            string hv = d.HostVersion?.ToString() ?? "?";
            string jv = d.JoinerVersion?.ToString() ?? "?";
            switch (d.Kind)
            {
                case ModSetDifferenceKind.GameVersion:
                    return Translations.T("The host runs game version {0}; you run {1}. Install the same version of the game as the host.", hv, jv);
                case ModSetDifferenceKind.PluginApi:
                    return Translations.T("The host's game runs plugin API {0}; yours runs {1}. Install the same build of the game as the host.", d.HostApis, d.JoinerApis);
                case ModSetDifferenceKind.CommandSchema:
                    return Translations.T("Your game is another build than the host's: its commands differ. Install the same build of the game as the host.");
                case ModSetDifferenceKind.Unreadable:
                    return Translations.T("The host's game could not read your list of packages: you probably run another version of the game. Install the same version as the host.");
                case ModSetDifferenceKind.Missing:
                    return d.IsCore
                        ? Translations.T("You do not have {0} {1}, part of the host's game. Install the same version of the game as the host.", id, hv)
                        : Join(Translations.T("You do not have {0} {1} switched on. Install it and switch it on on the Content page.", id, hv), Where(d.Source));
                case ModSetDifferenceKind.Extra:
                    return d.IsCore
                        ? Translations.T("Your game has {0} {1}, which the host's does not. Install the same version of the game as the host.", id, jv)
                        : Translations.T("You have {0} {1} switched on; the host does not. Switch it off on the Content page.", id, jv);
                case ModSetDifferenceKind.OtherVersion:
                    return d.IsCore
                        ? Translations.T("You have {0} {1}; the host's game has {2}. Install the same version of the game as the host.", id, jv, hv)
                        : Join(Translations.T("You have {0} {1}; the host has {2}. Install version {2} and switch it on instead.", id, jv, hv), Where(d.Source));
                case ModSetDifferenceKind.CodeDiffers:
                    return Join(Translations.T("The C# code of your {0} {1} differs from the host's. Install the host's copy again.", id, hv), Where(d.Source));
                case ModSetDifferenceKind.OtherContent:
                    return d.IsCore
                        ? Translations.T("Your copy of {0} {1} differs from the host's: one of the games was changed. Install the same version of the game as the host, or repair it.", id, hv)
                        : Join(Translations.T("Your copy of {0} {1} differs from the host's: it was changed, or comes from another commit. Install the host's copy again.", id, hv), Where(d.Source));
                case ModSetDifferenceKind.CodeAllowed:
                    return d.HostRunsCode
                        ? Translations.T("The host runs the C# code of {0} {1}, which you have not allowed. Trust its signer and allow it on the Content page, or ask the host to play without it.", id, hv)
                        : Translations.T("You run the C# code of {0} {1}; the host does not. Ask the host to allow it, or take back your permission on the Content page.", id, hv);
                default:
                    return string.Empty;
            }
        }

        /// <summary>Where the host's copy came from, when known.</summary>
        static string Where(ModSetSource source)
        {
            switch (source.Kind)
            {
                case ModSourceKind.Repository:
                    return Translations.T("The host installed it from the repository {0}.", source.Address);
                case ModSourceKind.Git:
                    return source.Commit.Length > 0
                        ? Translations.T("The host installed it from git: {0}, commit {1}.", source.Address, GitAddress.Short(source.Commit))
                        : Translations.T("The host installed it from git: {0}.", source.Address);
                default:
                    return Translations.T("Ask the host where it comes from.");
            }
        }

        static string Join(string first, string second) => second.Length == 0 ? first : first + " " + second;
    }
}
