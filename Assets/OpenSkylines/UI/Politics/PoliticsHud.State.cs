using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    // The state tab of the politics panel (issue #325): the state's budget for
    // the municipality this year, asking the state for its roads, railways and
    // co-funding, and the requests on their way.
    public sealed partial class PoliticsHud
    {
        /// <summary>Co-funding the panel offers to ask for, as shares of the state's year (5 % and 20 %).</summary>
        static readonly int[] s_FundingSizesBp = { 500, 2_000 };

        /// <summary>The city's share of a co-funded project the panel offers (30 %).</summary>
        const int FundingCityShareBp = 3_000;

        static long LobbyState(PoliticsWorld w)
        {
            long s = w.Lobbies.Count * 31L;
            foreach (LobbyRequest r in w.Lobbies)
            {
                s += (long)r.Stage * 3 + r.Meetings;
            }

            return s;
        }

        static string Euros(long cents) => DisplayUnits.Money(cents / 100.0);

        void StateTab(VisualElement into, PoliticsWorld w)
        {
            StateBudget b = w.National.Budget;
            var top = Ui.Box("os-row");
            top.Add(Stat(IconKind.Money, Euros(b.YearCents), "The state's money for the town this year"));
            top.Add(Stat(IconKind.Grant, Euros(b.GrantedCents), "Granted to our requests this year"));
            top.Add(Stat(IconKind.Savings, Euros(b.LeftCents), "Left this year"));
            top.Add(Stat(IconKind.Calendar, Date(w.National.NextElectionDay), "Next national election"));
            into.Add(top);
            into.Add(Ui.Raw(Translations.T("The state looks at our requests on the first day of each quarter, best first, while its money lasts."),
                "os-small", "os-dim"));

            bool canLobby = GovernanceSession.LocalMay(Permissions.PoliticsLobby) && (w.PlayerIsMayor || w.PlayerActsAsState);
            if (!canLobby)
            {
                into.Add(Ui.Text("Only the mayor's office lobbies the state.", "os-dim"));
            }
            else
            {
                into.Add(Ui.Text("Ask the state to build", "os-h3"));
                var works = Ui.Box("os-row");
                foreach (string id in RoadPresets.Ids)
                {
                    CrossSection preset = RoadPresets.Get(id);
                    if (preset == null || !RoadCosts.IsState(preset)) continue;
                    string presetId = id;
                    string name = Translations.T(preset.Name ?? id);
                    works.Add(Ui.IconButton(RoadCosts.IsRail(preset) ? IconKind.Train : IconKind.Road,
                        Translations.T("Draw a {0} to ask the state for it", name), () => DrawForTheState(presetId)));
                }

                into.Add(works);
                into.Add(Ui.Text("Ask the state to co-fund (we pay 30 % of the whole)", "os-h3"));
                foreach (string tag in PoliticsWorld.FundingTags)
                {
                    var row = Ui.Box("os-row", "os-politics-promise");
                    row.Add(Ui.Raw(Translations.T(PoliticsWorld.FundingName(tag)), "os-grow", "os-small"));
                    foreach (int sizeBp in s_FundingSizesBp)
                    {
                        long amount = System.Math.Max(1_000_000, b.YearCents / 10_000 * sizeBp / 1_000_000 * 1_000_000); // whole 10 000s
                        string chosen = tag;
                        row.Add(Ui.IconButton(sizeBp > 1_000 ? IconKind.Grant : IconKind.Money, Translations.T("Ask for {0}", Euros(amount)),
                            () => Act(new LobbyForFundingCommand(chosen, amount, FundingCityShareBp))));
                    }

                    into.Add(row);
                }
            }

            into.Add(Ui.Text("Our requests", "os-h3"));
            if (w.Lobbies.Count == 0)
            {
                into.Add(Ui.Text("We have asked the state for nothing yet.", "os-dim"));
            }

            foreach (LobbyRequest r in w.Lobbies.Where(r => r.IsWaiting || w.Day - r.DecidedDay <= 365).OrderByDescending(r => r.IsWaiting).ThenByDescending(r => r.SubmittedDay))
            {
                into.Add(LobbyCard(w, r, canLobby));
            }
        }

        VisualElement LobbyCard(PoliticsWorld w, LobbyRequest r, bool canLobby)
        {
            var card = Ui.Box("os-politics-card", "os-col");
            var row = Ui.Box("os-row");
            IconKind stage = r.Stage == LobbyStage.Granted ? IconKind.Check : r.Stage == LobbyStage.Waiting ? IconKind.Clock : IconKind.Close;
            row.Add(new Icon(stage).Classes("os-icon-sm", "os-lead"));
            row.Add(Ui.Raw(r.Title.ToString(), "os-grow", "os-small"));
            row.Add(Ui.Raw(LobbyStageName(r.Stage), "os-tiny", "os-dim"));
            card.Add(row);

            string money = r.Kind == LobbyKind.Funding
                ? Translations.T("{0} from the state; we pay {1} % of the whole", Euros(r.CostCents), r.CityShareBp / 100)
                : Translations.T("About {0}: the state {1}, we {2}", Euros(r.CostCents), Euros(r.StateShareCents), Euros(r.CityShareCents));
            card.Add(Ui.Raw(money, "os-tiny", "os-dim"));
            if (r.IsWaiting)
            {
                card.Add(Ui.Raw(Translations.T("Asked on {0}; meetings: {1}; last rating: {2}", Date(r.SubmittedDay), r.Meetings, r.LastScore), "os-tiny", "os-dim"));
                if (canLobby && w.PlayerIsMayor)
                {
                    var actions = Ui.Box("os-row");
                    int id = r.Id;
                    actions.Add(Ui.IconButton(IconKind.Handshake, Translations.T("Meet the government about it ({0} from party funds)", Euros(w.LobbyMeetingCostCents)),
                        () => Act(new LobbyMeetingCommand(id))));
                    actions.Add(Ui.Box("os-grow"));
                    actions.Add(Ui.IconButton(IconKind.Restore, "Withdraw it", () => Act(new WithdrawLobbyCommand(id)), "os-quiet"));
                    card.Add(actions);
                }
            }
            else
            {
                card.Add(Ui.Raw(Date(r.DecidedDay), "os-tiny", "os-dim"));
            }

            return card;
        }

        static string LobbyStageName(LobbyStage s)
        {
            switch (s)
            {
                case LobbyStage.Waiting: return Translations.T("Waiting for the state");
                case LobbyStage.Granted: return Translations.T("Granted");
                case LobbyStage.Refused: return Translations.T("Turned down");
                default: return Translations.T("Withdrawn");
            }
        }

        /// <summary>Picks the state's road or railway in the road tool: drawing it asks the state for it (<see cref="RoadTool.AsksTheState"/>).</summary>
        void DrawForTheState(string presetId)
        {
            RoadTool road = FindAnyObjectByType<RoadTool>();
            CrossSection chosen = RoadPresets.Get(presetId, GameSetup.Current.TrafficSides);
            if (road == null || chosen == null)
            {
                return;
            }

            RoadTool.Section = chosen;
            road.SetMode(RoadTool.Mode.StraightRoad);
            SetOpen(false);
        }
    }
}
