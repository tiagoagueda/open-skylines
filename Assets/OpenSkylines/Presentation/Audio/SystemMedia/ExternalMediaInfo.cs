using System;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// What another app is playing: its state, the track's title and artist,
    /// and the app's name. Immutable; a backend returns a new one on each poll.
    /// </summary>
    public sealed class ExternalMediaInfo : IEquatable<ExternalMediaInfo>
    {
        public static readonly ExternalMediaInfo Nothing = new ExternalMediaInfo(ExternalPlayback.None, null, null, null);

        public ExternalMediaInfo(ExternalPlayback playback, string title, string artist, string appName)
        {
            Playback = playback;
            Title = Clean(title);
            Artist = Clean(artist);
            AppName = Clean(appName);
        }

        public ExternalPlayback Playback { get; }

        /// <summary>The track's title, or null when the app does not say.</summary>
        public string Title { get; }

        public string Artist { get; }

        /// <summary>The app playing (Spotify, Firefox...), or null.</summary>
        public string AppName { get; }

        public bool HasSession => Playback != ExternalPlayback.None;

        /// <summary>"Title – Artist", the title alone, or null when neither is known.</summary>
        public string Track
        {
            get
            {
                if (Title == null) return Artist;
                return Artist == null ? Title : Title + " – " + Artist;
            }
        }

        static string Clean(string s)
        {
            if (s == null) return null;
            s = s.Trim();
            return s.Length == 0 ? null : s;
        }

        /// <summary>
        /// A readable app name from what the system calls it: a Windows app id
        /// ("Spotify.exe", "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
        /// "308046B0AF4A39CB" for Firefox) or an MPRIS identity ("Rhythmbox").
        /// </summary>
        public static string FriendlyAppName(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string name = id.Trim();
            switch (name)
            {
                // Firefox registers a hash of its install folder; these are the release and the developer edition.
                case "308046B0AF4A39CB":
                case "6F193CCC56814779":
                    return "Firefox";
                case "MSEdge":
                    return "Microsoft Edge";
                case "Chrome":
                    return "Google Chrome";
            }

            int bang = name.LastIndexOf('!');
            if (bang >= 0)
            {
                // A Store app, "Publisher.Package_hash!AppId": the AppId is often "App", so prefer the package.
                string app = name.Substring(bang + 1);
                string package = name.Substring(0, bang);
                int underscore = package.IndexOf('_');
                if (underscore >= 0) package = package.Substring(0, underscore);
                int dot = package.LastIndexOf('.');
                if (dot >= 0) package = package.Substring(dot + 1);
                name = app.Length == 0 || app.Equals("App", StringComparison.OrdinalIgnoreCase) ? package : app;
                int appDot = name.LastIndexOf('.');
                if (appDot >= 0 && appDot < name.Length - 1) name = name.Substring(appDot + 1);
                return name.Length == 0 ? null : name;
            }

            // A path: keep its last part. Split on both separators by hand, since
            // Path.GetFileName only knows the running system's (a Windows app id read
            // on Linux, as in the CI tests, keeps its backslashes).
            int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
            if (slash >= 0)
            {
                name = name.Substring(slash + 1);
            }

            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - 4);
            }

            return name.Length == 0 ? null : char.ToUpperInvariant(name[0]) + name.Substring(1);
        }

        public bool Equals(ExternalMediaInfo other) =>
            other != null && Playback == other.Playback && Title == other.Title && Artist == other.Artist && AppName == other.AppName;

        public override bool Equals(object obj) => Equals(obj as ExternalMediaInfo);

        public override int GetHashCode() => ((int)Playback * 397) ^ (Title?.GetHashCode() ?? 0) ^ (Artist?.GetHashCode() ?? 0);

        public override string ToString() => $"{Playback}: {Track ?? "?"} ({AppName ?? "?"})";
    }
}
