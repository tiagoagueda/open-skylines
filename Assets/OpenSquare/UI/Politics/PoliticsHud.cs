using System.Collections.Generic;
using System.Linq;
using OpenSquare.Commands;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Setup;
using OpenSquare.Presentation.Cameras;
using OpenSquare.Presentation.Tools;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSquare.UI
{
    /// <summary>
    /// The politics panel: the assembly and the mayor, the parties, public
    /// opinion, proposals on their way to a decision, and the campaign.
    /// Pictograms first, names in tooltips. It reads
    /// <see cref="PoliticsSession.Current"/> and acts only through commands.
    /// Opens from the toolbar or with P.
    /// </summary>
    public sealed partial class PoliticsHud : MonoBehaviour
    {
        enum Tab
        {
            Assembly,
            Parties,
            Opinion,
            Proposals,
            Campaign,
            State,
        }

        VisualElement m_Root;
        VisualElement m_Body;
        readonly Dictionary<Tab, Button> m_TabButtons = new Dictionary<Tab, Button>();
        Tab m_Tab = Tab.Assembly;
        bool m_Open;
        float m_RefreshAt = -1f;
        long m_ShownState = long.MinValue;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            InstallInActiveScene();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => InstallInActiveScene();

        static void InstallInActiveScene()
        {
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<PoliticsHud>() != null)
            {
                return;
            }

            new GameObject("Politics UI").AddComponent<PoliticsHud>();
        }

        void Start()
        {
            m_Root = Ui.Box("os-panel", "os-politics", "os-col", "os-hidden");
            var header = Ui.Box("os-row", "os-politics-header");
            header.Add(new Icon(IconKind.Politics).Classes("os-lead-lg"));
            var tabs = Ui.Box("os-row", "os-grow");
            AddTab(tabs, Tab.Assembly, IconKind.Seat, "Assembly");
            AddTab(tabs, Tab.Parties, IconKind.Party, "Parties");
            AddTab(tabs, Tab.Opinion, IconKind.Opinion, "Public opinion");
            AddTab(tabs, Tab.Proposals, IconKind.Proposal, "Proposals");
            AddTab(tabs, Tab.Campaign, IconKind.Megaphone, "Campaign and promises");
            AddTab(tabs, Tab.State, IconKind.Globe, "The state: its budget and our requests");
            header.Add(tabs);
            header.Add(Ui.IconButton(IconKind.Close, "Close (P)", () => SetOpen(false)));
            m_Root.Add(header);
            m_Body = new ScrollView(ScrollViewMode.Vertical);
            m_Body.AddToClassList("os-grow");
            m_Root.Add(m_Body);

            Register();
        }

        void Register()
        {
            HudRegistry.Register(new HudPanel { Id = "politics", Root = m_Root });
            HudRegistry.Register(new HudTool
            {
                Id = "politics.panel", Group = "Politics", Order = 60, Name = "Politics", Icon = IconKind.Politics, Key = "P",
                IsActive = () => m_Open,
                Toggle = () => SetOpen(!m_Open),
                Hint = () => null,
            });
        }

        void AddTab(VisualElement row, Tab tab, IconKind icon, [Localised] string name)
        {
            Button b = Ui.IconButton(icon, name, () =>
            {
                m_Tab = tab;
                Refresh();
            });
            m_TabButtons[tab] = b;
            row.Add(b);
        }

        void SetOpen(bool open)
        {
            m_Open = open;
            m_Root.SetShown(open);
            if (open)
            {
                Refresh();
            }
        }

        void Update()
        {
            // The HUD clears the registry when a city closes and a new one opens with this object gone;
            // register again if something cleared it while this city runs.
            if (!HudRegistry.Panels.Any(p => p.Id == "politics"))
            {
                Register();
            }

            Keyboard k = Keyboard.current;
            if (k != null && !ToolCoordinator.TextInputActive && k.pKey.wasPressedThisFrame)
            {
                SetOpen(!m_Open);
            }

            // Rebuild only when politics changed (a new day, news, proposals) or after the player acted,
            // so hovering and clicking are not interrupted.
            if (m_Open && (State() != m_ShownState || (m_RefreshAt >= 0f && Time.unscaledTime >= m_RefreshAt)))
            {
                Refresh();
            }
        }

        // ---------- Content ----------

        static long State()
        {
            using System.IDisposable local = GovernanceSession.EnterMunicipality(GovernanceSession.LocalMunicipality);   // a neighbour's player: its own politics (issue #442)
            PoliticsWorld w = PoliticsSession.Current;
            return w == null ? -1 : (w.Day * 1_000 + w.News.Items.Count) * 1_000 + w.Proposals.Count + w.Promises.Count * 7 + LobbyState(w);
        }

        /// <summary>Sends a player action and shows its effect once applied (commands apply on the next tick).</summary>
        void Act(OpenSquare.Commands.ISimCommand command)
        {
            CommandQueue.Enqueue(command);
            m_RefreshAt = Time.unscaledTime + 0.25f;
        }

        void Refresh()
        {
            using System.IDisposable local = GovernanceSession.EnterMunicipality(GovernanceSession.LocalMunicipality);   // a neighbour's player: its own politics (issue #442)
            m_RefreshAt = -1f;
            m_ShownState = State();
            foreach (KeyValuePair<Tab, Button> t in m_TabButtons)
            {
                t.Value.SetSelected(t.Key == m_Tab);
            }

            // Keep the scroll position across refreshes.
            var scroll = (ScrollView)m_Body;
            Vector2 offset = scroll.scrollOffset;
            scroll.Clear();
            PoliticsWorld w = PoliticsSession.Current;
            if (w == null || !w.Started)
            {
                scroll.Add(Ui.Text("Politics starts with the game's first day.", "os-dim"));
                return;
            }

            switch (m_Tab)
            {
                case Tab.Assembly: Assembly(scroll, w); break;
                case Tab.Parties: Parties(scroll, w); break;
                case Tab.Opinion: Opinion(scroll, w); break;
                case Tab.Proposals: Proposals(scroll, w); break;
                case Tab.State: StateTab(scroll, w); break;
                default: Campaign(scroll, w); break;
            }

            scroll.schedule.Execute(() => scroll.scrollOffset = offset);
        }

        static string Percent(long bp) => DisplayUnits.Number(bp / 100.0, "0") + " %";

        static VisualElement Chip(Party p)
        {
            var chip = Ui.Box("os-party-chip", "os-party-" + p.Colour.ToString().ToLowerInvariant());
            chip.tooltip = p.Name;
            return chip;
        }

        static VisualElement Stat(IconKind icon, string value, [Localised] string tooltip)
        {
            var box = Ui.Box("os-stat");
            box.Add(new Icon(icon));
            box.Add(Ui.Raw(value, "os-stat-value"));
            Ui.LocaliseTooltip(box, tooltip);
            return box;
        }

        static VisualElement Bar(long valueBp, string colourClass, string tooltip)
        {
            var track = Ui.Box("os-politics-bar");
            var fill = Ui.Box("os-politics-bar-fill", colourClass);
            fill.style.width = Length.Percent(Mathf.Clamp(valueBp / 100f, 0f, 100f));
            track.Add(fill);
            track.tooltip = tooltip;
            return track;
        }

        static string Date(long day) => GameDates.Day(day * GameCalendar.MsPerDay);

        void Assembly(VisualElement into, PoliticsWorld w)
        {
            Party mayor = w.MayorParty;
            var top = Ui.Box("os-row");
            var mayorBox = Ui.Box("os-row", "os-grow");
            mayorBox.Add(new Icon(IconKind.Mayor).Classes("os-lead"));
            mayorBox.Add(Chip(mayor));
            mayorBox.Add(Ui.Raw(mayor.ShortName, "os-politics-name"));
            Ui.LocaliseTooltip(mayorBox, w.PlayerIsMayor ? "You are the mayor" : "The mayor (you lead the opposition)");
            top.Add(mayorBox);
            top.Add(Stat(IconKind.Opinion, Percent(w.ApprovalBp), "Residents who approve of the mayor"));
            into.Add(top);

            foreach (BodyView body in w.Rules.Bodies)
            {
                IReadOnlyList<int> seats = w.SeatsIn(body.Id);
                int total = seats.Sum();
                int coalition = 0;
                foreach (int id in w.Coalition) coalition += id < seats.Count ? seats[id] : 0;
                var title = Ui.Box("os-row");
                title.Add(Ui.Raw(body.Name, "os-h3", "os-grow"));
                bool majority = coalition * 2 > total;
                var count = Stat(IconKind.Handshake, coalition + " / " + total, "Seats of the governing parties");
                count.AddToClassList(majority ? "os-politics-good" : "os-politics-bad");
                title.Add(count);
                into.Add(title);
                into.Add(Hemicycle(w, seats));
            }

            var next = Ui.Box("os-row");
            next.Add(new Icon(IconKind.Vote).Classes("os-lead"));
            next.Add(Ui.Raw(Date(w.NextElectionDay)));
            Ui.LocaliseTooltip(next, "Next local election");
            into.Add(next);

            if (!w.PlayerIsMayor)
            {
                var motion = Ui.Box("os-row");
                motion.Add(Ui.IconButton(IconKind.Gavel, "Table a motion of no confidence in the mayor", () => Act(new NoConfidenceCommand())));
                into.Add(motion);
            }

            NewsList(into, w, 6);
        }

        /// <summary>The seats as dots in a half circle, party by party; governing parties full, the opposition faded.</summary>
        static VisualElement Hemicycle(PoliticsWorld w, IReadOnlyList<int> seats)
        {
            const float width = 320f, height = 150f;
            var box = Ui.Box("os-hemicycle");
            box.style.width = width;
            box.style.height = height;
            int total = Mathf.Max(1, seats.Sum());
            int rows = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(total / 3f)), 1, 8);
            float dot = Mathf.Clamp(120f / (rows * 1.6f), 6f, 16f);

            // Places on the arcs, outer rows holding more, filled left to right by angle.
            var places = new List<(float angle, float radius)>();
            float sumRadius = 0f;
            for (int r = 0; r < rows; r++) sumRadius += 60f + r * (80f / rows);
            int given = 0;
            for (int r = 0; r < rows; r++)
            {
                float radius = 60f + r * (80f / rows);
                int n = r == rows - 1 ? total - given : Mathf.RoundToInt(total * radius / sumRadius);
                given += n;
                for (int i = 0; i < n; i++)
                {
                    float a = n == 1 ? Mathf.PI / 2 : Mathf.PI * i / (n - 1);
                    places.Add((a, radius));
                }
            }

            places.Sort((a, b) => b.angle.CompareTo(a.angle));
            int seat = 0;
            foreach (Party p in w.Parties)
            {
                int s = p.Id < seats.Count ? seats[p.Id] : 0;
                for (int i = 0; i < s && seat < places.Count; i++, seat++)
                {
                    (float angle, float radius) = places[seat];
                    var d = Ui.Box("os-seat", "os-party-" + p.Colour.ToString().ToLowerInvariant());
                    if (!w.InCoalition(p.Id)) d.AddToClassList("os-seat-opposition");
                    d.style.width = dot;
                    d.style.height = dot;
                    d.style.left = width / 2 + Mathf.Cos(angle) * radius - dot / 2;
                    d.style.top = height - 6 - Mathf.Sin(angle) * radius - dot / 2;
                    d.tooltip = p.Name;
                    box.Add(d);
                }
            }

            return box;
        }

        static readonly (Axis axis, IconKind icon, string english)[] s_Axes =
        {
            (Axis.Economy, IconKind.Finance, Translations.Mark("Economy: public services (left) or low taxes (right)")),
            (Axis.Environment, IconKind.Environment, Translations.Mark("Environment: development (left) or nature (right)")),
            (Axis.Growth, IconKind.Building, Translations.Mark("Growth: keep the town as it is (left) or build (right)")),
            (Axis.Social, IconKind.Residents, Translations.Mark("Society: traditional (left) or progressive (right)")),
        };

        void Parties(VisualElement into, PoliticsWorld w)
        {
            IReadOnlyList<int> seats = w.SeatsIn(w.Rules.MayorFrom);
            foreach (Party p in w.Parties.OrderByDescending(x => w.PollBp(x.Id)).ThenBy(x => x.Id))
            {
                var card = Ui.Box("os-politics-card", "os-col");
                var row = Ui.Box("os-row");
                row.Add(Chip(p));
                Label name = Ui.Raw(p.ShortName, "os-politics-name");
                name.tooltip = p.Name;
                row.Add(name);
                if (p.IsPlayer) row.Add(new Icon(IconKind.Check) { tooltip = Translations.T("Your party") });
                if (p.Id == w.MayorPartyId) row.Add(new Icon(IconKind.Mayor) { tooltip = Translations.T("The mayor's party") });
                else if (w.InCoalition(p.Id)) row.Add(new Icon(IconKind.Handshake) { tooltip = Translations.T("In government") });
                row.Add(Ui.Box("os-grow"));
                row.Add(Stat(IconKind.Seat, (p.Id < seats.Count ? seats[p.Id] : 0).ToString(), "Seats"));
                row.Add(Stat(IconKind.Vote, Percent(w.PollBp(p.Id)), "Polls"));
                row.Add(Stat(IconKind.Trust, Percent(p.TrustBp), "Trust"));
                if (p.IsPlayer)
                {
                    row.Add(Stat(IconKind.Money, DisplayUnits.Money(p.FundsCents / 100.0), "Party funds"));
                }
                else if (w.PlayerIsMayor && !w.InCoalition(p.Id))
                {
                    int id = p.Id;
                    row.Add(Ui.IconButton(IconKind.Handshake, "Ask them to govern with you", () => Act(new ProposeCoalitionCommand(id))));
                }
                else if (w.PlayerIsMayor && w.InCoalition(p.Id))
                {
                    int id = p.Id;
                    row.Add(Ui.IconButton(IconKind.Close, "End the coalition", () => Act(new EndCoalitionCommand(id))));
                }

                card.Add(row);
                var axes = Ui.Box("os-row");
                foreach ((Axis axis, IconKind icon, string english) in s_Axes)
                {
                    var a = Ui.Box("os-row", "os-grow");
                    a.Add(new Icon(icon).Classes("os-icon-sm", "os-lead-sm"));
                    a.Add(AxisScale(p.Ideology[axis], Translations.T(english)));
                    axes.Add(a);
                }

                card.Add(axes);
                if (p.Goals.Count > 0)
                {
                    card.Add(Ui.Raw(string.Join(" · ", p.Goals.Select(g => g.Describe())), "os-tiny", "os-dim"));
                }

                into.Add(card);
            }
        }

        /// <summary>A small scale from -100 to 100 with a marker where the party stands.</summary>
        static VisualElement AxisScale(int value, string tooltip)
        {
            var track = Ui.Box("os-axis");
            var mark = Ui.Box("os-axis-mark");
            mark.style.left = Length.Percent((value + 100) / 2f);
            track.Add(mark);
            track.tooltip = tooltip;
            return track;
        }

        static readonly (Topic topic, IconKind icon)[] s_Topics =
        {
            (Topic.Commute, IconKind.Traffic), (Topic.Housing, IconKind.Home), (Topic.Services, IconKind.Health), (Topic.Pollution, IconKind.Pollution),
            (Topic.Noise, IconKind.Sound), (Topic.Safety, IconKind.Trust), (Topic.Jobs, IconKind.Jobs), (Topic.Taxes, IconKind.Money),
        };

        void Opinion(VisualElement into, PoliticsWorld w)
        {
            var top = Ui.Box("os-row");
            top.Add(Stat(IconKind.Opinion, Percent(w.ApprovalBp), "Residents who approve of the mayor"));
            top.Add(Stat(IconKind.Residents, DisplayUnits.Number(w.Electorate.Electors), "Electors"));
            into.Add(top);
            foreach ((Topic topic, IconKind icon) in s_Topics)
            {
                int s = w.Electorate.TopicSatisfaction[(int)topic];
                var row = Ui.Box("os-row", "os-politics-topic");
                row.Add(new Icon(icon).Classes("os-lead-lg"));
                row.Add(Bar(s, s >= 5_500 ? "os-politics-good" : s <= 4_000 ? "os-politics-bad" : "os-politics-mid",
                    Translations.T("{0}: {1} satisfied", Translations.T(Topics.Name(topic)), Percent(s))));
                into.Add(row);
            }

            PollChart(into, w);
            NewsList(into, w, 10);
        }

        /// <summary>The most months the poll chart shows (five years).</summary>
        const int PollChartMonths = 60;

        /// <summary>Opinion on housing, traffic, safety and the environment, month by month (issue #755), with the chronicle's events marked.</summary>
        static void PollChart(VisualElement into, PoliticsWorld w)
        {
            into.Add(Ui.Text("Opinion over time", "os-h3"));
            if (w.TopicPolls.Count == 0)
            {
                into.Add(Ui.Text("The first poll is taken when the town has electors.", "os-small", "os-dim"));
                return;
            }

            List<TopicPoll> polls = w.TopicPolls.Skip(System.Math.Max(0, w.TopicPolls.Count - PollChartMonths)).ToList();
            var months = new int[polls.Count];
            var labels = new string[polls.Count];
            var titles = new string[polls.Count];
            for (int i = 0; i < polls.Count; i++)
            {
                GameCalendar.CivilFromDays(polls[i].Day, out int year, out int month, out _);
                months[i] = (year - 1970) * 12 + month - 1;
                labels[i] = StatisticsWindow.MonthLabel(months[i]);
                titles[i] = StatisticsWindow.MonthTitle(months[i]);
            }

            var series = new ChartSeries[PollThemes.Count];
            for (int t = 0; t < PollThemes.Count; t++)
            {
                var theme = (PollTheme)t;
                series[t] = new ChartSeries(PollThemes.Name(theme), polls.Select(p => PollThemes.Value(p, theme) / 100.0).ToArray());
            }

            var chart = new Chart { Format = v => Percent((long)System.Math.Round(v * 100)) };
            chart.SetData(ChartKind.Line, labels, titles, series);
            StatisticsWindow.MarkEvents(chart, months);
            into.Add(chart);
            into.Add(Ui.Text("Residents satisfied, polled on the first of each month. Environment is the air and the noise.", "os-tiny", "os-dim"));
        }

        static void NewsList(VisualElement into, PoliticsWorld w, int count)
        {
            into.Add(Ui.Text("News", "os-h3"));
            foreach (NewsItem n in w.News.Items.Reverse().Where(n => n.Importance >= 0).Take(count))
            {
                var row = Ui.Box("os-row", "os-politics-news");
                row.Add(new Icon(n.Sentiment > 0 ? IconKind.ThumbsUp : n.Sentiment < 0 ? IconKind.ThumbsDown : IconKind.Info).Classes("os-icon-sm", "os-lead"));
                var text = Ui.Box("os-col", "os-grow");
                text.Add(Ui.Raw(n.Text(), "os-small"));
                text.Add(Ui.Raw(Date(n.Day), "os-tiny", "os-dim"));
                row.Add(text);
                into.Add(row);
            }
        }

        static IconKind StageIcon(ProposalStage s)
        {
            switch (s)
            {
                case ProposalStage.Consultation: return IconKind.Opinion;
                case ProposalStage.StateOpinion: return IconKind.Politics;
                case ProposalStage.AwaitingVote: return IconKind.Seat;
                case ProposalStage.Referendum: return IconKind.Vote;
                case ProposalStage.AwaitingDecision: return IconKind.Mayor;
                case ProposalStage.ChallengeWindow:
                case ProposalStage.InCourt:
                case ProposalStage.StruckDown: return IconKind.Gavel;
                case ProposalStage.Enacted: return IconKind.Check;
                default: return IconKind.Close;
            }
        }

        internal static string StageName(ProposalStage s)
        {
            switch (s)
            {
                case ProposalStage.Consultation: return Translations.T("Public consultation");
                case ProposalStage.StateOpinion: return Translations.T("Waiting for the state's opinion");
                case ProposalStage.AwaitingVote: return Translations.T("On the assembly's agenda");
                case ProposalStage.Referendum: return Translations.T("Referendum");
                case ProposalStage.AwaitingDecision: return Translations.T("Waiting for a decision");
                case ProposalStage.ChallengeWindow: return Translations.T("Approved; may still be challenged in court");
                case ProposalStage.InCourt: return Translations.T("Before a court");
                case ProposalStage.Enacted: return Translations.T("Approved and in force");
                case ProposalStage.Rejected: return Translations.T("Rejected");
                case ProposalStage.StruckDown: return Translations.T("Annulled by a court");
                default: return Translations.T("Withdrawn");
            }
        }

        void Proposals(VisualElement into, PoliticsWorld w)
        {
            List<Proposal> open = w.Proposals.Where(p => p.IsOpen).OrderBy(p => p.StageEndsDay).ToList();
            List<Proposal> recent = w.Proposals.Where(p => p.Settled && w.Day - p.SettledDay <= 120).OrderByDescending(p => p.SettledDay).Take(6).ToList();
            if (open.Count == 0 && recent.Count == 0)
            {
                into.Add(Ui.Text("Nothing on the agenda.", "os-dim"));
                return;
            }

            foreach (Proposal p in open.Concat(recent))
            {
                into.Add(ProposalCard(w, p));
            }
        }

        VisualElement ProposalCard(PoliticsWorld w, Proposal p)
        {
            var card = Ui.Box("os-politics-card", "os-col");
            var row = Ui.Box("os-row");
            var stage = new Icon(StageIcon(p.Stage)) { tooltip = StageName(p.Stage) }.Classes("os-lead");
            stage.pickingMode = PickingMode.Position;
            row.Add(stage);
            Party sponsor = p.SponsorParty >= 0 && p.SponsorParty < w.Parties.Count ? w.Parties[p.SponsorParty] : w.MayorParty;
            row.Add(Chip(sponsor));
            row.Add(Ui.Raw(p.Title.ToString(), "os-grow", "os-small"));
            if (p.IsOpen && p.StageEndsDay > w.Day)
            {
                var days = Ui.Raw(Translations.N(p.StageEndsDay - w.Day, "{0} day", "{0} days"), "os-tiny", "os-dim");
                days.tooltip = Date(p.StageEndsDay);
                row.Add(days);
            }

            card.Add(row);

            long counted = p.CityFor + p.CityAgainst;
            if (counted > 0)
            {
                var support = Ui.Box("os-row");
                support.Add(new Icon(IconKind.Residents).Classes("os-icon-sm", "os-lead"));
                support.Add(Bar(p.CityFor * 10_000 / counted, "os-politics-good", Translations.T("For {0}, against {1}", Percent(p.CityFor * 10_000 / counted), Percent(p.CityAgainst * 10_000 / counted))));
                card.Add(support);
            }

            if (p.LocalElectors > 0 || p.Petition != null)
            {
                var local = Ui.Box("os-row");
                if (p.LocalElectors > 0)
                {
                    local.Add(Stat(IconKind.Home, Percent(p.LocalOppositionBp), "Neighbours against it"));
                }

                if (p.Petition != null)
                {
                    VisualElement pet = Stat(IconKind.Petition, DisplayUnits.Number(p.Petition.Signatures) + " / " + DisplayUnits.Number(p.Petition.Needed),
                        p.Petition.Delivered ? "Petition delivered" : "Petition: signatures and the number needed");
                    local.Add(pet);
                    if (p.Petition.Protests > 0)
                    {
                        local.Add(Stat(IconKind.Megaphone, p.Petition.Protests.ToString(), "Protests"));
                    }
                }

                card.Add(local);
            }

            if (p.Vote != null)
            {
                var result = Ui.Box("os-row");
                result.Add(new Icon(p.Vote.Referendum ? IconKind.Vote : IconKind.Seat).Classes("os-icon-sm", "os-lead"));
                result.Add(Stat(IconKind.ThumbsUp, DisplayUnits.Number(p.Vote.For), "For"));
                result.Add(Stat(IconKind.ThumbsDown, DisplayUnits.Number(p.Vote.Against), "Against"));
                result.Add(Stat(IconKind.Minus, DisplayUnits.Number(p.Vote.Abstain), p.Vote.Referendum ? "Did not vote" : "Abstained"));
                if (p.Vote.Referendum ? p.Vote.Why != null : p.Vote.ByParty.Length > 0)
                {
                    int voted = p.Id;
                    result.Add(Ui.Box("os-grow"));
                    Button why = Ui.IconButton(IconKind.Info, p.Vote.Referendum ? Translations.Mark("What moved the voters") : Translations.Mark("How each party voted, and why"), () =>
                    {
                        if (!m_Explained.Remove(voted)) m_Explained.Add(voted);
                        Refresh();
                    }, "os-quiet");
                    why.SetSelected(m_Explained.Contains(voted));
                    result.Add(why);
                }

                card.Add(result);
                if (m_Explained.Contains(p.Id))
                {
                    if (p.Vote.Referendum)
                    {
                        ExplainReferendum(card, p.Vote);
                    }
                    else
                    {
                        VoteReasons(card, w, p.Vote);
                    }
                }
            }

            if (!p.IsOpen)
            {
                return card;
            }

            var actions = Ui.Box("os-row");
            int id = p.Id;
            if (p.Stage <= ProposalStage.AwaitingVote && p.Rule.By == Approver.Body && !p.GoesToReferendum)
            {
                Vote? mine = p.PlayerVote;
                Button Choice(IconKind icon, string tip, Vote? vote)
                {
                    Button b = Ui.IconButton(icon, tip, () => Act(new SetPartyVoteCommand(id, vote)));
                    b.SetSelected(mine == vote && mine.HasValue);
                    return b;
                }

                actions.Add(Choice(IconKind.ThumbsUp, Translations.Mark("Your party votes for"), Vote.For));
                actions.Add(Choice(IconKind.Minus, Translations.Mark("Your party abstains"), Vote.Abstain));
                actions.Add(Choice(IconKind.ThumbsDown, Translations.Mark("Your party votes against"), Vote.Against));
            }

            if (w.PlayerIsMayor && p.Rule.ReferendumAllowed && !p.GoesToReferendum && p.Stage <= ProposalStage.AwaitingVote)
            {
                actions.Add(Ui.IconButton(IconKind.Vote, "Call a referendum instead", () => Act(new CallReferendumCommand(id))));
            }

            if (p.Petition == null && p.SponsorParty != w.PlayerPartyId && p.Stage <= ProposalStage.AwaitingDecision)
            {
                actions.Add(Ui.IconButton(IconKind.Petition, "Start a petition against it", () => Act(new StartPetitionCommand(id))));
            }

            if (w.PlayerIsMayor && p.Stage == ProposalStage.AwaitingDecision && p.Rule.By == Approver.Mayor)
            {
                actions.Add(Ui.IconButton(IconKind.Check, "Approve", () => Act(new DecideProposalCommand(id, true))));
                actions.Add(Ui.IconButton(IconKind.Close, "Reject", () => Act(new DecideProposalCommand(id, false))));
            }

            // God mode: the state's say is the player's (state.oversight, issue #329).
            bool asState = w.PlayerActsAsState && Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateOversight);
            if (asState && p.Stage == ProposalStage.StateOpinion)
            {
                actions.Add(Ui.IconButton(IconKind.ThumbsUp, "The state supports it", () => Act(new GiveStateOpinionCommand(id, true))));
                actions.Add(Ui.IconButton(IconKind.ThumbsDown, "The state objects to it", () => Act(new GiveStateOpinionCommand(id, false))));
            }

            if (asState && p.Stage == ProposalStage.AwaitingDecision && p.Rule.By == Approver.State)
            {
                actions.Add(Ui.IconButton(IconKind.Check, "Approve as the state", () => Act(new DecideAsStateCommand(id, true))));
                actions.Add(Ui.IconButton(IconKind.Close, "Reject as the state", () => Act(new DecideAsStateCommand(id, false))));
            }

            if (p.SponsorParty == w.PlayerPartyId && p.Stage < ProposalStage.ChallengeWindow)
            {
                actions.Add(Ui.Box("os-grow"));
                actions.Add(Ui.IconButton(IconKind.Restore, "Withdraw it", () => Act(new WithdrawProposalCommand(id)), "os-quiet"));
            }

            if (actions.childCount > 0)
            {
                card.Add(actions);
            }

            return card;
        }

        /// <summary>The votes whose reasons are open, by proposal id.</summary>
        readonly HashSet<int> m_Explained = new HashSet<int>();

        static IconKind VoteIcon(Vote v) => v == Vote.For ? IconKind.ThumbsUp : v == Vote.Against ? IconKind.ThumbsDown : IconKind.Minus;

        static string VoteName(Vote v) => v == Vote.For ? Translations.T("For") : v == Vote.Against ? Translations.T("Against") : Translations.T("Abstained");

        /// <summary>Who voted how and why (issue #763): the parties with seats, the biggest first.</summary>
        // What moved those who voted yes, and those who voted no (issue #763): the heaviest things, the points on mouse-over.
        static void ExplainReferendum(VisualElement card, VoteRecord vote)
        {
            if (vote.Why == null) return;
            AddGroup(card, IconKind.ThumbsUp, Translations.T("For"), vote.Why.Yes, true);
            AddGroup(card, IconKind.ThumbsDown, Translations.T("Against"), vote.Why.No, false);
        }

        static void AddGroup(VisualElement card, IconKind icon, string name, ReferendumGroup g, bool yes)
        {
            var row = Ui.Box("os-row", "os-politics-promise");
            row.Add(new Icon(icon) { tooltip = name }.Classes("os-icon-sm", "os-lead"));
            row.Add(Ui.Raw(DisplayUnits.Number(g.Electors), "os-small", "os-grow"));
            card.Add(row);
            Label reason = Ui.Raw(ReferendumExplanation.Why(g, yes), "os-tiny", "os-dim", "os-politics-why");
            reason.tooltip = Translations.T("Their outlook {0}, the town {1}, their street {2}, on average for each of them.", g.Outlook, g.Town, g.Street);
            card.Add(reason);
        }

        static void VoteReasons(VisualElement card, PoliticsWorld w, VoteRecord vote)
        {
            bool explained = vote.Ballots.Length == vote.ByParty.Length;
            if (!explained)
            {
                card.Add(Ui.Text("This vote was saved before its reasons were recorded.", "os-tiny", "os-dim"));
            }

            IEnumerable<Party> voters = w.Parties.Where(x => x.Id < vote.ByParty.Length && (!explained || vote.Ballots[x.Id].Seats > 0))
                .OrderByDescending(x => explained ? vote.Ballots[x.Id].Seats : 0).ThenBy(x => x.Id);
            foreach (Party party in voters)
            {
                Vote v = vote.ByParty[party.Id];
                var row = Ui.Box("os-row", "os-politics-promise");
                row.Add(Chip(party));
                Label name = Ui.Raw(party.ShortName, "os-politics-name");
                name.tooltip = party.Name;
                row.Add(name);
                var icon = new Icon(VoteIcon(v)) { tooltip = VoteName(v) }.Classes("os-icon-sm", "os-lead");
                icon.pickingMode = PickingMode.Position;
                row.Add(icon);
                row.Add(Ui.Raw(VoteName(v), "os-small", "os-grow"));
                if (explained)
                {
                    PartyBallot ballot = vote.Ballots[party.Id];
                    row.Add(Stat(IconKind.Seat, DisplayUnits.Number(ballot.Seats), "Seats"));
                    card.Add(row);
                    Label reason = Ui.Raw(VoteExplanation.Why(ballot, v), "os-tiny", "os-dim", "os-politics-why");
                    if (ballot.Basis == VoteBasis.Weighed)
                    {
                        reason.tooltip = Translations.T("Programme {0}, residents {1}, neighbours {2}, government or opposition {3}: {4} in all. Above 30 is a vote for, below -30 against.",
                            ballot.Programme, ballot.Voters, ballot.Neighbours, ballot.Government, ballot.Score);
                    }

                    card.Add(reason);
                }
                else
                {
                    card.Add(row);
                }
            }
        }

        void Campaign(VisualElement into, PoliticsWorld w)
        {
            var top = Ui.Box("os-row");
            top.Add(Stat(IconKind.Vote, Date(w.NextElectionDay), "Next local election"));
            top.Add(Stat(IconKind.Money, DisplayUnits.Money(w.PlayerParty.FundsCents / 100.0), "Party funds"));
            top.Add(Stat(IconKind.Trust, Percent(w.PlayerParty.TrustBp), "Trust in your party"));
            into.Add(top);

            if (w.InCampaign)
            {
                int made = w.CampaignPromisesMade(w.PlayerPartyId);
                into.Add(Ui.Raw(Translations.T("Promises: {0} of {1}", made, PoliticsWorld.MaxCampaignPromises), "os-h3"));
                foreach (PromiseSpec option in w.PromiseOptions())
                {
                    var row = Ui.Box("os-row", "os-politics-promise");
                    row.Add(new Icon(TopicIcon(option.Topic)).Classes("os-icon-sm", "os-lead"));
                    row.Add(Ui.Raw(option.Describe(), "os-grow", "os-small"));
                    PromiseSpec chosen = option;
                    Button add = Ui.IconButton(IconKind.Plus, "Promise it", () => Act(new MakePromiseCommand(chosen.Kind, chosen.Target, chosen.Topic)));
                    add.SetEnabled(made < PoliticsWorld.MaxCampaignPromises);
                    row.Add(add);
                    into.Add(row);
                }

                long funds = w.PlayerParty.FundsCents;
                var spend = new SliderInt(0, (int)System.Math.Min(int.MaxValue, funds / 100)) { value = (int)(w.PlayerParty.CampaignCents / 100) };
                spend.RegisterCallback<PointerCaptureOutEvent>(_ => Act(new SetCampaignSpendingCommand(spend.value * 100L)));
                var spendRow = Ui.Box("os-row");
                spendRow.Add(new Icon(IconKind.Megaphone).Classes("os-lead"));
                spend.AddToClassList("os-grow");
                spendRow.Add(spend);
                spendRow.Add(Ui.Raw(DisplayUnits.Money(w.PlayerParty.CampaignCents / 100.0), "os-small"));
                Ui.LocaliseTooltip(spendRow, "Campaign spending, from party funds: the more you spend, the more voters hear your promises");
                into.Add(spendRow);
            }
            else
            {
                into.Add(Ui.Raw(Translations.T("The campaign opens on {0}.", Date(w.CampaignStartDay)), "os-dim", "os-small"));
            }

            into.Add(Ui.Text("Your promises", "os-h3"));
            foreach (Promise pr in w.Promises.Where(x => x.PartyId == w.PlayerPartyId).OrderByDescending(x => x.MadeDay))
            {
                into.Add(PromiseGoalView.Build(w, pr));
            }
        }

        internal static IconKind TopicIcon(Topic t) => s_Topics.First(x => x.topic == t).icon;
    }
}
