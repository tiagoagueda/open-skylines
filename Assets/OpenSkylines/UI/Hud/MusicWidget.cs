using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Audio;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The music player on the top bar: previous, play or pause, next. They
    /// play the game's music, or the music another app plays when the Music
    /// tab's source says so (<see cref="SystemMedia"/>); the badge on the left
    /// shows which (a note, or headphones). The track's name, and the app's,
    /// are in the tooltip; the game's whole playlist is in the settings' Music
    /// tab. Hidden when there is nothing to control.
    /// </summary>
    public static class MusicWidget
    {
        public static VisualElement Build()
        {
            MusicPlayer player = MusicPlayer.Instance;
            var section = Ui.Box("os-topbar-section", "os-music");
            var badge = new Icon(IconKind.Music);
            badge.AddToClassList("os-music-note");
            section.Add(badge);

            // The controls follow the source at the moment of the click.
            section.Add(Ui.IconButton(IconKind.Previous, "Previous track", MusicControls.Previous));
            var playIcon = new Icon(IconKind.Pause);
            var play = new Button(MusicControls.PlayPause);
            play.AddToClassList("os-icon-button");
            play.Add(playIcon);
            section.Add(play);
            section.Add(Ui.IconButton(IconKind.Next, "Next track", MusicControls.Next));

            void Refresh()
            {
                if (SystemMedia.Controlling)
                {
                    section.SetShown(true);
                    badge.Kind = IconKind.SystemMedia;
                    badge.tooltip = MusicControls.SystemMediaTooltip(SystemMedia.Info);
                    playIcon.Kind = MusicControls.PlayIcon;
                    play.tooltip = MusicControls.PlayTooltip;
                    return;
                }

                section.SetShown(MusicPlayer.Enabled && player.Tracks.Count > 0);
                badge.Kind = IconKind.Music;
                playIcon.Kind = MusicControls.PlayIcon;
                play.tooltip = MusicControls.PlayTooltip;
                string playing = player.NowPlaying;
                badge.tooltip = playing == null ? Translations.T("Music") : Translations.T("Now playing: {0}", playing);
            }

            MusicPlayer.Changed += Refresh;
            SystemMedia.Changed += Refresh;
            section.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                MusicPlayer.Changed -= Refresh;
                SystemMedia.Changed -= Refresh;
            });

            // The setting can change from the pause menu while the bar is up.
            section.schedule.Execute(Refresh).Every(500);
            Refresh();
            return section;
        }
    }
}
