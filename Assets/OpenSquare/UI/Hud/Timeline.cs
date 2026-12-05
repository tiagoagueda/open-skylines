using System;
using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core.Advisors;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Disasters;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.People;
using OpenSquare.Core.Politics;
using OpenSquare.Simulation.Disasters;
using OpenSquare.Simulation.People;
using Unity.Entities;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The notification timeline: news, alerts, advisors and the citizen feed
    /// in one list, newest first, filtered by importance and by area so it
    /// stays readable at real population scale. Notices that say the same
    /// thing are one alert with their count (<see cref="NotificationGrouping"/>),
    /// which can be snoozed for a month (issue #679). Entries with a place
    /// move the camera there when clicked; a warning's offers to evacuate its
    /// zone, or to lift the order there (issue #615).
    /// </summary>
    public sealed class Timeline
    {
        const int MaxShown = 200;

        /// <summary>The most entries of one alert listed when it is opened out.</summary>
        const int MaxMembers = 30;

        readonly HashSet<string> m_Expanded = new HashSet<string>();
        bool m_ShowSnoozed;
        (long day, int orders) m_Rendered;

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

        /// <summary>The city's calendar time now, for the snoozes; null (no clock) takes the newest entry's.</summary>
        public Func<long?> Now;

        /// <summary>Alerts with an entry newer than the last time the timeline was open that passes the importance filter; snoozed ones not counted.</summary>
        public int Unread
        {
            get
            {
                if (IsOpen) return 0;
                var alerts = new HashSet<string>();
                IReadOnlyList<Notification> items = NotificationFeed.Items;
                long now = NowMs();
                for (int i = items.Count - 1; i >= 0 && items[i].Id > m_LastSeenId; i--)
                {
                    if (items[i].Importance < m_Minimum) continue;
                    string key = NotificationFeed.KeyOf(items[i]);
                    if (!NotificationFeed.Snoozes.IsSnoozed(key, now)) alerts.Add(key);
                }

                return alerts.Count;
            }
        }

        long NowMs()
        {
            IReadOnlyList<Notification> items = NotificationFeed.Items;
            return Now?.Invoke() ?? (items.Count > 0 ? items[items.Count - 1].CalendarMs : 0);
        }

        static EvacuationLedger Evacuations() => EvacuationSystem.Of(World.DefaultGameObjectInjectionWorld);

        // A snooze runs out by the day, and an evacuation order changes a step after its button: either shows without a new notice.
        void Watch()
        {
            if (!IsOpen || (NowMs() / GameCalendar.MsPerDay, Evacuations()?.Version ?? 0) == m_Rendered) return;
            m_Dirty = true;
            Refresh();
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
            Root.schedule.Execute(Watch).Every(500);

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
            long now = NowMs();
            m_Rendered = (now / GameCalendar.MsPerDay, Evacuations()?.Version ?? 0);
            m_List.Clear();
            List<NotificationGroup<Notification>> groups = NotificationGrouping.Group(
                NotificationFeed.Filter(m_Minimum, m_Areas.Count == 0 ? null : m_Areas),
                n => NotificationFeed.KeyOf(n), n => n.CalendarMs);
            var snoozed = new List<NotificationGroup<Notification>>();
            var offered = new HashSet<string>();
            int shown = 0;
            foreach (NotificationGroup<Notification> group in groups)
            {
                if (NotificationFeed.Snoozes.IsSnoozed(group.Key, now))
                {
                    snoozed.Add(group);
                }
                else if (shown < MaxShown)
                {
                    shown++;
                    m_List.Add(Item(group, false, offered));
                }
            }

            if (shown == 0)
            {
                m_List.Add(Ui.Box("os-empty").With(Ui.Text("Nothing to show with these filters.")));
            }

            if (snoozed.Count > 0)
            {
                var alerts = new HashSet<string>();
                foreach (NotificationGroup<Notification> group in snoozed) alerts.Add(group.Key);
                var toggle = new Button(() =>
                {
                    m_ShowSnoozed = !m_ShowSnoozed;
                    Redraw();
                })
                {
                    text = m_ShowSnoozed
                        ? Translations.T("Hide the snoozed alerts")
                        : Translations.N(alerts.Count, "{0} snoozed alert: show", "{0} snoozed alerts: show"),
                };
                m_List.Add(toggle);
                if (m_ShowSnoozed)
                {
                    foreach (NotificationGroup<Notification> group in snoozed) m_List.Add(Item(group, true, offered));
                }
            }

            MarkSeen();
        }

        void Redraw()
        {
            m_Dirty = true;
            Refresh();
        }

        /// <summary>One alert: its newest notice, how many say the same, snooze, and the older ones when opened out.</summary>
        VisualElement Item(NotificationGroup<Notification> group, bool snoozed, HashSet<string> offered)
        {
            Notification n = group.Head;
            string key = group.Key;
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
            meta.Add(Ui.Raw(GameDates.Short(n.CalendarMs), "os-grow"));
            if (group.Count > 1)
            {
                Label count = Ui.Raw("×" + group.Count, "os-note-count");
                count.tooltip = Translations.T("{0} notices like this", group.Count);
                meta.Add(count);
                bool open = m_Expanded.Contains(key);
                meta.Add(MetaButton(open ? IconKind.Minus : IconKind.Plus, open ? Translations.Mark("Show only the newest") : Translations.Mark("Show them all"), () =>
                {
                    if (!m_Expanded.Remove(key)) m_Expanded.Add(key);
                    Redraw();
                }));
            }

            if (snoozed)
            {
                meta.Add(MetaButton(IconKind.Bell, "Stop snoozing this alert", () =>
                {
                    NotificationFeed.Snoozes.Wake(key);
                    Redraw();
                }));
            }
            else
            {
                meta.Add(MetaButton(IconKind.Clock, "Snooze this alert for a month", () =>
                {
                    NotificationFeed.Snoozes.Snooze(key, NowMs());
                    Redraw();
                }));
            }

            if (AdvisorBoard.IsAdvisorSource(n.Source, out NotificationArea advisor) && !UserSettings.Current.IsAdvisorMuted(advisor))
            {
                // Advice can be silenced where it is read; the settings page switches it back on.
                meta.Add(MetaButton(IconKind.EyeOff, "Mute this advisor", () =>
                {
                    UserSettings.Current.SetAdvisorMuted(advisor, true);
                    UserSettings.Current.Save();
                    Redraw();
                }));
            }

            item.Add(meta);
            Words(item, n, offered);
            if (group.Count > 1 && m_Expanded.Contains(key))
            {
                for (int i = 1; i < group.Count && i < MaxMembers; i++)
                {
                    var member = Ui.Box("os-note-member");
                    member.Add(Ui.Raw(GameDates.Short(group.Items[i].CalendarMs), "os-note-meta"));
                    Words(member, group.Items[i], offered);
                    item.Add(member);
                }
            }

            return item;
        }

        static Button MetaButton(IconKind icon, [Localised] string englishTooltip, Action clicked)
        {
            Button button = Ui.IconButton(icon, englishTooltip, clicked, "os-quiet");
            button.RegisterCallback<ClickEvent>(e => e.StopPropagation()); // not a click on the notice
            return button;
        }

        // A notice's title, body and evacuation action; a click moves the camera to it.
        void Words(VisualElement into, Notification n, HashSet<string> offered)
        {
            into.Add(Ui.Raw(n.Title, "os-note-title"));
            // Where it happened, as an address, when it is by a named street (issue #627).
            string address = n.HasLocation ? Addresses.Near(n.Location) : null;
            if (address != null) into.Add(Ui.Raw(address, "os-note-body"));
            if (!string.IsNullOrEmpty(n.Body))
            {
                into.Add(Ui.Raw(n.Body, "os-note-body"));
            }

            AddEvacuationActions(into, n, offered);
            AddObjectAction(into, n, offered);
            if (n.HasLocation)
            {
                into.tooltip = Translations.T("Click to look");
                into.RegisterCallback<ClickEvent>(e =>
                {
                    e.StopPropagation(); // an opened-out entry is inside its alert's, which looks elsewhere
                    FocusRequested?.Invoke(n);
                });
            }
        }

        // "Object to it" on the notice that announced a project of the state's, while it can still be objected to (issue #608).
        static void AddObjectAction(VisualElement into, in Notification n, HashSet<string> offered)
        {
            if (n.Area != NotificationArea.Politics) return;
            PoliticsWorld politics = PoliticsSession.Current;
            LobbyRequest project = politics?.AnnouncedByNotice(n.Title);
            if (project == null || !offered.Add("s" + project.Id)) return;
            if (project.Objected)
            {
                into.Add(Ui.Raw(Translations.T(PoliticsWorld.LobbyStatus(project)), "os-note-body"));
                return;
            }

            int id = project.Id;
            Button button = null;
            button = Ui.Button("Object to it", () =>
            {
                SentCommands.Send(new ObjectToStateProjectCommand(id));
                button.SetEnabled(false);
            });
            button.RegisterCallback<ClickEvent>(e => e.StopPropagation()); // not a click on the notice
            button.SetEnabled(politics.PlayerIsMayor);
            if (!politics.PlayerIsMayor) button.tooltip = Translations.T("Only the mayor's office lobbies the state.");
            into.Add(button);
        }

        // The "Evacuate" action of a warning's notice (issue #615), or Lift once its zone is ordered; on the newest notice about each only.
        static void AddEvacuationActions(VisualElement into, in Notification n, HashSet<string> offered)
        {
            if (n.Importance < Importance.Warning || !n.HasLocation) return;
            NoticeEvacuation action = EvacuationNotices.For(WarningSession.Centre.Active, Evacuations(), n.Location.x, n.Location.z);
            if (action.Kind == NoticeEvacuationKind.None) return;
            string about = action.Warning != null ? "w" + action.Warning.Id : "z" + action.Zone.Id;
            if (!offered.Add(about)) return;

            var actions = Ui.Box("os-row", "os-wrap-items");
            void EvacuationButton([Localised] string english, ISimCommand command)
            {
                Button button = null;
                button = Ui.Button(english, () =>
                {
                    CommandQueue.Enqueue(command);
                    button.SetEnabled(false); // once; the order shows at the next step
                }, "os-frame-action");
                button.SetEnabled(GovernanceSession.LocalMay(Permissions.ServicesLevel));
                button.RegisterCallback<ClickEvent>(e => e.StopPropagation());
                actions.Add(button);
            }

            // A storm surge has its own evacuation: everyone living below the forecast peak (#345).
            bool coast = action.Warning != null && action.Warning.Kind == HazardKinds.CoastalFlood;
            if (coast && CoastalFloodSession.Find((int)action.Warning.DisasterId)?.Data is CoastalSurge surge && !surge.Evacuated)
            {
                EvacuationButton("Evacuate the low coast", new EvacuateCoastCommand((int)action.Warning.DisasterId));
            }

            if (action.Kind == NoticeEvacuationKind.Lift) EvacuationButton("Lift the evacuation", new LiftEvacuationCommand(action.Zone.Id));
            else if (!coast) EvacuationButton("Evacuate", new EvacuateWarningCommand(action.Warning.Id));

            if (actions.childCount > 0) into.Add(actions);
        }
    }
}
