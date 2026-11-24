using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Audio;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The music on the top bar: one button, a note for the game's music or
    /// headphones when another app's music is in control (<see cref="SystemMedia"/>,
    /// as the Music tab's source says). Clicking it opens a mini player beside
    /// it with what is playing and previous, play or pause, and next; clicking
    /// again closes it. It stays as it was left for the rest of the session.
    /// The game's whole playlist is in the settings' Music tab. Hidden when
    /// there is nothing to control.
    /// </summary>
    public static class MusicWidget
    {
        /// <summary>Whether the mini player is open, kept while the game runs (the bar is rebuilt on a new game).</summary>
        static bool s_Open;

        public static VisualElement Build()
        {
            MusicPlayer player = MusicPlayer.Instance;
            var section = Ui.Box("os-topbar-section", "os-music");

            var badge = new Icon(IconKind.Music);
            var toggle = new Button();
            toggle.AddToClassList("os-icon-button");
            toggle.Add(badge);
            section.Add(toggle);

            // The mini player: what is playing, then the controls, which follow the source at the moment of the click.
            var mini = Ui.Box("os-music-mini");
            var title = Ui.Raw(string.Empty, "os-music-title");
            mini.Add(title);
            mini.Add(Ui.IconButton(IconKind.Previous, "Previous track", MusicControls.Previous));
            var playIcon = new Icon(IconKind.Pause);
            var play = new Button(MusicControls.PlayPause);
            play.AddToClassList("os-icon-button");
            play.Add(playIcon);
            mini.Add(play);
            mini.Add(Ui.IconButton(IconKind.Next, "Next track", MusicControls.Next));
            section.Add(mini);

            void Refresh()
            {
                bool system = SystemMedia.Controlling;
                section.SetShown(system || (MusicPlayer.Enabled && player.Tracks.Count > 0));
                badge.Kind = system ? IconKind.SystemMedia : IconKind.Music;
                playIcon.Kind = MusicControls.PlayIcon;
                play.tooltip = MusicControls.PlayTooltip;

                string playing = system ? MusicControls.SystemMediaTooltip(SystemMedia.Info) : player.NowPlaying;
                title.text = playing ?? Translations.T("Music");
                title.tooltip = title.text;

                mini.SetShown(s_Open);
                toggle.EnableInClassList("os-on", s_Open);
                toggle.tooltip = s_Open
                    ? Translations.T("Hide the music player")
                    : playing == null ? Translations.T("Music") : Translations.T("Now playing: {0}", playing);
            }

            toggle.clicked += () =>
            {
                s_Open = !s_Open;
                Refresh();
            };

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
