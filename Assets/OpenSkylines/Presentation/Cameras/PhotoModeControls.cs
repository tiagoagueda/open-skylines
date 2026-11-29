using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>A slider in photo mode: the time of day, cloud cover, rain, fog...</summary>
    public sealed class PhotoSlider
    {
        /// <summary>
        /// Unique id. "time" replaces photo mode's own time-of-day slider (which only turns the
        /// sun); register it from the sky and weather system to drive the real sky.
        /// </summary>
        public string Id;

        /// <summary>Tooltip, in English.</summary>
        [Localised]
        public string Name;

        /// <summary>A Lucide icon name that the game's icon set includes, for example "clock" or "cloud-sun".</summary>
        public string Icon;

        public float Min;
        public float Max = 1f;
        public Func<float> Get = () => 0f;
        public Action<float> Set = _ => { };

        /// <summary>The value as shown next to the slider; the number with one decimal when null.</summary>
        public Func<float, string> Format;

        /// <summary>Order in the panel (lower first). Photo mode's own sliders use 0 to 50.</summary>
        public int Order = 100;
    }

    /// <summary>A choice of a few options in photo mode: a weather preset, a season...</summary>
    public sealed class PhotoChoice
    {
        /// <summary>Unique id. "weather" replaces photo mode's placeholder weather row.</summary>
        public string Id;

        /// <summary>Tooltip, in English.</summary>
        [Localised]
        public string Name;

        /// <summary>A Lucide icon name that the game's icon set includes.</summary>
        public string Icon;

        /// <summary>The options, in English.</summary>
        [Localised]
        public string[] Options = Array.Empty<string>();

        public Func<int> Get = () => 0;
        public Action<int> Set = _ => { };

        public int Order = 100;
    }

    /// <summary>A one-click button in photo mode that sets several things at once: a light preset.</summary>
    public sealed class PhotoPreset
    {
        public string Id;

        /// <summary>The button's text, in English.</summary>
        [Localised]
        public string Name;

        public Action Apply = () => { };

        public int Order = 100;
    }

    /// <summary>
    /// What photo mode lets the player change besides the camera. Systems with
    /// something worth posing (the sky thread's time of day and weather, seasons,
    /// street lights) register controls here; photo mode lists them while open.
    /// Changes made here are for the picture: photo mode pauses the game, and
    /// owners should restore their own state in <see cref="Closed"/> if the
    /// change must not last.
    /// </summary>
    public static class PhotoModeControls
    {
        static readonly List<PhotoSlider> s_Sliders = new List<PhotoSlider>();
        static readonly List<PhotoChoice> s_Choices = new List<PhotoChoice>();

        static readonly List<PhotoPreset> s_Presets = new List<PhotoPreset>();

        public static IReadOnlyList<PhotoPreset> Presets => s_Presets;

        public static event Action Changed;

        /// <summary>Raised when photo mode opens.</summary>
        public static event Action Opened;

        /// <summary>Raised when photo mode closes: put back what was only for the picture.</summary>
        public static event Action Closed;

        public static IReadOnlyList<PhotoSlider> Sliders => s_Sliders;
        public static IReadOnlyList<PhotoChoice> Choices => s_Choices;

        public static bool IsOpen { get; private set; }

        public static bool Has(string id) => s_Sliders.Exists(s => s.Id == id) || s_Choices.Exists(c => c.Id == id);

        /// <summary>Adds or replaces (same id) a slider.</summary>
        public static void Register(PhotoSlider slider)
        {
            s_Sliders.RemoveAll(s => s.Id == slider.Id);
            s_Sliders.Add(slider);
            s_Sliders.Sort((a, b) => a.Order.CompareTo(b.Order));
            Changed?.Invoke();
        }

        /// <summary>Adds or replaces (same id) a choice.</summary>
        public static void Register(PhotoChoice choice)
        {
            s_Choices.RemoveAll(c => c.Id == choice.Id);
            s_Choices.Add(choice);
            s_Choices.Sort((a, b) => a.Order.CompareTo(b.Order));
            Changed?.Invoke();
        }

        /// <summary>Adds or replaces (same id) a one-click button.</summary>
        public static void Register(PhotoPreset preset)
        {
            s_Presets.RemoveAll(p => p.Id == preset.Id);
            s_Presets.Add(preset);
            s_Presets.Sort((a, b) => a.Order.CompareTo(b.Order));
            Changed?.Invoke();
        }

        public static void Unregister(string id)
        {
            if (s_Sliders.RemoveAll(s => s.Id == id) + s_Choices.RemoveAll(c => c.Id == id) + s_Presets.RemoveAll(p => p.Id == id) > 0)
            {
                Changed?.Invoke();
            }
        }

        /// <summary>Called by photo mode itself.</summary>
        public static void NotifyOpen(bool open)
        {
            if (open == IsOpen)
            {
                return;
            }

            IsOpen = open;
            if (open) Opened?.Invoke();
            else Closed?.Invoke();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Sliders.Clear();
            s_Choices.Clear();
            s_Presets.Clear();
            Changed = null;
            Opened = null;
            Closed = null;
            IsOpen = false;
        }
    }
}
