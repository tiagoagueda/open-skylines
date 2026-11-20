using System;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Audio;

namespace OpenSkylines.UI
{
    /// <summary>Console commands for sound and music (documented in docs/COMMANDS.md).</summary>
    static class AudioConsole
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "music", Usage = "[next|previous|pause|play <number>|list|rescan]",
                Help = "Controls the music player; without an argument, says what is playing.",
                Run = Music,
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "sound", Usage = "[list [prefix]|play <id>|ambience|reload]",
                Help = "Lists or plays the loaded sounds, shows the ambience levels, or reloads the sound packages.",
                Run = Sound,
            });
        }

        static string Music(string[] args)
        {
            MusicPlayer player = MusicPlayer.Instance;
            string what = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
            switch (what)
            {
                case "":
                    if (!MusicPlayer.Enabled) return Translations.T("Music is off (settings, Music tab).");
                    return player.NowPlaying == null
                        ? Translations.N(player.Tracks.Count(MusicPlayer.IsIncluded), "Nothing playing; {0} track in the playlist.", "Nothing playing; {0} tracks in the playlist.")
                        : player.Paused ? Translations.T("Paused: {0}", player.NowPlaying) : Translations.T("Now playing: {0}", player.NowPlaying);
                case "next":
                    player.Next();
                    return Translations.T("Next track.");
                case "previous":
                case "prev":
                    player.Previous();
                    return Translations.T("Previous track.");
                case "pause":
                    player.TogglePause();
                    return player.Paused ? Translations.T("Music paused.") : Translations.T("Music playing.");
                case "list":
                {
                    var text = new StringBuilder();
                    for (int i = 0; i < player.Tracks.Count; i++)
                    {
                        MusicTrack t = player.Tracks[i];
                        text.Append(t == player.Current ? "▶ " : "  ").Append(i + 1).Append(". ").Append(t.Title)
                            .Append(MusicPlayer.IsIncluded(t) ? string.Empty : "  " + Translations.T("(left out)"))
                            .Append("  [").Append(t.Key).Append("]\n");
                    }

                    return text.Length == 0 ? Translations.T("No music.") : text.ToString().TrimEnd();
                }
                case "play":
                    if (args.Length < 2 || !int.TryParse(args[1], out int n) || n < 1 || n > player.Tracks.Count)
                    {
                        return Translations.T("Use: music play <number>, with a number from music list.");
                    }

                    player.Play(player.Tracks[n - 1]);
                    return Translations.T("Now playing: {0}", player.Tracks[n - 1].Title);
                case "rescan":
                    player.Rescan();
                    return Translations.N(player.Tracks.Count, "{0} track.", "{0} tracks.");
                default:
                    return Translations.T("Use: music, music next, music previous, music pause, music list, music play <number> or music rescan.");
            }
        }

        static string Sound(string[] args)
        {
            string what = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
            switch (what)
            {
                case "list":
                {
                    string prefix = args.Length > 1 ? args[1] : string.Empty;
                    var text = new StringBuilder();
                    foreach (SoundDefinition s in AudioSystem.Catalog.Sounds.Values
                                 .Where(s => s.Id.StartsWith(prefix, StringComparison.Ordinal))
                                 .OrderBy(s => s.Id, StringComparer.Ordinal))
                    {
                        text.Append(s.Id).Append("  ×").Append(s.Variants.Count).Append("  ").Append(s.From);
                        if (Math.Abs(s.Gain - 1f) > 0.001f) text.Append("  gain ").Append(s.Gain.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                        text.Append('\n');
                    }

                    foreach (string e in AudioSystem.Errors)
                    {
                        text.Append("! ").Append(e).Append('\n');
                    }

                    return text.Length == 0 ? Translations.T("No sounds loaded.") : text.ToString().TrimEnd();
                }
                case "play":
                    if (args.Length < 2) return Translations.T("Use: sound play <id>, with an id from sound list.");
                    return GameSounds.Play(args[1]) ? Translations.T("Playing {0}.", args[1]) : Translations.T("No sound '{0}'.", args[1]);
                case "ambience":
                {
                    var text = new StringBuilder();
                    foreach (AmbienceLayer layer in Enum.GetValues(typeof(AmbienceLayer)))
                    {
                        float v = AmbiencePlayer.Playing[(int)layer];
                        text.Append(layer.ToString().PadRight(9)).Append(' ')
                            .Append(new string('█', (int)Math.Round(v * 20))).Append(' ')
                            .Append((v * 100f).ToString("0", System.Globalization.CultureInfo.InvariantCulture)).Append("%\n");
                    }

                    return text.ToString().TrimEnd();
                }
                case "reload":
                    AudioSystem.LoadInstalled();
                    return Translations.T("Sounds: {0}. Music tracks: {1}. Packages: {2}.",
                        AudioSystem.Catalog.Sounds.Count, AudioSystem.Catalog.Music.Count, AudioSystem.Catalog.Packages.Count);
                default:
                    return Translations.T("Use: sound list, sound play <id>, sound ambience or sound reload.");
            }
        }
    }
}
