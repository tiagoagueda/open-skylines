using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Politics;
using OpenSquare.Core.Transit;
using OpenSquare.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// Builds a monorail line (issue #199) through points in order: stations,
    /// and bends the beam curves round (<see cref="MonorailLayout"/>). The
    /// municipality pays for the beam, the piers, the stations and the trains;
    /// refused, with <see cref="Reason"/>, when it cannot afford it or the line
    /// cannot be laid out there.
    /// </summary>
    public sealed class AddMonorailLineCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float3[] Points;

        /// <summary>Whether each point is a station (false: a bend).</summary>
        public readonly bool[] Stations;

        /// <summary>Trains to buy for it; 0 for the default for its length.</summary>
        public readonly int Trains;

        [Net.RulesOnly] public readonly bool Editor;

        public Entity Line { get; private set; }
        public int Number { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public AddMonorailLineCommand(string type, IEnumerable<float3> points, IEnumerable<bool> stations, int trains = 0)
            : this(type, points, stations, trains, GameSession.IsScenarioEditor)
        {
        }

        public AddMonorailLineCommand(string type, IEnumerable<float3> points, IEnumerable<bool> stations, int trains, bool editor)
        {
            Type = type;
            Points = new List<float3>(points).ToArray();
            Stations = stations == null ? null : new List<bool>(stations).ToArray();
            Trains = trains;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            MonorailType type = MonorailCatalog.Type(Type);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (type != null && !Editor && budget != null)
            {
                MonorailLayout layout = MonorailEditor.Plan(type, Points, Stations);
                if (layout.Ok && !budget.CanAfford(layout.BuildCents(type, MonorailEditor.TrainsFor(type, layout.SectionMetres, Trains))))
                {
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Line = MonorailEditor.AddLine(entityManager, Type, Points, Stations, Trains, Editor, out string reason, out long cost);
            Reason = reason;
            if (Line == Entity.Null)
            {
                return;
            }

            Number = entityManager.GetComponentData<MonorailLine>(Line).Number;
            CostCents = cost;
            if (cost > 0 && budget != null)
            {
                budget.Pay("construction:transport", cost);
                float3 mid = Points.Length > 0 ? Points[Points.Length / 2] : default;
                budget.ReportProject(cost, PlaceUtilityFacilityCommand.SiteOf(type?.Name, mid.x, mid.z), ProjectTags.Transport, ProjectTags.Transit);
            }

            // A monorail is a transit line too, for promises (issue #316).
            if (!Editor)
            {
                PoliticsSession.Current?.ReportBuilt(PromiseTags.Transit);
            }
        }
    }

    /// <summary>Takes down a monorail line, by number.</summary>
    public sealed class RemoveMonorailLineCommand : ISimCommand
    {
        public readonly int Number;

        public bool Removed { get; private set; }

        public RemoveMonorailLineCommand(int number)
        {
            Number = number;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = MonorailEditor.RemoveLine(entityManager, Number);
    }

    /// <summary>
    /// Sets how many trains a monorail line runs (between one and what its
    /// signalling allows). New trains are bought (refused, with
    /// <see cref="Reason"/>, when the city cannot afford them); trains taken
    /// off bring nothing back.
    /// </summary>
    public sealed class SetMonorailTrainsCommand : ISimCommand
    {
        public readonly int Number;
        public readonly int Trains;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>The trains the line has now (0: no such line).</summary>
        public int Result { get; private set; }

        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public SetMonorailTrainsCommand(int number, int trains)
            : this(number, trains, GameSession.IsScenarioEditor)
        {
        }

        public SetMonorailTrainsCommand(int number, int trains, bool editor)
        {
            Number = number;
            Trains = trains;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Entity e = MonorailEditor.FindLine(entityManager, Number);
            if (e == Entity.Null)
            {
                Reason = Translations.Mark("There is no such monorail.");
                return;
            }

            MonorailLine line = entityManager.GetComponentData<MonorailLine>(e);
            MonorailType type = MonorailCatalog.Type(line.TypeId);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (type != null && !Editor && budget != null)
            {
                int wanted = MonorailEditor.TrainsFor(type, MonorailLayout.Of(MonorailEditor.Supports(entityManager, e)).SectionMetres, math.max(1, Trains));
                long price = math.max(0, wanted - line.Trains) * type.TrainCents;
                if (price > 0 && !budget.CanAfford(price))
                {
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Result = MonorailEditor.SetTrains(entityManager, Number, Trains, out int bought);
            if (type != null && bought > 0 && !Editor)
            {
                CostCents = bought * type.TrainCents;
                budget?.Pay("construction:transport", CostCents);
            }
        }
    }

    /// <summary>Sets a monorail line's colour on the map (0xRRGGBB; 0 for its number's).</summary>
    public sealed class SetMonorailColourCommand : ISimCommand
    {
        public readonly int Number;
        public readonly int Colour;

        public bool Done { get; private set; }

        public SetMonorailColourCommand(int number, int colour)
        {
            Number = number;
            Colour = colour;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Done = MonorailEditor.SetColour(entityManager, Number, Colour);
    }
}
