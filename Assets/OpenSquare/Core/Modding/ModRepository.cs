using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Modding
{
    // Package repositories (#362): an index file (index.json) lists packages
    // and their versions with download addresses and checksums; the Content
    // page browses one or more indexes, installs a package with what it needs
    // and updates installed ones. Unity-free; downloads sit behind
    // IRepositoryTransport so tests need no network. See "Repositories" in
    // docs/MODDING.md for the format and where the game's own index lives.

    /// <summary>Checks of repository and download addresses.</summary>
    public static class RepositoryAddress
    {
        const string Forbidden = "\"'`\\<>|{}^";

        /// <summary>
        /// True for an <c>https://</c> address with a host, no user name or
        /// password, and nothing a player could not type into a browser. Plain
        /// http, <c>file://</c> and local paths are refused.
        /// </summary>
        public static bool IsValid(string url, out string error)
        {
            error = null;
            string u = url?.Trim();
            if (string.IsNullOrEmpty(u))
            {
                error = Translations.T("Paste the address of a repository index (index.json).");
                return false;
            }

            if (u.Length > 2048 || u.Any(c => c <= ' ' || c == 0x7f || Forbidden.IndexOf(c) >= 0))
            {
                error = Translations.T("This address has characters a repository address cannot have.");
                return false;
            }

            if (!u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(u, UriKind.Absolute, out Uri parsed)
                || string.IsNullOrEmpty(parsed.Host))
            {
                error = Translations.T("Only https:// repository addresses can be used.");
                return false;
            }

            if (parsed.UserInfo.Length > 0)
            {
                error = Translations.T("Leave user names and passwords out of the address.");
                return false;
            }

            return true;
        }

        /// <summary>
        /// A download address from an index, made absolute against the index's
        /// own address (so an index can name files next to it), or null when
        /// the result is not a valid https address.
        /// </summary>
        public static string Resolve(string indexUrl, string reference)
        {
            if (string.IsNullOrWhiteSpace(reference) || !Uri.TryCreate(indexUrl, UriKind.Absolute, out Uri baseUri)) return null;
            if (!Uri.TryCreate(baseUri, reference.Trim(), out Uri full)) return null;
            string result = full.AbsoluteUri;
            return IsValid(result, out _) ? result : null;
        }

        /// <summary>The same index, whatever its spelling: case and a trailing slash.</summary>
        public static string Canonical(string url) => (url ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
    }

    /// <summary>One downloadable version of a package, as an index lists it.</summary>
    public sealed class RepositoryVersion
    {
        public RepositoryPackage Package;
        public SemVersion Version;
        /// <summary>Absolute https address of the <c>.osmod</c> file.</summary>
        public string Url;
        /// <summary>SHA-256 of the file, 64 lower-case hex digits.</summary>
        public string Sha256;
        /// <summary>Size of the file in bytes.</summary>
        public long Size;
        /// <summary>
        /// Fingerprint of the key the package must be signed with (#361), or
        /// empty when the index does not say. When given, an unsigned file or
        /// one signed with another key is refused.
        /// </summary>
        public string Key = string.Empty;

        /// <summary>
        /// The repository's signed verification result for this file (#409),
        /// or null when the index has none (or a malformed one). It counts only
        /// when <see cref="RepositoryVerification.Check"/> says Trusted.
        /// </summary>
        public RepositoryVerification Verification;

        /// <summary>
        /// A stand-in package built from the index entry (manifest only, no
        /// files), so the resolver, the compatibility badge and the listing
        /// item treat it like an installed package.
        /// </summary>
        public ModPackage Stub;

        public string Id => Package.Id;
        public ModManifest Manifest => Stub.Manifest;

        /// <summary>The file name it is installed under: <c>&lt;id&gt;-&lt;version&gt;.osmod</c>.</summary>
        public string FileName => Id + "-" + Version + ModPaths.Extension;

        public override string ToString() => $"{Id} {Version}";
    }

    /// <summary>One package of an index, with every version it offers.</summary>
    public sealed class RepositoryPackage
    {
        public string Id;
        public string Name;
        public string Description = string.Empty;
        public string Author = string.Empty;
        /// <summary>A web page about the package (https), or empty.</summary>
        public string Homepage = string.Empty;
        /// <summary>The index it came from.</summary>
        public RepositoryIndex Index;
        public readonly List<RepositoryVersion> Versions = new List<RepositoryVersion>();

        /// <summary>
        /// Its name and description in other languages, by language code
        /// (<c>"translations"</c>, #821); English is <see cref="Name"/> and
        /// <see cref="Description"/>. Either may be empty.
        /// </summary>
        public readonly Dictionary<string, (string Name, string Description)> Translations =
            new Dictionary<string, (string, string)>(StringComparer.Ordinal);

        /// <summary>The name in <paramref name="language"/>: regional, then base language, then English.</summary>
        public string NameIn(string language) => In(language, t => t.Name) ?? Name;

        /// <summary>The description in <paramref name="language"/>, falling back as <see cref="NameIn"/> does.</summary>
        public string DescriptionIn(string language) => In(language, t => t.Description) ?? Description;

        string In(string language, Func<(string Name, string Description), string> pick)
        {
            foreach (string code in LanguageCode.FallbackChain(language))
            {
                if (Translations.TryGetValue(code, out (string Name, string Description) t) && !string.IsNullOrEmpty(pick(t)))
                {
                    return pick(t);
                }
            }

            return null;
        }

        public RepositoryVersion Newest => Versions.OrderByDescending(v => v.Version).FirstOrDefault();
    }

    /// <summary>
    /// A repository index (<c>index.json</c>), format 1:
    /// <code>
    /// { "format": 1, "name": "OpenSquare community content",
    ///   "packages": [ { "id": "someone.station-props", "name": "Station props",
    ///     "description": "...", "author": "...", "homepage": "https://...",
    ///     "category": ["props"],
    ///     "versions": [ { "version": "1.2.0", "url": "someone.station-props-1.2.0.osmod",
    ///       "sha256": "...", "size": 123456, "game": "&gt;=0.1", "api": "1", "kind": ["assets"],
    ///       "dependencies": { "core.rail": "&gt;=1.0" }, "conflicts": {} } ] } ] }
    /// </code>
    /// A package may also carry <c>"translations": { "pt-PT": { "name": "...",
    /// "description": "..." } }</c> (#821): its name and description in other
    /// languages, at most <see cref="MaxLanguages"/>, clipped like the English,
    /// which stays required.
    /// Version fields repeat the package's manifest so the game can resolve
    /// and badge it before downloading; once downloaded, the file's own
    /// manifest must agree on id and version. Entries that are not valid are
    /// skipped and reported, not the whole index.
    /// </summary>
    public sealed class RepositoryIndex
    {
        public const string FileName = "index.json";
        public const int Format = 1;

        /// <summary>Largest index accepted.</summary>
        public const long MaxBytes = 16L << 20;

        /// <summary>Largest package file accepted.</summary>
        public const long MaxPackageBytes = 1L << 30;

        /// <summary>Most packages one index may list, and versions per package; the rest are skipped and reported (#516).</summary>
        public const int MaxPackages = 10_000;
        public const int MaxVersionsPerPackage = 500;

        /// <summary>Most languages one package's <c>"translations"</c> may hold; the rest are skipped and reported.</summary>
        public const int MaxLanguages = 64;

        static readonly Regex s_Sha256 = new Regex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

        /// <summary>Where it was read from.</summary>
        public string Url;
        public string Name;
        public readonly List<RepositoryPackage> Packages = new List<RepositoryPackage>();

        /// <summary>True when the copy was read from the cache because the repository could not be reached.</summary>
        public bool FromCache;

        public RepositoryPackage Find(string id) => Packages.FirstOrDefault(p => p.Id == id);

        public static RepositoryIndex Parse(string json, string url, List<string> errors = null)
        {
            var index = new RepositoryIndex { Url = url, Name = url };
            object root;
            try
            {
                root = JsonLite.Parse(json ?? string.Empty);
            }
            catch (JsonLite.ParseException e)
            {
                errors?.Add($"{url}: {e.Message}");
                return index;
            }

            if (!(root is Dictionary<string, object>))
            {
                errors?.Add($"{url}: not a repository index");
                return index;
            }

            int format = JsonLite.Int(root, "format", 0);
            if (format != Format)
            {
                errors?.Add($"{url}: index format {format} is not one this game reads (expected {Format}); the game may need an update");
                return index;
            }

            string name = JsonLite.Str(root, "name");
            if (!string.IsNullOrWhiteSpace(name)) index.Name = Clip(name, 200);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (object p in JsonLite.Arr(root, "packages") ?? new List<object>())
            {
                if (index.Packages.Count >= MaxPackages)
                {
                    errors?.Add($"{url}: lists more than {MaxPackages} packages; the rest are skipped");
                    break;
                }

                string id = JsonLite.Str(p, "id");
                if (!ModManifest.IsValidId(id) || id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal))
                {
                    errors?.Add($"{url}: package '{id}' is not a valid community package id and is skipped");
                    continue;
                }

                if (!ids.Add(id))
                {
                    errors?.Add($"{url}: package {id} is listed twice; the first is kept");
                    continue;
                }

                var package = new RepositoryPackage
                {
                    Id = id,
                    Index = index,
                    Name = Clip(JsonLite.Str(p, "name") ?? id, 200),
                    Description = Clip(JsonLite.Str(p, "description") ?? string.Empty, 4000),
                    Author = Clip(JsonLite.Str(p, "author") ?? string.Empty, 200),
                };
                ReadTranslations(url, package, JsonLite.Obj(p, "translations"), errors);
                string homepage = JsonLite.Str(p, "homepage");
                if (!string.IsNullOrEmpty(homepage) && RepositoryAddress.IsValid(homepage, out _)) package.Homepage = homepage.Trim();
                List<string> categories = Strings(p, "category");

                var numbers = new HashSet<SemVersion>();
                foreach (object v in JsonLite.Arr(p, "versions") ?? new List<object>())
                {
                    if (package.Versions.Count >= MaxVersionsPerPackage)
                    {
                        errors?.Add($"{url}: {id} lists more than {MaxVersionsPerPackage} versions; the rest are skipped");
                        break;
                    }

                    string problem = ReadVersion(index, package, categories, v, errors, out RepositoryVersion version);
                    if (problem != null)
                    {
                        errors?.Add($"{url}: {id} {JsonLite.Str(v, "version")}: {problem}");
                        continue;
                    }

                    if (!numbers.Add(version.Version))
                    {
                        errors?.Add($"{url}: {id} {version.Version} is listed twice; the first is kept");
                        continue;
                    }

                    package.Versions.Add(version);
                }

                if (package.Versions.Count > 0) index.Packages.Add(package);
            }

            return index;
        }

        static void ReadTranslations(string url, RepositoryPackage package, Dictionary<string, object> translations, List<string> errors)
        {
            if (translations == null)
            {
                return;
            }

            foreach (KeyValuePair<string, object> t in translations.OrderBy(t => t.Key, StringComparer.Ordinal))
            {
                string code = t.Key.Length > 35 ? string.Empty : LanguageCode.Normalise(t.Key);
                if (code.Length == 0 || LanguageCode.Primary(code) == "en" || !(t.Value is Dictionary<string, object>))
                {
                    errors?.Add($"{url}: {package.Id}: translations: '{Clip(t.Key, 40)}' is not another language's name and description; skipped");
                    continue;
                }

                if (package.Translations.Count >= MaxLanguages)
                {
                    errors?.Add($"{url}: {package.Id}: more than {MaxLanguages} translations; the rest are skipped");
                    break;
                }

                package.Translations[code] = (
                    Clip(JsonLite.Str(t.Value, "name") ?? string.Empty, 200),
                    Clip(JsonLite.Str(t.Value, "description") ?? string.Empty, 4000));
            }
        }

        static string ReadVersion(RepositoryIndex index, RepositoryPackage package, List<string> categories, object v, List<string> errors, out RepositoryVersion version)
        {
            version = null;
            if (!SemVersion.TryParse(JsonLite.Str(v, "version"), out SemVersion number))
            {
                return "not a semantic version";
            }

            string url = RepositoryAddress.Resolve(index.Url, JsonLite.Str(v, "url"));
            if (url == null)
            {
                return "its url is missing or not an https address";
            }

            string sha = JsonLite.Str(v, "sha256")?.Trim().ToLowerInvariant();
            if (sha == null || !s_Sha256.IsMatch(sha))
            {
                return "it has no valid sha256";
            }

            double size = JsonLite.Num(v, "size") ?? -1;
            if (size <= 0 || size > MaxPackageBytes || size != Math.Floor(size))
            {
                return $"its size must be between 1 byte and {MaxPackageBytes / (1024 * 1024)} MB";
            }

            string key = JsonLite.Str(v, "key")?.Trim().ToLowerInvariant() ?? string.Empty;
            if (key.Length > 0 && !ModTrust.IsFingerprint(key))
            {
                return "its key is not a key fingerprint (64 hex digits)";
            }

            // The stand-in manifest: the same fields a real one has, checked by the same parser.
            var toml = new TomlWriter()
                .Set("id", package.Id)
                .Set("name", package.Name)
                .Set("version", number.ToString())
                .Set("description", package.Description)
                .Set("author", package.Author)
                .Set("game", JsonLite.Str(v, "game") ?? "*");
            string api = JsonLite.Str(v, "api");
            if (!string.IsNullOrEmpty(api)) toml.Set("api", api);
            List<string> kind = Strings(v, "kind");
            if (kind.Count > 0) toml.Set("kind", kind);
            if (categories.Count > 0) toml.Set(ModCategories.ManifestKey, categories);
            foreach (string table in new[] { "dependencies", "conflicts" })
            {
                Dictionary<string, object> ranges = JsonLite.Obj(v, table);
                if (ranges == null || ranges.Count == 0) continue;
                toml.Table(table);
                foreach (KeyValuePair<string, object> r in ranges.OrderBy(r => r.Key, StringComparer.Ordinal))
                {
                    if (!(r.Value is string range)) return $"{table}: {r.Key} needs a version range string";
                    toml.Set(r.Key, range);
                }
            }

            ModPackage stub;
            try
            {
                stub = ModPackage.FromMemory(toml.ToString());
            }
            catch (ModException e)
            {
                return e.Message;
            }

            version = new RepositoryVersion { Package = package, Version = number, Url = url, Sha256 = sha, Size = (long)size, Key = key, Stub = stub };

            // A repository's signed check (#409): a bad one is dropped and reported, the version stays.
            if (v is Dictionary<string, object> entry && entry.TryGetValue(RepositoryVerification.JsonKey, out object verified) && verified != null)
            {
                version.Verification = RepositoryVerification.Read(verified, package.Id, number, sha, out string verificationProblem);
                if (verificationProblem != null) errors?.Add($"{index.Url}: {package.Id} {number}: {verificationProblem}; it is ignored");
            }

            return null;
        }

        static List<string> Strings(object o, string key)
        {
            var result = new List<string>();
            if (!(o is Dictionary<string, object> d) || !d.TryGetValue(key, out object value)) return result;
            if (value is string one) result.Add(one);
            else if (value is List<object> many) result.AddRange(many.OfType<string>());
            return result;
        }

        static string Clip(string text, int max) => text.Length <= max ? text : text.Substring(0, max);
    }

    /// <summary>
    /// Fetches files for the repository client. <see cref="HttpRepositoryTransport"/>
    /// downloads over https; tests use a fake that reads local files.
    /// </summary>
    public interface IRepositoryTransport
    {
        /// <summary>
        /// Downloads <paramref name="url"/> into a new file at
        /// <paramref name="destination"/>. False, with a reason in
        /// <paramref name="error"/>, when it fails or is larger than
        /// <paramref name="maxBytes"/> (no file is left behind then).
        /// </summary>
        bool Download(string url, string destination, long maxBytes, out string error);
    }

    /// <summary>Downloads over https with .NET's HttpClient; never follows a redirect to plain http.</summary>
    public sealed class HttpRepositoryTransport : IRepositoryTransport
    {
        static readonly HttpClient s_Client = CreateClient();

        static HttpClient CreateClient()
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenSquare/" + GameVersion.Current);
            return client;
        }

        public bool Download(string url, string destination, long maxBytes, out string error)
        {
            error = null;
            if (!RepositoryAddress.IsValid(url, out error)) return false;
            string partial = destination + ".part";
            try
            {
                using (HttpResponseMessage response = s_Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    if (response.RequestMessage?.RequestUri != null && response.RequestMessage.RequestUri.Scheme != Uri.UriSchemeHttps)
                    {
                        error = Translations.T("The server sent the download to an address that is not https.");
                        return false;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        error = Translations.T("The server answered {0} {1}.", (int)response.StatusCode, response.ReasonPhrase ?? string.Empty);
                        return false;
                    }

                    if (response.Content.Headers.ContentLength is long length && length > maxBytes)
                    {
                        error = Translations.T("The file is larger than {0} MB.", maxBytes / (1024 * 1024));
                        return false;
                    }

                    using (Stream input = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (FileStream output = File.Create(partial))
                    {
                        var buffer = new byte[81920];
                        long total = 0;
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            total += read;
                            if (total > maxBytes)
                            {
                                error = Translations.T("The file is larger than {0} MB.", maxBytes / (1024 * 1024));
                                return false;
                            }

                            output.Write(buffer, 0, read);
                        }
                    }
                }

                if (File.Exists(destination)) File.Delete(destination);
                File.Move(partial, destination);
                return true;
            }
            catch (Exception e) when (e is HttpRequestException || e is IOException || e is OperationCanceledException || e is UnauthorizedAccessException)
            {
                error = e.Message;
                return false;
            }
            finally
            {
                try
                {
                    if (File.Exists(partial)) File.Delete(partial);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>One package the client installed: which file, from which index, and what its signature check (#361) said.</summary>
    public sealed class RepositoryInstall
    {
        /// <summary>File name inside the content folder (<c>&lt;id&gt;-&lt;version&gt;.osmod</c>).</summary>
        public string File;
        public string Id;
        public SemVersion Version;
        /// <summary>The index it was installed from.</summary>
        public string Repository;
        public string Sha256;
        /// <summary>The signature check when it was installed (<see cref="ModSigning.Verify(ModPackage, ModTrust)"/>).</summary>
        public ModSignatureStatus Signature = ModSignatureStatus.Unsigned;
        /// <summary>The signer's name in the signature; empty when unsigned.</summary>
        public string Signer = string.Empty;
        /// <summary>The signing key's fingerprint; empty when unsigned. An update must keep it.</summary>
        public string Key = string.Empty;
    }

    /// <summary>
    /// The repositories the player uses and the packages installed from them,
    /// kept in <c>repositories.toml</c> in the content folder. Entries that
    /// fail the address or file-name checks are dropped on reading, so a
    /// hand-edited file cannot point the client outside the folder.
    /// </summary>
    public sealed class RepositoryRegistry
    {
        public const string FileName = "repositories.toml";

        /// <summary>
        /// The game's own index: a repository on the project's Forgejo whose
        /// <c>index.json</c> and package files are served as plain files
        /// (docs/MODDING.md, "Repositories").
        /// </summary>
        public const string DefaultRepository = "https://source.tiagoagueda.com/tiagoagueda/opensquare-content/raw/branch/main/index.json";

        static readonly Regex s_File = new Regex(@"^[a-z0-9][a-z0-9_.-]*-[0-9A-Za-z.+-]+\.osmod$", RegexOptions.CultureInvariant);

        /// <summary>Check the repositories for new versions when the main menu opens (never installs by itself).</summary>
        public bool CheckOnStart = true;

        /// <summary>Index addresses, in the order their packages win when two list the same version.</summary>
        public readonly List<string> Repositories = new List<string>();

        public readonly List<RepositoryInstall> Installed = new List<RepositoryInstall>();

        public static RepositoryRegistry CreateDefault()
        {
            var registry = new RepositoryRegistry();
            registry.Repositories.Add(DefaultRepository);
            return registry;
        }

        public RepositoryInstall FindFile(string file) => Installed.FirstOrDefault(i => string.Equals(i.File, file, StringComparison.OrdinalIgnoreCase));

        public static bool IsValidFile(string file) => file != null && file.Length <= 200 && s_File.IsMatch(file);

        public static RepositoryRegistry Parse(string toml, List<string> errors = null)
        {
            var registry = new RepositoryRegistry();
            Dictionary<string, object> root;
            try
            {
                root = TomlLite.Parse(toml ?? string.Empty);
            }
            catch (TomlLite.ParseException e)
            {
                errors?.Add($"{FileName}: {e.Message}");
                return CreateDefault();
            }

            if (root.TryGetValue("check_on_start", out object check) && check is bool c) registry.CheckOnStart = c;
            if (root.TryGetValue("repositories", out object repos) && repos is List<object> list)
            {
                foreach (string url in list.OfType<string>())
                {
                    if (RepositoryAddress.IsValid(url, out _) && !registry.Repositories.Any(r => RepositoryAddress.Canonical(r) == RepositoryAddress.Canonical(url)))
                    {
                        registry.Repositories.Add(url.Trim());
                    }
                    else
                    {
                        errors?.Add($"{FileName}: repository '{url}' is not valid and is ignored");
                    }
                }
            }

            foreach (KeyValuePair<string, object> kv in root.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!(kv.Value is Dictionary<string, object> table)) continue;
                string id = table.TryGetValue("id", out object i) ? i as string : null;
                string version = table.TryGetValue("version", out object v) ? v as string : null;
                string repository = table.TryGetValue("repository", out object r) ? r as string : null;
                string sha = table.TryGetValue("sha256", out object s) ? s as string ?? string.Empty : string.Empty;
                string signature = table.TryGetValue("signature", out object t) ? t as string : null;
                string signer = table.TryGetValue("signer", out object g) ? g as string ?? string.Empty : string.Empty;
                string key = table.TryGetValue("key", out object k) ? k as string ?? string.Empty : string.Empty;
                if (key.Length > 0 && !ModTrust.IsFingerprint(key)) key = string.Empty;
                if (!IsValidFile(kv.Key) || !ModManifest.IsValidId(id) || !SemVersion.TryParse(version, out SemVersion parsed)
                    || !string.Equals(kv.Key, id + "-" + parsed + ModPaths.Extension, StringComparison.Ordinal)
                    || !RepositoryAddress.IsValid(repository, out _) || registry.FindFile(kv.Key) != null)
                {
                    errors?.Add($"{FileName}: [{kv.Key}] is not a valid entry and is ignored");
                    continue;
                }

                registry.Installed.Add(new RepositoryInstall
                {
                    File = kv.Key,
                    Id = id,
                    Version = parsed,
                    Repository = repository,
                    Sha256 = sha,
                    Signature = Enum.TryParse(signature, true, out ModSignatureStatus st) ? st : ModSignatureStatus.Unsigned,
                    Signer = signer,
                    Key = key,
                });
            }

            return registry;
        }

        public string ToToml()
        {
            var sb = new StringBuilder();
            sb.Append("# Package repositories and what was installed from them (Content page, \"Repositories\"). Written by the game.\n");
            sb.Append("check_on_start = ").Append(CheckOnStart ? "true" : "false").Append('\n');
            sb.Append("repositories = [").Append(string.Join(", ", Repositories.Select(TomlWriter.Quote))).Append("]\n");
            foreach (RepositoryInstall i in Installed.OrderBy(i => i.File, StringComparer.Ordinal))
            {
                sb.Append('\n').Append('[').Append(TomlWriter.Key(i.File)).Append("]\n");
                sb.Append("id = ").Append(TomlWriter.Quote(i.Id)).Append('\n');
                sb.Append("version = ").Append(TomlWriter.Quote(i.Version.ToString())).Append('\n');
                sb.Append("repository = ").Append(TomlWriter.Quote(i.Repository)).Append('\n');
                sb.Append("sha256 = ").Append(TomlWriter.Quote(i.Sha256 ?? string.Empty)).Append('\n');
                sb.Append("signature = ").Append(TomlWriter.Quote(i.Signature.ToString().ToLowerInvariant())).Append('\n');
                sb.Append("signer = ").Append(TomlWriter.Quote(i.Signer ?? string.Empty)).Append('\n');
                sb.Append("key = ").Append(TomlWriter.Quote(i.Key ?? string.Empty)).Append('\n');
            }

            return sb.ToString();
        }

        /// <summary>The registry in <paramref name="modsFolder"/>; a new one lists <see cref="DefaultRepository"/>.</summary>
        public static RepositoryRegistry Load(string modsFolder, List<string> errors = null)
        {
            string path = Path.Combine(modsFolder, FileName);
            return File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8), errors) : CreateDefault();
        }

        public void Save(string modsFolder)
        {
            Directory.CreateDirectory(modsFolder);
            string path = Path.Combine(modsFolder, FileName);
            string temp = path + ".tmp";
            File.WriteAllText(temp, ToToml(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }

    /// <summary>What installing a package needs: the versions to download (dependencies first) or why it cannot.</summary>
    public sealed class RepositoryPlan
    {
        public bool Success => Errors.Count == 0;
        public readonly List<string> Errors = new List<string>();

        /// <summary>The version the player asked for (or the one chosen for them).</summary>
        public RepositoryVersion Target;

        /// <summary>Versions to download, in load order; packages already installed at the chosen version are not in it.</summary>
        public readonly List<RepositoryVersion> Downloads = new List<RepositoryVersion>();

        public long TotalBytes => Downloads.Sum(d => d.Size);
    }

    public sealed class RepositoryInstallResult
    {
        public bool Success => Error == null;
        public string Error;
        public RepositoryPlan Plan;
        /// <summary>What was installed, in load order.</summary>
        public readonly List<RepositoryInstall> Installed = new List<RepositoryInstall>();
        /// <summary>Older files removed by an update.</summary>
        public readonly List<string> Removed = new List<string>();
    }

    /// <summary>A newer version available for an installed package.</summary>
    public sealed class RepositoryUpdate
    {
        public string Id;
        public SemVersion Installed;
        public RepositoryVersion Available;
        /// <summary>True when the new version adds C# code the installed one did not have.</summary>
        public bool AddsCode;
    }

    /// <summary>
    /// Reads repository indexes, plans and runs installs and updates in one
    /// content folder. Downloads go to a hidden staging folder, are checked
    /// (size, SHA-256, signature, a valid package whose manifest agrees with
    /// the index) and only then moved in as <c>&lt;id&gt;-&lt;version&gt;.osmod</c>.
    /// Nothing is written outside the content folder, nothing downloaded
    /// runs, and installing never enables a package. Thread safe: the
    /// Content page runs it off the main thread.
    /// </summary>
    public sealed class RepositoryClient
    {
        /// <summary>Hidden folder inside the content folder where downloads wait for their checks.</summary>
        public const string StagingFolder = ".repo-staging";

        /// <summary>Hidden folder inside the content folder with the last copy of each index, for browsing offline.</summary>
        public const string CacheFolder = ".repo-cache";

        readonly object m_Lock = new object();
        readonly IRepositoryTransport m_Transport;
        readonly Func<ModTrust> m_Trust;
        RepositoryRegistry m_Registry;
        List<RepositoryIndex> m_Indexes = new List<RepositoryIndex>();
        List<string> m_IndexErrors = new List<string>();

        public string ModsFolder { get; }

        /// <param name="trust">The keys signatures are checked against (#361; the game passes <see cref="ModTrust.Current"/>); null: only the game's keys.</param>
        public RepositoryClient(string modsFolder, IRepositoryTransport transport, ModTrust trust = null)
            : this(modsFolder, transport, () => trust)
        {
        }

        /// <param name="trust">Asked for the current trust at every install, so keys trusted meanwhile count (the game passes <c>() =&gt; ModTrust.Current</c>).</param>
        public RepositoryClient(string modsFolder, IRepositoryTransport transport, Func<ModTrust> trust)
        {
            ModsFolder = Path.GetFullPath(modsFolder);
            m_Transport = transport ?? throw new ArgumentNullException(nameof(transport));
            m_Trust = trust ?? (() => null);
        }

        public RepositoryRegistry Registry
        {
            get
            {
                lock (m_Lock)
                {
                    return m_Registry ??= RepositoryRegistry.Load(ModsFolder);
                }
            }
        }

        /// <summary>The indexes as last read by <see cref="Refresh"/>, in the registry's order.</summary>
        public IReadOnlyList<RepositoryIndex> Indexes
        {
            get
            {
                lock (m_Lock)
                {
                    return m_Indexes.ToList();
                }
            }
        }

        /// <summary>Problems of the last <see cref="Refresh"/>: unreachable repositories, skipped entries.</summary>
        public IReadOnlyList<string> IndexErrors
        {
            get
            {
                lock (m_Lock)
                {
                    return m_IndexErrors.ToList();
                }
            }
        }

        /// <summary>True once <see cref="Refresh"/> ran.</summary>
        public bool HasRefreshed { get; private set; }

        /// <summary>
        /// Downloads every index the registry lists. An index that cannot be
        /// downloaded is read from its last cached copy (marked
        /// <see cref="RepositoryIndex.FromCache"/>), so the player can still
        /// browse offline; installing from it then fails with the reason.
        /// </summary>
        public IReadOnlyList<RepositoryIndex> Refresh()
        {
            List<string> repositories;
            lock (m_Lock)
            {
                repositories = (m_Registry ??= RepositoryRegistry.Load(ModsFolder)).Repositories.ToList();
            }

            var indexes = new List<RepositoryIndex>();
            var errors = new List<string>();
            string cache = Path.Combine(ModsFolder, CacheFolder);
            foreach (string url in repositories)
            {
                string cached = Path.Combine(cache, CacheName(url));
                string fresh = cached + ".new";
                bool fromCache = false;
                try
                {
                    Directory.CreateDirectory(cache);
                    if (m_Transport.Download(url, fresh, RepositoryIndex.MaxBytes, out string error))
                    {
                        if (File.Exists(cached)) File.Delete(cached);
                        File.Move(fresh, cached);
                    }
                    else
                    {
                        errors.Add(Translations.T("{0} could not be reached: {1}", url, error));
                        fromCache = true;
                    }

                    if (!File.Exists(cached)) continue;
                    RepositoryIndex index = RepositoryIndex.Parse(File.ReadAllText(cached, Encoding.UTF8), url, errors);
                    index.FromCache = fromCache;
                    indexes.Add(index);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    errors.Add($"{url}: {e.Message}");
                }
                finally
                {
                    TryDelete(fresh);
                }
            }

            lock (m_Lock)
            {
                m_Indexes = indexes;
                m_IndexErrors = errors;
                HasRefreshed = true;
            }

            return indexes;
        }

        /// <summary>
        /// Every package of every index, by id; where two indexes list the same
        /// version, the one listed first in the registry wins. Versions sorted
        /// newest first.
        /// </summary>
        public List<(string Id, List<RepositoryVersion> Versions)> Catalog()
        {
            var byId = new Dictionary<string, List<RepositoryVersion>>(StringComparer.Ordinal);
            var seen = new HashSet<(string, SemVersion)>();
            foreach (RepositoryIndex index in Indexes)
            {
                foreach (RepositoryPackage p in index.Packages)
                {
                    if (!byId.TryGetValue(p.Id, out List<RepositoryVersion> list)) byId[p.Id] = list = new List<RepositoryVersion>();
                    foreach (RepositoryVersion v in p.Versions)
                    {
                        if (seen.Add((p.Id, v.Version))) list.Add(v);
                    }
                }
            }

            return byId.OrderBy(k => k.Key, StringComparer.Ordinal)
                .Select(k => (k.Key, k.Value.OrderByDescending(v => v.Version).ToList())).ToList();
        }

        /// <summary>
        /// What installing <paramref name="id"/> takes, resolved with the same
        /// resolver a game start uses over the installed packages and every
        /// indexed version: the newest version that loads with its
        /// dependencies (or exactly <paramref name="version"/>), and the
        /// dependencies to download. A dependency already installed in range is
        /// not downloaded again when it is the version chosen.
        /// </summary>
        public RepositoryPlan Plan(string id, IReadOnlyCollection<ModPackage> installed, SemVersion? version = null, SemVersion? gameVersion = null)
        {
            var plan = new RepositoryPlan();
            List<(string Id, List<RepositoryVersion> Versions)> catalog = Catalog();
            var stubs = new Dictionary<ModPackage, RepositoryVersion>();
            var available = new List<ModPackage>(installed ?? Array.Empty<ModPackage>());
            var have = new HashSet<(string, SemVersion)>(available.Select(p => (p.Id, p.Version)));
            bool listed = false;
            foreach (var entry in catalog)
            {
                listed |= entry.Id == id;
                foreach (RepositoryVersion v in entry.Versions)
                {
                    // The installed copy stands for a version that is both installed and indexed.
                    if (!have.Add((v.Id, v.Version))) continue;
                    stubs[v.Stub] = v;
                    available.Add(v.Stub);
                }
            }

            if (!listed)
            {
                plan.Errors.Add(Translations.T("No repository lists {0}.", id));
                return plan;
            }

            ModRequest request = version.HasValue ? ModRequest.Exactly(id, version.Value) : new ModRequest(id);
            ModResolution resolution = ModResolver.Resolve(available, new[] { request }, gameVersion);
            if (!resolution.Success)
            {
                plan.Errors.AddRange(resolution.Errors);
                return plan;
            }

            foreach (ModPackage p in resolution.LoadOrder)
            {
                if (stubs.TryGetValue(p, out RepositoryVersion download)) plan.Downloads.Add(download);
            }

            ModPackage chosen = resolution.LoadOrder.First(p => p.Id == id);
            plan.Target = stubs.TryGetValue(chosen, out RepositoryVersion t) ? t
                : catalog.First(c => c.Id == id).Versions.FirstOrDefault(v => v.Version == chosen.Version);
            return plan;
        }

        /// <summary>
        /// Installs <paramref name="id"/> (the newest version that loads, or
        /// exactly <paramref name="version"/>) and the dependencies it needs.
        /// All or nothing: when one download fails its checks, the files this
        /// call already moved in are removed again.
        /// </summary>
        public RepositoryInstallResult Install(string id, IReadOnlyCollection<ModPackage> installed, SemVersion? version = null)
        {
            var result = new RepositoryInstallResult();
            RepositoryPlan plan = Plan(id, installed, version);
            result.Plan = plan;
            if (!plan.Success)
            {
                result.Error = Translations.T("{0} cannot be installed: {1}", id, string.Join(" ", plan.Errors));
                return result;
            }

            if (plan.Downloads.Count == 0)
            {
                result.Error = Translations.T("{0} {1} is already installed.", id, plan.Target?.Version.ToString() ?? string.Empty);
                return result;
            }

            lock (m_Lock)
            {
                RepositoryRegistry registry = m_Registry ??= RepositoryRegistry.Load(ModsFolder);
                Directory.CreateDirectory(ModsFolder);
                string staging = Path.Combine(ModsFolder, StagingFolder);
                DeleteStaging(staging);
                Directory.CreateDirectory(staging);
                var moved = new List<string>();
                try
                {
                    foreach (RepositoryVersion download in plan.Downloads)
                    {
                        string final = Path.Combine(ModsFolder, download.FileName);
                        if (File.Exists(final) || Directory.Exists(final))
                        {
                            throw new RepositoryException(Translations.T("{0} is already in the content folder but could not be read; remove it first.", download.FileName));
                        }

                        string file = Path.Combine(staging, download.FileName);
                        RepositoryInstall entry = Fetch(download, file, RequiredKey(registry, download));
                        File.Move(file, final);
                        moved.Add(final);
                        registry.Installed.RemoveAll(i => string.Equals(i.File, entry.File, StringComparison.OrdinalIgnoreCase));
                        registry.Installed.Add(entry);
                        result.Installed.Add(entry);
                    }

                    registry.Save(ModsFolder);
                }
                catch (Exception e) when (e is RepositoryException || e is IOException || e is UnauthorizedAccessException)
                {
                    foreach (string f in moved) TryDelete(f);
                    foreach (RepositoryInstall i in result.Installed) registry.Installed.Remove(i);
                    result.Installed.Clear();
                    result.Error = e is RepositoryException ? e.Message : Translations.T("The package could not be written to the content folder: {0}", e.Message);
                }
                finally
                {
                    DeleteStaging(staging);
                }
            }

            return result;
        }

        /// <summary>
        /// The key a download must be signed with: the index's, else the key
        /// of the newest version installed from a repository before (so an
        /// update cannot swap the signer, or drop the signature), else none.
        /// </summary>
        static string RequiredKey(RepositoryRegistry registry, RepositoryVersion v)
        {
            if (!string.IsNullOrEmpty(v.Key)) return v.Key;
            RepositoryInstall previous = registry.Installed.Where(i => i.Id == v.Id).OrderByDescending(i => i.Version).FirstOrDefault();
            return previous?.Key ?? string.Empty;
        }

        /// <summary>Downloads one version into <paramref name="file"/> and checks it; throws <see cref="RepositoryException"/> with the reason.</summary>
        RepositoryInstall Fetch(RepositoryVersion v, string file, string requiredKey)
        {
            if (!m_Transport.Download(v.Url, file, Math.Min(v.Size, RepositoryIndex.MaxPackageBytes), out string error))
            {
                throw new RepositoryException(Translations.T("{0} could not be downloaded: {1}", v, error));
            }

            long size = new FileInfo(file).Length;
            if (size != v.Size)
            {
                throw new RepositoryException(Translations.T("{0} is not the file the repository lists (its size differs); it was not installed.", v));
            }

            string sha = Sha256Of(file);
            if (sha != v.Sha256)
            {
                throw new RepositoryException(Translations.T("{0} is not the file the repository lists (its checksum differs); it was not installed.", v));
            }

            ModSignatureReport signature;
            try
            {
                using (ModPackage package = ModPackage.Open(file))
                {
                    if (package.Id != v.Id || package.Version != v.Version)
                    {
                        throw new RepositoryException(Translations.T("The repository lists {0}, but the file holds {1}; it was not installed.", v, package));
                    }

                    signature = ModSigning.Verify(package, m_Trust() ?? ModTrust.GameOnly());
                }
            }
            catch (ModException e)
            {
                throw new RepositoryException(Translations.T("{0} is not a valid package: {1}", v, e.Message));
            }

            if (signature.Status == ModSignatureStatus.Invalid)
            {
                throw new RepositoryException(Translations.T("{0} has a signature that does not match its files ({1}); it was not installed.", v, signature.Problem));
            }

            if (!string.IsNullOrEmpty(requiredKey) && signature.Fingerprint != requiredKey)
            {
                throw new RepositoryException(signature.Status == ModSignatureStatus.Unsigned
                    ? Translations.T("{0} should be signed with the key {1} but is not signed; it was not installed.", v, ModPublicKey.ShortFingerprint(requiredKey))
                    : Translations.T("{0} should be signed with the key {1} but is signed with {2}; it was not installed.", v, ModPublicKey.ShortFingerprint(requiredKey), ModPublicKey.ShortFingerprint(signature.Fingerprint)));
            }

            return new RepositoryInstall
            {
                File = v.FileName,
                Id = v.Id,
                Version = v.Version,
                Repository = v.Package.Index.Url,
                Sha256 = sha,
                Signature = signature.Status,
                Signer = signature.Signer ?? string.Empty,
                Key = signature.Fingerprint ?? string.Empty,
            };
        }

        /// <summary>
        /// Newer versions for the packages installed from repositories: for
        /// each id, the version a fresh install would choose, when it is newer
        /// than the newest installed one.
        /// </summary>
        public List<RepositoryUpdate> Updates(IReadOnlyCollection<ModPackage> installed)
        {
            var updates = new List<RepositoryUpdate>();
            List<RepositoryInstall> ours;
            lock (m_Lock)
            {
                ours = (m_Registry ??= RepositoryRegistry.Load(ModsFolder)).Installed.ToList();
            }

            foreach (IGrouping<string, RepositoryInstall> group in ours.GroupBy(i => i.Id).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                SemVersion newest = group.Max(i => i.Version);
                ModPackage current = installed?.Where(p => p.Id == group.Key).OrderByDescending(p => p.Version).FirstOrDefault();
                if (current != null && current.Version > newest) newest = current.Version;
                RepositoryPlan plan = Plan(group.Key, installed);
                if (!plan.Success || plan.Target == null || plan.Target.Version <= newest) continue;
                bool hadCode = current != null && (current.Manifest.Kind & ModKind.CSharp) != 0;
                updates.Add(new RepositoryUpdate
                {
                    Id = group.Key,
                    Installed = newest,
                    Available = plan.Target,
                    AddsCode = !hadCode && (plan.Target.Manifest.Kind & ModKind.CSharp) != 0,
                });
            }

            return updates;
        }

        /// <summary>
        /// Installs the newest version of <paramref name="id"/> that loads, then
        /// removes the older versions this client installed, unless another
        /// installed package depends on an older one the new version does not satisfy.
        /// </summary>
        public RepositoryInstallResult Update(string id, IReadOnlyCollection<ModPackage> installed)
        {
            RepositoryInstallResult result = Install(id, installed);
            if (!result.Success) return result;
            RepositoryInstall now = result.Installed.FirstOrDefault(i => i.Id == id);
            if (now == null) return result;

            lock (m_Lock)
            {
                RepositoryRegistry registry = m_Registry ??= RepositoryRegistry.Load(ModsFolder);
                foreach (RepositoryInstall old in registry.Installed.Where(i => i.Id == id && i.Version < now.Version).ToList())
                {
                    bool needed = (installed ?? Array.Empty<ModPackage>())
                        .Where(p => p.Id != id && p.Manifest.Dependencies.ContainsKey(id))
                        .Any(p => p.Manifest.Dependencies[id].Matches(old.Version) && !p.Manifest.Dependencies[id].Matches(now.Version));
                    if (needed) continue;
                    try
                    {
                        string path = Path.Combine(ModsFolder, old.File);
                        if (File.Exists(path)) File.Delete(path);
                        registry.Installed.Remove(old);
                        result.Removed.Add(old.File);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        // Still open somewhere (a game holds the zip): it stays, and the newer version wins.
                    }
                }

                registry.Save(ModsFolder);
            }

            return result;
        }

        /// <summary>Deletes a package file this client installed and forgets it. Only files the registry lists.</summary>
        public bool Remove(string file, out string error)
        {
            error = null;
            lock (m_Lock)
            {
                RepositoryRegistry registry = m_Registry ??= RepositoryRegistry.Load(ModsFolder);
                RepositoryInstall entry = registry.FindFile(file);
                if (entry == null || !RepositoryRegistry.IsValidFile(entry.File))
                {
                    error = Translations.T("This package was not installed from a repository.");
                    return false;
                }

                try
                {
                    string path = Path.Combine(ModsFolder, entry.File);
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    error = Translations.T("The file could not be deleted: {0}", e.Message);
                    return false;
                }

                registry.Installed.Remove(entry);
                registry.Save(ModsFolder);
                return true;
            }
        }

        /// <summary>The install record of the package at <paramref name="location"/> (a file in the content folder), or null.</summary>
        public RepositoryInstall SourceOf(string location)
        {
            if (string.IsNullOrEmpty(location) || location.StartsWith("memory:", StringComparison.Ordinal)) return null;
            string full;
            try
            {
                full = Path.GetFullPath(location);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                return null;
            }

            if (!string.Equals(Path.GetDirectoryName(full), ModsFolder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return null;
            return Registry.FindFile(Path.GetFileName(full));
        }

        /// <summary>Adds an index address; false with the reason when it is not valid or already listed.</summary>
        public bool AddRepository(string url, out string error)
        {
            if (!RepositoryAddress.IsValid(url, out error)) return false;
            lock (m_Lock)
            {
                RepositoryRegistry registry = m_Registry ??= RepositoryRegistry.Load(ModsFolder);
                if (registry.Repositories.Any(r => RepositoryAddress.Canonical(r) == RepositoryAddress.Canonical(url)))
                {
                    error = Translations.T("This repository is already listed.");
                    return false;
                }

                registry.Repositories.Add(url.Trim());
                registry.Save(ModsFolder);
                return true;
            }
        }

        /// <summary>Stops using an index (what was installed from it stays).</summary>
        public void RemoveRepository(string url)
        {
            lock (m_Lock)
            {
                RepositoryRegistry registry = m_Registry ??= RepositoryRegistry.Load(ModsFolder);
                registry.Repositories.RemoveAll(r => RepositoryAddress.Canonical(r) == RepositoryAddress.Canonical(url));
                m_Indexes.RemoveAll(i => RepositoryAddress.Canonical(i.Url) == RepositoryAddress.Canonical(url));
                registry.Save(ModsFolder);
                TryDelete(Path.Combine(ModsFolder, CacheFolder, CacheName(url)));
            }
        }

        public void SetCheckOnStart(bool on)
        {
            lock (m_Lock)
            {
                RepositoryRegistry registry = m_Registry ??= RepositoryRegistry.Load(ModsFolder);
                registry.CheckOnStart = on;
                registry.Save(ModsFolder);
            }
        }

        /// <summary>SHA-256 of a file, lower-case hex.</summary>
        public static string Sha256Of(string file)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream s = File.OpenRead(file))
            {
                byte[] hash = sha.ComputeHash(s);
                var sb = new StringBuilder(64);
                foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        /// <summary>The cache file name of an index: a hash of its address, so no address reaches the file system.</summary>
        static string CacheName(string url)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(RepositoryAddress.Canonical(url)));
                var sb = new StringBuilder();
                for (int i = 0; i < 12; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.Append(".json").ToString();
            }
        }

        void DeleteStaging(string staging)
        {
            if (!Directory.Exists(staging)) return;
            foreach (string f in Directory.GetFiles(staging)) TryDelete(f);
            try
            {
                Directory.Delete(staging, true);
            }
            catch (IOException)
            {
            }
        }

        static void TryDelete(string file)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Why a repository download was not installed; the message is for players.</summary>
    public sealed class RepositoryException : Exception
    {
        public RepositoryException(string message) : base(message)
        {
        }
    }
}
