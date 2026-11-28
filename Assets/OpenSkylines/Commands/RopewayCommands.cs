using System.Collections.Generic;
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
    /// Builds a cable car line (issue #196) through stations at the given
    /// points, in order; the towers go where the ground needs them
    /// (<see cref="RopewayLayout"/>). The municipality pays for it; refused,
    /// with <see cref="Reason"/>, when it cannot afford it or the line cannot
    /// be laid out there.
    /// </summary>
    public sealed class AddCableCarLineCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float3[] Stations;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Line { get; private set; }
        public int Number { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public AddCableCarLineCommand(string type, IEnumerable<float3> stations)
            : this(type, stations, GameSession.IsScenarioEditor)
        {
        }

        public AddCableCarLineCommand(string type, IEnumerable<float3> stations, bool editor)
        {
            Type = type;
            Stations = new List<float3>(stations).ToArray();
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            RopewayType type = RopewayCatalog.Type(Type);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (type != null && !Editor && budget != null)
            {
                RopewayLayout layout = RopewayEditor.Plan(type, Stations);
                if (layout.Ok && !budget.CanAfford(layout.BuildCents(type)))
                {
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Line = RopewayEditor.AddLine(entityManager, Type, Stations, Editor, out string reason, out long cost);
            Reason = reason;
            if (Line == Entity.Null)
            {
                return;
            }

            Number = entityManager.GetComponentData<CableCarLine>(Line).Number;
            CostCents = cost;
            if (cost > 0)
            {
                budget?.Pay("construction:transport", cost);
            }

            // A cable car is a transit line too, for promises (issue #316).
            if (!Editor)
            {
                Core.Politics.PoliticsSession.Current?.ReportBuilt(Core.Politics.PromiseTags.Transit);
            }
        }
    }

    /// <summary>Takes down a cable car line, by number.</summary>
    public sealed class RemoveCableCarLineCommand : ISimCommand
    {
        public readonly int Number;

        public bool Removed { get; private set; }

        public RemoveCableCarLineCommand(int number)
        {
            Number = number;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = RopewayEditor.RemoveLine(entityManager, Number);
    }

    /// <summary>Sets a cable car line's colour on the map (0xRRGGBB; 0 for its number's).</summary>
    public sealed class SetCableCarColourCommand : ISimCommand
    {
        public readonly int Number;
        public readonly int Colour;

        public bool Done { get; private set; }

        public SetCableCarColourCommand(int number, int colour)
        {
            Number = number;
            Colour = colour;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Done = RopewayEditor.SetColour(entityManager, Number, Colour);
    }
}
