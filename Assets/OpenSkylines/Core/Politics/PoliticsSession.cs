using System;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// The politics of the running game, and the services it is built on.
    /// The simulation starts the <see cref="PoliticsWorld"/> on the first
    /// calendar day once a ruleset is in force.
    ///
    /// Other systems connect by replacing a service, for example
    /// <c>PoliticsSession.Services.Voters = new PeopleVoters(...)</c>, and ask
    /// for decisions with <see cref="Gate"/>.
    /// </summary>
    public static class PoliticsSession
    {
        public static PoliticsServices Services { get; private set; } = new PoliticsServices();

        /// <summary>Choices for the next game (the new-game screen may set them).</summary>
        public static PoliticsSetup Setup { get; set; } = new PoliticsSetup();

        static PoliticsWorld s_Home;

        /// <summary>The running politics, or null before the game's first day (and in games without a ruleset). While a neighbour's command applies: the neighbour's own (<see cref="Scoped"/>, issue #442).</summary>
        public static PoliticsWorld Current { get => Scoped ?? s_Home; private set => s_Home = value; }

        /// <summary>The governed municipality's politics, whatever <see cref="Scoped"/> says.</summary>
        public static PoliticsWorld Home => s_Home;

        /// <summary>A neighbour's own politics while one of its commands applies (<see cref="GovernanceSession.EnterMunicipality"/>), else null.</summary>
        public static PoliticsWorld Scoped { get; internal set; }

        public static event Action<PoliticsWorld> Started;

        public static PoliticsWorld Start(IPoliticalRules rules, uint seed, long calendarMs)
        {
            if (PendingLoad != null)
            {
                using (var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(PendingLoad)))
                {
                    Current = PoliticsWorld.Read(reader, rules, Services);
                }

                PendingLoad = null;
            }
            else
            {
                Current = new PoliticsWorld(rules, Services, seed, calendarMs, Setup);
            }

            Started?.Invoke(Current);
            return Current;
        }

        /// <summary>
        /// Asks politics to decide something. Returns true when the caller may
        /// carry it out now (no politics running, or the mayor's own decision);
        /// otherwise <paramref name="proposal"/> is on its way and the
        /// requester learns the outcome through <see cref="PoliticsWorld.Enacted"/>
        /// and <see cref="PoliticsWorld.Settled"/> (or by reading the proposal).
        /// </summary>
        public static bool Gate(ProposalRequest request, out Proposal proposal)
        {
            proposal = null;
            if (Current == null)
            {
                return true;
            }

            proposal = Current.Submit(request);
            return proposal.Stage == ProposalStage.Enacted;
        }

        /// <summary>Who a player action is proposed by: the player's party, or the mayor's office when nothing runs.</summary>
        public static int PlayerSponsor => Current?.PlayerPartyId ?? -1;

        /// <summary>Makes a world the running one (tests).</summary>
        internal static void Use(PoliticsWorld world) => Current = world;

        /// <summary>
        /// Politics read from a saved game (the bytes of <see cref="PoliticsWorld.Write"/>),
        /// waiting for the game's first tick to be rebuilt under its ruleset; null for a new game.
        /// </summary>
        public static byte[] PendingLoad { get; set; }

        /// <summary>Forgets the running game's politics but keeps the plugged-in services (the world is being thrown away).</summary>
        public static void EndGame()
        {
            Current = null;
            PendingLoad = null;
        }

        public static void Reset()
        {
            Current = null;
            PendingLoad = null;
            Services = new PoliticsServices();
            Setup = new PoliticsSetup();
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Reset();
            Started = null;
        }
#endif
    }
}
