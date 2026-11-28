using System;
using System.Collections.Generic;
using OpenSkylines.Core.Advisors;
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

            // Pictograms only: importance levels, then areas; names are tooltips.
            var header = Ui.Box("os-timeline-header");
            header.Add(new Icon(IconKind.Bell).Classes("os-lead-lg"));
            var levels = Ui.Box("os-row", "os-grow");
            var levelButtons = new List<(Importance, Button)>();
            foreach (Importance level in Enum.GetValues(typeof(Importance)))
            {
                Importance l = level;
                Button b = Ui.IconButton(ImportanceIcon(level), string.Empty, () =>
                {
                    m_Minimum = l;
                    foreach ((Importance i, Button button) in levelButtons) button.EnableInClassList("os-on", i >= m_Minimum);
                    m_Dirty = true;
                    Refresh();
                }, "os-importance-" + level.ToString().ToLowerInvariant());
                b.tooltip = SettingsPage.ImportanceName(level);
                b.EnableInClassList("os-on", level >= m_Minimum);
                levelButtons.Add((level, b));
                levels.Add(b);
            }

            header.Add(levels);
            header.Add(Ui.IconButton(IconKind.Close, "Close", () => SetOpen(false), "os-quiet"));
            Root.Add(header);

            var filters = Ui.Box("os-timeline-filters");
            Button all = null;
            all = Ui.IconButton(IconKind.Layers, "All areas", () =>
            {
                m_Areas.Clear();
                UpdateAreaButtons(all);
            });
            filters.Add(all);
            foreach (NotificationArea area in Enum.GetValues(typeof(NotificationArea)))
            {
                NotificationArea a = area;
                Button b = Ui.IconButton(AreaIcon(area), string.Empty, () =>
                {
                    if (!m_Areas.Remove(a)) m_Areas.Add(a);
                    UpdateAreaButtons(all);
                });
                b.tooltip = SettingsPage.AreaName(area);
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

        public static IconKind AreaIcon(NotificationArea area) => area switch
        {
            NotificationArea.Finance => IconKind.Finance,
            NotificationArea.Planning => IconKind.Zoning,
            NotificationArea.Transport => IconKind.Transport,
            NotificationArea.Utilities => IconKind.Utilities,
            NotificationArea.Services => IconKind.Health,
            NotificationArea.Politics => IconKind.Politics,
            NotificationArea.Environment => IconKind.Environment,
            NotificationArea.Citizens => IconKind.Residents,
            _ => IconKind.Info,
        };

        public static IconKind ImportanceIcon(Importance importance) => importance switch
        {
            Importance.Notable => IconKind.Notable,
            Importance.Warning => IconKind.Warning,
            Importance.Critical => IconKind.Critical,
            _ => IconKind.Info,
        };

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
            bool was = IsOpen;
            IsOpen = open;
            Root.SetShown(open);
            if (open)
            {
                // The Manage slot (#454): opening the feed closes the window that was there, and Esc closes it.
                HudLayout.Open(HudSlot.Manage, "notifications", () => SetOpen(false), shown => Root.SetShown(shown));
                Refresh();
            }
            else if (was)
            {
                HudLayout.Closed("notifications");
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
                meta.Add(new Icon(AreaIcon(n.Area)) { tooltip = SettingsPage.AreaName(n.Area) }.Classes("os-icon-sm", "os-lead"));
                meta.Add(Ui.Raw(GameDates.Short(n.CalendarMs)));
                if (AdvisorBoard.IsAdvisorSource(n.Source, out NotificationArea advisor) && !UserSettings.Current.IsAdvisorMuted(advisor))
                {
                    // Advice can be silenced where it is read; the settings page switches it back on.
                    Button mute = Ui.IconButton(IconKind.EyeOff, "Mute this advisor", () =>
                    {
                        UserSettings.Current.SetAdvisorMuted(advisor, true);
                        UserSettings.Current.Save();
                        m_Dirty = true;
                        Refresh();
                    }, "os-quiet");
                    mute.RegisterCallback<ClickEvent>(e => e.StopPropagation());
                    meta.Add(mute);
                }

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
