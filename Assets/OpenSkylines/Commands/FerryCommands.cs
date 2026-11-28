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
    /// Opens a ferry line (issue #215) through piers at the given points, in
    /// order; the way over the water between them is found for its ferries'
    /// draught (<see cref="FerryRoute"/>); a pier by a port's ferry terminal or
    /// linkspan stands at its berth. The municipality pays for the piers it builds;
    /// refused, with <see cref="Reason"/>, when it cannot afford them or the
    /// line cannot run there.
    /// </summary>
    public sealed class AddFerryLineCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float3[] Piers;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Line { get; private set; }
        public int Number { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public AddFerryLineCommand(string type, IEnumerable<float3> piers)
            : this(type, piers, GameSession.IsScenarioEditor)
        {
        }

        public AddFerryLineCommand(string type, IEnumerable<float3> piers, bool editor)
        {
            Type = type;
            Piers = new List<float3>(piers).ToArray();
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            FerryType type = FerryCatalog.Type(Type);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (type != null && !Editor && budget != null && !budget.CanAfford(FerryEditor.BuildCents(entityManager, type, Piers)))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            Line = FerryEditor.AddLine(entityManager, Type, Piers, Editor, out string reason, out long cost);
            Reason = reason;
            if (Line == Entity.Null)
            {
                return;
            }

            Number = entityManager.GetComponentData<FerryLine>(Line).Number;
            CostCents = cost;
            if (cost > 0)
            {
                budget?.Pay("construction:transport", cost);
            }

            // A ferry line is a transit line too, for promises (issue #316).
            if (!Editor)
            {
                Core.Politics.PoliticsSession.Current?.ReportBuilt(Core.Politics.PromiseTags.Transit);
            }
        }
    }

    /// <summary>Closes a ferry line, by number.</summary>
    public sealed class RemoveFerryLineCommand : ISimCommand
    {
        public readonly int Number;

        public bool Removed { get; private set; }

        public RemoveFerryLineCommand(int number)
        {
            Number = number;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = FerryEditor.RemoveLine(entityManager, Number);
    }

    /// <summary>Sets a ferry line's colour on the map (0xRRGGBB; 0 for its number's).</summary>
    public sealed class SetFerryColourCommand : ISimCommand
    {
        public readonly int Number;
        public readonly int Colour;

        public bool Done { get; private set; }

        public SetFerryColourCommand(int number, int colour)
        {
            Number = number;
            Colour = colour;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Done = FerryEditor.SetColour(entityManager, Number, Colour);
    }

    /// <summary>
    /// Gives a ferry line a timetable, period by period for weekdays,
    /// Saturdays and Sundays (null: back to the default for its ferries). The
    /// fleet follows it: as many vessels as its busiest headway needs.
    /// </summary>
    public sealed class SetFerryTimetableCommand : ISimCommand
    {
        public readonly int Number;
        public readonly Timetable Timetable;

        public bool Done { get; private set; }

        public SetFerryTimetableCommand(int number, Timetable timetable)
        {
            Number = number;
            Timetable = timetable?.Clone();
        }

        public void Apply(EntityManager entityManager, ulong tick) => Done = FerryEditor.SetTimetable(entityManager, Number, Timetable);
    }
}
