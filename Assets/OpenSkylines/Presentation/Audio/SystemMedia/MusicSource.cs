namespace OpenSkylines.Presentation.Audio
{
    /// <summary>What the music controls (top bar, Music tab, console) play and skip.</summary>
    public enum MusicSource
    {
        /// <summary>The game's own playlist (<see cref="MusicPlayer"/>).</summary>
        Game,

        /// <summary>The music another app is playing, through the operating system (<see cref="SystemMedia"/>).</summary>
        System,

        /// <summary>The other app while it plays (the game's music stays quiet), the game's playlist otherwise.</summary>
        Automatic,
    }
}
