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
    /// Lays a ski run (issue #426) from its top through the given points to
    /// its foot, with or without snowmaking; graded by its steepest stretch
    /// (<see cref="SkiRuns.Lay"/>). The municipality pays for it; refused,
    /// with <see cref="Reason"/>, when it cannot afford it or the run cannot be laid there.
    /// </summary>
    public sealed class AddSkiRunCommand : ISimCommand
    {
        public readonly float3[] Points;
        public readonly bool Snowmaking;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Run { get; private set; }
        public int Number { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public AddSkiRunCommand(IEnumerable<float3> points, bool snowmaking)
            : this(points, snowmaking, GameSession.IsScenarioEditor)
        {
        }

        public AddSkiRunCommand(IEnumerable<float3> points, bool snowmaking, bool editor)
        {
            // A peer's command is bounded like the tool's: no more points than a run may have.
            var list = new List<float3>();
            if (points != null)
            {
                foreach (float3 p in points)
                {
                    if (list.Count > SkiRuns.MaxPoints) break;
                    list.Add(p);
                }
            }

            Points = list.ToArray();
            Snowmaking = snowmaking;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (!Editor && budget != null)
            {
                SkiRuns.Plan plan = SkiRunEditor.Plan(Points, Snowmaking);
                if (plan.Ok && !budget.CanAfford(plan.BuildCents))
                {
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Run = SkiRunEditor.AddRun(entityManager, Points, Snowmaking, Editor, out string reason, out long cost);
            Reason = reason;
            if (Run == Entity.Null)
            {
                return;
            }

            Number = entityManager.GetComponentData<SkiRun>(Run).Number;
            CostCents = cost;
            if (cost > 0)
            {
                budget?.Pay("construction:transport", cost);
            }
        }
    }

    /// <summary>Removes a ski run, by number.</summary>
    public sealed class RemoveSkiRunCommand : ISimCommand
    {
        public readonly int Number;

        public bool Removed { get; private set; }

        public RemoveSkiRunCommand(int number)
        {
            Number = number;
        }

        public void Apply(EntityManager entityManager, ulong tick) => Removed = SkiRunEditor.RemoveRun(entityManager, Number);
    }
}
