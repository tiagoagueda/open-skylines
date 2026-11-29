using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Notifications
{
    // Importance and NotificationArea live in NotificationKinds.cs (Unity-free).

    /// <summary>One entry of the timeline: news, an alert, an advisor's warning, a citizen's opinion.</summary>
    public readonly struct Notification
    {
        /// <summary>Increasing number, unique within a game.</summary>
        public readonly long Id;

        /// <summary>Calendar time it happened, in calendar milliseconds (see <see cref="Calendar.GameCalendar"/>).</summary>
        public readonly long CalendarMs;

        public readonly NotificationArea Area;
        public readonly Importance Importance;
        public readonly string Title;
        public readonly string Body;

        /// <summary>Where on the map it happened, so the timeline can move the camera there; NaN when nowhere in particular.</summary>
        public readonly float3 Location;

        /// <summary>Advisor that raised it (finance, transport...), empty for news. Lets the player mute one advisor.</summary>
        public readonly string Source;

        /// <summary>
        /// The title's English text with <c>{0}</c>... unfilled, when it was
        /// posted as a <see cref="Politics.LocalText"/>; empty otherwise. The
        /// same on every machine whatever the language, so plugins may decide
        /// from it (issue #513).
        /// </summary>
        public readonly string MessageId;

        /// <summary>The values for <see cref="MessageId"/>'s placeholders: strings, doubles and booleans only (never null).</summary>
        public readonly object[] MessageArgs;

        /// <summary>What it warns of, for the auto-pause rules (issue #709). Set only on a new post: not saved.</summary>
        public readonly AlertKind Alert;

        public Notification(long id, long calendarMs, NotificationArea area, Importance importance, string title, string body, float3 location, string source,
            string messageId = null, object[] messageArgs = null, AlertKind alert = AlertKind.None)
        {
            Alert = alert;
            Id = id;
            CalendarMs = calendarMs;
            Area = area;
            Importance = importance;
            Title = title ?? string.Empty;
            Body = body ?? string.Empty;
            Location = location;
            Source = source ?? string.Empty;
            MessageId = messageId ?? string.Empty;
            MessageArgs = messageArgs ?? Array.Empty<object>();
        }

        public bool HasLocation => !math.any(math.isnan(Location));
    }

    /// <summary>
    /// The single notification timeline: news, alerts, advisors and the
    /// citizen feed, newest last. Output only: nothing in the simulation reads
    /// it back, so posting from anywhere cannot change simulation results.
    /// Main thread only. Keeps the most recent <see cref="Capacity"/> entries.
    /// </summary>
    public static class NotificationFeed
    {
        public const int Capacity = 2000;

        static readonly List<Notification> s_Items = new List<Notification>();
        static long s_NextId = 1;

        /// <summary>Raised after a notification is added.</summary>
        public static event Action<Notification> Posted;

        /// <summary>Raised when the feed is emptied (a new game).</summary>
        public static event Action Cleared;

        public static IReadOnlyList<Notification> Items => s_Items;

        /// <summary>
        /// While true, <see cref="Post"/> still records but does not raise
        /// <see cref="Posted"/>: no toasts or sounds. Set while a before and
        /// after replay runs, whose news is not the player's city's.
        /// </summary>
        public static bool Silent { get; set; }

        /// <summary>The alerts snoozed on the timeline (issue #679), saved with it.</summary>
        public static NotificationSnoozes Snoozes { get; } = new NotificationSnoozes();

        /// <summary>Which alert a notice is (<see cref="NotificationGrouping.Key"/>).</summary>
        public static string KeyOf(in Notification n) => NotificationGrouping.Key(n.Area, n.Importance, n.Source, n.MessageId, n.Title);

        /// <summary>
        /// Whether a notice's alert was snoozed when it happened: it is still
        /// recorded, but makes no sound, counts as nothing unread and ends no run.
        /// </summary>
        public static bool IsSnoozed(in Notification n) => Snoozes.Count > 0 && Snoozes.IsSnoozed(KeyOf(n), n.CalendarMs);

        public static Notification Post(long calendarMs, NotificationArea area, Importance importance, string title,
            string body = null, float3? location = null, string source = null, AlertKind alert = AlertKind.None)
        {
            var n = new Notification(s_NextId++, calendarMs, area, importance, title, body,
                location ?? new float3(float.NaN), source, alert: alert);
            s_Items.Add(n);
            if (s_Items.Count > Capacity)
            {
                s_Items.RemoveRange(0, s_Items.Count - Capacity);
            }

            if (!Silent) Posted?.Invoke(n);
            return n;
        }

        /// <summary>
        /// Posts a notification whose title is English with values
        /// (<see cref="Politics.LocalText"/>): it is shown translated, as with
        /// <c>Post(..., Translations.T(english, args), ...)</c>, and keeps its
        /// English and values as a language-free message id
        /// (<see cref="Notification.MessageId"/>, issue #513). Prefer it
        /// for anything the simulation posts.
        /// </summary>
        public static Notification Post(long calendarMs, NotificationArea area, Importance importance, Politics.LocalText title,
            string body = null, float3? location = null, string source = null, AlertKind alert = AlertKind.None)
        {
            var n = new Notification(s_NextId++, calendarMs, area, importance, title.ToString(), body,
                location ?? new float3(float.NaN), source, title.English, NotificationMessage.PlainArgs(title.Args), alert);
            s_Items.Add(n);
            if (s_Items.Count > Capacity)
            {
                s_Items.RemoveRange(0, s_Items.Count - Capacity);
            }

            if (!Silent) Posted?.Invoke(n);
            return n;
        }

        /// <summary>Entries at or above <paramref name="minimum"/> in one of <paramref name="areas"/> (null for all), newest first.</summary>
        public static List<Notification> Filter(Importance minimum, ICollection<NotificationArea> areas = null, int max = int.MaxValue)
        {
            var result = new List<Notification>();
            for (int i = s_Items.Count - 1; i >= 0 && result.Count < max; i--)
            {
                Notification n = s_Items[i];
                if (n.Importance >= minimum && (areas == null || areas.Contains(n.Area)))
                {
                    result.Add(n);
                }
            }

            return result;
        }

        public static void Clear()
        {
            s_Items.Clear();
            s_NextId = 1;
            Snoozes.Clear();
            Cleared?.Invoke();
        }

        /// <summary>The id the next entry gets. Saved with the timeline so ids keep increasing after a load.</summary>
        public static long NextId => s_NextId;

        /// <summary>
        /// Replaces the timeline with a saved game's entries (oldest first) and
        /// id counter (<see cref="Saving.NotificationSaveSection"/>). Raises
        /// <see cref="Cleared"/>, not <see cref="Posted"/>: nothing new happened.
        /// The snoozes are forgotten: the save section reads its own after this.
        /// </summary>
        public static void Restore(IEnumerable<Notification> items, long nextId)
        {
            s_Items.Clear();
            Snoozes.Clear();
            long highest = 0;
            foreach (Notification n in items)
            {
                s_Items.Add(n);
                highest = Math.Max(highest, n.Id);
            }

            if (s_Items.Count > Capacity)
            {
                s_Items.RemoveRange(0, s_Items.Count - Capacity);
            }

            s_NextId = Math.Max(nextId, highest + 1);
            Cleared?.Invoke();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Items.Clear();
            s_NextId = 1;
            Snoozes.Clear();
            Posted = null;
            Cleared = null;
        }
    }
}
