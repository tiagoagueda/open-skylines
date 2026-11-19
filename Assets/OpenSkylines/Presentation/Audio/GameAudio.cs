using System;
using UnityEngine;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>Groups of sounds with their own volume.</summary>
    public enum AudioChannel
    {
        /// <summary>Sounds of the city: traffic, construction, sirens.</summary>
        Effects,

        /// <summary>Background of places: wind, birds, the sea, the crowd.</summary>
        Ambience,

        /// <summary>Clicks and alerts of the interface.</summary>
        Interface,

        Music,
    }

    /// <summary>
    /// Volumes of the game's sound, set from the player's settings. The master
    /// volume is the listener's; every sound source multiplies its channel's
    /// volume (<see cref="Volume"/>) into its own. Presentation only: sound
    /// never affects the simulation.
    /// </summary>
    public static class GameAudio
    {
        static readonly float[] s_Volumes = { 1f, 1f, 1f, 0.6f };

        /// <summary>Raised when a volume changes, for sources that cache it.</summary>
        public static event Action Changed;

        public static float Master
        {
            get => AudioListener.volume;
            set => AudioListener.volume = Mathf.Clamp01(value);
        }

        /// <summary>Whether sound stops while the game window is in the background.</summary>
        public static bool MuteInBackground { get; set; } = true;

        public static float Volume(AudioChannel channel) => s_Volumes[(int)channel];

        public static void SetVolume(AudioChannel channel, float volume)
        {
            s_Volumes[(int)channel] = Mathf.Clamp01(volume);
            Changed?.Invoke();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Changed = null;
    }
}
