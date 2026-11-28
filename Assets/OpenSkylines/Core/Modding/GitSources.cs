using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    // Packages installed from a git repository (#405): the player pastes an
    // address on the Content page, the game clones it into the user content
    // folder, checks it is a package, and on every game start fetches and
    // fast-forwards it unless it is pinned. Unity-free; git itself sits behind
    // IGitRunner so tests need no git. See "Installing from git" in docs/MODDING.md.

    /// <summary>Checks of what a player pastes: repository addresses, branch or tag names, commits.</summary>
    public static class GitAddress
    {
        static readonly Regex s_ScpLike = new Regex(@"^[A-Za-z0-9._-]+@[A-Za-z0-9][A-Za-z0-9.-]*:[A-Za-z0-9._~/-]+$", RegexOptions.CultureInvariant);
        static readonly Regex s_SshUser = new Regex(@"^[A-Za-z0-9._][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
        static readonly Regex s_Ref =new Regex(@"^[A-Za-z0-9._/+-]+$", RegexOptions.CultureInvariant);
        static readonly Regex s_Commit = new Regex(@"^[0-9a-f]{40}([0-9a-f]{24})?$", RegexOptions.CultureInvariant);
        static readonly Regex s_Folder = new Regex(@"^[a-z0-9][a-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
        const string Forbidden = "\"'`\\<>|;$&*?[]{}^!";

        /// <summary>
        /// True for an <c>https://</c> or ssh (<c>ssh://</c> or <c>user@host:path</c>)
        /// address of a repository. Everything else is refused: plain http,
        /// <c>file://</c> and local paths, git's own <c>transport::</c> helpers,
        /// anything that git could read as an option, and passwords in the address.
        /// </summary>
        public static bool IsValidUrl(string url, out string error)
        {
            error = null;
            string u = url?.Trim();
            if (string.IsNullOrEmpty(u))
            {
                error = Translations.T("Paste the address of a git repository.");
                return false;
            }

            if (u.Length > 2048 || u.Any(c => c <= ' ' || c == 0x7f || Forbidden.IndexOf(c) >= 0) || u.StartsWith("-", StringComparison.Ordinal))
            {
                error = Translations.T("This address has characters a repository address cannot have.");
                return false;
            }

            bool https = u.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            bool ssh = u.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase);
            if (https || ssh)
            {
                if (!Uri.TryCreate(u, UriKind.Absolute, out Uri parsed) || string.IsNullOrEmpty(parsed.Host) || parsed.Host.StartsWith("-", StringComparison.Ordinal)
                    || u.IndexOf("::", StringComparison.Ordinal) >= 0)
                {
                    error = Translations.T("This is not a valid repository address.");
                    return false;
                }

                if (https && parsed.UserInfo.Length > 0)
                {
                    error = Translations.T("Leave user names and passwords out of the address; git asks for them, or uses your saved credentials.");
                    return false;
                }

                // ssh gets the user name as an argument: "-oProxyCommand=..." would be
                // an option (older git does not refuse it, #520). Only a plain name;
                // no password, no percent-escapes git would decode into one.
                int authorityStart = u.IndexOf("://", StringComparison.Ordinal) + 3;
                int authorityEnd = u.IndexOf('/', authorityStart);
                string authority = authorityEnd < 0 ? u.Substring(authorityStart) : u.Substring(authorityStart, authorityEnd - authorityStart);
                if (authority.IndexOf('%') >= 0 || (parsed.UserInfo.Length > 0 && !s_SshUser.IsMatch(parsed.UserInfo)))
                {
                    error = Translations.T("This is not a valid repository address.");
                    return false;
                }

                if (parsed.AbsolutePath.Trim('/').Length == 0 || parsed.AbsolutePath.Split('/').Any(s => s == ".."))
                {
                    error = Translations.T("The address names a server but no repository.");
                    return false;
                }

                return true;
            }

            if (u.IndexOf("://", StringComparison.Ordinal) < 0 && s_ScpLike.IsMatch(u) && !u.Contains(".."))
            {
                return true;
            }

            error = Translations.T("Only https:// and ssh repository addresses can be installed.");
            return false;
        }

        /// <summary>
        /// True for an empty reference (the repository's default branch) or a
        /// plain branch or tag name: letters, digits and <c>. _ / + -</c>, in
        /// the shape git itself accepts, never starting with "-".
        /// </summary>
        public static bool IsValidRef(string reference, out string error)
        {
            error = null;
            string r = reference?.Trim() ?? string.Empty;
            if (r.Length == 0)
            {
                return true;
            }

            if (r.Length > 200 || !s_Ref.IsMatch(r) || r.StartsWith("-", StringComparison.Ordinal) || r.StartsWith("/", StringComparison.Ordinal)
                || r.EndsWith("/", StringComparison.Ordinal) || r.EndsWith(".", StringComparison.Ordinal) || r.EndsWith(".lock", StringComparison.Ordinal)
                || r.Contains("..") || r.Contains("//") || r.Split('/').Any(s => s.StartsWith(".", StringComparison.Ordinal)))
            {
                error = Translations.T("'{0}' is not a branch or tag name.", r);
                return false;
            }

            return true;
        }

        /// <summary>A full commit hash as git prints it (SHA-1 or SHA-256).</summary>
        public static bool IsValidCommit(string commit) => commit != null && s_Commit.IsMatch(commit);

        /// <summary>A folder name the installer could have chosen: lower case, no path separators, not hidden.</summary>
        public static bool IsValidFolder(string folder) => folder != null && s_Folder.IsMatch(folder) && folder != "." && folder != "..";

        /// <summary>The same repository, whatever its spelling: case, a trailing slash or ".git".</summary>
        public static string Canonical(string url)
        {
            string u = (url ?? string.Empty).Trim().TrimEnd('/');
            if (u.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) u = u.Substring(0, u.Length - 4);
            return u.ToLowerInvariant();
        }

        /// <summary>
        /// The folder a repository is cloned into: its last path segment
        /// without ".git", lower case, other characters made "-", with "-2",
        /// "-3"... when the name is <paramref name="taken"/> (compared ignoring case).
        /// </summary>
        public static string FolderNameFor(string url, IEnumerable<string> taken)
        {
            string u = (url ?? string.Empty).Trim().TrimEnd('/');
            int cut = Math.Max(u.LastIndexOf('/'), u.LastIndexOf(':'));
            string last = cut >= 0 ? u.Substring(cut + 1) : u;
            if (last.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) last = last.Substring(0, last.Length - 4);
            var sb = new StringBuilder();
            foreach (char c in last.ToLowerInvariant())
            {
                sb.Append((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-' ? c : '-');
            }

            string name = sb.ToString().Trim('-', '.', '_');
            if (name.Length > 56) name = name.Substring(0, 56).TrimEnd('-', '.', '_');
            if (name.Length == 0) name = "package";

            var used = new HashSet<string>(taken ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            string chosen = name;
            for (int i = 2; used.Contains(chosen); i++)
            {
                chosen = name + "-" + i.ToString(CultureInfo.InvariantCulture);
            }

            return chosen;
        }

        /// <summary>The first characters of a commit, as shown to players.</summary>
        public static string Short(string commit) => string.IsNullOrEmpty(commit) ? "?" : commit.Substring(0, Math.Min(10, commit.Length));
    }

    /// <summary>One package installed from git: its folder in the user content folder, where it came from and what it is at.</summary>
    public sealed class GitSource
    {
        /// <summary>Folder name inside the user content folder.</summary>
        public string Folder;

        public string Url;

        /// <summary>Branch or tag; empty for the repository's default branch.</summary>
        public string Ref = string.Empty;

        /// <summary>Not updated when the game starts; "Update now" still updates it.</summary>
        public bool Pinned;

        /// <summary>The commit installed, recorded after every successful clone or update.</summary>
        public string Commit = string.Empty;
    }

    /// <summary>
    /// Every git-installed package and the global auto-update switch, kept in
    /// <c>git-sources.toml</c> in the user content folder. Entries that do
    /// not pass <see cref="GitAddress"/>'s checks are dropped on reading, so a
    /// hand-edited file cannot point the installer outside the folder.
    /// </summary>
    public sealed class GitSourceRegistry
    {
        public const string FileName = "git-sources.toml";

        /// <summary>Update git packages when the game starts (each may still be pinned).</summary>
        public bool AutoUpdate = true;

        public readonly List<GitSource> Sources = new List<GitSource>();

        public GitSource Find(string folder) => Sources.FirstOrDefault(s => string.Equals(s.Folder, folder, StringComparison.OrdinalIgnoreCase));

        public static GitSourceRegistry Parse(string toml, List<string> errors = null)
        {
            var registry = new GitSourceRegistry();
            Dictionary<string, object> root;
            try
            {
                root = TomlLite.Parse(toml ?? string.Empty);
            }
            catch (TomlLite.ParseException e)
            {
                errors?.Add($"{FileName}: {e.Message}");
                return registry;
            }

            foreach (KeyValuePair<string, object> kv in root.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (kv.Key == "auto_update" && kv.Value is bool auto)
                {
                    registry.AutoUpdate = auto;
                    continue;
                }

                if (!(kv.Value is Dictionary<string, object> table))
                {
                    continue;
                }

                var source = new GitSource
                {
                    Folder = kv.Key,
                    Url = table.TryGetValue("url", out object url) ? url as string : null,
                    Ref = table.TryGetValue("ref", out object r) ? r as string ?? string.Empty : string.Empty,
                    Pinned = table.TryGetValue("pinned", out object p) && p is bool pinned && pinned,
                    Commit = table.TryGetValue("commit", out object c) ? c as string ?? string.Empty : string.Empty,
                };
                if (!GitAddress.IsValidFolder(source.Folder) || !GitAddress.IsValidUrl(source.Url, out _) || !GitAddress.IsValidRef(source.Ref, out _)
                    || (source.Commit.Length > 0 && !GitAddress.IsValidCommit(source.Commit)) || registry.Find(source.Folder) != null)
                {
                    errors?.Add($"{FileName}: [{kv.Key}] is not a valid entry and is ignored");
                    continue;
                }

                registry.Sources.Add(source);
            }

            return registry;
        }

        public string ToToml()
        {
            var sb = new StringBuilder();
            sb.Append("# Packages installed from git (Content page, \"Add from git\"). Written by the game.\n");
            sb.Append("auto_update = ").Append(AutoUpdate ? "true" : "false").Append('\n');
            foreach (GitSource s in Sources.OrderBy(s => s.Folder, StringComparer.Ordinal))
            {
                sb.Append('\n').Append('[').Append(TomlWriter.Key(s.Folder)).Append("]\n");
                sb.Append("url = ").Append(TomlWriter.Quote(s.Url)).Append('\n');
                sb.Append("ref = ").Append(TomlWriter.Quote(s.Ref ?? string.Empty)).Append('\n');
                sb.Append("pinned = ").Append(s.Pinned ? "true" : "false").Append('\n');
                sb.Append("commit = ").Append(TomlWriter.Quote(s.Commit ?? string.Empty)).Append('\n');
            }

            return sb.ToString();
        }

        public static GitSourceRegistry Load(string modsFolder, List<string> errors = null)
        {
            string path = Path.Combine(modsFolder, FileName);
            return File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8), errors) : new GitSourceRegistry();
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

    /// <summary>What a git command did: success, its output (trimmed) and its error text.</summary>
    public readonly struct GitResult
    {
        public readonly bool Ok;
        public readonly string Output;
        public readonly string Error;

        public GitResult(bool ok, string output, string error)
        {
            Ok = ok;
            Output = output?.Trim() ?? string.Empty;
            Error = error?.Trim() ?? string.Empty;
        }

        public static GitResult Success(string output = "") => new GitResult(true, output, null);
        public static GitResult Failure(string error) => new GitResult(false, null, error);
    }

    /// <summary>
    /// The git operations the installer needs. <see cref="ProcessGitRunner"/>
    /// runs the system's git; tests use a fake. Inputs reach it already checked
    /// by <see cref="GitAddress"/>.
    /// </summary>
    public interface IGitRunner
    {
        /// <summary>Whether git can run here; <paramref name="detail"/> is its version or why not.</summary>
        bool IsAvailable(out string detail);

        /// <summary>Clones <paramref name="url"/> at a branch or tag (empty: the default branch) into a new folder, logging in with <paramref name="auth"/>.</summary>
        GitResult Clone(string url, string reference, string destination, GitAuth auth);

        /// <summary>Fetches the branch or tag from the clone's origin and fast-forwards to it; never merges or rewrites.</summary>
        GitResult Pull(string folder, string reference, GitAuth auth);

        /// <summary>The commit checked out; its hash in <see cref="GitResult.Output"/>.</summary>
        GitResult Head(string folder);

        /// <summary>Puts the working tree back at a commit (undoes an update that failed its checks).</summary>
        GitResult ResetHard(string folder, string commit);
    }

    /// <summary>
    /// Runs the git installed on the player's system (a bundled git is still
    /// to come; see docs/MODDING.md). Every command turns off what could run
    /// or reach something the player did not ask for: only https and ssh, no
    /// submodules, no symbolic links, no LFS downloads, no terminal prompts.
    /// Logging in: ssh uses the player's keys or agent (BatchMode, so a key
    /// that needs a passphrase fails instead of waiting); https uses the
    /// player's credential helpers, or a token from <see cref="GitAuth"/>
    /// passed in the environment and read by a helper scoped to its host.
    /// </summary>
    public sealed class ProcessGitRunner : IGitRunner
    {
        public string Executable = "git";
        public TimeSpan Timeout = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Hears a clone's or fetch's progress (#586): the phase as git names
        /// it ("Receiving objects", "Resolving deltas") and its percentage,
        /// read from git's <c>--progress</c> output (<see cref="GitProgress"/>).
        /// Null: git runs quietly.
        /// </summary>
        public Action<string, int> Progress;

        static readonly string[] s_Safety =
        {
            "-c", "protocol.allow=never", "-c", "protocol.https.allow=always", "-c", "protocol.ssh.allow=always",
            "-c", "core.symlinks=false", "-c", "submodule.recurse=false", "-c", "core.fsmonitor=false",
            "-c", "filter.lfs.smudge=", "-c", "filter.lfs.process=", "-c", "filter.lfs.required=false",
            "-c", "advice.detachedHead=false",
        };

        public bool IsAvailable(out string detail)
        {
            GitResult r = Run(null, GitAuth.None, "--version");
            detail = r.Ok ? r.Output : r.Error;
            return r.Ok;
        }

        public GitResult Clone(string url, string reference, string destination, GitAuth auth)
        {
            var args = new List<string> { "clone", Progress != null ? "--progress" : "--quiet", "--no-recurse-submodules", "--single-branch" };
            if (!string.IsNullOrEmpty(reference))
            {
                args.Add("--branch");
                args.Add(reference);
            }

            args.Add("--");
            args.Add(url);
            args.Add(destination);
            return Run(null, auth, args.ToArray());
        }

        public GitResult Pull(string folder, string reference, GitAuth auth)
        {
            GitResult fetch = Run(folder, auth, "fetch", Progress != null ? "--progress" : "--quiet", "--no-tags", "--no-recurse-submodules", "origin", string.IsNullOrEmpty(reference) ? "HEAD" : reference);
            return fetch.Ok ? Run(folder, GitAuth.None, "merge", "--ff-only", "--quiet", "--no-edit", "FETCH_HEAD") : fetch;
        }

        public GitResult Head(string folder) => Run(folder, GitAuth.None, "rev-parse", "HEAD");

        public GitResult ResetHard(string folder, string commit) => Run(folder, GitAuth.None, "reset", "--hard", "--quiet", commit);

        /// <summary>
        /// The process a git command runs as: arguments and environment. A
        /// token goes only into the environment (<see cref="GitAuth.SecretVariable"/>);
        /// the command line names the variables, never their values, and
        /// clears the other helpers for that host only, so the token is used.
        /// </summary>
        public ProcessStartInfo StartInfo(string folder, GitAuth auth, params string[] args)
        {
            auth ??= GitAuth.None;
            var all = new List<string>();
            if (folder != null)
            {
                all.Add("-C");
                all.Add(folder);
            }

            all.AddRange(s_Safety);
            if (auth.Credential != null)
            {
                string key = "credential." + auth.Origin + ".helper";
                all.Add("-c");
                all.Add(key + "=");
                all.Add("-c");
                all.Add(key + "=!f() { test \"$1\" = get && printf 'username=%s\npassword=%s\n' \"$" + GitAuth.UsernameVariable + "\" \"$" + GitAuth.SecretVariable + "\"; }; f");
            }

            all.AddRange(args);
            var info = new ProcessStartInfo
            {
                FileName = Executable,
                Arguments = string.Join(" ", all.Select(QuoteArgument)),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            // The child starts from the game's own environment: what this command allows is set here either
            // way, never left to what the game was started with (a GCM_INTERACTIVE of the shell, a stray token).
            if (!auth.AllowPrompts) info.EnvironmentVariables["GCM_INTERACTIVE"] = "never";
            else info.EnvironmentVariables.Remove("GCM_INTERACTIVE");
            if (auth.Credential != null)
            {
                info.EnvironmentVariables[GitAuth.UsernameVariable] = auth.Credential.Username;
                info.EnvironmentVariables[GitAuth.SecretVariable] = auth.Credential.Secret;
            }
            else
            {
                info.EnvironmentVariables.Remove(GitAuth.UsernameVariable);
                info.EnvironmentVariables.Remove(GitAuth.SecretVariable);
            }

            info.EnvironmentVariables["GIT_LFS_SKIP_SMUDGE"] = "1";
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GIT_SSH_COMMAND")))
            {
                info.EnvironmentVariables["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";
            }

            return info;
        }

        GitResult Run(string folder, GitAuth auth, params string[] args)
        {
            ProcessStartInfo info = StartInfo(folder, auth, args);
            GitCredential credential = auth?.Credential;
            try
            {
                Action<string, int> progress = Progress;
                ChildProcess.Outcome run = ChildProcess.Run(info, Timeout, null, progress == null ? (Func<string, bool>)null : line =>
                {
                    if (!GitProgress.TryParse(line, out string phase, out int percent)) return false;
                    progress(phase, percent);
                    return true;
                });
                if (!run.Started) return GitResult.Failure(Translations.T("git could not be started."));
                if (run.TimedOut)
                {
                    // The whole tree was stopped: git's https and ssh helpers
                    // carry the token in their environment (#518).
                    return GitResult.Failure(Translations.T("git took too long and was stopped."));
                }

                return run.ExitCode == 0
                    ? GitResult.Success(GitRedact.Clean(run.Output, credential))
                    : GitResult.Failure(GitRedact.Clean(run.Error.Length > 0 ? run.Error : run.Output, credential));
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is FileNotFoundException || e is InvalidOperationException)
            {
                return GitResult.Failure(Translations.T("git is not installed or cannot be found ({0}).", e.Message));
            }
        }

        /// <summary>Quotes one argument for a command line the way CommandLineToArgvW and .NET's own parser read it back.</summary>
        public static string QuoteArgument(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
            {
                return arg;
            }

            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }

                sb.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
                backslashes = 0;
                sb.Append(c);
            }

            sb.Append('\\', backslashes * 2);
            return sb.Append('"').ToString();
        }
    }

    /// <summary>
    /// git's progress lines (<c>--progress</c> on stderr), for a percentage on
    /// the Content page (#586): "Receiving objects:  45% (123/456), 1.2 MiB |
    /// 2.0 MiB/s", "Resolving deltas: 100% (8/8), done.", with or without
    /// "remote: " in front. Anything else is not progress.
    /// </summary>
    public static class GitProgress
    {
        static readonly Regex s_Line = new Regex(@"^(?:remote:\s*)?([A-Za-z][A-Za-z ]{0,40}):\s+(\d{1,3})%", RegexOptions.CultureInvariant);

        public static bool TryParse(string line, out string phase, out int percent)
        {
            phase = null;
            percent = 0;
            if (string.IsNullOrEmpty(line) || line.Length > ChildProcess.MaxLine) return false;
            Match m = s_Line.Match(line.Trim());
            if (!m.Success || !int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out percent) || percent > 100) return false;
            phase = m.Groups[1].Value.Trim();
            return true;
        }
    }

    /// <summary>
    /// Runs a helper program (git, secret-tool) with a time limit that holds
    /// whatever the program does: both output streams are read while it runs,
    /// so a full pipe or a grandchild holding the pipe open cannot block the
    /// caller, and on time-out the whole process tree is stopped, not only the
    /// program itself, so no helper is left running with a token in its
    /// environment (#518).
    /// </summary>
    public static class ChildProcess
    {
        public struct Outcome
        {
            public bool Started;
            public bool TimedOut;
            public int ExitCode;
            public string Output;
            public string Error;
        }

        /// <summary>How long output is still awaited after the program exits (a grandchild may hold the pipe).</summary>
        static readonly TimeSpan s_Drain = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Starts <paramref name="info"/> (which must redirect stdin, stdout and
        /// stderr), writes <paramref name="input"/> to it, and waits at most
        /// <paramref name="timeout"/>. Throws what <see cref="Process.Start(ProcessStartInfo)"/> throws.
        /// </summary>
        public static Outcome Run(ProcessStartInfo info, TimeSpan timeout, string input = null) => Run(info, timeout, input, null);

        /// <summary>Longest stderr line passed on, and most stderr kept, when stderr is read line by line.</summary>
        public const int MaxLine = 1024;
        public const int MaxError = 64 * 1024;

        /// <param name="errorLine">
        /// When not null, stderr is read as it comes, split at '\r' and '\n'
        /// (git redraws its progress with '\r'); each line, cut to
        /// <see cref="MaxLine"/>, goes to it, and only the lines it returns
        /// false for are kept as <see cref="Outcome.Error"/> (at most <see cref="MaxError"/>).
        /// </param>
        public static Outcome Run(ProcessStartInfo info, TimeSpan timeout, string input, Func<string, bool> errorLine)
        {
            using (Process process = Process.Start(info))
            {
                if (process == null) return new Outcome { Output = string.Empty, Error = string.Empty };
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = errorLine == null ? process.StandardError.ReadToEndAsync() : Task.Run(() => ReadLines(process.StandardError, errorLine));
                try
                {
                    if (input != null) process.StandardInput.Write(input);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // It exited (or closed stdin) before reading: its exit code says the rest.
                }

                if (!process.WaitForExit((int)Math.Min(int.MaxValue, Math.Max(0, timeout.TotalMilliseconds))))
                {
                    KillTree(process);
                    return new Outcome { Started = true, TimedOut = true, ExitCode = -1, Output = string.Empty, Error = string.Empty };
                }

                process.WaitForExit(); // flushes the asynchronous reads
                Task.WaitAll(new Task[] { output, error }, s_Drain);
                return new Outcome
                {
                    Started = true,
                    ExitCode = process.ExitCode,
                    Output = output.Status == TaskStatus.RanToCompletion ? output.Result : string.Empty,
                    Error = error.Status == TaskStatus.RanToCompletion ? error.Result : string.Empty,
                };
            }
        }

        /// <summary>Reads a stream line by line (see <see cref="Run(ProcessStartInfo, TimeSpan, string, Func{string, bool})"/>), keeping what the callback does not take.</summary>
        public static string ReadLines(TextReader reader, Func<string, bool> line)
        {
            var kept = new StringBuilder();
            var current = new StringBuilder();
            var buffer = new char[4096];
            int read;

            void End()
            {
                if (current.Length == 0) return;
                string text = current.ToString();
                current.Clear();
                bool taken;
                try
                {
                    taken = line(text);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    taken = false;
                }

                if (!taken && kept.Length < MaxError) kept.Append(text, 0, Math.Min(text.Length, MaxError - kept.Length)).Append('\n');
            }

            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    char c = buffer[i];
                    if (c == '\r' || c == '\n') End();
                    else if (current.Length < MaxLine) current.Append(c);
                }
            }

            End();
            return kept.ToString();
        }

        /// <summary>Stops a process and everything it started (children, grandchildren...). Never throws.</summary>
        public static void KillTree(Process process)
        {
            int root;
            try
            {
                root = process.Id;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            // Collected before the kill: on Unix orphans are re-parented, so they could not be found afterwards.
            var starts = new Dictionary<int, DateTime>();
            List<int> descendants = Descendants(root, starts);
            try { process.Kill(); } catch (Exception) { /* it may have just finished */ }
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (int pid in descendants)
                {
                    try
                    {
                        using (Process p = Process.GetProcessById(pid)) p.Kill();
                    }
                    catch (Exception)
                    {
                        // gone already
                    }
                }

                // Anything a dying child started meanwhile (Windows keeps the dead parent's id).
                List<int> more = new List<int>();
                foreach (int pid in descendants) more.AddRange(Descendants(pid, starts));
                more.RemoveAll(descendants.Contains);
                if (more.Count == 0) break;
                descendants = more;
            }
        }

        /// <summary>Ids of every process below <paramref name="root"/>, nearest first; empty when the system cannot tell.</summary>
        public static List<int> Descendants(int root) => Descendants(root, new Dictionary<int, DateTime>());

        /// <summary>
        /// A process counts as a child only when it started after its parent:
        /// Windows keeps a dead parent's id, which a later process may reuse.
        /// <paramref name="starts"/> remembers start times, also of processes since stopped.
        /// </summary>
        static List<int> Descendants(int root, Dictionary<int, DateTime> starts)
        {
            List<(int pid, int parent)> table;
            try
            {
                table = Environment.OSVersion.Platform == PlatformID.Win32NT ? WindowsProcessTable() : UnixProcessTable();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                return new List<int>();
            }

            var children = new Dictionary<int, List<int>>();
            foreach ((int pid, int parent) in table)
            {
                if (pid == parent) continue;
                if (!children.TryGetValue(parent, out List<int> list)) children[parent] = list = new List<int>();
                list.Add(pid);
            }

            var found = new List<int>();
            var seen = new HashSet<int> { root };
            var queue = new Queue<int>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                int parent = queue.Dequeue();
                if (!children.TryGetValue(parent, out List<int> list)) continue;
                DateTime? parentStart = StartOf(parent, starts);
                foreach (int child in list)
                {
                    if (seen.Contains(child)) continue;
                    DateTime? childStart = StartOf(child, starts);
                    if (parentStart == null || childStart == null || childStart.Value < parentStart.Value) continue;
                    seen.Add(child);
                    found.Add(child);
                    queue.Enqueue(child);
                }
            }

            return found;
        }

        static DateTime? StartOf(int pid, Dictionary<int, DateTime> starts)
        {
            if (starts.TryGetValue(pid, out DateTime known)) return known;
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    DateTime start = p.StartTime;
                    starts[pid] = start;
                    return start;
                }
            }
            catch (Exception)
            {
                return null; // gone, or not ours to look at
            }
        }

        /// <summary>pid and parent pid of every process, from <c>ps</c> (Linux and macOS).</summary>
        static List<(int, int)> UnixProcessTable()
        {
            var result = new List<(int, int)>();
            var info = new ProcessStartInfo
            {
                FileName = "ps",
                Arguments = "-A -o pid= -o ppid=",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            using (Process ps = Process.Start(info))
            {
                if (ps == null) return result;
                ps.StandardInput.Close();
                Task<string> output = ps.StandardOutput.ReadToEndAsync();
                Task<string> ignored = ps.StandardError.ReadToEndAsync();
                if (!ps.WaitForExit(10000) || !output.Wait(5000))
                {
                    try { ps.Kill(); } catch (Exception) { }
                    return result;
                }

                foreach (string line in output.Result.Split('\n'))
                {
                    string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid)
                        && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parent))
                    {
                        result.Add((pid, parent));
                    }
                }
            }

            return result;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ProcessEntry32
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public IntPtr DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int PriorityClassBase;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string ExeFile;
        }

        const uint SnapProcess = 0x00000002;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);

        /// <summary>pid and parent pid of every process, from a Toolhelp snapshot (Windows).</summary>
        static List<(int, int)> WindowsProcessTable()
        {
            var result = new List<(int, int)>();
            IntPtr snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1)) return result;
            try
            {
                var entry = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
                for (bool ok = Process32First(snapshot, ref entry); ok; ok = Process32Next(snapshot, ref entry))
                {
                    result.Add(((int)entry.ProcessId, (int)entry.ParentProcessId));
                }
            }
            finally
            {
                CloseHandle(snapshot);
            }

            return result;
        }
    }

    /// <summary>
    /// Whether a checked-out repository is a package the game will accept:
    /// a valid manifest at its root, no symbolic links, no Git LFS pointers
    /// in place of files, and at most <see cref="MaxBytes"/> of files.
    /// Reads files only; nothing in the repository is run.
    /// </summary>
    public static class GitPackageCheck
    {
        /// <summary>Largest working tree accepted (its .git folder not counted).</summary>
        public const long MaxBytes = 1L << 30;

        const string LfsPointer = "version https://git-lfs.github.com/spec/";

        /// <summary>Null when the folder is an acceptable package, else why not; <paramref name="manifest"/> is its manifest when it has a valid one.</summary>
        public static string Check(string folder, out ModManifest manifest)
        {
            manifest = null;
            long total = 0;
            var top = new DirectoryInfo(folder);
            var pending = new Stack<DirectoryInfo>();
            pending.Push(top);
            while (pending.Count > 0)
            {
                DirectoryInfo dir = pending.Pop();
                foreach (FileSystemInfo entry in dir.GetFileSystemInfos())
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        return Translations.T("The repository has a symbolic link ({0}); packages cannot have links.", entry.Name);
                    }

                    if (entry is DirectoryInfo sub)
                    {
                        if (!(dir == top && sub.Name == ".git")) pending.Push(sub);
                        continue;
                    }

                    var file = (FileInfo)entry;
                    total += file.Length;
                    if (total > MaxBytes)
                    {
                        return Translations.T("The repository is larger than {0} MB.", MaxBytes / (1024 * 1024));
                    }

                    if (file.Length < 1024 && IsLfsPointer(file.FullName))
                    {
                        return Translations.T("The repository keeps {0} in Git LFS, which the game cannot download; its author can commit the file itself.", file.Name);
                    }
                }
            }

            if (!File.Exists(Path.Combine(folder, ModManifest.FileName)))
            {
                return Translations.T("The repository has no {0} at its root, so it is not a package.", ModManifest.FileName);
            }

            try
            {
                using (ModPackage package = ModPackage.Open(folder))
                {
                    manifest = package.Manifest;
                }
            }
            catch (ModException e)
            {
                return Translations.T("The package's manifest is not valid: {0}", e.Message);
            }

            return null;
        }

        static bool IsLfsPointer(string path)
        {
            byte[] head = new byte[LfsPointer.Length];
            using (FileStream s = File.OpenRead(path))
            {
                int read = s.Read(head, 0, head.Length);
                return read == head.Length && Encoding.ASCII.GetString(head) == LfsPointer;
            }
        }
    }

    public sealed class GitInstallResult
    {
        public bool Success => Error == null;
        public string Error;
        public GitSource Source;
        public ModManifest Manifest;

        /// <summary>Where a token given with the install was kept: the system's store, or only until the game closes (null: no token).</summary>
        public bool? CredentialPersisted;
    }

    public enum GitUpdateOutcome
    {
        UpToDate,
        Updated,
        /// <summary>Pinned: not updated when the game starts.</summary>
        Pinned,
        /// <summary>Its folder is gone; the entry is forgotten.</summary>
        Missing,
        /// <summary>git failed (offline, server down, history rewritten); the installed version stays.</summary>
        Failed,
        /// <summary>The new version failed the package checks and was undone; the installed version stays.</summary>
        Refused,
    }

    public sealed class GitUpdateResult
    {
        public GitSource Source;
        public GitUpdateOutcome Outcome;
        public string Message;
        public string OldCommit;
        public string NewCommit;
    }

    /// <summary>
    /// Installs, updates and removes git packages in one content folder. It
    /// only ever writes inside that folder: clones go to a hidden staging
    /// folder first and are moved in once they pass <see cref="GitPackageCheck"/>.
    /// Installing never enables a package; the player switches it on. Thread
    /// safe: the Content page runs it off the main thread.
    /// </summary>
    public sealed class GitInstaller
    {
        /// <summary>Hidden folder inside the content folder where clones wait for their checks.</summary>
        public const string StagingFolder = ".git-staging";

        readonly object m_Lock = new object();
        readonly IGitRunner m_Git;
        readonly ICredentialStore m_Store;
        readonly MemoryCredentialStore m_Session = new MemoryCredentialStore();
        GitSourceRegistry m_Registry;

        public string ModsFolder { get; }

        /// <param name="credentials">The system's credential store for tokens (<see cref="CredentialStores.ForThisSystem"/>); null keeps them for the session only.</param>
        public GitInstaller(string modsFolder, IGitRunner git, ICredentialStore credentials = null)
        {
            ModsFolder = Path.GetFullPath(modsFolder);
            m_Git = git ?? throw new ArgumentNullException(nameof(git));
            m_Store = credentials;
        }

        /// <summary>The system store tokens are saved in, or null when they last only for the session.</summary>
        public ICredentialStore CredentialStore => m_Store != null && m_Store.IsPersistent ? m_Store : null;

        /// <summary>The token kept for a repository (session first, then the system's store), or null.</summary>
        GitCredential CredentialFor(string url)
        {
            string key = GitAuth.StoreKey(url);
            GitCredential c = m_Session.Get(key);
            if (c != null || m_Store == null) return c;
            try
            {
                return m_Store.Get(key);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                return null;
            }
        }

        /// <summary>Whether a token is kept for this package's repository.</summary>
        public bool HasCredential(GitSource source) => source?.Url != null && CredentialFor(source.Url) != null;

        /// <summary>Keeps a token in the system's store, or for the session when there is none or it fails; true when saved for good.</summary>
        bool KeepCredential(string url, GitCredential credential)
        {
            string key = GitAuth.StoreKey(url);
            try
            {
                if (m_Store != null && m_Store.IsPersistent && m_Store.Set(key, credential, out _))
                {
                    m_Session.Delete(key);
                    return true;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
            }

            m_Session.Set(key, credential, out _);
            return false;
        }

        void ForgetCredential(string url)
        {
            string key = GitAuth.StoreKey(url);
            m_Session.Delete(key);
            try
            {
                m_Store?.Delete(key);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
            }
        }

        /// <summary>Adds what to do about a failed login to git's error, without any secret in it.</summary>
        static string Explain(string error, GitCredential credential)
        {
            string e = GitRedact.Clean(error, credential);
            if (e.IndexOf("Permission denied (publickey", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf("passphrase", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return e + " " + Translations.T("The server refused your ssh key, or the key needs a passphrase: add it to your ssh agent (ssh-add) and try again, or use the https address with a token.");
            }

            if (e.IndexOf("Authentication failed", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf("could not read Username", StringComparison.OrdinalIgnoreCase) >= 0
                || e.IndexOf("terminal prompts disabled", StringComparison.OrdinalIgnoreCase) >= 0 || e.IndexOf(" 401", StringComparison.Ordinal) >= 0 || e.IndexOf(" 403", StringComparison.Ordinal) >= 0)
            {
                return e + " " + Translations.T("The repository needs a login: enter a user name and token for it, or sign in with your git credential manager.");
            }

            return e;
        }

        public IGitRunner Git => m_Git;

        /// <summary>
        /// The Git LFS client (#416, <see cref="GitLfs"/>): fills in the LFS
        /// files of every clone and update before the package checks run.
        /// Null: LFS is off, and a repository with LFS pointers is refused.
        /// </summary>
        public GitLfs Lfs { get; set; }

        static int s_Jobs;

        /// <summary>
        /// True while any installer clones, updates or removes a package. A
        /// game does not start meanwhile (#517): its packages would be read
        /// while git rewrites their files.
        /// </summary>
        public static bool AnyJobRunning => System.Threading.Volatile.Read(ref s_Jobs) > 0;

        static IDisposable BeginJob()
        {
            System.Threading.Interlocked.Increment(ref s_Jobs);
            return new JobScope();
        }

        sealed class JobScope : IDisposable
        {
            int m_Done;

            public void Dispose()
            {
                if (System.Threading.Interlocked.Exchange(ref m_Done, 1) == 0) System.Threading.Interlocked.Decrement(ref s_Jobs);
            }
        }

        /// <summary>The registry as last read or written; read again with <see cref="Reload"/>.</summary>
        public GitSourceRegistry Registry
        {
            get
            {
                lock (m_Lock)
                {
                    return m_Registry ??= GitSourceRegistry.Load(ModsFolder);
                }
            }
        }

        public void Reload()
        {
            lock (m_Lock)
            {
                m_Registry = null;
            }
        }

        /// <summary>The source of the package at <paramref name="location"/> (a folder in the content folder), or null.</summary>
        public GitSource SourceOf(string location)
        {
            if (string.IsNullOrEmpty(location) || location.StartsWith("memory:", StringComparison.Ordinal)) return null;
            string full;
            try
            {
                full = Path.GetFullPath(location).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                return null;
            }

            if (!string.Equals(Path.GetDirectoryName(full), ModsFolder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return null;
            return Registry.Find(Path.GetFileName(full));
        }

        /// <param name="credential">A user name and token for a private https repository; kept in the system's store once the install works.</param>
        /// <param name="allowPrompts">Whether the system's credential helper may show its own sign-in window.</param>
        public GitInstallResult Install(string url, string reference, GitCredential credential = null, bool allowPrompts = false)
        {
            url = url?.Trim();
            reference = reference?.Trim() ?? string.Empty;
            if (!GitAddress.IsValidUrl(url, out string error) || !GitAddress.IsValidRef(reference, out error))
            {
                return new GitInstallResult { Error = error };
            }

            if (credential != null && credential.IsEmpty) credential = null;
            if (credential != null && GitAuth.OriginOf(url) == null)
            {
                return new GitInstallResult { Error = Translations.T("A token is only used with https addresses; ssh uses your ssh keys.") };
            }

            using (BeginJob())
            lock (m_Lock)
            {
                GitSourceRegistry registry = m_Registry ??= GitSourceRegistry.Load(ModsFolder);
                GitSource same = registry.Sources.FirstOrDefault(s => GitAddress.Canonical(s.Url) == GitAddress.Canonical(url) && s.Ref == reference);
                if (same != null)
                {
                    return new GitInstallResult { Error = Translations.T("This repository is already installed, in the folder {0}.", same.Folder), Source = same };
                }

                string stagingRoot = Path.Combine(ModsFolder, StagingFolder);
                try
                {
                    Directory.CreateDirectory(ModsFolder);
                    TryDeleteInside(stagingRoot);
                    Directory.CreateDirectory(stagingRoot);
                    IEnumerable<string> taken = Directory.GetFileSystemEntries(ModsFolder).Select(Path.GetFileName)
                        .Concat(registry.Sources.Select(s => s.Folder));
                    string name = GitAddress.FolderNameFor(url, taken);
                    // A clone an earlier cleanup could not delete (a helper still had it open) stays out of the way.
                    string staging = Path.Combine(stagingRoot, name);
                    for (int i = 2; Directory.Exists(staging) || File.Exists(staging); i++)
                    {
                        staging = Path.Combine(stagingRoot, name + "-" + i.ToString(CultureInfo.InvariantCulture));
                    }
                    GitCredential login = credential ?? CredentialFor(url);
                    GitResult clone = m_Git.Clone(url, reference, staging, new GitAuth(GitAuth.OriginOf(url), login, allowPrompts));
                    if (!clone.Ok)
                    {
                        return new GitInstallResult { Error = Translations.T("The repository could not be downloaded: {0}", Explain(clone.Error, login)) };
                    }

                    // Git LFS files first, so the checks see the files, never their pointers (#416).
                    string lfsProblem = GitLfs.FillChecked(Lfs, staging, url, login);
                    if (lfsProblem != null)
                    {
                        return new GitInstallResult { Error = lfsProblem };
                    }

                    string problem = GitPackageCheck.Check(staging, out ModManifest manifest);
                    if (problem != null)
                    {
                        return new GitInstallResult { Error = problem };
                    }

                    GitResult head = m_Git.Head(staging);
                    string final = Path.Combine(ModsFolder, name);
                    Directory.Move(staging, final);
                    var source = new GitSource { Folder = name, Url = url, Ref = reference, Commit = head.Ok && GitAddress.IsValidCommit(head.Output) ? head.Output : string.Empty };
                    registry.Sources.Add(source);
                    registry.Save(ModsFolder);
                    bool? persisted = credential != null ? KeepCredential(url, credential) : (bool?)null;
                    return new GitInstallResult { Source = source, Manifest = manifest, CredentialPersisted = persisted };
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    return new GitInstallResult { Error = Translations.T("The package could not be written to the content folder: {0}", GitRedact.Clean(e.Message, credential)) };
                }
                finally
                {
                    // Not fatal: what is left is retried on the next install (#518).
                    TryDeleteInside(stagingRoot);
                }
            }
        }

        /// <summary><see cref="DeleteInside"/>, ignoring files that cannot be deleted yet; false when something is left.</summary>
        internal bool TryDeleteInside(string path)
        {
            try
            {
                DeleteInside(path);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Fetches and fast-forwards one package. A pinned package is left
        /// alone unless <paramref name="manual"/>. An update that fails the
        /// package checks is undone, and so is one that adds C# code to a
        /// package that had none, unless <paramref name="manual"/>.
        /// </summary>
        /// <summary>The fingerprint of the key a folder package is signed with; null when unsigned or the signature is broken.</summary>
        static string SigningKeyOf(string folder)
        {
            try
            {
                using (ModPackage package = ModPackage.Open(folder))
                {
                    ModSignatureReport report = ModSigning.Verify(package, ModTrust.GameOnly());
                    return report.IsValid ? report.Fingerprint : null;
                }
            }
            catch (Exception e) when (e is ModException || e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Puts a git package at <paramref name="commit"/> (#586: the commit a
        /// save was made with) and pins it, so updating at game start does not
        /// move it on. A commit the clone does not have yet is fetched first.
        /// The package checks run as for an update; one that fails is undone.
        /// "Update now" (or unpinning) moves it on again.
        /// </summary>
        public GitUpdateResult CheckOut(GitSource source, string commit)
        {
            using (BeginJob())
            lock (m_Lock)
            {
                GitSourceRegistry registry = m_Registry ??= GitSourceRegistry.Load(ModsFolder);
                var result = new GitUpdateResult { Source = source, OldCommit = source.Commit, NewCommit = source.Commit };
                string folder = Path.Combine(ModsFolder, source.Folder);
                if (!GitAddress.IsValidCommit(commit))
                {
                    result.Outcome = GitUpdateOutcome.Failed;
                    result.Message = Translations.T("'{0}' is not a commit.", commit ?? string.Empty);
                    return result;
                }

                if (!GitAddress.IsValidFolder(source.Folder) || !Directory.Exists(folder) || !registry.Sources.Contains(source))
                {
                    result.Outcome = GitUpdateOutcome.Missing;
                    result.Message = Translations.T("The folder {0} is gone; the game forgets where it came from.", source.Folder);
                    return result;
                }

                GitResult before = m_Git.Head(folder);
                string old = before.Ok ? before.Output : source.Commit;
                result.OldCommit = old;
                GitCredential login = CredentialFor(source.Url);
                GitLfs.TryPark(Lfs, folder);
                GitResult moved = m_Git.ResetHard(folder, commit);
                if (!moved.Ok)
                {
                    // Not in the clone yet: fetch what the branch has now, then try again.
                    GitResult pull = m_Git.Pull(folder, source.Ref, new GitAuth(GitAuth.OriginOf(source.Url), login, true));
                    moved = pull.Ok ? m_Git.ResetHard(folder, commit) : pull;
                }

                if (!moved.Ok)
                {
                    if (GitAddress.IsValidCommit(old)) m_Git.ResetHard(folder, old);
                    GitLfs.FillChecked(Lfs, folder, source.Url, login);
                    result.Outcome = GitUpdateOutcome.Failed;
                    result.Message = Translations.T("Commit {0} could not be checked out; the installed version stays: {1}", GitAddress.Short(commit), Explain(moved.Error, login));
                    return result;
                }

                string problem = GitLfs.FillChecked(Lfs, folder, source.Url, login);
                ModManifest manifest = null;
                if (problem == null) problem = GitPackageCheck.Check(folder, out manifest);
                if (problem != null)
                {
                    GitLfs.TryPark(Lfs, folder);
                    if (GitAddress.IsValidCommit(old) && m_Git.ResetHard(folder, old).Ok) GitLfs.FillChecked(Lfs, folder, source.Url, login);
                    result.Outcome = GitUpdateOutcome.Refused;
                    result.Message = Translations.T("Commit {0} was not installed: {1}", GitAddress.Short(commit), problem);
                    return result;
                }

                GitLfs.TryPrune(Lfs, folder);
                source.Commit = commit;
                source.Pinned = true;
                registry.Save(ModsFolder);
                result.Outcome = GitUpdateOutcome.Updated;
                result.NewCommit = commit;
                result.Message = Translations.T("Now at {0} {1}, pinned.", manifest.Version, GitAddress.Short(commit));
                return result;
            }
        }

        public GitUpdateResult Update(GitSource source, bool manual)
        {
            using (BeginJob())
            lock (m_Lock)
            {
                GitSourceRegistry registry = m_Registry ??= GitSourceRegistry.Load(ModsFolder);
                var result = new GitUpdateResult { Source = source, OldCommit = source.Commit, NewCommit = source.Commit };
                string folder = Path.Combine(ModsFolder, source.Folder);
                if (!GitAddress.IsValidFolder(source.Folder) || !Directory.Exists(folder))
                {
                    result.Outcome = GitUpdateOutcome.Missing;
                    result.Message = Translations.T("The folder {0} is gone; the game forgets where it came from.", source.Folder);
                    registry.Sources.Remove(source);
                    registry.Save(ModsFolder);
                    ForgetCredentialIfUnused(registry, source.Url);
                    return result;
                }

                if (source.Pinned && !manual)
                {
                    result.Outcome = GitUpdateOutcome.Pinned;
                    return result;
                }

                GitResult before = m_Git.Head(folder);
                string old = before.Ok ? before.Output : source.Commit;
                result.OldCommit = old;
                bool hadCode = false;
                try
                {
                    using (ModPackage package = ModPackage.Open(folder))
                    {
                        hadCode = (package.Manifest.Kind & ModKind.CSharp) != 0;
                    }
                }
                catch (ModException)
                {
                }

                string keyBefore = SigningKeyOf(folder); // #586: an update may not change who signs the package

                GitCredential login = CredentialFor(source.Url);
                GitLfs.TryPark(Lfs, folder); // pointers back, so git sees the checkout as it left it (#416)
                GitResult pull = m_Git.Pull(folder, source.Ref, new GitAuth(GitAuth.OriginOf(source.Url), login, manual));
                if (!pull.Ok)
                {
                    GitLfs.FillChecked(Lfs, folder, source.Url, login); // from the clone's cache
                    result.Outcome = GitUpdateOutcome.Failed;
                    result.Message = Translations.T("Could not update; the installed version stays: {0}", Explain(pull.Error, login));
                    return result;
                }

                GitResult after = m_Git.Head(folder);
                string now = after.Ok ? after.Output : old;
                if (now == old)
                {
                    GitLfs.FillChecked(Lfs, folder, source.Url, login); // from the clone's cache
                    result.Outcome = GitUpdateOutcome.UpToDate;
                    if (source.Commit != now && GitAddress.IsValidCommit(now))
                    {
                        source.Commit = now;
                        registry.Save(ModsFolder);
                    }

                    return result;
                }

                // Git LFS files first, so the checks see the files, never their pointers (#416).
                string problem = GitLfs.FillChecked(Lfs, folder, source.Url, login);
                ModManifest manifest = null;
                if (problem == null) problem = GitPackageCheck.Check(folder, out manifest);
                if (problem == null && !manual && !hadCode && (manifest.Kind & ModKind.CSharp) != 0)
                {
                    problem = Translations.T("The new version adds C# code, which is not sandboxed; update it by hand with \"Update now\" if you trust it.");
                }

                if (problem == null && keyBefore != null && SigningKeyOf(folder) != keyBefore)
                {
                    problem = Translations.T("The new version is not signed with the key the installed one was signed with (#361), so it may not come from the same author; it was not installed.");
                }

                if (problem != null)
                {
                    GitLfs.TryPark(Lfs, folder);
                    GitResult undo = GitAddress.IsValidCommit(old) ? m_Git.ResetHard(folder, old) : GitResult.Failure("no commit to go back to");
                    if (undo.Ok) GitLfs.FillChecked(Lfs, folder, source.Url, login); // the old version's files, from the cache
                    result.Outcome = GitUpdateOutcome.Refused;
                    result.Message = undo.Ok
                        ? Translations.T("The new version was not installed: {0}", problem)
                        : Translations.T("The new version is broken and could not be undone ({0}): {1}", GitRedact.Clean(undo.Error, login), problem);
                    return result;
                }

                GitLfs.TryPrune(Lfs, folder); // the old version's files are no longer needed
                result.Outcome = GitUpdateOutcome.Updated;
                result.NewCommit = now;
                result.Message = Translations.T("Updated to {0} {1}.", manifest.Version, GitAddress.Short(now));
                source.Commit = GitAddress.IsValidCommit(now) ? now : string.Empty;
                registry.Save(ModsFolder);
                return result;
            }
        }

        /// <summary>
        /// What the game does when it starts: updates every git package that
        /// is not pinned, if auto-update is on. <paramref name="progress"/>
        /// hears (index, count, source) before each one. Failures (offline)
        /// leave the installed versions in place.
        /// </summary>
        public List<GitUpdateResult> UpdateAll(Action<int, int, GitSource> progress = null)
        {
            using IDisposable job = BeginJob();
            var results = new List<GitUpdateResult>();
            Reload();
            GitSourceRegistry registry = Registry;
            if (!registry.AutoUpdate) return results;
            List<GitSource> sources = registry.Sources.ToList();
            for (int i = 0; i < sources.Count; i++)
            {
                progress?.Invoke(i, sources.Count, sources[i]);
                results.Add(Update(sources[i], manual: false));
            }

            return results;
        }

        public void SetPinned(GitSource source, bool pinned)
        {
            lock (m_Lock)
            {
                source.Pinned = pinned;
                Registry.Save(ModsFolder);
            }
        }

        public void SetAutoUpdate(bool on)
        {
            lock (m_Lock)
            {
                GitSourceRegistry registry = m_Registry ??= GitSourceRegistry.Load(ModsFolder);
                registry.AutoUpdate = on;
                registry.Save(ModsFolder);
            }
        }

        /// <summary>Deletes a git package's folder and forgets it. Only folders the registry lists, inside the content folder.</summary>
        public bool Remove(GitSource source, out string error)
        {
            error = null;
            using (BeginJob())
            lock (m_Lock)
            {
                GitSourceRegistry registry = m_Registry ??= GitSourceRegistry.Load(ModsFolder);
                if (!registry.Sources.Contains(source) || !GitAddress.IsValidFolder(source.Folder))
                {
                    error = Translations.T("This package was not installed from git.");
                    return false;
                }

                try
                {
                    DeleteInside(Path.Combine(ModsFolder, source.Folder));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    error = Translations.T("The folder could not be deleted: {0}", e.Message);
                    return false;
                }

                registry.Sources.Remove(source);
                registry.Save(ModsFolder);
                ForgetCredentialIfUnused(registry, source.Url);
                return true;
            }
        }

        /// <summary>
        /// Replaces (or, with an empty one, forgets) the token of a package's
        /// repository, e.g. after it expired; true when saved in the system's store.
        /// </summary>
        public bool SetCredential(GitSource source, GitCredential credential)
        {
            lock (m_Lock)
            {
                if (credential == null || credential.IsEmpty || GitAuth.OriginOf(source.Url) == null)
                {
                    ForgetCredential(source.Url);
                    return false;
                }

                return KeepCredential(source.Url, credential);
            }
        }

        /// <summary>Forgets a repository's token once no installed branch of it is left.</summary>
        void ForgetCredentialIfUnused(GitSourceRegistry registry, string url)
        {
            if (!registry.Sources.Any(s => GitAddress.Canonical(s.Url) == GitAddress.Canonical(url))) ForgetCredential(url);
        }

        /// <summary>Deletes a folder that must lie inside the content folder, clearing git's read-only flags and never following links.</summary>
        void DeleteInside(string path)
        {
            string full = Path.GetFullPath(path);
            string root = ModsFolder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Length <= root.Length)
            {
                throw new IOException($"refusing to delete {full}: not inside {ModsFolder}");
            }

            if (!Directory.Exists(full)) return;
            var dir = new DirectoryInfo(full);
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                dir.Delete();
                return;
            }

            ClearReadOnly(dir);
            dir.Delete(true);
        }

        static void ClearReadOnly(DirectoryInfo dir)
        {
            foreach (FileSystemInfo entry in dir.GetFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReadOnly) != 0) entry.Attributes &= ~FileAttributes.ReadOnly;
                if (entry is DirectoryInfo sub && (sub.Attributes & FileAttributes.ReparsePoint) == 0) ClearReadOnly(sub);
            }
        }
    }
}
