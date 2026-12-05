using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.UI
{
    /// <summary>
    /// Addresses (issue #627): a place's street and house number, as cards
    /// show them ("Rua Direita 12"). The street is the one nearest the place's
    /// front; the number counts along the street from its start
    /// (<see cref="StreetNetwork.HouseNumber"/>). Reads only; how far along
    /// each street its segments begin is kept until the roads change.
    /// </summary>
    public static class Addresses
    {
        /// <summary>How far from a street a place may front onto it, metres.</summary>
        public const float Reach = 40f;

        static World s_World;
        static uint s_Version = uint.MaxValue;
        static int s_Segments = -1;
        static readonly Dictionary<Entity, (float from, bool forward)> s_Along = new Dictionary<Entity, (float, bool)>();

        /// <summary>The address of a place whose front is at <paramref name="front"/> and middle at <paramref name="centre"/>; null when no named street is near.</summary>
        public static string Of(EntityManager em, float3 front, float3 centre)
        {
            Entity segment = RoadNetworkEditor.FindSegment(em, front, Reach, out float t, TrackNetwork.Road);
            uint street = StreetEditor.StreetOf(em, segment);
            string name = StreetNameEditor.Get(em, segment);
            if (street == 0 || name.Length == 0) return null;
            Refresh(em);
            if (!s_Along.TryGetValue(segment, out (float from, bool forward) along)) return null;

            RoadSegment data = em.GetComponentData<RoadSegment>(segment);
            float metres = along.from + (along.forward ? t : 1f - t) * data.Length;
            float3 way = data.Curve.Position(math.min(1f, t + 0.01f)) - data.Curve.Position(math.max(0f, t - 0.01f));
            if (!along.forward) way = -way;
            float3 to = centre - data.Curve.Position(t);
            // X east, Z north: a place to the left of the way has a positive cross product.
            bool left = way.x * to.z - way.z * to.x > 0f;
            return Translations.TC("address", "{0} {1}", name, StreetNetwork.HouseNumber(metres, left));
        }

        /// <summary>The address nearest a point in the running game (a notice's place); null when no named street is near or no game runs.</summary>
        public static string Near(float3 at)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated || math.any(math.isnan(at))) return null;
            return Of(world.EntityManager, at, at);
        }

        static void Refresh(EntityManager em)
        {
            using EntityQuery networkQuery = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNetwork>());
            using EntityQuery segmentQuery = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadStreet>());
            uint version = networkQuery.TryGetSingleton(out RoadNetwork network) ? network.Version : 0u;
            int segments = segmentQuery.CalculateEntityCount();
            if (s_World == em.World && version == s_Version && segments == s_Segments) return;
            s_World = em.World;
            s_Version = version;
            s_Segments = segments;
            s_Along.Clear();
            var entities = new List<Entity>();
            StreetNetwork streets = StreetEditor.Snapshot(em, entities);
            var done = new HashSet<uint>();
            foreach (StreetNetwork.Piece p in streets.Pieces)
            {
                if (p.Street == 0 || !done.Add(p.Street)) continue;
                foreach (KeyValuePair<int, (float from, bool forward)> a in streets.Along(p.Street)) s_Along[entities[a.Key]] = a.Value;
            }
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_World = null;
            s_Version = uint.MaxValue;
            s_Segments = -1;
            s_Along.Clear();
        }
    }
}
