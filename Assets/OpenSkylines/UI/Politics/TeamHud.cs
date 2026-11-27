using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Presentation.Cameras;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The team panel: every office of the government level by level, who
    /// holds it, who runs it while it is vacant, what each holder was handed,
    /// and what the local player may do about it (appoint, dismiss, resign,
    /// delegate). Pictograms first, names in tooltips. It reads
    /// <see cref="GovernanceTeam"/> and acts only through the governance
    /// commands, which check the rules again and may turn the change into a
    /// proposal. Opens from the toolbar (Politics) or the role on the top bar.
    /// The <c>gov</c> console command stays for developers.
    /// </summary>
    public sealed class TeamHud : MonoBehaviour
    {
        public const string ToolId = "politics.team";
        const string PanelId = "politics.team";

        VisualElement m_Root;
        ScrollView m_Body;
        Label m_Name;
        bool m_Open;
        float m_NextCheck;
        float m_RefreshAt = -1f;
        string m_Shown;

        // The office whose candidates are listed (after pressing its appoint button), or null.
        string m_Picking;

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
            if (FindAnyObjectByType<RtsCameraController>() == null || FindAnyObjectByType<TeamHud>() != null)
            {
                return;
            }

            new GameObject("Team UI").AddComponent<TeamHud>();
        }

        void Start()
        {
            m_Root = Ui.Box("os-panel", "os-team", "os-col", "os-hidden");
            var header = Ui.Box("os-row", "os-team-header");
            header.Add(new Icon(IconKind.Team).Classes("os-lead-lg"));
            m_Name = Ui.Raw(string.Empty, "os-team-name", "os-grow");
            header.Add(m_Name);
            header.Add(Ui.IconButton(IconKind.Close, "Close", () => SetOpen(false)));
            m_Root.Add(header);
            m_Body = new ScrollView(ScrollViewMode.Vertical);
            m_Body.AddToClassList("os-grow");
            m_Root.Add(m_Body);
            Register();
        }

        void Register()
        {
            HudRegistry.Register(new HudPanel { Id = PanelId, Root = m_Root });
            HudRegistry.Register(new HudTool
            {
                Id = ToolId, Group = "Politics", Order = 61, Name = "Team", Icon = IconKind.Team,
                IsActive = () => m_Open,
                Toggle = () => SetOpen(!m_Open),
                Hint = () => null,
            });
        }

        void SetOpen(bool open)
        {
            m_Open = open;
            m_Root.SetShown(open);
            m_Picking = null;
            if (open)
            {
                // The politics panel sits in the same place: one at a time.
                HudTool politics = HudRegistry.Tools.FirstOrDefault(t => t.Id == "politics.panel");
                if (politics != null && politics.IsActive())
                {
                    politics.Toggle();
                }

                Refresh();
            }
        }

        void Update()
        {
            // The HUD clears the registry when a city closes; register again if it was cleared while this city runs.
            if (!HudRegistry.Panels.Any(p => p.Id == PanelId))
            {
                Register();
            }

            if (!m_Open)
            {
                return;
            }

            HudTool politics = HudRegistry.Tools.FirstOrDefault(t => t.Id == "politics.panel");
            if (politics != null && politics.IsActive())
            {
                SetOpen(false);
                return;
            }

            // Rebuild only when the team changed or after the player acted, so hovering and clicking are not interrupted.
            if (Time.unscaledTime >= m_NextCheck || (m_RefreshAt >= 0f && Time.unscaledTime >= m_RefreshAt))
            {
                m_NextCheck = Time.unscaledTime + 0.5f;
                if (Signature() != m_Shown || m_RefreshAt >= 0f)
                {
                    Refresh();
                }
            }
        }

        /// <summary>Sends a team change; the panel shows its effect once applied (commands apply on the next tick).</summary>
        void Act(ISimCommand command)
        {
            m_Picking = null;
            CommandQueue.Enqueue(command);
            Refresh();
            m_RefreshAt = Time.unscaledTime + 0.25f;
        }

        static string Who(int player) => GovernanceText.Who(player, GovernanceSession.LocalPlayer);

        // What the panel shows, as text: rebuilt only when it changes.
        static string Signature()
        {
            GovernanceState s = GovernanceSession.Current;
            if (s == null)
            {
                return string.Empty;
            }

            int me = GovernanceSession.LocalPlayer;
            var sb = new StringBuilder();
            sb.Append(me).Append('|').Append(s.GodModePlayer).Append('|').Append(s.Vacancies).Append('|').Append(s.History.Count);
            foreach (OfficeDefinition o in s.Definition.Offices)
            {
                sb.Append(';').Append(o.Id);
                foreach (OfficeHolder h in s.HoldersOf(o.Id))
                {
                    sb.Append(',').Append(h.Player).Append(':').Append(string.Join("+", h.Delegated));
                }
            }

            return sb.ToString();
        }

        void Refresh()
        {
            m_RefreshAt = -1f;
            m_Shown = Signature();
            Vector2 offset = m_Body.scrollOffset;
            m_Body.Clear();
            GovernanceState s = GovernanceSession.Current;
            if (s == null)
            {
                m_Name.text = string.Empty;
                m_Body.Add(Ui.Text("No government yet: start or load a game.", "os-dim"));
                return;
            }

            int me = GovernanceSession.LocalPlayer;
            m_Name.text = s.Definition.Name;

            // What the local player may do, area by area.
            var mine = Ui.Box("os-row", "os-team-card", "os-team-mine");
            mine.Add(new Icon(IconKind.Person).Classes("os-lead"));
            mine.Add(Areas(s.PermissionsOf(me)));
            mine.tooltip = Translations.T("You may: {0}", string.Join(", ", s.PermissionsOf(me).Select(GovernanceText.Name)));
            m_Body.Add(mine);

            string level = null;
            foreach (TeamOffice t in GovernanceTeam.Offices(s, me))
            {
                if (t.Level.Id != level)
                {
                    level = t.Level.Id;
                    m_Body.Add(Ui.Raw(t.Level.Name, "os-h3"));
                }

                m_Body.Add(Card(s, t, me));
            }

            m_Body.schedule.Execute(() => m_Body.scrollOffset = offset);
        }

        VisualElement Card(GovernanceState s, TeamOffice t, int me)
        {
            OfficeDefinition o = t.Office;
            var card = Ui.Box("os-col", "os-team-card");
            card.EnableInClassList("os-team-mine", t.Held);

            var top = Ui.Box("os-row", "os-team-office");
            var name = Ui.Box("os-row", "os-grow", "os-shrink");
            name.Add(new Icon(string.IsNullOrEmpty(o.Icon) ? "user" : o.Icon).Classes("os-lead"));
            name.Add(Ui.Raw(o.Name, "os-team-who"));
            name.tooltip = GovernanceTeam.Describe(s.Definition, o);
            top.Add(name);

            var areas = Areas(t.Permissions);
            areas.tooltip = Translations.T("May: {0}", string.Join(", ", t.Permissions.Select(GovernanceText.Name)));
            top.Add(areas);

            if (t.CanAppoint)
            {
                string tip = t.AppointNeedsVote ? Translations.Mark("Appoint someone (goes to a vote)") : Translations.Mark("Appoint someone");
                Button appoint = Ui.IconButton(IconKind.Appoint, tip, () =>
                {
                    m_Picking = m_Picking == o.Id ? null : o.Id;
                    Refresh();
                }, "os-lines-small");
                appoint.SetSelected(m_Picking == o.Id);
                top.Add(appoint);
            }

            card.Add(top);

            if (t.Vacant)
            {
                var vacant = Ui.Box("os-row", "os-team-seat");
                vacant.Add(new Icon(t.RunByGame ? IconKind.RunByGame : IconKind.Vacant).Classes("os-lead-sm"));
                vacant.Add(Ui.Raw(t.Acting.Count > 0 ? string.Join(", ", t.Acting.Select(Who)) : "-", "os-dim"));
                vacant.tooltip = t.Acting.Count > 0
                    ? Translations.T("vacant, run by {0}", string.Join(", ", t.Acting.Select(Who)))
                    : Translations.T("vacant");
                card.Add(vacant);
            }

            foreach (TeamSeat seat in t.Seats)
            {
                card.Add(Seat(s, t, seat));
            }

            if (m_Picking == o.Id && t.CanAppoint)
            {
                var pick = Ui.Box("os-row", "os-team-grants");
                foreach (int candidate in t.Candidates)
                {
                    int target = candidate;
                    var b = new Button(() => Act(new AppointCommand(o.Id, target)));
                    b.AddToClassList("os-team-candidate");
                    b.Add(new Icon(GovernanceActors.IsHuman(target) ? IconKind.Person : IconKind.RunByGame).Classes("os-lead-sm"));
                    b.Add(Ui.Raw(Who(target)));
                    b.tooltip = Translations.T("Appoint {0} as {1}", Who(target), o.Name);
                    pick.Add(b);
                }

                card.Add(pick);
            }

            return card;
        }

        VisualElement Seat(GovernanceState s, TeamOffice t, TeamSeat seat)
        {
            OfficeDefinition o = t.Office;
            var box = Ui.Box("os-col");
            var row = Ui.Box("os-row", "os-team-seat");
            row.Add(new Icon(seat.IsHuman ? IconKind.Person : IconKind.RunByGame).Classes("os-lead-sm"));
            row.Add(Ui.Raw(Who(seat.Player), "os-team-who", "os-grow"));
            if (seat.CanResign)
            {
                row.Add(Ui.IconButton(IconKind.Resign, "Resign from this office", () => Act(new ResignCommand(o.Id)), "os-lines-small"));
            }

            if (seat.CanDismiss && !seat.IsViewer)
            {
                string tip = t.DismissNeedsVote ? Translations.Mark("Dismiss (goes to a vote)") : Translations.Mark("Dismiss");
                row.Add(Ui.IconButton(IconKind.Dismiss, tip, () => Act(new DismissCommand(o.Id, seat.Player)), "os-lines-small"));
            }

            box.Add(row);

            // What they were handed: lit when given; the appointer turns each on and off.
            IEnumerable<string> shown = seat.CanDelegate ? t.Delegable.Union(seat.Delegated) : seat.Delegated;
            List<string> grants = shown.Distinct().OrderBy(p => p, System.StringComparer.Ordinal).ToList();
            if (grants.Count > 0)
            {
                var line = Ui.Box("os-row", "os-team-grants");
                line.Add(new Icon(IconKind.Delegate).Classes("os-icon-sm", "os-lead-sm"));
                foreach (string permission in grants)
                {
                    string p = permission;
                    bool given = seat.Delegated.Contains(p);
                    var b = new Button(() => Act(new DelegateCommand(o.Id, seat.Player, GovernanceTeam.Toggle(seat.Delegated, p))));
                    b.AddToClassList("os-icon-button");
                    b.AddToClassList("os-team-grant");
                    b.Add(new Icon(GovernanceTeam.AreaIcon(p)));
                    b.SetSelected(given);
                    b.SetEnabled(seat.CanDelegate && t.Delegable.Contains(p));
                    b.tooltip = given ? Translations.T("Given: {0}", GovernanceText.Name(p)) : Translations.T("Not given: {0}", GovernanceText.Name(p));
                    line.Add(b);
                }

                box.Add(line);
            }

            return box;
        }

        /// <summary>One pictogram per area of <paramref name="permissions"/> (roads, finance...).</summary>
        static VisualElement Areas(IEnumerable<string> permissions)
        {
            var row = Ui.Box("os-row", "os-team-areas");
            foreach (string icon in permissions.Select(GovernanceTeam.AreaIcon).Distinct())
            {
                row.Add(new Icon(icon));
            }

            return row;
        }
    }
}
