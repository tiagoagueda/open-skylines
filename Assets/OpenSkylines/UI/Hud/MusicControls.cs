using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Audio;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Previous, play/pause and next for whatever the music controls point at
    /// now: the game's playlist (<see cref="MusicPlayer"/>) or another app's
    /// music (<see cref="SystemMedia"/>). Shared by the top bar, the Music tab
    /// and the console, so they always agree.
    /// </summary>
    public static class MusicControls
    {
        public static void Previous()
        {
            if (SystemMedia.Controlling) SystemMedia.Previous();
            else MusicPlayer.Instance.Previous();
        }

        public static void PlayPause()
        {
            if (SystemMedia.Controlling) SystemMedia.PlayPause();
            else MusicPlayer.Instance.TogglePause();
        }

        public static void Next()
        {
            if (SystemMedia.Controlling) SystemMedia.Next();
            else MusicPlayer.Instance.Next();
        }

        /// <summary>Whether what the controls point at is paused (always false for media keys, which cannot tell).</summary>
        public static bool Paused => SystemMedia.Controlling
            ? SystemMedia.KnowsWhatIsPlaying && SystemMedia.Info.Playback != ExternalPlayback.Playing
            : MusicPlayer.Instance.Paused;

        public static IconKind PlayIcon => SystemMedia.Controlling && !SystemMedia.KnowsWhatIsPlaying ? IconKind.Play
            : Paused ? IconKind.Play : IconKind.Pause;

        public static string PlayTooltip
        {
            get
            {
                if (SystemMedia.Controlling && !SystemMedia.KnowsWhatIsPlaying) return Translations.T("Play or pause");
                return Paused ? Translations.T("Play music") : Translations.T("Pause music");
            }
        }

        /// <summary>"System media", then what plays and in which app, as far as the system says.</summary>
        public static string SystemMediaTooltip(ExternalMediaInfo info)
        {
            string track = info.Track;
            if (track == null)
            {
                return info.AppName == null ? Translations.T("System media") : Translations.T("System media: {0}", info.AppName);
            }

            return info.AppName == null
                ? Translations.T("Now playing: {0}", track)
                : Translations.T("Now playing: {0} ({1})", track, info.AppName);
        }

        /// <summary>The source's name, for tooltips and the console.</summary>
        public static string SourceName(MusicSource source)
        {
            switch (source)
            {
                case MusicSource.System: return Translations.T("System media: the music another app plays");
                case MusicSource.Automatic: return Translations.T("Automatic: another app's music while it plays, the game's otherwise");
                default: return Translations.T("Game music");
            }
        }
    }
}
