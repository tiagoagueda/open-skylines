using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    // Git LFS for content installed from git (#416). git itself never runs
    // LFS (ProcessGitRunner turns its filters off), so a clone has small
    // pointer files where the large files go. The game then fetches those
    // files itself with the LFS batch API (https://github.com/git-lfs/git-lfs/blob/main/docs/api/batch.md),
    // in process, with its own rules: the LFS server is the repository's own
    // host (.lfsconfig and lfs.url are never read), only https, redirects only
    // to https and to the hosts the server declared, every object checked
    // against the SHA-256 and size in its pointer, and the sizes counted
    // against GitPackageCheck.MaxBytes before anything downloads. Objects are
    // kept in the clone's .git folder between updates, so an update only
    // downloads what changed, and an interrupted download resumes.

    /// <summary>A Git LFS pointer file: the SHA-256 and size of the file it stands for.</summary>
    public readonly struct GitLfsPointer
    {
        /// <summary>Largest pointer file read; the spec keeps them well under it.</summary>
        public const int MaxBytes = 1024;

        public const string Version = "version https://git-lfs.github.com/spec/v1";

        static readonly Regex s_Oid = new Regex(@"^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

        /// <summary>The object's SHA-256, lower-case hex.</summary>
        public readonly string Oid;
        public readonly long Size;

        public GitLfsPointer(string oid, long size)
        {
            Oid = oid;
            Size = size;
        }

        /// <summary>
        /// Reads a pointer file: the version line first, then <c>oid sha256:…</c>
        /// and <c>size N</c> (other keys are allowed and ignored). False for
        /// anything else, including a pointer of another hash algorithm.
        /// </summary>
        public static bool TryParse(byte[] content, out GitLfsPointer pointer)
        {
            pointer = default;
            if (content == null || content.Length == 0 || content.Length > MaxBytes) return false;
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(content);
            }
            catch (ArgumentException)
            {
                return false;
            }

            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            if (lines[0] != Version) return false;
            string oid = null;
            long size = -1;
            foreach (string line in lines.Skip(1))
            {
                if (line.Length == 0) continue;
                int space = line.IndexOf(' ');
                if (space <= 0) return false;
                string key = line.Substring(0, space);
                string value = line.Substring(space + 1);
                if (key == "oid")
                {
                    if (!value.StartsWith("sha256:", StringComparison.Ordinal) || !s_Oid.IsMatch(value.Substring(7))) return false;
                    oid = value.Substring(7);
                }
                else if (key == "size")
                {
                    if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out size) || size < 0) return false;
                }
            }

            if (oid == null || size < 0) return false;
            pointer = new GitLfsPointer(oid, size);
            return true;
        }

        public string Text => Version + "\noid sha256:" + Oid + "\nsize " + Size.ToString(CultureInfo.InvariantCulture) + "\n";
    }

    /// <summary>One HTTP request of the LFS client. Redirects are never followed by the transport; <see cref="GitLfs"/> decides.</summary>
    public sealed class LfsHttpRequest
    {
        public string Method = "GET";
        public Uri Uri;
        public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public byte[] Body;

        /// <summary>Ask for the body from this byte on (resuming a download); 0 for all of it.</summary>
        public long RangeFrom;
    }

    /// <summary>What the server answered. Dispose it to close the body.</summary>
    public sealed class LfsHttpResponse : IDisposable
    {
        public int Status;

        /// <summary>The Location header of a redirect, or null.</summary>
        public string Location;

        public Stream Body = Stream.Null;

        public void Dispose() => Body?.Dispose();
    }

    /// <summary>The HTTP the LFS client needs; <see cref="HttpLfsTransport"/> in the game, a fake server in tests.</summary>
    public interface ILfsTransport
    {
        /// <summary>Sends one request, never following a redirect. Throws <see cref="IOException"/> or <see cref="HttpRequestException"/> when it cannot.</summary>
        LfsHttpResponse Send(LfsHttpRequest request);
    }

    /// <summary>LFS over .NET's HttpClient, redirects off (the client follows them itself, by its rules).</summary>
    public sealed class HttpLfsTransport : ILfsTransport
    {
        static readonly HttpClient s_Client = CreateClient();

        static HttpClient CreateClient()
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("OpenSkylines/" + GameVersion.Current);
            return client;
        }

        public LfsHttpResponse Send(LfsHttpRequest request)
        {
            var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Uri);
            if (request.Body != null)
            {
                message.Content = new ByteArrayContent(request.Body);
            }

            foreach (KeyValuePair<string, string> h in request.Headers)
            {
                if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    if (message.Content != null) message.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    continue;
                }

                message.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }

            if (request.RangeFrom > 0) message.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(request.RangeFrom, null);
            HttpResponseMessage response = s_Client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            return new LfsHttpResponse
            {
                Status = (int)response.StatusCode,
                Location = response.Headers.Location?.ToString(),
                Body = new ResponseStream(response),
            };
        }

        /// <summary>The body, disposing the response with it.</summary>
        sealed class ResponseStream : Stream
        {
            readonly HttpResponseMessage m_Response;
            readonly Stream m_Inner;

            public ResponseStream(HttpResponseMessage response)
            {
                m_Response = response;
                m_Inner = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult();
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => m_Inner.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    m_Inner.Dispose();
                    m_Response.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }

    /// <summary>What <see cref="GitLfs.Fill"/> did.</summary>
    public sealed class GitLfsResult
    {
        public bool Success => Error == null;
        public string Error;

        /// <summary>LFS files in the checkout, and their size together.</summary>
        public int Files;
        public long Bytes;

        /// <summary>Bytes downloaded this time (the rest came from the clone's object cache).</summary>
        public long Downloaded;

        /// <summary>Hosts other than the repository's own that served files (signed storage addresses), sorted; shown to the player.</summary>
        public List<string> OtherHosts = new List<string>();
    }

    /// <summary>
    /// The game's Git LFS client for git content (#416); see the comment at
    /// the top of this file for its rules. <see cref="Fill"/> replaces the
    /// pointer files of a checkout with their files; <see cref="Park"/> puts
    /// the pointers back (before git updates the checkout, so git sees no
    /// local change) and keeps the files in the clone's object cache, where
    /// the next <see cref="Fill"/> finds them; <see cref="Prune"/> empties
    /// that cache once an update is settled. Thread safe per checkout folder
    /// as long as one caller works on a folder at a time (GitInstaller locks).
    /// </summary>
    public sealed class GitLfs
    {
        /// <summary>Most LFS files in one package.</summary>
        public const int MaxFiles = 20_000;

        /// <summary>Objects asked for in one batch request.</summary>
        public const int BatchSize = 100;

        /// <summary>Largest batch response read.</summary>
        public const int MaxBatchResponseBytes = 8 << 20;

        /// <summary>Largest error body read (for its message).</summary>
        const int MaxErrorBytes = 16 << 10;

        public const int MaxRedirects = 5;

        /// <summary>Most headers a batch response may ask a download to send, and their longest value.</summary>
        const int MaxActionHeaders = 16;
        const int MaxHeaderLength = 8192;

        /// <summary>Inside the clone's .git folder: the cached objects and what was filled in.</summary>
        public const string CacheFolder = "openskylines-lfs";
        public const string StateFile = "openskylines-lfs.txt";

        readonly ILfsTransport m_Transport;
        volatile bool m_Cancel;

        /// <summary>Hears (bytes downloaded, bytes to download) while files download.</summary>
        public Action<long, long> Progress;

        /// <summary>
        /// Asked before anything downloads, with what it will take; false
        /// stops the install or update (a manual install shows the size and
        /// waits for the player). Null: no question (updates at game start).
        /// </summary>
        public Func<GitLfsPlan, bool> Approve;

        /// <summary>
        /// For ssh addresses: <c>git-lfs-authenticate</c> over the player's
        /// ssh login (<see cref="GitLfsLogin.SshAuthenticate"/>); null, or a
        /// null answer, uses https on the same host without a login.
        /// </summary>
        public Func<string, LfsSshAuth> SshAuthenticate;

        /// <summary>
        /// When the LFS server wants a login git did not need and no token is
        /// saved: the player's own git credential helpers
        /// (<see cref="GitLfsLogin.FromCredentialHelper"/>); null: none.
        /// </summary>
        public Func<Uri, GitCredential> CredentialHelper;

        /// <summary>The headers git-lfs-authenticate gave, while a <see cref="Fill"/> runs.</summary>
        Dictionary<string, string> m_ServerHeaders;

        public GitLfs(ILfsTransport transport)
        {
            m_Transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        /// <summary>Stops the download in progress; what was downloaded is kept and resumes next time.</summary>
        public void Cancel() => m_Cancel = true;

        /// <summary>The last <see cref="Fill"/>'s result (for the Content page: sizes and other hosts).</summary>
        public GitLfsResult LastResult { get; private set; }

        // The installer's hooks (GitInstaller): each does nothing when LFS is off (lfs null) and never throws.

        /// <summary>Fills a checkout's LFS files; null when that worked or LFS is off, else why not.</summary>
        public static string FillChecked(GitLfs lfs, string folder, string repositoryUrl, GitCredential login)
        {
            if (lfs == null) return null;
            GitLfsResult r = lfs.Fill(folder, repositoryUrl, login, GitPackageCheck.MaxBytes);
            lfs.LastResult = r;
            return r.Error;
        }

        /// <summary><see cref="Park"/>, ignoring what cannot be done (git then reports the local change).</summary>
        public static void TryPark(GitLfs lfs, string folder)
        {
            if (lfs == null) return;
            try
            {
                Park(folder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        /// <summary><see cref="Prune"/>, ignoring what cannot be deleted now.</summary>
        public static void TryPrune(GitLfs lfs, string folder)
        {
            if (lfs == null) return;
            try
            {
                Prune(folder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        /// <summary>
        /// The LFS endpoint of a repository, as git-lfs works it out when
        /// nothing overrides it: <c>https://host/path.git/info/lfs</c>. An ssh
        /// address maps to https on the same host (git-lfs-authenticate over
        /// ssh is not used). Null for anything else.
        /// </summary>
        public static Uri Endpoint(string repositoryUrl)
        {
            string u = repositoryUrl?.Trim();
            if (!GitAddress.IsValidUrl(u, out _)) return null;
            string host;
            string path;
            if (u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
            {
                var parsed = new Uri(u);
                host = u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? parsed.Authority : parsed.Host;
                path = parsed.AbsolutePath;
            }
            else
            {
                // user@host:path
                int at = u.IndexOf('@');
                int colon = u.IndexOf(':', at + 1);
                host = u.Substring(at + 1, colon - at - 1);
                path = "/" + u.Substring(colon + 1);
            }

            path = path.TrimEnd('/');
            if (!path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path += ".git";
            return Uri.TryCreate("https://" + host + path + "/info/lfs", UriKind.Absolute, out Uri endpoint) ? endpoint : null;
        }

        /// <summary>A pointer file found in a checkout.</summary>
        public readonly struct Found
        {
            /// <summary>Path inside the checkout, with '/'.</summary>
            public readonly string Path;
            public readonly GitLfsPointer Pointer;
            public readonly byte[] Raw;

            public Found(string path, GitLfsPointer pointer, byte[] raw)
            {
                Path = path;
                Pointer = pointer;
                Raw = raw;
            }
        }

        /// <summary>
        /// The pointer files in a checkout (its .git folder left out), sorted
        /// by path, and the size of every other file together. Throws
        /// <see cref="ModException"/> on a symbolic link (packages cannot have them).
        /// </summary>
        public static List<Found> FindPointers(string folder, out long otherBytes)
        {
            otherBytes = 0;
            var found = new List<Found>();
            var top = new DirectoryInfo(folder);
            var pending = new Stack<DirectoryInfo>();
            pending.Push(top);
            int root = top.FullName.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar).Length + 1;
            while (pending.Count > 0)
            {
                DirectoryInfo dir = pending.Pop();
                foreach (FileSystemInfo entry in dir.GetFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new ModException(Translations.T("The repository has a symbolic link ({0}); packages cannot have links.", entry.Name));
                    }

                    if (entry is DirectoryInfo sub)
                    {
                        if (!(dir.FullName == top.FullName && sub.Name == ".git")) pending.Push(sub);
                        continue;
                    }

                    var file = (FileInfo)entry;
                    if (file.Length <= GitLfsPointer.MaxBytes)
                    {
                        byte[] raw = File.ReadAllBytes(file.FullName);
                        if (GitLfsPointer.TryParse(raw, out GitLfsPointer pointer))
                        {
                            found.Add(new Found(file.FullName.Substring(root).Replace('\\', '/'), pointer, raw));
                            continue;
                        }
                    }

                    otherBytes += file.Length;
                }
            }

            found.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            return found;
        }

        static string Cache(string folder) => System.IO.Path.Combine(folder, ".git", CacheFolder);

        static string ObjectFile(string folder, string oid) => System.IO.Path.Combine(Cache(folder), oid);

        static string StatePath(string folder) => System.IO.Path.Combine(folder, ".git", StateFile);

        /// <summary>
        /// Replaces every pointer file of the checkout in <paramref name="folder"/>
        /// with its file: from the clone's object cache, else downloaded from
        /// the repository's LFS server (logging in with <paramref name="login"/>,
        /// sent only to that server). Refuses before downloading anything when
        /// the files together would make the package larger than
        /// <paramref name="maxBytes"/>. On failure the pointers that were not
        /// filled stay; <see cref="Park"/> undoes the rest.
        /// </summary>
        public GitLfsResult Fill(string folder, string repositoryUrl, GitCredential login, long maxBytes)
        {
            m_Cancel = false;
            var result = new GitLfsResult();
            List<Found> pointers;
            long other;
            try
            {
                pointers = FindPointers(folder, out other);
            }
            catch (Exception e) when (e is ModException || e is IOException || e is UnauthorizedAccessException)
            {
                result.Error = e.Message;
                return result;
            }

            if (pointers.Count == 0) return result;
            result.Files = pointers.Count;
            if (pointers.Count > MaxFiles)
            {
                result.Error = Translations.T("The repository keeps more than {0} files in Git LFS.", MaxFiles);
                return result;
            }

            var objects = pointers.GroupBy(p => p.Pointer.Oid, StringComparer.Ordinal).Select(g => g.First().Pointer).ToList();
            var sizes = objects.ToDictionary(o => o.Oid, o => o.Size, StringComparer.Ordinal);
            if (pointers.Any(p => sizes[p.Pointer.Oid] != p.Pointer.Size))
            {
                result.Error = Translations.T("The repository's Git LFS pointers disagree about a file's size.");
                return result;
            }

            // Sizes as the pointers declare them, before anything downloads.
            result.Bytes = pointers.Sum(p => p.Pointer.Size);
            if (other + result.Bytes > maxBytes || result.Bytes < 0)
            {
                result.Error = Translations.T("The repository with its Git LFS files is larger than {0} MB.", maxBytes / (1024 * 1024));
                return result;
            }

            Uri endpoint = Endpoint(repositoryUrl);
            if (endpoint == null)
            {
                result.Error = Translations.T("Git LFS files can only be downloaded for https and ssh repository addresses.");
                return result;
            }

            // An ssh address: the server may say where its LFS lives, and how to log in, over the same ssh login (git-lfs-authenticate).
            var batchHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!repositoryUrl.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase) && SshAuthenticate != null)
            {
                LfsSshAuth ssh = null;
                try
                {
                    ssh = SshAuthenticate(repositoryUrl);
                }
                catch (Exception e) when (e is IOException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
                {
                }

                if (ssh != null && ssh.Href != null && ssh.Href.Scheme == Uri.UriSchemeHttps && string.Equals(ssh.Href.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase))
                {
                    endpoint = ssh.Href;
                    foreach (KeyValuePair<string, string> h in ssh.Header) batchHeaders[h.Key] = h.Value;
                }
            }

            m_ServerHeaders = batchHeaders;

            try
            {
                Directory.CreateDirectory(Cache(folder));
                List<GitLfsPointer> missing = objects.Where(o => !Cached(folder, o)).ToList();
                long toDownload = missing.Sum(o => o.Size);

                // The player sees the size before anything downloads (a manual install or update).
                if (toDownload > 0 && Approve != null && !Approve(new GitLfsPlan(pointers.Count, result.Bytes, missing.Count, toDownload)))
                {
                    result.Error = Translations.T("The Git LFS download ({0} MB) was not approved; nothing was installed.", (toDownload / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture));
                    return result;
                }

                long done = 0;
                var hosts = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                bool askedHelper = false;
                for (int i = 0; i < missing.Count; i += BatchSize)
                {
                    List<GitLfsPointer> batch = missing.Skip(i).Take(BatchSize).ToList();
                    Dictionary<string, LfsAction> actions = Batch(endpoint, login, batchHeaders, batch, out string error, out int status);
                    if ((status == 401 || status == 403) && !askedHelper && (login == null || login.IsEmpty) && batchHeaders.Count == 0 && CredentialHelper != null)
                    {
                        // The LFS server wants a login git did not: ask the player's own credential helpers, once.
                        askedHelper = true;
                        GitCredential helped = null;
                        try
                        {
                            helped = CredentialHelper(endpoint);
                        }
                        catch (Exception e) when (e is IOException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
                        {
                        }

                        if (helped != null && !helped.IsEmpty)
                        {
                            login = helped;
                            actions = Batch(endpoint, login, batchHeaders, batch, out error, out status);
                        }
                    }

                    if (error != null)
                    {
                        result.Error = error;
                        return result;
                    }

                    foreach (GitLfsPointer o in batch)
                    {
                        if (m_Cancel)
                        {
                            result.Error = Translations.T("The download was stopped; it goes on from where it stopped next time.");
                            return result;
                        }

                        if (!actions.TryGetValue(o.Oid, out LfsAction action))
                        {
                            result.Error = Translations.T("The Git LFS server did not say where to download a file from ({0}).", Short(o.Oid));
                            return result;
                        }

                        if (action.Error != null)
                        {
                            result.Error = action.Error;
                            return result;
                        }

                        long before = done;
                        error = Download(endpoint, login, o, action, folder, n => Progress?.Invoke(before + n, toDownload));
                        if (error != null)
                        {
                            result.Error = error;
                            return result;
                        }

                        done += o.Size;
                        result.Downloaded += o.Size;
                        if (!string.Equals(action.Href.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase)) hosts.Add(action.Href.Host);
                    }
                }

                result.OtherHosts = hosts.ToList();
                Place(folder, pointers);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is HttpRequestException || e is OperationCanceledException)
            {
                result.Error = Translations.T("Git LFS files could not be downloaded: {0}", GitRedact.Clean(e.Message, login));
            }

            return result;
        }

        static bool Cached(string folder, GitLfsPointer o)
        {
            var file = new FileInfo(ObjectFile(folder, o.Oid));
            return file.Exists && file.Length == o.Size;
        }

        /// <summary>Moves the cached objects into place (copying for all but the last path of an object) and records what was filled in.</summary>
        static void Place(string folder, List<Found> pointers)
        {
            var state = new StringBuilder();
            foreach (IGrouping<string, Found> group in pointers.GroupBy(p => p.Pointer.Oid, StringComparer.Ordinal))
            {
                string cached = ObjectFile(folder, group.Key);
                List<Found> paths = group.ToList();
                for (int i = 0; i < paths.Count; i++)
                {
                    string target = Inside(folder, paths[i].Path);
                    File.Delete(target);
                    if (i < paths.Count - 1) File.Copy(cached, target);
                    else File.Move(cached, target);
                    state.Append(paths[i].Path).Append('\t').Append(Convert.ToBase64String(paths[i].Raw)).Append('\n');
                }
            }

            File.WriteAllText(StatePath(folder), state.ToString(), new UTF8Encoding(false));
        }

        /// <summary>A path of the checkout as a full path, refusing anything that would leave it.</summary>
        static string Inside(string folder, string relative)
        {
            string root = System.IO.Path.GetFullPath(folder).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
            if (string.IsNullOrEmpty(relative) || relative.StartsWith("/", StringComparison.Ordinal) || relative.Split('/').Any(s => s == ".." || s.Length == 0)
                || relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"bad path in the Git LFS state: {relative}");
            }

            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new IOException($"bad path in the Git LFS state: {relative}");
            return full;
        }

        /// <summary>
        /// Puts the pointer files back where <see cref="Fill"/> put files, so
        /// the checkout is as git left it, keeping the files in the object
        /// cache for the next <see cref="Fill"/>. Does nothing when nothing was filled in.
        /// </summary>
        public static void Park(string folder)
        {
            string state = StatePath(folder);
            if (!File.Exists(state)) return;
            Directory.CreateDirectory(Cache(folder));
            foreach (string line in File.ReadAllLines(state, Encoding.UTF8))
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string path = line.Substring(0, tab);
                byte[] raw;
                try
                {
                    raw = Convert.FromBase64String(line.Substring(tab + 1));
                }
                catch (FormatException)
                {
                    continue;
                }

                if (!GitLfsPointer.TryParse(raw, out GitLfsPointer pointer)) continue;
                string target = Inside(folder, path);
                var file = new FileInfo(target);
                if (file.Exists && file.Length == pointer.Size && !Cached(folder, pointer))
                {
                    string cached = ObjectFile(folder, pointer.Oid);
                    if (File.Exists(cached)) File.Delete(cached);
                    File.Move(target, cached);
                }
                else if (file.Exists)
                {
                    file.Delete();
                }

                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target));
                File.WriteAllBytes(target, raw);
            }

            File.Delete(state);
        }

        /// <summary>Empties the clone's object cache (what is left there is no longer used), partial downloads included.</summary>
        public static void Prune(string folder)
        {
            string cache = Cache(folder);
            if (!Directory.Exists(cache)) return;
            foreach (string file in Directory.GetFiles(cache))
            {
                File.Delete(file);
            }
        }

        sealed class LfsAction
        {
            public Uri Href;
            public readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Error;
        }

        static string Short(string oid) => oid.Substring(0, Math.Min(12, oid.Length));

        static void Authorise(LfsHttpRequest request, GitCredential login)
        {
            if (login == null || login.IsEmpty) return;
            request.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(login.Username + ":" + login.Secret));
        }

        /// <summary>One batch request: where to download each object from, or why not.</summary>
        /// <param name="headers">Headers git-lfs-authenticate gave for the LFS server (they replace the login).</param>
        Dictionary<string, LfsAction> Batch(Uri endpoint, GitCredential login, Dictionary<string, string> headers, List<GitLfsPointer> objects, out string error, out int status)
        {
            error = null;
            status = 0;
            var body = new StringBuilder("{\"operation\":\"download\",\"transfers\":[\"basic\"],\"hash_algo\":\"sha256\",\"objects\":[");
            for (int i = 0; i < objects.Count; i++)
            {
                if (i > 0) body.Append(',');
                body.Append("{\"oid\":\"").Append(objects[i].Oid).Append("\",\"size\":").Append(objects[i].Size.ToString(CultureInfo.InvariantCulture)).Append('}');
            }

            body.Append("]}");
            var request = new LfsHttpRequest { Method = "POST", Uri = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/objects/batch"), Body = Encoding.UTF8.GetBytes(body.ToString()) };
            request.Headers["Accept"] = "application/vnd.git-lfs+json";
            request.Headers["Content-Type"] = "application/vnd.git-lfs+json";
            if (headers != null && headers.Count > 0)
            {
                foreach (KeyValuePair<string, string> h in headers) request.Headers[h.Key] = h.Value;
            }
            else
            {
                Authorise(request, login);
            }

            string text;
            using (LfsHttpResponse response = m_Transport.Send(request))
            {
                status = response.Status;
                text = ReadText(response.Body, status == 200 ? MaxBatchResponseBytes : MaxErrorBytes, out bool tooLong);
                if (tooLong && status == 200)
                {
                    error = Translations.T("The Git LFS server's answer is too large.");
                    return null;
                }
            }

            if (status != 200)
            {
                error = ServerError(status, ServerMessage(text), login);
                return null;
            }

            object json;
            try
            {
                json = JsonLite.Parse(text);
            }
            catch (JsonLite.ParseException)
            {
                error = Translations.T("The Git LFS server's answer could not be read.");
                return null;
            }

            var actions = new Dictionary<string, LfsAction>(StringComparer.Ordinal);
            var asked = new HashSet<string>(objects.Select(o => o.Oid), StringComparer.Ordinal);
            List<object> list = JsonLite.Arr(json, "objects") ?? new List<object>();
            foreach (object o in list)
            {
                string oid = JsonLite.Str(o, "oid");
                if (oid == null || !asked.Contains(oid) || actions.ContainsKey(oid)) continue;
                var action = new LfsAction();
                actions[oid] = action;
                Dictionary<string, object> err = JsonLite.Obj(o, "error");
                if (err != null)
                {
                    int code = JsonLite.Int(err, "code", 0);
                    action.Error = code == 404 || code == 410
                        ? Translations.T("A file kept in Git LFS is missing on the server ({0}); its author needs to push it.", Short(oid))
                        : Translations.T("The Git LFS server refused a file ({0}): {1}", Short(oid), Clip(JsonLite.Str(err, "message") ?? code.ToString(CultureInfo.InvariantCulture)));
                    continue;
                }

                Dictionary<string, object> download = JsonLite.Obj(JsonLite.Obj(o, "actions"), "download");
                string href = JsonLite.Str(download, "href");
                if (href == null || !Uri.TryCreate(href, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0)
                {
                    action.Error = Translations.T("The Git LFS server sent a download address that is not https ({0}).", Short(oid));
                    continue;
                }

                action.Href = uri;
                Dictionary<string, object> actionHeaders = JsonLite.Obj(download, "header");
                if (actionHeaders != null)
                {
                    foreach (KeyValuePair<string, object> h in actionHeaders.Take(MaxActionHeaders))
                    {
                        if (!(h.Value is string value) || !IsHeaderName(h.Key) || value.Length > MaxHeaderLength || value.Any(c => c == '\r' || c == '\n' || c == '\0'))
                        {
                            continue;
                        }

                        action.Headers[h.Key] = value;
                    }
                }
            }

            return actions;
        }

        static readonly Regex s_HeaderName = new Regex(@"^[A-Za-z0-9-]{1,64}$", RegexOptions.CultureInvariant);

        static bool IsHeaderName(string name) =>
            s_HeaderName.IsMatch(name) && !string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase) && !string.Equals(name, "Range", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase) && !string.Equals(name, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase);

        static string Clip(string text) => text.Length <= 300 ? text : text.Substring(0, 300);

        static string ServerMessage(string body)
        {
            try
            {
                return JsonLite.Str(JsonLite.Parse(body), "message");
            }
            catch (JsonLite.ParseException)
            {
                return null;
            }
        }

        static string ServerError(int status, string message, GitCredential login)
        {
            string detail = message == null ? string.Empty : " " + Clip(GitRedact.Clean(message, login));
            if (status == 401 || status == 403)
            {
                return Translations.T("The Git LFS server needs a login, even though the repository did not: enter a user name and token for it.") + detail;
            }

            if (status == 507 || status == 509 || (message ?? string.Empty).IndexOf("quota", StringComparison.OrdinalIgnoreCase) >= 0
                || (message ?? string.Empty).IndexOf("bandwidth", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Translations.T("The repository's host has used up its Git LFS quota; try again later, or ask its author.") + detail;
            }

            if (status == 404)
            {
                return Translations.T("The repository's host has no Git LFS server for it.") + detail;
            }

            if (status == 429)
            {
                return Translations.T("The Git LFS server asks to slow down; try again later.") + detail;
            }

            return Translations.T("The Git LFS server answered {0}.", status) + detail;
        }

        static string ReadText(Stream body, int max, out bool tooLong)
        {
            var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            tooLong = false;
            while ((read = body.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > max)
                {
                    tooLong = true;
                    buffer.Write(chunk, 0, (int)Math.Max(0, max - buffer.Length));
                    break;
                }

                buffer.Write(chunk, 0, read);
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        /// <summary>
        /// Downloads one object into the cache, resuming a partial download,
        /// following redirects only to https and to the hosts of the LFS
        /// server and of the address it gave, checking size and SHA-256.
        /// Null when it worked, else why not.
        /// </summary>
        string Download(Uri endpoint, GitCredential login, GitLfsPointer o, LfsAction action, string folder, Action<long> progress)
        {
            string final = ObjectFile(folder, o.Oid);
            string part = final + ".part";
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { endpoint.Host, action.Href.Host };
            Uri uri = action.Href;
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                if (have > o.Size)
                {
                    File.Delete(part);
                    have = 0;
                }

                var request = new LfsHttpRequest { Uri = uri, RangeFrom = have };
                foreach (KeyValuePair<string, string> h in action.Headers)
                {
                    // The server's own headers go only where it sent us first, not to a host a redirect names.
                    if (hop == 0 || string.Equals(uri.Host, action.Href.Host, StringComparison.OrdinalIgnoreCase)) request.Headers[h.Key] = h.Value;
                }

                if (!request.Headers.ContainsKey("Authorization") && string.Equals(uri.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase)
                    && uri.Port == endpoint.Port)
                {
                    if (m_ServerHeaders != null && m_ServerHeaders.TryGetValue("Authorization", out string sshAuth)) request.Headers["Authorization"] = sshAuth;
                    else Authorise(request, login);
                }

                using (LfsHttpResponse response = m_Transport.Send(request))
                {
                    if (response.Status >= 300 && response.Status < 400)
                    {
                        if (response.Location == null || !Uri.TryCreate(uri, response.Location, out Uri next))
                        {
                            return Translations.T("The Git LFS server sent a redirect without an address.");
                        }

                        if (next.Scheme != Uri.UriSchemeHttps)
                        {
                            return Translations.T("A Git LFS download was sent to an address that is not https; it was not followed.");
                        }

                        if (!allowed.Contains(next.Host))
                        {
                            return Translations.T("A Git LFS download was sent on to {0}, which the server did not name; it was not followed.", next.Host);
                        }

                        uri = next;
                        continue;
                    }

                    if (response.Status != 200 && response.Status != 206)
                    {
                        string text = ReadText(response.Body, MaxErrorBytes, out _);
                        return ServerError(response.Status, ServerMessage(text), login);
                    }

                    bool append = response.Status == 206 && have > 0;
                    return Receive(response.Body, part, final, o, append ? have : 0, progress);
                }
            }

            return Translations.T("A Git LFS download was redirected too many times.");
        }

        string Receive(Stream body, string part, string final, GitLfsPointer o, long have, Action<long> progress)
        {
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                int read;
                if (have > 0)
                {
                    using (FileStream old = File.OpenRead(part))
                    {
                        while ((read = old.Read(buffer, 0, buffer.Length)) > 0) sha.AppendData(buffer, 0, read);
                    }
                }

                long total = have;
                using (var output = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write))
                {
                    while ((read = body.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > o.Size)
                        {
                            output.Dispose();
                            File.Delete(part);
                            return Translations.T("A Git LFS file is larger than its pointer says ({0}); it was refused.", Short(o.Oid));
                        }

                        output.Write(buffer, 0, read);
                        sha.AppendData(buffer, 0, read);
                        progress?.Invoke(total);
                        if (m_Cancel) return Translations.T("The download was stopped; it goes on from where it stopped next time.");
                    }
                }

                if (total != o.Size)
                {
                    // Cut short: keep it to resume.
                    return Translations.T("A Git LFS download ended early ({0}); it goes on from where it stopped next time.", Short(o.Oid));
                }

                string hash = ModSigning.Hex(sha.GetHashAndReset());
                if (!string.Equals(hash, o.Oid, StringComparison.Ordinal))
                {
                    File.Delete(part);
                    return Translations.T("A Git LFS file does not match its hash ({0}); it was refused.", Short(o.Oid));
                }
            }

            if (File.Exists(final)) File.Delete(final);
            File.Move(part, final);
            return null;
        }
    }
}
