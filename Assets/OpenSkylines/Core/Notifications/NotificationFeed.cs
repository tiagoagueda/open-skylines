using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Notifications
{
    /// <summary>How much a notification matters. The timeline filters by a minimum importance.</summary>
    public enum Importance : byte
    {
        /// <summary>Background news and the citizen feed.</summary>
        Info,

        /// <summary>Worth a look: a milestone, a new month's figures.</summary>
        Notable,

        /// <summary>A problem is building up: an advisor's warning.</summary>
        Warning,

        /// <summary>Act now: a disaster, bankruptcy, an election lost.</summary>
        Critical,
    }

    /// <summary>The part of the city a notification is about, for filtering and for advisors.</summary>
    public enum NotificationArea : byte
    {
        General,
        Finance,
        Planning,
        Transport,
        Utilities,
        Services,
        Politics,
        Environment,
        Citizens,
    }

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

        public Notification(long id, long calendarMs, NotificationArea area, Importance importance, string title, string body, float3 location, string source)
        {
            Id = id;
            CalendarMs = calendarMs;
            Area = area;
            Importance = importance;
            Title = title ?? string.Empty;
            Body = body ?? string.Empty;
            Location = location;
            Source = source ?? string.Empty;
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

        public static Notification Post(long calendarMs, NotificationArea area, Importance importance, string title,
            string body = null, float3? location = null, string source = null)
        {
            var n = new Notification(s_NextId++, calendarMs, area, importance, title, body,
                location ?? new float3(float.NaN), source);
            s_Items.Add(n);
            if (s_Items.Count > Capacity)
            {
                s_Items.RemoveRange(0, s_Items.Count - Capacity);
            }

            Posted?.Invoke(n);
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
            Cleared?.Invoke();
        }

        /// <summary>The id the next entry gets. Saved with the timeline so ids keep increasing after a load.</summary>
        public static long NextId => s_NextId;

        /// <summary>
        /// Replaces the timeline with a saved game's entries (oldest first) and
        /// id counter (<see cref="Saving.NotificationSaveSection"/>). Raises
        /// <see cref="Cleared"/>, not <see cref="Posted"/>: nothing new happened.
        /// </summary>
        public static void Restore(IEnumerable<Notification> items, long nextId)
        {
            s_Items.Clear();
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
            Posted = null;
            Cleared = null;
        }
    }
}
