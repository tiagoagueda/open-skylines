using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The notification timeline: news, alerts, advisors and the citizen feed
    /// in one list, newest first, filtered by importance and by area so it
    /// stays readable at real population scale. Entries with a place move the
    /// camera there when clicked.
    /// </summary>
    public sealed class Timeline
    {
        const int MaxShown = 200;

        readonly VisualElement m_List;
        readonly HashSet<NotificationArea> m_Areas = new HashSet<NotificationArea>();
        readonly Dictionary<NotificationArea, Button> m_AreaButtons = new Dictionary<NotificationArea, Button>();
        Importance m_Minimum;
        long m_LastSeenId;
        bool m_Dirty = true;

        public VisualElement Root { get; }
        public bool IsOpen { get; private set; }

        public event Action<bool> OpenChanged;
        public event Action<Notification> FocusRequested;

        /// <summary>Entries newer than the last time the timeline was open that pass the importance filter.</summary>
        public int Unread
        {
            get
            {
                int count = 0;
                IReadOnlyList<Notification> items = NotificationFeed.Items;
                for (int i = items.Count - 1; i >= 0 && items[i].Id > m_LastSeenId; i--)
                {
                    if (items[i].Importance >= m_Minimum) count++;
                }

                return IsOpen ? 0 : count;
            }
        }

        public Timeline()
        {
            m_Minimum = UserSettings.Current.TimelineMinimum;
            Root = Ui.Box("os-panel", "os-timeline", "os-col", "os-hidden");

            var header = Ui.Box("os-timeline-header");
            header.Add(Ui.Text("Notifications", "os-h2", "os-grow"));
            header.Add(Ui.IconButton(IconKind.Close, "Close", () => SetOpen(false), "os-quiet"));
            Root.Add(header);

            var importance = new DropdownField(new List<string>
            {
                SettingsPage.ImportanceName(Importance.Info),
                SettingsPage.ImportanceName(Importance.Notable),
                SettingsPage.ImportanceName(Importance.Warning),
                SettingsPage.ImportanceName(Importance.Critical),
            }, (int)m_Minimum);
            importance.RegisterValueChangedCallback(_ =>
            {
                m_Minimum = (Importance)importance.index;
                m_Dirty = true;
                Refresh();
            });
            Root.Add(importance);

            var filters = Ui.Box("os-timeline-filters");
            Button all = null;
            all = Ui.Button("All areas", () =>
            {
                m_Areas.Clear();
                UpdateAreaButtons(all);
            });
            filters.Add(all);
            foreach (NotificationArea area in Enum.GetValues(typeof(NotificationArea)))
            {
                NotificationArea a = area;
                Button b = Ui.Button(string.Empty, () =>
                {
                    if (!m_Areas.Remove(a)) m_Areas.Add(a);
                    UpdateAreaButtons(all);
                });
                b.text = SettingsPage.AreaName(area);
                m_AreaButtons[area] = b;
                filters.Add(b);
            }

            UpdateAreaButtons(all);
            Root.Add(filters);

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            m_List = scroll.contentContainer;
            Root.Add(scroll);

            NotificationFeed.Posted += OnPosted;
            NotificationFeed.Cleared += OnCleared;
            Root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                NotificationFeed.Posted -= OnPosted;
                NotificationFeed.Cleared -= OnCleared;
            });
        }

        void UpdateAreaButtons(Button all)
        {
            all.EnableInClassList("os-on", m_Areas.Count == 0);
            foreach (KeyValuePair<NotificationArea, Button> pair in m_AreaButtons)
            {
                pair.Value.EnableInClassList("os-on", m_Areas.Contains(pair.Key));
            }

            m_Dirty = true;
            Refresh();
        }

        void OnPosted(Notification n)
        {
            m_Dirty = true;
            if (IsOpen)
            {
                Refresh();
            }
        }

        void OnCleared()
        {
            m_LastSeenId = 0;
            m_Dirty = true;
            Refresh();
        }

        public void SetOpen(bool open)
        {
            IsOpen = open;
            Root.SetShown(open);
            if (open)
            {
                Refresh();
            }

            MarkSeen();
            OpenChanged?.Invoke(open);
        }

        void MarkSeen()
        {
            IReadOnlyList<Notification> items = NotificationFeed.Items;
            if (items.Count > 0)
            {
                m_LastSeenId = Math.Max(m_LastSeenId, items[items.Count - 1].Id);
            }
        }

        void Refresh()
        {
            if (!m_Dirty || !IsOpen)
            {
                return;
            }

            m_Dirty = false;
            m_List.Clear();
            List<Notification> shown = NotificationFeed.Filter(m_Minimum, m_Areas.Count == 0 ? null : m_Areas, MaxShown);
            if (shown.Count == 0)
            {
                m_List.Add(Ui.Box("os-empty").With(Ui.Text("Nothing to show with these filters.")));
            }

            foreach (Notification n in shown)
            {
                Notification note = n;
                var item = Ui.Box("os-note-item");
                item.AddToClassList(n.Importance switch
                {
                    Importance.Notable => "os-note-item--notable",
                    Importance.Warning => "os-note-item--warning",
                    Importance.Critical => "os-note-item--critical",
                    _ => "os-note-item--info",
                });
                var meta = Ui.Box("os-note-meta");
                meta.Add(Ui.Raw(GameDates.Short(n.CalendarMs)));
                meta.Add(Ui.Box("os-grow"));
                meta.Add(Ui.Raw(SettingsPage.AreaName(n.Area)));
                item.Add(meta);
                item.Add(Ui.Raw(n.Title, "os-note-title"));
                if (!string.IsNullOrEmpty(n.Body))
                {
                    item.Add(Ui.Raw(n.Body, "os-note-body"));
                }

                if (n.HasLocation)
                {
                    item.tooltip = Translations.T("Click to look");
                    item.RegisterCallback<ClickEvent>(_ => FocusRequested?.Invoke(note));
                }

                m_List.Add(item);
            }

            MarkSeen();
        }
    }
}
