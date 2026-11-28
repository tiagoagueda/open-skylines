using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// The city's response to a river flood warning (issue #344): whether the
    /// gates of every flood wall and levee are closed when a flood is warned
    /// of, and opened again when it is over (<see cref="RiverFloods.CloseGates"/>,
    /// on in a new game). Needs what the flood walls need: <c>utilities.build</c>,
    /// or <c>state.grid</c> where the ruleset gives storm drainage to the state.
    /// </summary>
    public sealed class SetFloodResponseCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly bool CloseGates;

        public string Reason { get; private set; }

        public SetFloodResponseCommand(bool closeGates) => CloseGates = closeGates;

        public string PermissionIn(EntityManager em) => WaterworksCommandRules.BuildPermission(WallKind.FloodWall, WaterworksSession.StateOwned(WallKind.FloodWall));

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (RiverFloodSession.Current == null)
            {
                Reason = Translations.Mark("No map is open.");
                return;
            }

            RiverFloodSession.CloseGates = CloseGates;
        }
    }
}
