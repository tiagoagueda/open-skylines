using System;
using System.IO;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// The government of the running game: who holds which office and so
    /// who may do what. The rules layer starts it with the ruleset's
    /// hierarchy; the command layer asks <see cref="Allows"/> before it
    /// applies each command, and the HUD asks <see cref="LocalMay"/> to
    /// grey out tools that are not the local player's to use.
    /// </summary>
    public static partial class GovernanceSession
    {
        /// <summary>The running government, or null (no ruleset yet: everything is allowed).</summary>
        public static GovernanceState Current { get; private set; }

        /// <summary>The player on this machine.</summary>
        public static int LocalPlayer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>
        /// What happens to offices nobody holds in the next game: the
        /// appointer runs them (single player, the default) or the AI does
        /// (co-op; the lobby sets it).
        /// </summary>
        public static VacancyPolicy NextVacancies { get; set; } = VacancyPolicy.AppointerActs;

        /// <summary>Saved state waiting for the game's first tick, or null.</summary>
        public static byte[] PendingLoad { get; set; }

        public static event Action<GovernanceState> Started;

        /// <summary>Starts the government (a saved one when <see cref="PendingLoad"/> holds one).</summary>
        public static GovernanceState Start(GovernanceDefinition definition, VacancyPolicy vacancies)
        {
            ClearNeighbours();
            if (PendingLoad != null)
            {
                using (var reader = new Saving.BoundedBinaryReader(new MemoryStream(PendingLoad)))
                {
                    Current = GovernanceState.Read(reader, definition);
                    // Layout 5 (issue #442): the neighbours' own governments follow the governed municipality's.
                    ReadMunicipalities(reader, definition);
                }

                PendingLoad = null;
            }
            else
            {
                Current = new GovernanceState(definition, vacancies);
            }

            Started?.Invoke(Current);
            return Current;
        }

        /// <summary>True when <paramref name="actor"/> may act on <paramref name="permission"/> in their own municipality's government (<see cref="GovernmentOf"/>; always, with no government running).</summary>
        public static bool Allows(int actor, string permission)
        {
            GovernanceState g = GovernmentOf(actor);
            return g == null || g.Allows(actor, permission);
        }

        /// <summary>True when <paramref name="actor"/> may act on <paramref name="permission"/> at <paramref name="place"/>: a district's number or a <see cref="GovernedPlace"/> value, in their own municipality's government (always, with no government running).</summary>
        public static bool AllowsAt(int actor, string permission, int place)
        {
            GovernanceState g = GovernmentOf(actor);
            return g == null || g.AllowsAt(actor, permission, place);
        }

        /// <summary>True when the local player may act on <paramref name="permission"/> somewhere (a territorial office: in its territory).</summary>
        public static bool LocalMay(string permission) => Allows(LocalPlayer, permission);

        public static void EndGame()
        {
            ClearNeighbours();
            Current = null;
            PendingLoad = null;
            LocalPlayer = GovernanceActors.LocalPlayer;
        }
    }
}
