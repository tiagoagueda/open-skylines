using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Underground;
using OpenSquare.Simulation.Underground;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Commands
{
    /// <summary>
    /// Builds a utility gallery (a walk-through tunnel for pipes and cables)
    /// from one point to another, dug as cut and cover under whatever is there.
    /// Each end starts at a road junction or another gallery's end within
    /// reach. The municipality pays: the box, by the ground it is dug in, and
    /// moving the buried lines in its way. Refused, with <see cref="Reason"/>,
    /// when too short, off the map, under water, or into a basement, car park,
    /// tunnel or another gallery.
    /// </summary>
    public sealed class BuildUtilityGalleryCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float3 From;
        public readonly float3 To;
        [Net.RulesOnly] public readonly bool Editor;

        public Entity Built { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public BuildUtilityGalleryCommand(string type, float3 from, float3 to) : this(type, from, to, GameSession.IsScenarioEditor)
        {
        }

        public BuildUtilityGalleryCommand(string type, float3 from, float3 to, bool editor)
        {
            Type = type;
            From = from;
            To = to;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            GalleryType type = UtilityGalleries.Type(Type);
            float3 a = UtilityGalleryEditor.SnapEnd(entityManager, From), b = UtilityGalleryEditor.SnapEnd(entityManager, To);
            if ((Reason = UtilityGalleryEditor.Check(entityManager, type, a, b, Editor, out long estimate)) != null)
            {
                return;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (!Editor && estimate > 0 && budget != null && !budget.CanAfford(estimate))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            Built = UtilityGalleryEditor.Build(entityManager, type, From, To, Editor, out string reason, out long cost);
            Reason = reason;
            if (Built == Entity.Null || Editor || cost <= 0)
            {
                return;
            }

            CostCents = cost;
            GameSession.UtilitySpent += cost / 100.0;
            if (budget != null)
            {
                budget.Pay("construction:utilities", cost);
                budget.ReportProject(cost, new ProjectSite(type.Name, (From.x + To.x) * 0.5f, (From.z + To.z) * 0.5f), ProjectTags.Utilities);   // what and where (#762)
            }
        }
    }

    /// <summary>Removes the utility gallery nearest a point, once no lines run in it. Addressed by position so replays do not depend on entity ids.</summary>
    public sealed class RemoveUtilityGalleryCommand : ISimCommand
    {
        public readonly float3 Point;
        public readonly float Radius;

        public bool Removed { get; private set; }
        public string Reason { get; private set; }

        public RemoveUtilityGalleryCommand(float3 point, float radius = 6f)
        {
            Point = point;
            Radius = radius;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Reason = UtilityGalleryEditor.Remove(entityManager, Point, Radius, out bool removed);
            Removed = removed;
        }
    }
}
