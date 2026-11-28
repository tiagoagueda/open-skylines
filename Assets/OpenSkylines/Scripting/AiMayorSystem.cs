using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// The AI mayor acts on its agenda (issue #317, docs/POLITICS.md "The AI
    /// mayor"). While the player is in opposition, on the second day of each
    /// month (a day after the month's service assignment) it builds at most
    /// one thing <see cref="PoliticsWorld.MayorAgenda"/> asks for, as
    /// <see cref="MayorPlanner"/> ranks it: social housing it promised, or a
    /// public service building where homes go unserved (promised parks and
    /// schools first, then what its party line weighs). It issues the same
    /// commands the player would, as <see cref="GovernanceActors.Ai"/>, so the
    /// head office's permissions, the money and the site rules apply; a
    /// building of the same category put up in the last month holds it back.
    /// Everything it reads is saved simulation state, so it keeps no state of
    /// its own and replays and loads decide the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(GovernanceSystem))]
    public partial class AiMayorSystem : SystemBase
    {
        /// <summary>The day of the month the AI mayor builds.</summary>
        public const int BuildDayOfMonth = 2;

        /// <summary>A category the city built for this recently waits for the next assignment.</summary>
        public const int RecentBuildDays = 30;

        /// <summary>At most this many needs are tried in a month before giving up.</summary>
        public const int NeedsTried = 3;

        /// <summary>The steepest site, as the placement tool's (<c>ServicePlacement.MaxSlope</c>).</summary>
        const float MaxSlope = 0.20f;

        const float StandInSize = 20f;

        // Commands sent and not yet heard back from: only for the timeline, so not saved.
        readonly List<(ISimCommand command, string what)> m_Sent = new List<(ISimCommand, string)>();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            ReportSent(clock.CalendarMs);
            if (!clock.StartedNewDay || GameSession.IsScenarioEditor)
            {
                return;
            }

            PoliticsWorld politics = PoliticsSession.Current;
            if (politics == null || !politics.Started || politics.MayorParty == null)
            {
                return;
            }

            // A mayor who dropped out of a live game (issue #376): the AI mayor governs for them by their party's line,
            // and decides what is the mayor's to decide before it lapses.
            bool covering = politics.PlayerIsMayor && GovernanceSession.Current != null && GovernanceSession.Current.HeadCovered;
            if (covering)
            {
                foreach (Proposal p in AiCover.DecisionsDue(politics))
                {
                    CommandQueue.Enqueue(new DecideProposalCommand(p.Id, AiCover.Approves(politics, p)), GovernanceActors.Ai);
                }
            }

            if (clock.Date.Day != BuildDayOfMonth || (politics.PlayerIsMayor && !covering))
            {
                return;
            }

            Act(EntityManager, politics, (int)clock.DayNumber, covering ? AiCover.Agenda(politics) : politics.MayorAgenda);
        }

        void Act(EntityManager em, PoliticsWorld politics, int today, IReadOnlyList<string> agenda)
        {
            Ideology stance = MayorPlanner.StanceOf(agenda);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            long money = budget?.BalanceCents ?? long.MaxValue;
            bool unlimited = budget == null || budget.UnlimitedMoney;
            List<ServiceSite> sites = ServiceMonthSystem.Sites(em);

            List<string> promised = MayorPlanner.PromisedBuilds(agenda);
            if (promised.Contains(MayorPlanner.SocialHousing) && TrySocialHousing(em, sites, stance, money, unlimited))
            {
                return;
            }

            // Promised roads and lines (issue #579): one thing a month, as for the rest.
            if ((promised.Contains(PromiseTags.Road) && TryRoad(em)) || (promised.Contains(PromiseTags.Transit) && TryTransit(em, politics)))
            {
                return;
            }

            ServiceRegistry registry = ServiceRegistry.Current;
            ServiceCoverageMap coverage = ServiceBuildings.Coverage(em);
            List<ServiceBuilding> buildings = ServiceBuildings.All(em);
            var recent = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (ServiceBuilding b in buildings)
            {
                if (today - b.BuiltDay < RecentBuildDays && registry.Find(b.TypeKey) is ServiceType t) recent.Add(t.CategoryId);
            }

            // A building already put to politics waits for its vote.
            foreach (Proposal p in politics.Proposals)
            {
                if (p.IsOpen && p.Payload is PlaceServiceBuildingCommand pending && (registry.Find(pending.Service) ?? registry.ForAsset(pending.Service)) is ServiceType t)
                {
                    recent.Add(t.CategoryId);
                }
            }

            List<MayorNeed> needs = MayorPlanner.Needs(registry, sites, (s, category) => coverage.ServedBy(s.X, s.Z, category) != 0, agenda,
                t => !recent.Contains(t.CategoryId) && Buildable(em, t));
            for (int n = 0; n < needs.Count && n < NeedsTried; n++)
            {
                if (TryBuild(em, politics, registry, coverage, buildings, sites, needs[n], stance, money, unlimited))
                {
                    return;
                }
            }

            // Nothing of its own to build: it asks the state for what the state runs and homes lack (issue #579).
            TryLobbyForStateService(politics, registry, coverage, sites);
        }

        bool TryBuild(EntityManager em, PoliticsWorld politics, ServiceRegistry registry, ServiceCoverageMap coverage, List<ServiceBuilding> buildings, List<ServiceSite> sites,
            MayorNeed need, Ideology stance, long money, bool unlimited)
        {
            var types = new List<ServiceType>();
            foreach (ServiceType t in registry.TypesOf(need.CategoryId))
            {
                if (Buildable(em, t)) types.Add(t);
            }

            if (types.Count == 0) return false;
            ServiceType probe = types[0];
            float radius = probe.RangeMetres * 0.5f;
            if (!MayorPlanner.TryPickCentre(sites, s => coverage.ServedBy(s.X, s.Z, need.CategoryId) == 0, probe.Demand, radius, out float cx, out float cz, out int reached))
            {
                return false;
            }

            ServiceType type = MayorPlanner.PickType(types, reached, t => ServiceOwnership.CityCost(t.CategoryId, t.BuildCostCents), money, stance, unlimited);
            if (type == null) return false;
            CatalogAsset asset = AssetOf(type);
            float3 size = SizeOf(asset);
            foreach ((float x, float z) in MayorPlanner.SpotsAround(cx, cz, math.max(size.x, size.z)))
            {
                var position = new float2(x, z);
                float yaw = RoadHeading(em, position, size.z) ?? 0f;
                if (CheckSite(em, buildings, size, position, yaw) != null) continue;
                // The asset's full id names both the service and the model; a type with no model goes by its own id.
                string service = asset != null && registry.ForAsset(asset.FullId) == type ? asset.FullId : type.Id;
                // The mayor's office asks consent itself (the command would ask it for the player's party):
                // within its own tier it builds at once, above it the works go to politics as the mayor's.
                var approved = new PlaceServiceBuildingCommand(service, position, yaw, false, approved: true);
                long cost = ServiceOwnership.CityCost(type.CategoryId, type.BuildCostCents);
                if (PublicWorks.MayorsOwn(politics, -1, cost)
                    || PoliticsSession.Gate(PublicWorks.Request(politics.MayorPartyId, type.Name, cost, x, z, 300, approved), out _))
                {
                    Send(approved, Translations.T("The mayor builds: {0}", type.Name));
                }

                return true;
            }

            return false;
        }

        bool TrySocialHousing(EntityManager em, List<ServiceSite> sites, Ideology stance, long money, bool unlimited)
        {
            SocialHousingRules rules = SocialHousingRules.Current;
            if (rules == null || !rules.PlayerRuns) return false;
            foreach (ServiceSite s in MayorPlanner.SocialHousingCandidates(sites))
            {
                var point = new float2(s.X, s.Z);
                Entity building = SocialHousingOps.BuildingAt(em, point);
                if (SocialHousingOps.CheckBuilding(em, building, out int homeId, out OpenSkylines.Core.Zoning.Building b) != null || SocialHousingOps.Contains(em, homeId)) continue;
                long cost = rules.MunicipalShare(rules.PriceCents(b.HousingArea));
                if (!unlimited && cost > 0 && money - cost < MayorPlanner.ReserveCents(stance, cost)) continue;
                Send(new TakeIntoSocialHousingCommand(point, false), Translations.T("The mayor takes homes into social housing"));
                return true;
            }

            return false;
        }

        void Send(ISimCommand command, string what)
        {
            CommandQueue.Enqueue(command, GovernanceActors.Ai);
            m_Sent.Add((command, what));
        }

        /// <summary>Posts what the mayor built once its command was carried out.</summary>
        void ReportSent(long calendarMs)
        {
            for (int i = m_Sent.Count - 1; i >= 0; i--)
            {
                (ISimCommand command, string what) = m_Sent[i];
                bool done;
                float3? at = null;
                switch (command)
                {
                    case PlaceServiceBuildingCommand place:
                        done = place.Placed != 0;
                        if (done) at = new float3(place.Position.x, MapSession.GroundHeight(place.Position.x, place.Position.y), place.Position.y);
                        else if (place.Reason != null) { m_Sent.RemoveAt(i); continue; }
                        break;
                    case TakeIntoSocialHousingCommand take:
                        done = take.HomeId >= 0;
                        if (!done && take.Reason != null) { m_Sent.RemoveAt(i); continue; }
                        break;
                    default:
                        done = true;
                        break;
                }

                if (!done)
                {
                    // Refused (applied without a result, or by the office's permissions while nothing is left to apply), or not applied yet.
                    if (InHistory(command) || CommandQueue.PendingCount == 0) m_Sent.RemoveAt(i);
                    continue;
                }

                NotificationFeed.Post(calendarMs, NotificationArea.Politics, Importance.Info, what, null, at, "politics");
                m_Sent.RemoveAt(i);
            }
        }

        static bool InHistory(ISimCommand command)
        {
            IReadOnlyList<CommandQueue.Entry> history = CommandQueue.History;
            for (int i = history.Count - 1; i >= CommandQueue.HistoryStart && i >= history.Count - 64; i--)
            {
                if (ReferenceEquals(history[i].Command, command)) return true;
            }

            return false;
        }

        /// <summary>Whether the mayor may put up a type: the city runs it, the scenario has unlocked it and it has a model on offer (or needs none).</summary>
        static bool Buildable(EntityManager em, ServiceType type)
        {
            if (type == null || !ServiceOwnership.PlayerRuns(type.CategoryId)) return false;
            if (!RulesStateAccess.IsUnlocked(em, Features.Service(type.CategoryId))) return false;
            // A contested project (a landfill) is never the AI's idea: it waits for someone to propose it.
            if (ContestedProjects.Listed(ContestedProjects.OfService(type.Id))) return false;
            if (type.Demand != ServiceDemand.Residents && type.Demand != ServiceDemand.Households && type.Demand != ServiceDemand.Pupils
                && type.Demand != ServiceDemand.PrimaryPupils && type.Demand != ServiceDemand.SecondaryPupils && type.Demand != ServiceDemand.Students
                && type.Demand != ServiceDemand.Infants)
            {
                return false; // city-wide services (courts, cemeteries, sorting, waste) are not about homes
            }

            return type.AssetIds.Count == 0 || AssetOf(type) != null;
        }

        /// <summary>The first of a type's models the catalog has and the calendar offers, as the placement tool picks it.</summary>
        static CatalogAsset AssetOf(ServiceType type)
        {
            AssetCatalog catalog = AssetCatalog.Current;
            if (catalog == null) return null;
            foreach (string id in type.AssetIds)
            {
                CatalogAsset a = catalog.Find(id) ?? catalog.FindLoose(id);
                if (a != null && AssetCalendar.Offered(a)) return a;
            }

            return null;
        }

        static float3 SizeOf(CatalogAsset asset)
        {
            AssetDefinition d = asset?.Definition;
            if (d == null || d.WidthMetres <= 0 || d.DepthMetres <= 0) return new float3(StandInSize, 8f, StandInSize);
            return new float3((float)d.WidthMetres, (float)math.max(3.0, d.HeightMetres), (float)d.DepthMetres);
        }

        static Rect2 Footprint(float3 size, float2 position, float yawDegrees)
        {
            float a = math.radians(yawDegrees);
            return new Rect2(position, new float2(math.sin(a), math.cos(a)), new float2(size.x, size.z) * 0.5f);
        }

        /// <summary>The heading that turns the front to the nearest road within reach, or null.</summary>
        static float? RoadHeading(EntityManager em, float2 position, float depth)
        {
            var p = new float3(position.x, 0f, position.y);
            Entity segment = RoadNetworkEditor.FindSegment(em, p, depth * 0.5f + TransportEditor.EntranceReach, out float t, TrackNetwork.Road);
            if (segment == Entity.Null) return null;
            float2 to = em.GetComponentData<RoadSegment>(segment).Curve.Position(t).xz - position;
            if (math.lengthsq(to) < 1e-4f) return null;
            float yaw = math.degrees(math.atan2(to.x, to.y));
            return yaw < 0f ? yaw + 360f : yaw;
        }

        /// <summary>
        /// The placement tool's site rules (<c>ServiceTool.Check</c>), as far
        /// as the simulation knows them: on the map, out of protected areas
        /// and water, level enough, clear of other buildings, roads, utilities
        /// and stops, its entrance on a road. Null when the site will do.
        /// </summary>
        static string CheckSite(EntityManager em, List<ServiceBuilding> buildings, float3 size, float2 position, float yaw)
        {
            Rect2 footprint = Footprint(size, position, yaw);
            var corners = new float2[4];
            corners[0] = footprint.Point(new float2(-footprint.HalfSize.x, -footprint.HalfSize.y));
            corners[1] = footprint.Point(new float2(footprint.HalfSize.x, -footprint.HalfSize.y));
            corners[2] = footprint.Point(new float2(footprint.HalfSize.x, footprint.HalfSize.y));
            corners[3] = footprint.Point(new float2(-footprint.HalfSize.x, footprint.HalfSize.y));
            if (MapSession.HasMap)
            {
                TerrainMap map = MapSession.Current;
                if (ProtectedAreas.BuildingRefusal(map, position, ProtectedBuilding.PublicService, false) is string refused) return refused;
                if (map.IsWater(position)) return "water";
                float low = float.MaxValue, high = float.MinValue;
                foreach (float2 c in corners)
                {
                    if (!map.Definition.Contains(c) || map.IsWater(c)) return "edge";
                    float h = MapSession.GroundHeight(c.x, c.y);
                    low = math.min(low, h);
                    high = math.max(high, h);
                }

                if (high - low > MaxSlope * math.max(size.x, size.z)) return "slope";
            }

            AssetCatalog catalog = AssetCatalog.Current;
            foreach (ServiceBuilding other in buildings)
            {
                if (Rect2.Overlap(footprint, Footprint(SizeOf(catalog?.Find(other.AssetKey)), other.Position, other.Yaw))) return "service";
            }

            if (TransportEditor.OverlapsRoad(em, footprint, underDecks: true)) return "road";
            if (TransportEditor.OverlapsBuilding(em, footprint) || TransportEditor.OverlapsUtility(em, footprint)) return "building";
            foreach ((Entity _, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType t = TransportCatalog.Type(f.Type.ToString());
                if (t != null && Rect2.Overlap(footprint, f.Footprint(t))) return "transport";
            }

            float2 entrance = position + footprint.Forward * size.z * 0.5f;
            var at = new float3(entrance.x, MapSession.GroundHeight(entrance.x, entrance.y), entrance.y);
            return RoadNetworkEditor.FindSegment(em, at, TransportEditor.EntranceReach, out _, TrackNetwork.Road) == Entity.Null ? "entrance" : null;
        }
    }
}
