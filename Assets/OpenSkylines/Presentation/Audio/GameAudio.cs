using System;
using UnityEngine;
using UnityEngine.Audio;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>Groups of sounds with their own volume, one mixer group each.</summary>
    public enum AudioChannel
    {
        /// <summary>Sounds of the city: traffic, industry, construction, sirens.</summary>
        Effects,

        /// <summary>Background of places: wind, birds, the sea, the crowd.</summary>
        Ambience,

        /// <summary>Clicks and alerts of the interface.</summary>
        Interface,

        Music,
    }

    /// <summary>
    /// The game's sound mixer (<c>Resources/Audio/GameMixer.mixer</c>) and the
    /// volumes the player sets. Every sound source is routed to the mixer group
    /// of its channel with <see cref="Route"/>:
    ///
    /// <code>
    /// Master ─┬─ World ─┬─ Effects     traffic, industry, construction
    ///         │         └─ Ambience    wind, water, nature, crowd
    ///         ├─ Interface             clicks and alerts
    ///         └─ Music
    /// </code>
    ///
    /// The World group carries a low-pass filter that muffles the city while
    /// the game is paused or a menu covers it (<see cref="Muffle"/>).
    /// Presentation only: sound never affects the simulation.
    /// </summary>
    public static class GameAudio
    {
        public const string MixerResource = "Audio/GameMixer";

        /// <summary>Low-pass cutoff with the city in the clear, and fully muffled.</summary>
        public const float OpenCutoff = 22000f, MuffledCutoff = 700f;

        static readonly float[] s_Volumes = { 1f, 1f, 1f, 0.6f };
        static readonly string[] s_GroupPaths = { "Master/World/Effects", "Master/World/Ambience", "Master/Interface", "Master/Music" };
        static readonly string[] s_Parameters = { "EffectsVolume", "AmbienceVolume", "InterfaceVolume", "MusicVolume" };
        static readonly AudioMixerGroup[] s_Groups = new AudioMixerGroup[4];
        static float s_Master = 1f;
        static float s_Muffle;
        static AudioMixer s_Mixer;
        static bool s_MixerLoaded;

        /// <summary>Raised when a volume changes, for sources that cache it.</summary>
        public static event Action Changed;

        /// <summary>The game's mixer, or null if it could not be loaded (then sources scale their own volume).</summary>
        public static AudioMixer Mixer
        {
            get
            {
                if (!s_MixerLoaded)
                {
                    s_MixerLoaded = true;
                    s_Mixer = Resources.Load<AudioMixer>(MixerResource);
                    if (s_Mixer == null)
                    {
                        Debug.LogWarning("OpenSkylines: the game mixer is missing; volumes apply per sound.");
                    }
                    else
                    {
                        for (int i = 0; i < s_Groups.Length; i++)
                        {
                            AudioMixerGroup[] found = s_Mixer.FindMatchingGroups(s_GroupPaths[i]);
                            s_Groups[i] = found.Length > 0 ? found[0] : null;
                        }

                        PushAll();
                    }
                }

                return s_Mixer;
            }
        }

        public static float Master
        {
            get => s_Master;
            set
            {
                s_Master = Mathf.Clamp01(value);
                if (Mixer != null)
                {
                    AudioListener.volume = 1f;
                    Mixer.SetFloat("MasterVolume", AudioMath.LinearToDecibels(s_Master));
                }
                else
                {
                    AudioListener.volume = s_Master;
                }

                Changed?.Invoke();
            }
        }

        /// <summary>Whether sound stops while the game window is in the background.</summary>
        public static bool MuteInBackground { get; set; } = true;

        public static float Volume(AudioChannel channel) => s_Volumes[(int)channel];

        public static void SetVolume(AudioChannel channel, float volume)
        {
            s_Volumes[(int)channel] = Mathf.Clamp01(volume);
            Mixer?.SetFloat(s_Parameters[(int)channel], AudioMath.LinearToDecibels(s_Volumes[(int)channel]));
            Changed?.Invoke();
        }

        /// <summary>
        /// How much the city (effects and ambience) is muffled, 0 (clear) to 1
        /// (as if behind a closed window). Interface and music stay clear.
        /// </summary>
        public static float Muffle
        {
            get => s_Muffle;
            set
            {
                float v = Mathf.Clamp01(value);
                if (Mathf.Abs(v - s_Muffle) < 0.001f)
                {
                    return;
                }

                s_Muffle = v;
                Mixer?.SetFloat("WorldLowpass", AudioMath.MuffleCutoff(s_Muffle, OpenCutoff, MuffledCutoff));
            }
        }

        /// <summary>The mixer group of a channel, or null without a mixer.</summary>
        public static AudioMixerGroup Group(AudioChannel channel) => Mixer != null ? s_Groups[(int)channel] : null;

        /// <summary>
        /// Sends a source to its channel's mixer group. Multiply the source's own
        /// volume by <see cref="SourceGain"/>, which is 1 when the mixer applies
        /// the channel volume.
        /// </summary>
        public static void Route(AudioSource source, AudioChannel channel)
        {
            if (source != null)
            {
                source.outputAudioMixerGroup = Group(channel);
            }
        }

        /// <summary>Volume a source of this channel applies itself: 1 with the mixer, the channel volume without.</summary>
        public static float SourceGain(AudioChannel channel) => Group(channel) != null ? 1f : Volume(channel);

        static void PushAll()
        {
            s_Mixer.SetFloat("MasterVolume", AudioMath.LinearToDecibels(s_Master));
            for (int i = 0; i < s_Parameters.Length; i++)
            {
                s_Mixer.SetFloat(s_Parameters[i], AudioMath.LinearToDecibels(s_Volumes[i]));
            }

            s_Mixer.SetFloat("WorldLowpass", AudioMath.MuffleCutoff(s_Muffle, OpenCutoff, MuffledCutoff));
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Changed = null;
            s_Muffle = 0f;
            s_MixerLoaded = false;
            s_Mixer = null;
        }
    }

    /// <summary>Small conversions for volumes, kept apart so they can be tested.</summary>
    public static class AudioMath
    {
        /// <summary>Quietest level the mixer is set to; below it the group is silent.</summary>
        public const float SilentDecibels = -80f;

        /// <summary>A volume from 0 to 1 (amplitude) as mixer decibels: 1 is 0 dB, 0.5 is about -6 dB, 0 is silent.</summary>
        public static float LinearToDecibels(float volume) =>
            volume <= 0.0001f ? SilentDecibels : Mathf.Max(SilentDecibels, 20f * Mathf.Log10(volume));

        public static float DecibelsToLinear(float decibels) =>
            decibels <= SilentDecibels ? 0f : Mathf.Pow(10f, decibels / 20f);

        /// <summary>Low-pass cutoff for a muffle amount, moving evenly in pitch (octaves), not in hertz.</summary>
        public static float MuffleCutoff(float muffle, float open, float muffled) =>
            Mathf.Exp(Mathf.Lerp(Mathf.Log(open), Mathf.Log(muffled), Mathf.Clamp01(muffle)));

        /// <summary>Moves <paramref name="current"/> towards <paramref name="target"/>, frame-rate independent.</summary>
        public static float Approach(float current, float target, float sharpness, float deltaTime) =>
            Mathf.Lerp(target, current, Mathf.Exp(-sharpness * Mathf.Max(0f, deltaTime)));
    }
}
