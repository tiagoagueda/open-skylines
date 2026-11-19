using Unity.Entities;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// A number that names an entity for as long as the city exists, across
    /// saves and loads. <see cref="Entity"/> handles change when a save is
    /// loaded; persistent ids do not, so saves store references as these and
    /// write entities in persistent-id order, which keeps a save of the same
    /// city byte for byte the same whatever happened to entity indices.
    ///
    /// Give one to every entity a save section owns, when it is created, with
    /// <see cref="PersistentIds.Assign"/>. Ids come from a counter that is part of
    /// the saved state, so they are handed out in the same order on every replay.
    /// </summary>
    public struct PersistentId : IComponentData
    {
        public ulong Value;
    }

    /// <summary>Singleton: the next persistent id to hand out. Saved with the city.</summary>
    public struct PersistentIdCounter : IComponentData
    {
        public ulong Next;
    }

    public static class PersistentIds
    {
        /// <summary>The first id ever given. 0 means "no entity".</summary>
        public const ulong First = 1;

        /// <summary>Takes the next id from the counter (creating the counter on first use).</summary>
        public static ulong Take(EntityManager em)
        {
            Entity counter = GetOrCreateCounter(em);
            PersistentIdCounter c = em.GetComponentData<PersistentIdCounter>(counter);
            ulong id = c.Next;
            c.Next++;
            em.SetComponentData(counter, c);
            return id;
        }

        /// <summary>Gives <paramref name="entity"/> an id if it has none yet. Returns its id.</summary>
        public static ulong Assign(EntityManager em, Entity entity)
        {
            if (em.HasComponent<PersistentId>(entity))
            {
                return em.GetComponentData<PersistentId>(entity).Value;
            }

            ulong id = Take(em);
            em.AddComponentData(entity, new PersistentId { Value = id });
            return id;
        }

        /// <summary>The entity's id, or 0 for <see cref="Entity.Null"/> and entities without one.</summary>
        public static ulong Of(EntityManager em, Entity entity) =>
            entity != Entity.Null && em.Exists(entity) && em.HasComponent<PersistentId>(entity)
                ? em.GetComponentData<PersistentId>(entity).Value
                : 0;

        /// <summary>The next id the counter will give.</summary>
        public static ulong PeekNext(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<PersistentIdCounter>());
            return query.TryGetSingleton(out PersistentIdCounter c) ? c.Next : First;
        }

        /// <summary>Sets the counter, when a save is loaded.</summary>
        public static void SetNext(EntityManager em, ulong next)
        {
            Entity counter = GetOrCreateCounter(em);
            em.SetComponentData(counter, new PersistentIdCounter { Next = next < First ? First : next });
        }

        static Entity GetOrCreateCounter(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadWrite<PersistentIdCounter>());
            if (query.TryGetSingletonEntity<PersistentIdCounter>(out Entity counter))
            {
                return counter;
            }

            counter = em.CreateEntity(typeof(PersistentIdCounter));
            em.SetName(counter, "PersistentIdCounter");
            em.SetComponentData(counter, new PersistentIdCounter { Next = First });
            return counter;
        }
    }
}
