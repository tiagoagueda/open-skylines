using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Economy;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Lays an oil pipeline (issue #255, <see cref="OilPipelines.Build"/>) of
    /// <see cref="Type"/> from <see cref="From"/> to <see cref="To"/>. Each end
    /// joins an end of a pipeline of the same product within
    /// <see cref="OilPipelines.SnapM"/>; an end at the map edge is an outside
    /// connection. The oil companies build and pay for it: the city grants the
    /// route, so it needs <c>planning.land_use_plan</c>. Refused, with
    /// <see cref="Reason"/>, off the map, for an unknown type or ends too close.
    /// </summary>
    public sealed class BuildOilPipelineCommand : ISimCommand
    {
        public readonly string Type;
        public readonly float2 From;
        public readonly float2 To;

        /// <summary>The segment laid, or null.</summary>
        public PipelineSegment Built { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public BuildOilPipelineCommand(string type, float2 from, float2 to)
        {
            Type = type;
            From = math.round(from);
            To = math.round(to);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap || !OnMap(From) || !OnMap(To))
            {
                Reason = Translations.Mark("That is off the map.");
                return;
            }

            Built = OilPipelineSession.Current.Build(Type, new MapPoint((int)From.x, (int)From.y), new MapPoint((int)To.x, (int)To.y), Today(entityManager), out string reason);
            Reason = reason;
        }

        static bool OnMap(float2 p)
        {
            float2 min = MapSession.Current.Definition.Min, max = MapSession.Current.Definition.Max;
            return p.x >= min.x && p.y >= min.y && p.x <= max.x && p.y <= max.y;
        }

        static long Today(EntityManager entityManager)
        {
            using EntityQuery query = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return query.TryGetSingleton(out SimClock clock) ? clock.DayNumber : 0;
        }
    }

    /// <summary>
    /// Takes out the oil pipeline segment <see cref="Id"/> (issue #255), or,
    /// with no id, the one nearest <see cref="Point"/> within
    /// <see cref="OilPipelines.PickM"/>. What was on its way through it still
    /// arrives. Needs <c>planning.land_use_plan</c>.
    /// </summary>
    public sealed class RemoveOilPipelineCommand : ISimCommand
    {
        public readonly int Id;
        public readonly float2 Point;

        /// <summary>The segment taken out, or 0.</summary>
        public int Removed { get; private set; }

        public string Reason { get; private set; }

        public RemoveOilPipelineCommand(int id)
        {
            Id = id;
        }

        public RemoveOilPipelineCommand(float2 point)
        {
            Point = math.round(point);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            OilPipelines pipelines = OilPipelineSession.Current;
            PipelineSegment s = Id != 0 ? pipelines.Get(Id) : pipelines.At(new MapPoint((int)Point.x, (int)Point.y));
            if (s == null || !pipelines.Remove(s.Id))
            {
                Reason = Translations.Mark("No oil pipeline there.");
                return;
            }

            Removed = s.Id;
        }
    }
}
