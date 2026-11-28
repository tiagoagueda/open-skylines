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

        // Choosing a party to change to (issue #328).
        bool m_PickingParty;

        /// <summary>A member's own politics, beside what they may do: run against the head, change party (not for the head).</summary>
        void OwnPolitics(GovernanceState s, int me, VisualElement into)
        {
            var spacer = Ui.Box("os-grow");
            into.Add(spacer);
            if (s.CanRunAgainstMayor(me))
            {
                string tip = s.TeamOfficesOf(me).Any() ? Translations.Mark("Run against the head at the next election (you leave the team)") : Translations.Mark("Run against the head at the next election");
                into.Add(Ui.IconButton(IconKind.Vote, tip, () => Act(new RunAgainstMayorCommand()), "os-lines-small"));
            }
            else if (s.IsRunningAgainstHead(me))
            {
                var running = new Icon(IconKind.Vote).Classes("os-lead-sm");
                running.tooltip = Translations.T("You run against the head at the next election.");
                into.Add(running);
            }

            if (s.CanChangeParty(me) && PoliticsSession.Current != null)
            {
                Button party = Ui.IconButton(IconKind.Party, "Change party", () =>
                {
                    m_PickingParty = !m_PickingParty;
                    Refresh();
                }, "os-lines-small");
                party.SetSelected(m_PickingParty);
                into.Add(party);
            }
        }

        VisualElement PartyPicker(GovernanceState s, int me)
        {
            var pick = Ui.Box("os-row", "os-team-grants");
            PoliticsWorld w = PoliticsSession.Current;
            if (w == null || !s.CanChangeParty(me))
            {
                return pick;
            }

            int current = s.PartyOf(me) < 0 ? w.PlayerPartyId : s.PartyOf(me);
            foreach (Party p in w.Parties)
            {
                if (p.Id == current)
                {
                    continue;
                }

                int id = p.Id;
                var b = new Button(() =>
                {
                    m_PickingParty = false;
                    Act(new ChangePartyCommand(id));
                });
                b.AddToClassList("os-team-candidate");
                b.Add(new Icon(IconKind.Party).Classes("os-lead-sm"));
                b.Add(Ui.Raw(p.ShortName));
                b.tooltip = s.TeamOfficesOf(me).Any()
                    ? Translations.T("Join {0} (you leave the team)", p.Name)
                    : Translations.T("Join {0}", p.Name);
                pick.Add(b);
            }

            return pick;
        }

        // The map's districts: the territories of sub-municipal offices (issue #327).
        static IEnumerable<byte> Districts() =>
            Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.Current.Districts.All.Select(d => d.Id) : Enumerable.Empty<byte>();

        static string DistrictName(byte id)
        {
            Core.Districts.District d = Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.Current.Districts.Find(id) : null;
            return d != null ? d.Name : id == 0 ? Translations.T("no district") : Translations.T("district {0}", id);
        }

        // What the panel shows, as text: rebuilt only when it changes.
        static string Signature()
        {
            GovernanceState s = GovernanceSession.Local;   // the local player's municipality's team (issue #442)
            if (s == null)
            {
                return string.Empty;
            }

            int me = GovernanceSession.LocalPlayer;
            var sb = new StringBuilder();
            sb.Append(me).Append('|').Append(s.GodModePlayer).Append('|').Append(s.Vacancies).Append('|').Append(s.History.Count);
            sb.Append('|').Append(Core.Terrain.MapSession.HasMap ? Core.Terrain.MapSession.Current.Districts.Revision : 0u);
            foreach (OfficeDefinition o in s.Definition.Offices)
            {
                sb.Append(';').Append(o.Id);
                foreach (OfficeHolder h in s.HoldersOf(o.Id))
                {
                    sb.Append(',').Append(h.Player).Append('@').Append(h.Territory).Append(':').Append(string.Join("+", h.Delegated));
                }

                sb.Append('~').Append(s.LoyaltyOf(o.Id) / 500);
            }

            // The local player's own politics (issue #328): party, candidacy, whether they may speak out now.
            sb.Append('|').Append(s.PartyOf(me)).Append('|').Append(s.IsRunningAgainstHead(me)).Append('|').Append(s.CanSpeakOut(me));
            return sb.ToString();
        }

        void Refresh()
        {
            m_RefreshAt = -1f;
            m_Shown = Signature();
            Vector2 offset = m_Body.scrollOffset;
            m_Body.Clear();
            GovernanceState s = GovernanceSession.Local;   // the local player's municipality's team (issue #442)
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
            OwnPolitics(s, me, mine);
            m_Body.Add(mine);
            if (m_PickingParty)
            {
                m_Body.Add(PartyPicker(s, me));
            }

            string level = null;
            foreach (TeamOffice t in GovernanceTeam.Offices(s, me, null, Districts()))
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
                // A territorial office is filled district by district: one row of candidates per district with a free seat.
                IEnumerable<byte> rows = o.Territorial ? t.FreeTerritories : new byte[] { 0 };
                foreach (byte territory in rows)
                {
                    byte district = territory;
                    var pick = Ui.Box("os-row", "os-team-grants");
                    if (o.Territorial)
                    {
                        pick.Add(Ui.Raw(DistrictName(district), "os-dim"));
                    }

                    foreach (int candidate in t.Candidates)
                    {
                        int target = candidate;
                        var b = new Button(() => Act(new AppointCommand(o.Id, target, null, district)));
                        b.AddToClassList("os-team-candidate");
                        b.Add(new Icon(GovernanceActors.IsHuman(target) ? IconKind.Person : IconKind.RunByGame).Classes("os-lead-sm"));
                        b.Add(Ui.Raw(Who(target)));
                        b.tooltip = o.Territorial
                            ? Translations.T("Appoint {0} as {1} in {2}", Who(target), o.Name, DistrictName(district))
                            : Translations.T("Appoint {0} as {1}", Who(target), o.Name);
                        pick.Add(b);
                    }

                    card.Add(pick);
                }
            }

            return card;
        }

        VisualElement Seat(GovernanceState s, TeamOffice t, TeamSeat seat)
        {
            OfficeDefinition o = t.Office;
            var box = Ui.Box("os-col");
            var row = Ui.Box("os-row", "os-team-seat");
            row.Add(new Icon(seat.IsHuman ? IconKind.Person : IconKind.RunByGame).Classes("os-lead-sm"));
            row.Add(Ui.Raw(o.Territorial ? Who(seat.Player) + " · " + DistrictName(seat.Territory) : Who(seat.Player), "os-team-who", "os-grow"));
            int loyalty = seat.IsHuman ? -1 : s.LoyaltyOf(o.Id);
            if (loyalty >= 0)
            {
                // A party colleague the game plays: how loyal they are to the head (issue #328).
                row.tooltip = loyalty < GovernanceState.SpeakOutBelowBp
                    ? Translations.T("Loyalty {0}%: unhappy, may speak out or quit", loyalty / 100)
                    : Translations.T("Loyalty {0}%", loyalty / 100);
            }

            if (seat.IsViewer && s.CanSpeakOut(seat.Player))
            {
                row.Add(Ui.IconButton(IconKind.Megaphone, "Speak out against the head in public", () => Act(new SpeakOutCommand()), "os-lines-small"));
            }

            if (seat.CanResign)
            {
                row.Add(Ui.IconButton(IconKind.Resign, "Resign from this office", () => Act(new ResignCommand(o.Id)), "os-lines-small"));
            }

            if (seat.CanDismiss && !seat.IsViewer)
            {
                string tip = t.DismissNeedsVote ? Translations.Mark("Dismiss (goes to a vote)") : Translations.Mark("Dismiss");
                row.Add(Ui.IconButton(IconKind.Dismiss, tip, () => Act(new DismissCommand(o.Id, seat.Player, seat.Territory)), "os-lines-small"));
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
