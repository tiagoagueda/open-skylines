using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Paints a zone (or removes zoning, with a null id) within a radius. Only
    /// cells where the land-use plan allows the zone change.
    /// </summary>
    public sealed class PaintZoneCommand : ISimCommand
    {
        public const float MaxRadius = 1000f;

        public readonly float2 Centre;
        public readonly float Radius;

        /// <summary>Zone id from the ruleset, or null to remove zoning.</summary>
        public readonly string ZoneId;

        /// <summary>Cells changed when applied; -1 when the zone id is unknown, -2 when the scenario has not unlocked it yet.</summary>
        public int CellsChanged { get; private set; }

        public PaintZoneCommand(float2 centre, float radius, string zoneId)
        {
            Centre = centre;
            Radius = math.clamp(radius, 1f, MaxRadius);
            ZoneId = zoneId;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            ZoneRules zone = null;
            if (ZoneId != null && (zone = ZoneCatalog.Find(ZoneId)) == null)
            {
                CellsChanged = -1;
                return;
            }

            if (zone != null && !Core.Rules.RulesStateAccess.IsUnlocked(entityManager, Core.Rules.Features.ZonePrefix + zone.Id))
            {
                CellsChanged = -2;
                return;
            }

            CellsChanged = ZoningMap.Paint(MapSession.Current, Centre, Radius, zone);
        }
    }

    /// <summary>
    /// Changes the land-use plan within a radius. In a game only a political
    /// decision may do this (<see cref="PlanAuthority.Politics"/>); the scenario
    /// editor may always. Zoning the new plan no longer allows is cleared;
    /// standing buildings stay.
    /// </summary>
    public sealed class ChangeLandUsePlanCommand : ISimCommand
    {
        public readonly float2 Centre;
        public readonly float Radius;
        public readonly LandUse Use;
        public readonly PlanAuthority Authority;

        /// <summary>Whether the change was made in the scenario editor, captured when the command was made so replays agree.</summary>
        public readonly bool InScenarioEditor;

        /// <summary>Plan cells changed; -1 when the change was refused.</summary>
        public int CellsChanged { get; private set; }

        public ChangeLandUsePlanCommand(float2 centre, float radius, LandUse use, PlanAuthority authority)
            : this(centre, radius, use, authority, GameSession.IsScenarioEditor)
        {
        }

        public ChangeLandUsePlanCommand(float2 centre, float radius, LandUse use, PlanAuthority authority, bool inScenarioEditor)
        {
            Centre = centre;
            Radius = math.clamp(radius, 1f, PaintZoneCommand.MaxRadius);
            Use = use;
            Authority = authority;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            CellsChanged = LandUsePlanning.Change(MapSession.Current, Centre, Radius, Use, Authority, InScenarioEditor);
        }
    }

    /// <summary>
    /// Starts a building on the free plot under a point: generated from the
    /// zone's rules, placed at once, finished after its build time. Addressed
    /// by position so replays do not depend on entity ids.
    /// </summary>
    public sealed class PlaceBuildingCommand : ISimCommand
    {
        public readonly float2 Point;

        public Entity Placed { get; private set; }

        public PlaceBuildingCommand(float2 point) => Point = point;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TerrainMap map = MapSession.Current;
            PlotLayout layout = PlotService.Get(entityManager, map);
            if (layout == null)
            {
                return;
            }

            int index = layout.PlotAt(Point);
            if (index < PlotService.OccupiedCount)
            {
                return;
            }

            using EntityQuery query = entityManager.CreateEntityQuery(typeof(SimClock));
            SimClock clock = query.GetSingleton<SimClock>();
            Placed = BuildingPlacement.Place(entityManager, layout.Plots[index], clock, map);
        }
    }

    /// <summary>Starts demolishing the building or building site under a point (it comes down over real time; see BuildingPlacement.Demolish).</summary>
    public sealed class DemolishBuildingCommand : ISimCommand
    {
        public readonly float2 Point;

        public bool Removed { get; private set; }

        public DemolishBuildingCommand(float2 point) => Point = point;

        public void Apply(EntityManager entityManager, ulong tick) =>
            Removed = BuildingPlacement.Demolish(entityManager, Point);
    }
}

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Cheat and developer demo: moves every building site back in time by a
    /// random number of days up to a maximum (one seeded stream), so some
    /// finish at once and the rest are part-built. Construction otherwise
    /// always takes its real time. Demolition sites move too, after the
    /// building sites, so a demo shows every stage of both.
    /// </summary>
    public sealed class AdvanceConstructionCommand : ISimCommand
    {
        public const uint Stream = 0x7A0E1003u;

        public readonly int MaxDays;

        public int SitesMoved { get; private set; }

        public AdvanceConstructionCommand(int maxDays) => MaxDays = maxDays;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            using EntityQuery clockQuery = entityManager.CreateEntityQuery(typeof(SimClock));
            if (!clockQuery.TryGetSingleton(out SimClock clock) || MaxDays <= 0) return;

            using EntityQuery query = entityManager.CreateEntityQuery(typeof(Building), typeof(UnderConstruction));
            using var entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
            var order = new System.Collections.Generic.List<(ulong key, Entity entity)>();
            foreach (Entity e in entities) order.Add((entityManager.GetComponentData<Building>(e).PlotKey, e));
            order.Sort((a, b) => a.key.CompareTo(b.key));

            Random random = SimRandom.ForTick(clock.WorldSeed, Stream, tick);
            foreach (var (_, e) in order)
            {
                UnderConstruction site = entityManager.GetComponentData<UnderConstruction>(e);
                long shift = random.NextInt(0, MaxDays + 1) * Core.Calendar.GameCalendar.MsPerDay;
                site.StartMs -= shift;
                site.EndMs -= shift;
                entityManager.SetComponentData(e, site);
                SitesMoved++;
            }

            using EntityQuery demolitions = entityManager.CreateEntityQuery(typeof(Building), typeof(UnderDemolition));
            using var doomed = demolitions.ToEntityArray(Unity.Collections.Allocator.Temp);
            order.Clear();
            foreach (Entity e in doomed) order.Add((entityManager.GetComponentData<Building>(e).PlotKey, e));
            order.Sort((a, b) => a.key.CompareTo(b.key));
            foreach (var (_, e) in order)
            {
                UnderDemolition work = entityManager.GetComponentData<UnderDemolition>(e);
                long days = (work.EndMs - work.StartMs) / Core.Calendar.GameCalendar.MsPerDay;
                long shift = random.NextInt(0, (int)math.min(MaxDays, days) + 1) * Core.Calendar.GameCalendar.MsPerDay;
                work.StartMs -= shift;
                work.EndMs -= shift;
                entityManager.SetComponentData(e, work);
                SitesMoved++;
            }
        }
    }
}
