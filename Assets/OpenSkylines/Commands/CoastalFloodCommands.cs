using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Simulation.Disasters;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Orders the low coast evacuated for a coastal flood (issue #345): the
    /// households living below the forecast peak go to shelters until the
    /// water has gone, the city paying their keep (<see cref="CoastalFloodSession.ShelterLine"/>),
    /// and they take a little more of what they own with them. <see cref="DisasterId"/>
    /// 0 is the first coastal flood coming or striking. Civil protection is a
    /// municipal service: it needs <see cref="Core.Politics.Permissions.ServicesLevel"/>.
    /// </summary>
    public sealed class EvacuateCoastCommand : ISimCommand
    {
        public readonly int DisasterId;

        public bool Done { get; private set; }
        public string Reason { get; private set; }

        public EvacuateCoastCommand(int disasterId = 0) => DisasterId = disasterId;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            using EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            long now = q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs : 0;
            Disaster d = CoastalFloodSession.Find(DisasterId);
            if (d == null)
            {
                Reason = Translations.Mark("No coastal flood is coming.");
                return;
            }

            Done = CoastalFloodSession.Evacuate(entityManager, d.Id, now);
            if (!Done) Reason = Translations.Mark("The coast is already evacuated, or the water has gone.");
        }
    }

    /// <summary>
    /// Sets how big storm surges get on the map's sea (issue #345,
    /// <see cref="SurgeClimate"/>): a scenario's or the console's setting,
    /// not a player's action. Null is the map's own climate.
    /// </summary>
    public sealed class SetSurgeClimateCommand : ISimCommand
    {
        public readonly SurgeClimate? Climate;

        public SetSurgeClimateCommand(SurgeClimate? climate) => Climate = climate;

        public void Apply(EntityManager entityManager, ulong tick) => CoastalFloodSession.SetClimate(Climate);
    }
}
