using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Scripting
{
    // The AI mayor's roads, transit lines and lobbying of the state (issue #579), beside its services (AiMayorSystem.cs).
    public partial class AiMayorSystem
    {
        /// <summary>How far a road the mayor lays reaches on from a dead end, metres.</summary>
        public const float RoadStepMetres = 120f;

        /// <summary>The most stops of a line the mayor opens.</summary>
        public const int MaxLineStops = 6;

        /// <summary>Buses a line the mayor opens starts with.</summary>
        public const int LineBuses = 2;

        /// <summary>
        /// A promised road (<c>build:road</c>): the mayor carries a dead end of
        /// the municipality's roads on, straight ahead, when the land there is
        /// governed, dry, on the map and clear of roads, the first such end by
        /// position. The road command's own rules (money, the ground) apply.
        /// </summary>
        bool TryRoad(EntityManager em)
        {
            if (!MapSession.HasMap)
            {
                return false;
            }

            TerrainMap map = MapSession.Current;
            var ends = new List<(float3 at, float3 ahead)>();
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNode>(), ComponentType.ReadOnly<NodeSegment>()))
            using (NativeArray<Entity> nodes = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity n in nodes)
                {
                    DynamicBuffer<NodeSegment> segments = em.GetBuffer<NodeSegment>(n, true);
                    if (segments.Length != 1 || !em.HasComponent<RoadSegment>(segments[0].Segment)) continue;
                    RoadSegment s = em.GetComponentData<RoadSegment>(segments[0].Segment);
                    float3 ahead = s.Start == n ? s.Curve.A - s.Curve.B : s.Curve.D - s.Curve.C;
                    ahead.y = 0f;
                    if (math.lengthsq(ahead) < 1e-4f) continue;
                    ends.Add((em.GetComponentData<RoadNode>(n).Position, math.normalize(ahead)));
                }
            }

            ends.Sort((a, b) => a.at.x != b.at.x ? a.at.x.CompareTo(b.at.x) : a.at.z.CompareTo(b.at.z));
            foreach ((float3 at, float3 ahead) in ends)
            {
                float2 to = at.xz + ahead.xz * RoadStepMetres;
                if (!map.Definition.Contains(to) || map.IsWater(to) || !TerritoryLayer.IsGoverned(map, at.xz) || !TerritoryLayer.IsGoverned(map, to))
                {
                    continue;
                }

                var end = new float3(to.x, MapSession.GroundHeight(to.x, to.y), to.y);
                if (RoadNetworkEditor.FindSegment(em, end, 30f, out _, TrackNetwork.Road) != Entity.Null)
                {
                    continue;
                }

                var curve = new Bezier3(at, math.lerp(at, end, 1f / 3f), math.lerp(at, end, 2f / 3f), end);
                Send(new BuildRoadCommand(curve), Translations.T("The mayor lays a road"));
                return true;
            }

            return false;
        }

        /// <summary>
        /// A promised transit line (<c>build:transit</c>): from the
        /// municipality's first bus depot (by position) through its nearest bus
        /// stops, each to the next nearest, as the line tool would; through
        /// politics as the mayor's works.
        /// </summary>
        bool TryTransit(EntityManager em, PoliticsWorld politics)
        {
            var depots = new List<float3>();
            var stops = new List<float3>();
            foreach ((Entity _, TransportFacility f) in TransportEditor.Facilities(em))
            {
                TransportFacilityType t = TransportCatalog.Type(f.Type.ToString());
                if (t == null) continue;
                if (t.Kind == TransportFacilityKind.BusDepot && TransportRules.Current.OwnerOf(t) == TransportOwner.Municipal) depots.Add(f.Position);
                else if (t.Kind == TransportFacilityKind.BusStop) stops.Add(f.Position);
            }

            if (depots.Count == 0 || stops.Count < 2)
            {
                return false;
            }

            float3 depot = depots.OrderBy(p => p.x).ThenBy(p => p.z).First();
            var path = new List<float3>();
            float3 here = depot;
            List<float3> left = stops.OrderBy(p => p.x).ThenBy(p => p.z).ToList();
            while (path.Count < MaxLineStops && left.Count > 0)
            {
                int best = 0;
                for (int k = 1; k < left.Count; k++)
                {
                    if (math.distancesq(left[k].xz, here.xz) < math.distancesq(left[best].xz, here.xz)) best = k;
                }

                here = left[best];
                path.Add(here);
                left.RemoveAt(best);
            }

            var line = new AddBusLineCommand(depot, path, LineBuses, 15f, false, approved: true);
            var at = new MapPoint((int)math.round(depot.x), (int)math.round(depot.z));
            if (PoliticsSession.Gate(PlayerRequests.TransitLine(politics.MayorPartyId, path.Count, at, line), out _))
            {
                Send(line, Translations.T("The mayor opens a bus line"));
            }

            return true;
        }

        /// <summary>
        /// The AI mayor's office asks the state for a service the state runs
        /// (a hospital, a police station) where homes go unserved by it, at most
        /// one request a month and one waiting per category.
        /// </summary>
        bool TryLobbyForStateService(PoliticsWorld politics, ServiceRegistry registry, ServiceCoverageMap coverage, List<ServiceSite> sites)
        {
            foreach (ServiceCategory category in registry.Categories)
            {
                if (!ServiceOwnership.StateRun(category.Id) || politics.Lobbies.Any(r => r.IsWaiting && r.Kind == LobbyKind.Service && r.Target == category.Id))
                {
                    continue;
                }

                ServiceType type = registry.TypesOf(category.Id).FirstOrDefault(t => t.Demand == ServiceDemand.Residents || t.Demand == ServiceDemand.Households);
                if (type == null || !MayorPlanner.TryPickCentre(sites, s => coverage.ServedBy(s.X, s.Z, category.Id) == 0, type.Demand, type.RangeMetres * 0.5f,
                        out float x, out float z, out int reached) || reached < MayorPlanner.MinUnserved)
                {
                    continue;
                }

                CommandQueue.Enqueue(new LobbyForServiceCommand(type.Id, new float2(x, z)), GovernanceActors.Ai);
                return true;
            }

            return false;
        }
    }
}
