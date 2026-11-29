using OpenSkylines.Core.Notifications;
using OpenSkylines.Presentation.Audio;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Sounds of the interface, for every UI document at once: listening on the
    /// root of each document (<see cref="Ui.CreateDocument"/>) means screens get
    /// them without doing anything. The sounds are ordinary catalog sounds, so
    /// packages can replace them:
    ///
    /// <list type="bullet">
    /// <item><c>ui.hover</c>: the pointer enters a button.</item>
    /// <item><c>ui.click</c>: a button is pressed.</item>
    /// <item><c>ui.toggle.on</c>, <c>ui.toggle.off</c>: a check box.</item>
    /// <item><c>ui.slider</c>: a slider moves (a soft tick, not on every step).</item>
    /// <item><c>ui.select</c>: a choice in a drop-down.</item>
    /// <item><c>ui.open</c>, <c>ui.close</c>: a menu opens or closes.</item>
    /// <item><c>ui.notify.info</c>, <c>.notable</c>, <c>.warning</c>, <c>.critical</c>: a notification arrives.</item>
    /// <item><c>ui.error</c>: something cannot be done.</item>
    /// <item><c>ui.achievement</c>: an achievement is earned.</item>
    /// </list>
    /// </summary>
    public static class UiSounds
    {
        /// <summary>Class that keeps an element silent (and its children), for controls with their own sounds.</summary>
        public const string SilentClass = "os-silent";

        const float SliderGap = 0.07f;
        static float s_LastSlider;

        /// <summary>Plays a UI sound by its id (see the list above).</summary>
        public static void Play(string id, float volume = 1f) => GameSounds.Play(id, volume);

        /// <summary>Adds the interface sounds to a document's root.</summary>
        public static void Attach(VisualElement root)
        {
            root.RegisterCallback<PointerEnterEvent>(e =>
            {
                if (e.target is VisualElement element && IsClickable(element) && element.enabledInHierarchy && !IsSilent(element))
                {
                    Play("ui.hover");
                }
            }, TrickleDown.TrickleDown);

            root.RegisterCallback<ClickEvent>(e =>
            {
                VisualElement clickable = Clickable(e.target as VisualElement);
                if (clickable != null && clickable.enabledInHierarchy && !IsSilent(clickable) && !(clickable is Toggle))
                {
                    Play("ui.click");
                }
            }, TrickleDown.TrickleDown);

            root.RegisterCallback<ChangeEvent<bool>>(e =>
            {
                if (!IsSilent(e.target as VisualElement)) Play(e.newValue ? "ui.toggle.on" : "ui.toggle.off");
            }, TrickleDown.TrickleDown);

            root.RegisterCallback<ChangeEvent<float>>(e =>
            {
                if (e.target is Slider && !IsSilent(e.target as VisualElement) && Time.unscaledTime - s_LastSlider > SliderGap)
                {
                    s_LastSlider = Time.unscaledTime;
                    Play("ui.slider", 0.4f + 0.6f * Mathf.InverseLerp(((Slider)e.target).lowValue, ((Slider)e.target).highValue, e.newValue));
                }
            }, TrickleDown.TrickleDown);

            root.RegisterCallback<ChangeEvent<string>>(e =>
            {
                if (e.target is DropdownField && !IsSilent(e.target as VisualElement)) Play("ui.select");
            }, TrickleDown.TrickleDown);
        }

        static bool IsClickable(VisualElement element) =>
            element is Button || element is Toggle || element.ClassListContains("os-list-item") || element.ClassListContains("os-tab");

        static VisualElement Clickable(VisualElement element)
        {
            for (VisualElement e = element; e != null; e = e.parent)
            {
                if (IsClickable(e)) return e;
            }

            return null;
        }

        static bool IsSilent(VisualElement element)
        {
            for (VisualElement e = element; e != null; e = e.parent)
            {
                if (e.ClassListContains(SilentClass)) return true;
            }

            return false;
        }

        // ------------------------------------------------------------------ notifications

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void ListenToNotifications()
        {
            NotificationFeed.Posted -= OnPosted;
            NotificationFeed.Posted += OnPosted;
        }

        static void OnPosted(Notification n)
        {
            // Only what the player asked to see on the timeline makes a sound.
            if (n.Importance < UserSettings.Current.TimelineMinimum || UserSettings.Current.IsAdvisorMuted(n.Area) || NotificationFeed.IsSnoozed(n))
            {
                return;
            }

            // An achievement earned is celebrated with its own sound (CelebrationHud).
            if (n.MessageId == "Achievement unlocked: {0}")
            {
                return;
            }

            Play("ui.notify." + n.Importance.ToString().ToLowerInvariant());
        }
    }
}
