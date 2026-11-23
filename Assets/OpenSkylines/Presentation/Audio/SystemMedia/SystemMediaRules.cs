using System.Collections.Generic;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>The decisions of <see cref="SystemMedia"/>, kept apart so they can be tested without a system.</summary>
    public static class SystemMediaRules
    {
        /// <summary>
        /// Whether the music controls point at the other app rather than the game's playlist.
        /// </summary>
        /// <param name="source">The player's choice.</param>
        /// <param name="available">Whether any system integration works here.</param>
        /// <param name="knowsWhatIsPlaying">False for blind control (media keys).</param>
        /// <param name="playback">What the other app does now.</param>
        /// <param name="pausedFromGame">
        /// The other app was playing and the player paused it from the game's
        /// controls. In <see cref="MusicSource.Automatic"/> the controls stay on
        /// it, so pausing it does not start the game's music instead, and the
        /// play button can resume it.
        /// </param>
        public static bool ControlsSystem(MusicSource source, bool available, bool knowsWhatIsPlaying, ExternalPlayback playback, bool pausedFromGame)
        {
            switch (source)
            {
                case MusicSource.System:
                    return available;
                case MusicSource.Automatic:
                    // Blind control cannot tell whether anything plays: the game's music it is.
                    if (!available || !knowsWhatIsPlaying) return false;
                    return playback == ExternalPlayback.Playing || pausedFromGame && playback == ExternalPlayback.Paused;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The MPRIS player to follow among those on the bus: one playing (the
        /// most recently started), else the one that played last, else one
        /// paused, else the first. -1 when there are none.
        /// </summary>
        /// <param name="players">Each player's state and the last time (any increasing number) it was seen playing, 0 if never.</param>
        public static int PickPlayer(IReadOnlyList<(ExternalPlayback playback, long lastPlaying)> players)
        {
            int best = -1;
            int bestRank = -1;
            long bestTime = long.MinValue;
            for (int i = 0; i < players.Count; i++)
            {
                (ExternalPlayback playback, long lastPlaying) = players[i];
                int rank = playback == ExternalPlayback.Playing ? 3 : lastPlaying > 0 ? 2 : playback == ExternalPlayback.Paused ? 1 : 0;
                if (rank > bestRank || rank == bestRank && lastPlaying > bestTime)
                {
                    best = i;
                    bestRank = rank;
                    bestTime = lastPlaying;
                }
            }

            return best;
        }

        /// <summary>An MPRIS PlaybackStatus ("Playing", "Paused", "Stopped").</summary>
        public static ExternalPlayback FromMpris(string status)
        {
            switch (status)
            {
                case "Playing": return ExternalPlayback.Playing;
                case "Paused": return ExternalPlayback.Paused;
                case "Stopped": return ExternalPlayback.Stopped;
                default: return ExternalPlayback.None;
            }
        }

        /// <summary>A Windows GlobalSystemMediaTransportControlsSessionPlaybackStatus.</summary>
        public static ExternalPlayback FromWindows(int status)
        {
            switch (status)
            {
                case 4: // playing
                case 2: return ExternalPlayback.Playing; // changing track, between two that play
                case 5: return ExternalPlayback.Paused;
                case 1: // opened
                case 3: return ExternalPlayback.Stopped;
                default: return ExternalPlayback.None; // closed
            }
        }
    }
}
