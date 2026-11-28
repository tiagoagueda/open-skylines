using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics
{
    /// <summary>What players read about offices and permissions, translated.</summary>
    public static class GovernanceText
    {
        static readonly Dictionary<string, string> s_Names = new Dictionary<string, string>
        {
            { Permissions.RoadsBuild, Translations.Mark("Build roads") },
            { Permissions.RoadsTraffic, Translations.Mark("Set junctions and tolls") },
            { Permissions.RoadsDemolish, Translations.Mark("Demolish roads") },
            { Permissions.TerrainShape, Translations.Mark("Shape the ground") },
            { Permissions.PlanningZone, Translations.Mark("Zone land") },
            { Permissions.PlanningLandUsePlan, Translations.Mark("Change the land-use plan") },
            { Permissions.BuildingsPlace, Translations.Mark("Start buildings") },
            { Permissions.BuildingsDemolish, Translations.Mark("Demolish buildings") },
            { Permissions.PropsPlace, Translations.Mark("Place props") },
            { Permissions.UtilitiesBuild, Translations.Mark("Build utilities") },
            { Permissions.UtilitiesRemove, Translations.Mark("Remove utilities") },
            { Permissions.UtilitiesOperator, Translations.Mark("Choose who runs a utility") },
            { Permissions.ServicesBuild, Translations.Mark("Build city services") },
            { Permissions.ServicesLevel, Translations.Mark("Set service levels") },
            { Permissions.TransportFacilities, Translations.Mark("Build car parks, depots and stops") },
            { Permissions.TransportRemove, Translations.Mark("Remove car parks, depots and stops") },
            { Permissions.TransportLines, Translations.Mark("Run transit lines") },
            { Permissions.FinanceTaxes, Translations.Mark("Set taxes") },
            { Permissions.FinanceFees, Translations.Mark("Set fees") },
            { Permissions.FinanceLoans, Translations.Mark("Take and repay loans") },
            { Permissions.FinanceGrants, Translations.Mark("Apply for grants") },
            { Permissions.FinanceIncentives, Translations.Mark("Offer business incentives") },
            { Permissions.FinanceBudget, Translations.Mark("Share out the budget") },
            { Permissions.PoliticsVote, Translations.Mark("Vote with the party") },
            { Permissions.PoliticsPropose, Translations.Mark("Table and withdraw proposals") },
            { Permissions.PoliticsDecide, Translations.Mark("Decide the mayor's matters") },
            { Permissions.PoliticsReferendum, Translations.Mark("Call a referendum") },
            { Permissions.PoliticsPetition, Translations.Mark("Start a petition") },
            { Permissions.PoliticsCoalition, Translations.Mark("Make and end coalitions") },
            { Permissions.PoliticsCampaign, Translations.Mark("Campaign") },
            { Permissions.PoliticsMotion, Translations.Mark("Table a motion of no confidence") },
            { Permissions.PoliticsTerritory, Translations.Mark("Propose annexations and mergers") },
            { Permissions.PoliticsLobby, Translations.Mark("Lobby the state") },
            { Permissions.TeamAppoint, Translations.Mark("Appoint the team") },
            { Permissions.TeamDismiss, Translations.Mark("Dismiss team members") },
            { Permissions.TeamDelegate, Translations.Mark("Delegate responsibilities") },
            { Permissions.StateRoads, Translations.Mark("Build national roads") },
            { Permissions.StateRail, Translations.Mark("Build national rail") },
            { Permissions.StateGrid, Translations.Mark("Build the national grid") },
            { Permissions.StateServices, Translations.Mark("Run state services") },
            { Permissions.StateTaxes, Translations.Mark("Set national taxes") },
            { Permissions.StateOversight, Translations.Mark("Oversee local decisions") },
            { Permissions.GamePace, Translations.Mark("Change the calendar pace") },
            { Permissions.GameWeather, Translations.Mark("Change the weather") },
            { Permissions.GameRoles, Translations.Mark("Switch roles for testing") },
        };

        /// <summary>A permission in words, translated; a mod's own id as it is.</summary>
        public static string Name(string permission) =>
            permission != null && s_Names.TryGetValue(permission, out string english) ? Translations.T(english) : permission ?? string.Empty;

        /// <summary>Why something was refused: the permission the player lacks.</summary>
        public static string Missing(string permission) => Translations.T("Your office does not allow this: {0}", Name(permission));

        /// <summary>Why something was refused: a territorial office acting outside the district it serves (issue #327).</summary>
        public static string OutsideTerritory(string permission) => Translations.T("Only in the district your office serves: {0}", Name(permission));

        /// <summary>A player as the interface names them: "You", their lobby name (<see cref="PlayerNames"/>) or "Player N".</summary>
        public static string Who(int player, int localPlayer) =>
            player == localPlayer ? Translations.T("You")
            : player == GovernanceActors.Ai ? Translations.T("A party colleague")
            : PlayerNames.Of(player);

        /// <summary>One line for the timeline, or null for changes not worth a notification.</summary>
        public static string Event(GovernanceEvent e, GovernanceDefinition d, int localPlayer)
        {
            string who = Who(e.Player, localPlayer);
            string office = d.Office(e.Office)?.Name ?? e.Office;
            switch (e.Kind)
            {
                case GovernanceEventKind.Elected: return Translations.T("{0} took office as {1}", who, office);
                case GovernanceEventKind.Appointed: return Translations.T("{0} appointed as {1}", who, office);
                case GovernanceEventKind.Dismissed: return Translations.T("{0} dismissed as {1}", who, office);
                case GovernanceEventKind.Resigned: return Translations.T("{0} resigned as {1}", who, office);
                case GovernanceEventKind.Delegated: return Translations.T("{0}: responsibilities changed as {1}", who, office);
                case GovernanceEventKind.TermEnded: return Translations.T("{0} left office as {1} with the outgoing team", who, office);
                case GovernanceEventKind.CoveredByAi: return Translations.T("{0} dropped out: the game runs {1} until they return", who, office);
                case GovernanceEventKind.Returned: return Translations.T("{0} is back as {1}", who, office);
                default: return null;
            }
        }

        /// <summary>
        /// The news a team statement makes (issue #328): a story against the
        /// governing party (<paramref name="mayorPartyId"/>), and one for the
        /// party the speaker joined or runs for, if any. Party colleagues the
        /// game plays are named by their office, people as "Player N".
        /// </summary>
        public static List<NewsItem> StatementNews(TeamStatement st, GovernanceDefinition d, IReadOnlyList<Party> parties, int mayorPartyId, long day)
        {
            bool ai = st.Player == GovernanceActors.Ai;
            string office = st.Office == null ? null : d.Office(st.Office)?.Name ?? st.Office;
            string who = ai ? office ?? Translations.T("A party colleague") : Translations.T("Player {0}", st.Player + 1);
            string party = st.PartyId >= 0 && parties != null && st.PartyId < parties.Count ? parties[st.PartyId].Name : null;
            string headline;
            switch (st.Kind)
            {
                case TeamStatementKind.SpokeOut:
                    headline = Translations.Mark("{0} criticises the mayor in public");
                    break;
                case TeamStatementKind.ResignedInProtest:
                    headline = Translations.Mark("{0} resigns in protest against the mayor");
                    break;
                case TeamStatementKind.ChangedParty:
                    headline = ai ? Translations.Mark("The former {0} joins {1}") : Translations.Mark("{0} leaves the governing party for {1}");
                    break;
                case TeamStatementKind.RunsAgainstMayor:
                    headline = ai ? Translations.Mark("The former {0} will run against the mayor") : Translations.Mark("{0} will run against the mayor");
                    break;
                default:
                    headline = party != null
                        ? ai ? Translations.Mark("The former {0} campaigns against the mayor for {1}") : Translations.Mark("{0} campaigns against the mayor for {1}")
                        : ai ? Translations.Mark("The former {0} campaigns against the mayor") : Translations.Mark("{0} campaigns against the mayor");
                    break;
            }

            object[] args = party != null ? new object[] { who, party } : new object[] { who };
            int importance = st.Kind == TeamStatementKind.Campaigns ? 0 : 1;
            var news = new List<NewsItem>
            {
                new NewsItem { Day = day, Kind = NewsKind.Team, Headline = headline, Args = args, PartyId = mayorPartyId, Sentiment = st.MayorSentiment, Importance = importance, DecayDays = 45 },
            };
            if (party != null && st.PartySentiment != 0 && st.PartyId != mayorPartyId)
            {
                // The same story, heard as good news for the party they joined (no headline of its own in the feed).
                news.Add(new NewsItem { Day = day, Kind = NewsKind.Team, Headline = headline, Args = args, PartyId = st.PartyId, Sentiment = st.PartySentiment, Importance = -1, DecayDays = 45 });
            }

            return news;
        }
    }
}
