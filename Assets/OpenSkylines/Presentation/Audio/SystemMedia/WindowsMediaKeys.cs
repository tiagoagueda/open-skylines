using System;
using System.Runtime.InteropServices;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Windows without the media transport controls (older than 10 1809):
    /// presses the keyboard's media keys for the player. Whatever app listens
    /// to them reacts; nothing is known about what plays.
    /// </summary>
    public sealed class WindowsMediaKeys : IExternalMediaSession
    {
        const byte VkMediaNextTrack = 0xB0, VkMediaPrevTrack = 0xB1, VkMediaPlayPause = 0xB3;
        const uint KeyEventExtendedKey = 0x1, KeyEventKeyUp = 0x2;

        public WindowsMediaKeys(string why)
        {
            Why = why;
        }

        /// <summary>Why the full integration is not used, for the console.</summary>
        public string Why { get; }

        public string Name => "media keys";

        public bool IsAvailable => true;

        public bool KnowsWhatIsPlaying => false;

        public string Problem => null;

        public ExternalMediaInfo Poll() => ExternalMediaInfo.Nothing;

        public void PlayPause() => Press(VkMediaPlayPause);

        public void Next() => Press(VkMediaNextTrack);

        public void Previous() => Press(VkMediaPrevTrack);

        public void Dispose()
        {
        }

        [DllImport("user32.dll")]
        static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extraInfo);

        static void Press(byte key)
        {
            try
            {
                keybd_event(key, 0, KeyEventExtendedKey, UIntPtr.Zero);
                keybd_event(key, 0, KeyEventExtendedKey | KeyEventKeyUp, UIntPtr.Zero);
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                // Not Windows after all.
            }
        }
    }
}
