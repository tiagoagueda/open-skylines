using System;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// One way of reaching the music other apps play through the operating
    /// system: Windows' media transport controls, MPRIS on Linux, or media keys.
    /// <see cref="SystemMedia"/> calls every member from its own worker thread,
    /// never from Unity's main thread, so they may block for a moment.
    /// </summary>
    public interface IExternalMediaSession : IDisposable
    {
        /// <summary>A short name for the console and the log ("Windows media controls").</summary>
        string Name { get; }

        /// <summary>Whether it works on this machine; if not, <see cref="Problem"/> says why.</summary>
        bool IsAvailable { get; }

        /// <summary>
        /// Whether it can tell what is playing. Media keys cannot: they control
        /// the music blindly, and <see cref="Poll"/> always returns
        /// <see cref="ExternalMediaInfo.Nothing"/>.
        /// </summary>
        bool KnowsWhatIsPlaying { get; }

        /// <summary>Why it is not available, in English for the log and the console; null if it is.</summary>
        string Problem { get; }

        /// <summary>What the current session plays now.</summary>
        ExternalMediaInfo Poll();

        void PlayPause();

        void Next();

        void Previous();
    }
}
