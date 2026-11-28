using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Core.Modding
{
    /// <summary>What a Git LFS fill will download, for the player to approve first (#416).</summary>
    public readonly struct GitLfsPlan
    {
        /// <summary>LFS files in the checkout, and their size together.</summary>
        public readonly int Files;
        public readonly long Bytes;

        /// <summary>Objects not in the clone's cache yet, and their size: what downloads now.</summary>
        public readonly int Objects;
        public readonly long DownloadBytes;

        public GitLfsPlan(int files, long bytes, int objects, long downloadBytes)
        {
            Files = files;
            Bytes = bytes;
            Objects = objects;
            DownloadBytes = downloadBytes;
        }
    }

    /// <summary>What <c>git-lfs-authenticate</c> answered: the LFS server's address and the headers to log in with.</summary>
    public sealed class LfsSshAuth
    {
        public Uri Href;
        public readonly Dictionary<string, string> Header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Logging in to an LFS server the way git-lfs does, without git-lfs
    /// (#416): <c>git-lfs-authenticate</c> over the player's ssh login for ssh
    /// addresses, and the player's own git credential helpers
    /// (<c>git credential fill</c>) for an https LFS server that wants a login.
    /// Both run as child processes with a time limit (<see cref="ChildProcess"/>),
    /// with no terminal prompt; every input is already checked by
    /// <see cref="GitAddress"/>, and every answer is bounded and parsed here.
    /// </summary>
    public static class GitLfsLogin
    {
        public static TimeSpan Timeout = TimeSpan.FromSeconds(60);

        /// <summary>Largest answer read from either helper.</summary>
        public const int MaxAnswer = 64 * 1024;

        static readonly Regex s_User = new Regex(@"^[A-Za-z0-9._][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);
        static readonly Regex s_Host = new Regex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$", RegexOptions.CultureInvariant);
        static readonly Regex s_Path = new Regex(@"^[A-Za-z0-9._~/-]{1,1024}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// The parts of an ssh repository address: user (git when none),
        /// host, port (22 when none) and the path on the server without the
        /// leading '/'. False for anything that is not a checked ssh address.
        /// </summary>
        public static bool TryParseSsh(string url, out string user, out string host, out int port, out string path)
        {
            user = "git";
            host = null;
            port = 22;
            path = null;
            string u = url?.Trim();
            if (!GitAddress.IsValidUrl(u, out _) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
            if (u.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
            {
                var parsed = new Uri(u);
                if (parsed.UserInfo.Length > 0) user = parsed.UserInfo;
                host = parsed.Host;
                port = parsed.IsDefaultPort || parsed.Port <= 0 ? 22 : parsed.Port;
                path = parsed.AbsolutePath.TrimStart('/');
            }
            else
            {
                int at = u.IndexOf('@');
                int colon = u.IndexOf(':', at + 1);
                if (at <= 0 || colon <= at) return false;
                user = u.Substring(0, at);
                host = u.Substring(at + 1, colon - at - 1);
                path = u.Substring(colon + 1).TrimStart('/');
            }

            return s_User.IsMatch(user) && s_Host.IsMatch(host) && s_Path.IsMatch(path) && !path.Split('/').Contains("..") && port > 0 && port < 65536;
        }

        /// <summary>The ssh command line for <c>git-lfs-authenticate PATH download</c> on the server (the program stays ssh; nothing else runs here).</summary>
        public static string[] SshArguments(string user, string host, int port, string path)
        {
            var args = new List<string> { "-o", "BatchMode=yes", "-o", "ConnectTimeout=20" };
            if (port != 22)
            {
                args.Add("-p");
                args.Add(port.ToString(CultureInfo.InvariantCulture));
            }

            args.Add("--");
            args.Add(user + "@" + host);
            // One remote command; the path has no quotes or shell characters (checked above).
            args.Add("git-lfs-authenticate '" + path + "' download");
            return args.ToArray();
        }

        /// <summary>
        /// Reads git-lfs-authenticate's JSON: <c>href</c> (https only) and
        /// <c>header</c> (string values, bounded). Null when it is not that.
        /// </summary>
        public static LfsSshAuth ParseAuthenticate(string json)
        {
            if (string.IsNullOrEmpty(json) || json.Length > MaxAnswer) return null;
            object o;
            try
            {
                o = JsonLite.Parse(json.Trim());
            }
            catch (JsonLite.ParseException)
            {
                return null;
            }

            string href = JsonLite.Str(o, "href");
            if (href == null || !Uri.TryCreate(href, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0) return null;
            var auth = new LfsSshAuth { Href = uri };
            Dictionary<string, object> header = JsonLite.Obj(o, "header");
            if (header != null)
            {
                foreach (KeyValuePair<string, object> h in header.Take(16))
                {
                    if (h.Value is string v && Regex.IsMatch(h.Key, "^[A-Za-z0-9-]{1,64}$") && v.Length <= 8192 && v.IndexOfAny(new[] { '\r', '\n', '\0' }) < 0)
                    {
                        auth.Header[h.Key] = v;
                    }
                }
            }

            return auth;
        }

        /// <summary>Runs git-lfs-authenticate over ssh; null when it cannot (no ssh, the server has no LFS, the login is refused).</summary>
        public static LfsSshAuth SshAuthenticate(string url)
        {
            if (!TryParseSsh(url, out string user, out string host, out int port, out string path)) return null;
            var info = new ProcessStartInfo
            {
                FileName = "ssh",
                Arguments = string.Join(" ", SshArguments(user, host, port, path).Select(ProcessGitRunner.QuoteArgument)),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            ChildProcess.Outcome run = ChildProcess.Run(info, Timeout);
            if (!run.Started || run.TimedOut || run.ExitCode != 0) return null;
            return ParseAuthenticate(run.Output);
        }

        /// <summary>What <c>git credential fill</c> reads for an LFS server: its protocol, host and path, then a blank line.</summary>
        public static string CredentialRequest(Uri endpoint)
        {
            var sb = new StringBuilder();
            sb.Append("protocol=https\n");
            sb.Append("host=").Append(endpoint.IsDefaultPort ? endpoint.Host : endpoint.Authority).Append('\n');
            sb.Append("path=").Append(endpoint.AbsolutePath.TrimStart('/')).Append('\n');
            sb.Append('\n');
            return sb.ToString();
        }

        /// <summary>The user name and password in <c>git credential fill</c>'s answer; null when it has no password.</summary>
        public static GitCredential ParseCredential(string output)
        {
            if (string.IsNullOrEmpty(output) || output.Length > MaxAnswer) return null;
            string user = null, password = null;
            foreach (string line in output.Replace("\r\n", "\n").Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq);
                string value = line.Substring(eq + 1);
                if (key == "username") user = value;
                else if (key == "password") password = value;
            }

            return string.IsNullOrEmpty(password) ? null : new GitCredential(user, password);
        }

        /// <summary>
        /// Asks the player's git credential helpers for the LFS server's
        /// login (<c>git credential fill</c>), without prompting in a terminal
        /// and without a sign-in window unless <paramref name="allowPrompts"/>.
        /// Null when they have none.
        /// </summary>
        public static GitCredential FromCredentialHelper(ProcessGitRunner git, Uri endpoint, bool allowPrompts = false)
        {
            if (git == null || endpoint == null || endpoint.Scheme != Uri.UriSchemeHttps) return null;
            ProcessStartInfo info = git.StartInfo(null, new GitAuth(null, null, allowPrompts), "credential", "fill");
            ChildProcess.Outcome run = ChildProcess.Run(info, Timeout, CredentialRequest(endpoint));
            if (!run.Started || run.TimedOut || run.ExitCode != 0) return null;
            return ParseCredential(run.Output);
        }
    }
}
