using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Builds a hot-air balloon field or an airship mast and hangar (issue
    /// #222) with its middle at <see cref="Position"/>, its long side along
    /// <see cref="Heading"/> (radians about the vertical, 0 along +Z). The
    /// municipality pays for it; refused, with <see cref="Reason"/>, when it
    /// cannot afford it or the site cannot stand there.
    /// </summary>
    public sealed class AddAirTourSiteCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float3 Position;
        public readonly float Heading;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Site { get; private set; }
        public int Number { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public AddAirTourSiteCommand(string type, float3 position, float heading)
            : this(type, position, heading, GameSession.IsScenarioEditor)
        {
        }

        public AddAirTourSiteCommand(string type, float3 position, float heading, bool editor)
        {
            Type = type;
            Position = position;
            Heading = heading;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            AirTourType type = AirTourCatalog.Type(Type);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (type != null && !Editor && budget != null && !budget.CanAfford(type.BuildCents))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            Site = AirTourEditor.AddSite(entityManager, Type, Position, Heading, Editor, out string reason, out long cost);
            Reason = reason;
            if (Site == Entity.Null)
            {
                return;
            }

            Number = entityManager.GetComponentData<AirTourSite>(Site).Number;
            CostCents = cost;
            if (cost > 0)
            {
                budget?.Pay("construction:transport", cost);
            }
        }
    }

    /// <summary>Takes down a balloon field or airship mast, by number.</summary>
    public sealed class RemoveAirTourSiteCommand : ISimCommand
    {
        public readonly int Number;

        public bool Removed { get; private set; }

        public RemoveAirTourSiteCommand(int number)
        {
            Number = number;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = AirTourEditor.RemoveSite(entityManager, Number);
    }
}
