using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Audio;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The music player on the top bar: previous, play or pause, next. The
    /// track's name is in the tooltip; the whole playlist is in the settings'
    /// Music tab. Hidden when music is off or there is no music.
    /// </summary>
    public static class MusicWidget
    {
        public static VisualElement Build()
        {
            MusicPlayer player = MusicPlayer.Instance;
            var section = Ui.Box("os-topbar-section", "os-music");
            var note = new Icon(IconKind.Music);
            note.AddToClassList("os-music-note");
            section.Add(note);
            section.Add(Ui.IconButton(IconKind.Previous, "Previous track", player.Previous));
            var playIcon = new Icon(IconKind.Pause);
            var play = new Button(player.TogglePause);
            play.AddToClassList("os-icon-button");
            play.Add(playIcon);
            section.Add(play);
            section.Add(Ui.IconButton(IconKind.Next, "Next track", player.Next));

            void Refresh()
            {
                section.SetShown(MusicPlayer.Enabled && player.Tracks.Count > 0);
                playIcon.Kind = player.Paused ? IconKind.Play : IconKind.Pause;
                play.tooltip = player.Paused ? Translations.T("Play music") : Translations.T("Pause music");
                string playing = player.NowPlaying;
                note.tooltip = playing == null ? Translations.T("Music") : Translations.T("Now playing: {0}", playing);
            }

            MusicPlayer.Changed += Refresh;
            section.RegisterCallback<DetachFromPanelEvent>(_ => MusicPlayer.Changed -= Refresh);

            // The setting can change from the pause menu while the bar is up.
            section.schedule.Execute(Refresh).Every(500);
            Refresh();
            return section;
        }
    }
}
