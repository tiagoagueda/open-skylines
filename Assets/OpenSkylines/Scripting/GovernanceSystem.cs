using OpenSkylines.Core;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Simulation;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Runs the government of the game: starts it with the ruleset's
    /// hierarchy once a ruleset is in force (a saved one on load), gives the
    /// local player the head office or an opposition seat as elections
    /// decide, the state's head office in god mode, and posts appointments
    /// and dismissals to the timeline. Commands ask it who may do what
    /// (<see cref="GovernanceSession.Allows"/>).
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(PoliticsSystem))]
    public partial class GovernanceSystem : SystemBase
    {
        GovernanceState m_State;
        Ruleset m_Ruleset;
        bool? m_PlayerWasMayor;
        long m_NowMs;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnDestroy()
        {
            Detach();
            GovernanceSession.EndGame();
        }

        protected override void OnUpdate()
        {
            Ruleset rules = Rules.Current;
            if (rules == null || rules.Governance == null)
            {
                return;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            m_NowMs = clock.CalendarMs;
            if (m_State == null || m_Ruleset != rules || GovernanceSession.Current != m_State)
            {
                Begin(rules);
            }

            m_State.NowMs = clock.CalendarMs;

            // Follow elections and motions: only when who governs changes, so
            // a role taken on the dev console stays until the next change.
            PoliticsWorld politics = PoliticsSession.Current;
            bool playerIsMayor = politics == null || politics.PlayerIsMayor;
            if (m_PlayerWasMayor != playerIsMayor)
            {
                m_State.SyncElection(GovernanceSession.LocalPlayer, playerIsMayor);
                m_PlayerWasMayor = playerIsMayor;
            }
        }

        void Begin(Ruleset rules)
        {
            Detach();
            m_Ruleset = rules;
            bool loaded = GovernanceSession.PendingLoad != null;
            m_State = GovernanceSession.Start(rules.Governance, GovernanceSession.NextVacancies);
            m_State.NowMs = m_NowMs;
            if (!loaded && Rules.GodMode)
            {
                m_State.SetGodMode(GovernanceSession.LocalPlayer);
            }

            // A loaded game already holds its offices; only a change of government re-syncs.
            m_PlayerWasMayor = loaded ? PoliticsSession.Current?.PlayerIsMayor ?? true : (bool?)null;
            m_State.Changed += OnChanged;
        }

        void Detach()
        {
            if (m_State != null)
            {
                m_State.Changed -= OnChanged;
            }

            m_State = null;
            m_Ruleset = null;
            m_PlayerWasMayor = null;
        }

        void OnChanged(GovernanceEvent e)
        {
            string text = GovernanceText.Event(e, m_State.Definition, GovernanceSession.LocalPlayer);
            if (text != null)
            {
                Importance importance = e.Player == GovernanceSession.LocalPlayer ? Importance.Notable : Importance.Info;
                NotificationFeed.Post(m_NowMs, NotificationArea.Politics, importance, text, source: "politics");
            }
        }
    }
}
