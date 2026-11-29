using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Economy
{
    /// <summary>
    /// Drives the economy from the simulation tick: starts it on the first
    /// tick of a game, charges construction spending to the budget, finds
    /// road links at the map edge, steps it once per calendar hour and turns
    /// its events into notifications. Runs on the main thread, after player
    /// commands, so economy commands apply before the hour's work.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class EconomySystem : SystemBase
    {
        readonly RoadEdgeConnections m_RoadLinks = new RoadEdgeConnections();
        double m_ChargedConstruction;

        /// <summary>
        /// Terraforming and road grading done but not charged to the budget yet,
        /// in cents (this system charges it at its next update): what an
        /// affordability check adds to the next cost (issue #547). 0 before the
        /// economy is connected, which counts construction only from then.
        /// </summary>
        public long UnchargedConstructionCents =>
            m_World == null || m_World != EconomySession.Current ? 0 : (long)math.round(math.max(0.0, GameSession.TerraformSpent - m_ChargedConstruction) * 100.0);

        uint m_RoadVersion = uint.MaxValue;
        long m_SyncedHour = long.MinValue;
        EconomyWorld m_World;
        EntityQuery m_Nodes;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            m_Nodes = GetEntityQuery(ComponentType.ReadOnly<RoadNode>());
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            EconomyWorld world = EconomySession.Current;
            if (world == null)
            {
                if (!EconomySession.CanStart)
                {
                    return;
                }

                world = EconomySession.Start(clock.WorldSeed, clock.CalendarMs, GameSetup.Current.Has(Cheats.UnlimitedMoney));
            }

            if (world != m_World)
            {
                // A new game, or one just loaded: connect it and count construction from here.
                m_World = world;
                EconomySession.Services.Connections ??= m_RoadLinks;
                // Districts' property tax policies (issue #319): the rate on homes and premises where they live.
                EconomySession.Services.TaxZones ??= new Core.Politics.Policies.PolicyTaxZones(DistrictAt);
                m_ChargedConstruction = GameSession.TerraformSpent;
                m_RoadVersion = uint.MaxValue;
                m_SyncedHour = long.MinValue;
            }

            // The unlimited-resources cheat lives in the game's setup (saved with it), so a loaded game keeps it too.
            world.UnlimitedResources = GameSetup.Current.Has(Cheats.UnlimitedResources);

            // The weather (simulated and saved, so it replays) slows farms and keeps shoppers in (issue #339).
            if (SystemAPI.TryGetSingleton(out Core.Sky.WeatherNow weather))
            {
                world.WeatherFieldWorkPermille = Core.Sky.WeatherEffects.FieldWorkPermille(weather.State);
                world.WeatherSpendingPermille = Core.Sky.WeatherEffects.DiscretionarySpendingPermille(weather.State);
                world.WeatherSeaWorkPermille = Core.Sky.WeatherEffects.SeaWorkPermille(weather.State);
            }
            else
            {
                world.WeatherFieldWorkPermille = 1000;
                world.WeatherSpendingPermille = 1000;
                world.WeatherSeaWorkPermille = 1000;
            }

            // Terraforming and road grading are paid from the municipal budget.
            double spent = GameSession.TerraformSpent;
            if (spent > m_ChargedConstruction)
            {
                world.Budget.Pay("construction:ground", (long)math.round((spent - m_ChargedConstruction) * 100.0));
                m_ChargedConstruction = spent;
            }

            if (SystemAPI.TryGetSingleton(out RoadNetwork network) && network.Version != m_RoadVersion)
            {
                m_RoadVersion = network.Version;
                UpdateRoadLinks();
            }

            long hour = EconomyMath.HourNumber(clock.CalendarMs);
            if (hour != m_SyncedHour)
            {
                // Tax rates live in the rule state, where SetTaxRateCommand puts the player's choice
                // (the state's taxes too, set in god mode, issue #329; their default until then).
                m_SyncedHour = hour;
                foreach (TaxRate t in world.Budget.Rules.Taxes)
                {
                    world.Budget.SyncTaxRate(t.Id, RulesStateAccess.TaxRateBp(EntityManager, t.Id, t.RateBp));
                }
            }

            // The neighbouring municipalities trade as regions, scaled by their figures (issue #304).
            SyncNeighbours(world);

            // The oil pipelines of the map open now (issue #255; a load or a new map replaces them).
            world.Services.Pipelines = OilPipelineSession.Current;

            world.Step(clock.CalendarMs);

            if (world.PendingEvents.Count > 0)
            {
                foreach (EconomyEvent e in world.DrainEvents())
                {
                    Post(clock.CalendarMs, e);
                }
            }
        }

        static void Post(long calendarMs, in EconomyEvent e)
        {
            var args = new object[e.Args.Length];
            for (int i = 0; i < args.Length; i++)
            {
                args[i] = e.Args[i] is string s ? Translations.T(s) : e.Args[i];
            }

            float3? where = null;
            if (e.Where is MapPoint p)
            {
                where = new float3(p.X, MapSession.GroundHeight(p.X, p.Z), p.Z);
            }

            NotificationFeed.Post(calendarMs, NotificationArea.Finance, (Importance)math.clamp(e.Importance, 0, 3),
                Translations.T(e.Title, args), e.Body == null ? null : Translations.T(e.Body, args), where, "finance", e.Alert);
        }

        /// <summary>The district at a place (0 for none, or with no map), for the districts' policies.</summary>
        static byte DistrictAt(MapPoint at)
        {
            if (!MapSession.HasMap) return 0;
            TerrainMap map = MapSession.Current;
            byte d = Core.Terrain.Layers.DistrictLayer.At(map, new float2(at.X, at.Z));
            return map.Districts.Contains(d) ? d : (byte)0;
        }

        /// <summary>Every road end within <see cref="RoadEdgeConnections.EdgeMargin"/> of the map edge is a link to the outside world.</summary>
        void UpdateRoadLinks()
        {
            var links = new List<ExternalLinkView>();
            TerrainMap map = MapSession.Current;
            if (map != null)
            {
                float halfW = map.Definition.Width * 0.5f, halfL = map.Definition.Length * 0.5f;
                using NativeArray<Entity> entities = m_Nodes.ToEntityArray(Allocator.Temp);
                using NativeArray<RoadNode> nodes = m_Nodes.ToComponentDataArray<RoadNode>(Allocator.Temp);
                for (int i = 0; i < nodes.Length; i++)
                {
                    float3 p = nodes[i].Position;
                    if (halfW - math.abs(p.x) > RoadEdgeConnections.EdgeMargin && halfL - math.abs(p.z) > RoadEdgeConnections.EdgeMargin)
                    {
                        continue;
                    }

                    links.Add(new ExternalLinkView
                    {
                        // The node's persistent id, the same after a load and on every machine (an entity's index is neither).
                        Id = (int)(Core.Saving.PersistentIds.Of(EntityManager, entities[i]) & int.MaxValue),
                        Mode = TransportMode.Road,
                        Position = new MapPoint((int)math.round(p.x), (int)math.round(p.z)),
                        RegionId = 0,
                        CapacityKgPerDay = 0,
                    });
                }
            }

            links.Sort((a, b) => a.Id.CompareTo(b.Id));
            m_RoadLinks.Set(links);
        }
    }

    /// <summary>Road links to the outside world, from the road network (until external connections exist as their own system).</summary>
    public sealed class RoadEdgeConnections : IExternalConnections
    {
        /// <summary>A road node this close to the map edge, in metres, leaves the map.</summary>
        public const float EdgeMargin = 40f;

        readonly List<ExternalLinkView> m_Links = new List<ExternalLinkView>();

        public int Version { get; private set; }

        public void Set(List<ExternalLinkView> links)
        {
            m_Links.Clear();
            m_Links.AddRange(links);
            Version++;
        }

        public void GetLinks(List<ExternalLinkView> into) => into.AddRange(m_Links);
    }
}
