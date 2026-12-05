using System;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The news ticker above the toolbar (issue #668, docs/UI.md "News
    /// ticker"): one line of the notification feed at a time, under a local
    /// lead-in. A click goes to the place it is about, or opens the timeline;
    /// the eye mutes it (Settings brings it back), the bell only the area of
    /// the line on screen (#829). The rules are
    /// <see cref="TickerRules"/> and <see cref="NewsTicker{T}"/>.
    /// </summary>
    public sealed class NewsTickerStrip
    {
        readonly NewsTicker<Notification> m_Ticker = new NewsTicker<Notification>();
        readonly Button m_Line;
        readonly Label m_Lead;
        readonly Label m_Text;
        readonly Button m_MuteArea;
        bool m_Changed = true;

        public VisualElement Root { get; }

        /// <summary>A line with a place was clicked.</summary>
        public event Action<Notification> FocusRequested;

        /// <summary>A line without a place was clicked.</summary>
        public event Action TimelineRequested;

        public NewsTickerStrip()
        {
            Root = Ui.Box("os-panel", "os-ticker", "os-row", "os-hidden");
            m_Line = new Button(Clicked);
            m_Line.AddToClassList("os-ticker-line");
            m_Lead = Ui.Raw(string.Empty, "os-ticker-lead");
            m_Text = Ui.Raw(string.Empty, "os-ticker-text");
            m_Lead.pickingMode = PickingMode.Ignore;
            m_Text.pickingMode = PickingMode.Ignore;
            m_Line.Add(m_Lead);
            m_Line.Add(m_Text);
            Root.Add(m_Line);
            m_MuteArea = Ui.IconButton(IconKind.Bell, string.Empty, MuteArea, "os-quiet");
            Root.Add(m_MuteArea);
            Root.Add(Ui.IconButton(IconKind.EyeOff, "Mute the news ticker (Settings turns it back on)", () =>
            {
                UserSettings.Current.NewsTicker = false;
                UserSettings.Current.Save();
            }, "os-quiet"));

            NotificationFeed.Posted += OnPosted;
            NotificationFeed.Cleared += OnCleared;
            Root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                NotificationFeed.Posted -= OnPosted;
                NotificationFeed.Cleared -= OnCleared;
            });
        }

        // May be raised from inside a simulation tick: only noted here, shown in Update.
        void OnPosted(Notification n)
        {
            // An alert snoozed on the timeline (#679) is muted here too.
            if (UserSettings.Current.NewsTicker && TickerRules.Wants(n.Importance, n.Area, UserSettings.Current.TickerMutedAreas) && !NotificationFeed.IsSnoozed(n)
                && m_Ticker.Add(n, n.Importance))
            {
                m_Changed = true;
            }
        }

        void OnCleared()
        {
            m_Ticker.Clear();
            m_Changed = true;
        }

        public void Update(float seconds)
        {
            if (!UserSettings.Current.NewsTicker)
            {
                m_Ticker.Clear();
                Root.SetShown(false);
                return;
            }

            if (m_Ticker.Pass(seconds)) m_Changed = true;
            if (!m_Changed) return;
            m_Changed = false;
            Root.SetShown(m_Ticker.Showing);
            if (!m_Ticker.Showing) return;

            Notification n = m_Ticker.Current;
            string city = GameSetup.Current.CityNameOr(MapSession.Name) ?? Translations.T("City");
            m_Lead.text = TickerRules.Lead(n.Area, n.Id, city, DistrictOf(n));
            m_Text.text = n.Title;
            string go = n.HasLocation ? Translations.T("Click to look") : Translations.T("Click for the timeline");
            m_Line.tooltip = string.IsNullOrEmpty(n.Body) ? go : n.Body + "\n" + go;
            m_MuteArea.tooltip = Translations.T("No more news about {0} on the ticker (Settings turns it back on)", SettingsPage.AreaName(n.Area));
        }

        /// <summary>Mutes the area of the line on screen on the ticker only, and drops its lines waiting.</summary>
        void MuteArea()
        {
            if (!m_Ticker.Showing) return;
            NotificationArea area = m_Ticker.Current.Area;
            UserSettings.Current.SetTickerMuted(area, true);
            UserSettings.Current.Save();
            m_Ticker.Drop(n => n.Area == area);
            m_Changed = true;
        }

        static string DistrictOf(in Notification n)
        {
            TerrainMap map = MapSession.Current;
            if (map == null || !n.HasLocation) return null;
            return map.Districts.Find(DistrictLayer.At(map, n.Location.xz))?.Name;
        }

        void Clicked()
        {
            if (!m_Ticker.Showing) return;
            if (m_Ticker.Current.HasLocation) FocusRequested?.Invoke(m_Ticker.Current);
            else TimelineRequested?.Invoke();
        }
    }
}
