using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Sky;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets how many ploughs and gritters the city keeps for the winter
    /// (<see cref="WinterServiceLevel"/>): a service level, so it needs the
    /// <see cref="Permissions.ServicesLevel"/> permission. The fleet's monthly
    /// cost follows from the next tick (<see cref="RoadSnowSystem"/>).
    /// </summary>
    public sealed class SetWinterServiceCommand : ISimCommand, IGovernedCommand
    {
        public readonly WinterServiceLevel Level;

        public SetWinterServiceCommand(WinterServiceLevel level)
        {
            Level = level > WinterServiceLevel.Full ? WinterServiceLevel.Full : level;
        }

        public string Permission => Permissions.ServicesLevel;

        public void Apply(EntityManager entityManager, ulong tick) => RoadSnowSession.Level = Level;
    }
}
