namespace OpenSkylines.Presentation.Audio
{
    /// <summary>State of the music another app plays, as the operating system reports it.</summary>
    public enum ExternalPlayback
    {
        /// <summary>No app has a media session, or the system does not say.</summary>
        None,
        Stopped,
        Paused,
        Playing,
    }
}
