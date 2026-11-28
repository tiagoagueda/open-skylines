using OpenSkylines.Core;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Builds an irrigation scheme (issue #398): an outlet at dam
    /// <see cref="DamId"/> (or a river intake at the canal's first point) and
    /// the main canal along <see cref="Canal"/>; farm fields within
    /// <see cref="ServeM"/> of it are its district. Paid from the water
    /// sources' budget (<see cref="Irrigation.CostCents"/>); its upkeep is a
    /// monthly cost and the farms pay a fee for the water.
    /// </summary>
    public sealed class BuildIrrigationCommand : ISimCommand, IGovernedCommand
    {
        public readonly IrrigationSource Source;
        public readonly int DamId;
        public readonly float2[] Canal;
        public readonly float ServeM;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>The scheme built, 0 until applied or when refused.</summary>
        public int Built { get; private set; }

        public string Reason { get; private set; }
        public long CostCents { get; private set; }
        public bool Done => Built != 0 || Reason != null;

        public string Permission => Permissions.UtilitiesBuild;

        public BuildIrrigationCommand(IrrigationSource source, int damId, float2[] canal, float serveM = 0f)
        {
            Source = source;
            DamId = damId;
            Canal = canal != null ? (float2[])canal.Clone() : null;
            ServeM = serveM;
            Editor = GameSession.IsScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            IrrigationScheme planned = IrrigationSession.Plan(Source, DamId, Canal, ServeM, out string reason);
            if ((Reason = reason) != null) return;
            if ((Reason = PlaceUtilityFacilityCommand.CannotAfford(entityManager, UtilityLayer.WaterSources, planned.CostCents, Editor)) != null) return;

            long day = 0;
            using (EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                if (q.CalculateEntityCount() == 1) day = q.GetSingleton<SimClock>().DayNumber;
            }

            Built = IrrigationSession.Build(planned, day).Id;
            CostCents = PlaceUtilityFacilityCommand.Charge(entityManager, UtilityLayer.WaterSources, planned.CostCents, Editor);
        }
    }

    /// <summary>Removes irrigation scheme <see cref="Id"/> (issue #398) and its draw on the dam.</summary>
    public sealed class RemoveIrrigationCommand : ISimCommand, IGovernedCommand
    {
        public readonly int Id;

        public bool Removed { get; private set; }
        public string Reason { get; private set; }

        public string Permission => Permissions.UtilitiesRemove;

        public RemoveIrrigationCommand(int id)
        {
            Id = id;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Removed = IrrigationSession.Remove(Id);
            if (!Removed) Reason = Translations.Mark("No irrigation scheme there.");
        }
    }
}
