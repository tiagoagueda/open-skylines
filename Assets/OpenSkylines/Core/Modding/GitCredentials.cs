using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSkylines.Core.Modding
{
    // Credentials for private git repositories (#405). A token the player types
    // on the Content page is kept in the system's credential store (or for the
    // session only), never in git-sources.toml, an address, a command line or
    // a log, and reaches git through its environment, read by a credential
    // helper scoped to that one host and that one command. Without a token,
    // git uses the player's own credential helpers and ssh keys or agent.

    /// <summary>A user name and token (or password) for one https repository. Prints as stars.</summary>
    public sealed class GitCredential
    {
        /// <summary>User name used when the player leaves it empty; Forgejo, GitHub and GitLab accept any with a token.</summary>
        public const string DefaultUsername = "git";

        public string Username;
        public string Secret;

        public GitCredential(string username, string secret)
        {
            Username = string.IsNullOrWhiteSpace(username) ? DefaultUsername : username.Trim();
            Secret = secret ?? string.Empty;
        }

        public bool IsEmpty => string.IsNullOrEmpty(Secret);

        public override string ToString() => "GitCredential(***)";
    }

    /// <summary>
    /// How one git command may log in: a token for one https origin (supplied
    /// through the environment), and whether the system's credential helper
    /// may show its own sign-in window (manual installs and updates only).
    /// </summary>
    public sealed class GitAuth
    {
        /// <summary>Environment variables a scoped credential helper reads; never on the command line.</summary>
        public const string UsernameVariable = "OS_GIT_USERNAME";
        public const string SecretVariable = "OS_GIT_PASSWORD";

        public static readonly GitAuth None = new GitAuth(null, null, false);

        /// <summary>Scheme and authority (<c>https://host[:port]</c>) the credential is for; null for none.</summary>
        public readonly string Origin;
        public readonly GitCredential Credential;
        public readonly bool AllowPrompts;

        public GitAuth(string origin, GitCredential credential, bool allowPrompts)
        {
            Origin = credential == null || credential.IsEmpty ? null : origin;
            Credential = Origin == null ? null : credential;
            AllowPrompts = allowPrompts;
        }

        /// <summary><c>https://host[:port]</c> of an https address; null for ssh and anything else.</summary>
        public static string OriginOf(string url)
        {
            if (url == null || !url.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            return Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri u) ? u.GetLeftPart(UriPartial.Authority).ToLowerInvariant() : null;
        }

        /// <summary>The credential-store key of a repository: one token per repository address.</summary>
        public static string StoreKey(string url) => "OpenSkylines/git/" + GitAddress.Canonical(url);
    }

    /// <summary>Takes secrets out of text git printed: the token itself and any <c>user:password@</c> in an address.</summary>
    public static class GitRedact
    {
        static readonly Regex s_UserInfo = new Regex(@"(?<=://)[^/@\s]+@", RegexOptions.CultureInvariant);

        public static string Clean(string text, GitCredential credential = null)
        {
            if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
            string t = text;
            if (credential != null && !credential.IsEmpty)
            {
                t = t.Replace(credential.Secret, "***");
                string encoded = Uri.EscapeDataString(credential.Secret);
                if (encoded != credential.Secret) t = t.Replace(encoded, "***");
            }

            return s_UserInfo.Replace(t, "***@");
        }
    }

    /// <summary>Where tokens are kept between runs. <see cref="IsPersistent"/> false means until the game closes.</summary>
    public interface ICredentialStore
    {
        /// <summary>Shown to players: "Windows Credential Manager".</summary>
        string Name { get; }

        bool IsPersistent { get; }

        /// <summary>The credential under <paramref name="key"/>, or null.</summary>
        GitCredential Get(string key);

        bool Set(string key, GitCredential credential, out string error);

        void Delete(string key);
    }

    /// <summary>Keeps credentials in memory: the session-only fallback, and tests.</summary>
    public sealed class MemoryCredentialStore : ICredentialStore
    {
        readonly Dictionary<string, GitCredential> m_Items = new Dictionary<string, GitCredential>(StringComparer.Ordinal);
        readonly bool m_Persistent;

        public MemoryCredentialStore(bool pretendPersistent = false)
        {
            m_Persistent = pretendPersistent;
        }

        public string Name => "memory"; // i18n-ignore: internal
        public bool IsPersistent => m_Persistent;
        public int Count => m_Items.Count;

        public GitCredential Get(string key)
        {
            lock (m_Items)
            {
                return m_Items.TryGetValue(key, out GitCredential c) ? new GitCredential(c.Username, c.Secret) : null;
            }
        }

        public bool Set(string key, GitCredential credential, out string error)
        {
            error = null;
            lock (m_Items)
            {
                m_Items[key] = new GitCredential(credential.Username, credential.Secret);
            }

            return true;
        }

        public void Delete(string key)
        {
            lock (m_Items)
            {
                m_Items.Remove(key);
            }
        }
    }

    /// <summary>The system's credential store, when this platform has one the game can use without a command line.</summary>
    public static class CredentialStores
    {
        /// <summary>Windows Credential Manager, or libsecret's secret-tool on Linux; null elsewhere (macOS: session only for now).</summary>
        public static ICredentialStore ForThisSystem()
        {
            switch (Environment.OSVersion.Platform)
            {
                case PlatformID.Win32NT: return new WindowsCredentialStore();
                case PlatformID.Unix: return RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? new SecretToolCredentialStore() : null;
                default: return null;
            }
        }
    }

    /// <summary>Generic credentials in Windows Credential Manager (advapi32), one per repository, for this user.</summary>
    public sealed class WindowsCredentialStore : ICredentialStore
    {
        const int CredTypeGeneric = 1;
        const int CredPersistLocalMachine = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Credential
        {
            public int Flags;
            public int Type;
            public string TargetName;
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredWrite(ref Credential credential, int flags);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredDelete(string target, int type, int flags);

        [DllImport("advapi32.dll", EntryPoint = "CredFree")]
        static extern void CredFree(IntPtr buffer);

        public string Name => "Windows Credential Manager"; // i18n-ignore: a name
        public bool IsPersistent => true;

        public GitCredential Get(string key)
        {
            try
            {
                if (!CredRead(key, CredTypeGeneric, 0, out IntPtr ptr)) return null;
                try
                {
                    var c = Marshal.PtrToStructure<Credential>(ptr);
                    string secret = c.CredentialBlobSize > 0 ? Marshal.PtrToStringUni(c.CredentialBlob, c.CredentialBlobSize / 2) : string.Empty;
                    return new GitCredential(c.UserName, secret);
                }
                finally
                {
                    CredFree(ptr);
                }
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                return null;
            }
        }

        public bool Set(string key, GitCredential credential, out string error)
        {
            error = null;
            byte[] blob = Encoding.Unicode.GetBytes(credential.Secret);
            IntPtr buffer = Marshal.AllocHGlobal(Math.Max(1, blob.Length));
            try
            {
                Marshal.Copy(blob, 0, buffer, blob.Length);
                var c = new Credential
                {
                    Type = CredTypeGeneric,
                    TargetName = key,
                    UserName = credential.Username,
                    CredentialBlob = buffer,
                    CredentialBlobSize = blob.Length,
                    Persist = CredPersistLocalMachine,
                };
                if (CredWrite(ref c, 0)) return true;
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                error = e.Message;
                return false;
            }
            finally
            {
                for (int i = 0; i < blob.Length; i++) Marshal.WriteByte(buffer, i, 0);
                Marshal.FreeHGlobal(buffer);
            }
        }

        public void Delete(string key)
        {
            try
            {
                CredDelete(key, CredTypeGeneric, 0);
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
            }
        }
    }

    /// <summary>
    /// libsecret (GNOME Keyring, KWallet) through <c>secret-tool</c>. The
    /// secret goes over stdin and comes back over stdout, never as an
    /// argument; the key (a repository address) is not secret.
    /// </summary>
    public sealed class SecretToolCredentialStore : ICredentialStore
    {
        const string Service = "open-skylines-git";

        public string Name => "libsecret"; // i18n-ignore: a name
        public bool IsPersistent => true;

        public GitCredential Get(string key)
        {
            string output = Run(null, "lookup", "service", Service, "account", key);
            if (string.IsNullOrEmpty(output)) return null;
            int cut = output.IndexOf('\n');
            return cut < 0 ? null : new GitCredential(output.Substring(0, cut), output.Substring(cut + 1).TrimEnd('\n'));
        }

        public bool Set(string key, GitCredential credential, out string error)
        {
            error = null;
            if (Run(credential.Username + "\n" + credential.Secret, "store", "--label=Open Skylines git", "service", Service, "account", key) != null) return true;
            error = "secret-tool is not available"; // i18n-ignore: shown after a translated sentence
            return false;
        }

        public void Delete(string key) => Run(null, "clear", "service", Service, "account", key);

        /// <summary>How long secret-tool may take before it is stopped.</summary>
        static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

        /// <summary>Runs secret-tool; its output, or null when it failed or is missing.</summary>
        static string Run(string input, params string[] args)
        {
            var info = new ProcessStartInfo
            {
                FileName = "secret-tool",
                Arguments = string.Join(" ", Array.ConvertAll(args, ProcessGitRunner.QuoteArgument)),
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            try
            {
                // A locked keyring makes secret-tool wait for an unlock prompt:
                // the limit must hold while it waits, not only after its output
                // ends, or the installer's lock is held for ever (#518).
                ChildProcess.Outcome run = ChildProcess.Run(info, Timeout, input);
                return run.Started && !run.TimedOut && run.ExitCode == 0 ? run.Output : null;
            }
            catch (Exception e) when (e is Win32Exception || e is InvalidOperationException || e is System.IO.IOException)
            {
                return null;
            }
        }
    }
}
