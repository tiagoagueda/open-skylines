using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>Singleton holding the world's service level per category (<see cref="ServiceLevels"/>, issue #282).</summary>
    public sealed class ServiceLevelState : IComponentData
    {
        public ServiceLevels Levels = new ServiceLevels();
    }

    /// <summary>
    /// The service level of each category (docs/design/SERVICES.md): read by
    /// the monthly staffing and the upkeep, changed by <c>SetServiceLevelCommand</c>.
    /// </summary>
    public static class ServiceLevelStore
    {
        /// <summary>The world's levels (all at full service until one is set).</summary>
        public static ServiceLevels Of(EntityManager em) => State(em).Levels;

        /// <summary>
        /// Sets a category's level (clamped to 0..10 000 basis points) and
        /// staffs its open buildings to it at once; its upkeep is booked again
        /// on the next tick. False when the level was already that.
        /// </summary>
        public static bool Set(EntityManager em, string categoryId, int levelBp)
        {
            ServiceLevels levels = Of(em);
            if (!levels.Set(categoryId, levelBp)) return false;
            int departmentBp = EconomySession.Current?.Budget.ServiceLevelBp(Departments.Services) ?? EconomyMath.BasisPoints;
            using (EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding)))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    ServiceBuilding b = em.GetComponentData<ServiceBuilding>(e);
                    ServiceType type = ServiceRegistry.Current.Find(b.TypeKey);
                    if (!b.Open || type == null || type.CategoryId != categoryId) continue;
                    b.StaffingBp = levels.StaffingBp(categoryId, departmentBp);
                    b.Staffed = ServiceUpkeep.Staffed(type, b.StaffingBp);
                    em.SetComponentData(e, b);
                }
            }

            ServiceBuildings.Bump(em);
            return true;
        }

        internal static void Replace(EntityManager em, ServiceLevels levels) => State(em).Levels = levels ?? new ServiceLevels();

        static ServiceLevelState State(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceLevelState));
            if (!q.IsEmpty) return em.GetComponentData<ServiceLevelState>(q.GetSingletonEntity());
            Entity e = em.CreateEntity();
            em.SetName(e, "ServiceLevels"); // i18n-ignore: entity name for the debugger
            var state = new ServiceLevelState();
            em.AddComponentData(e, state);
            return state;
        }
    }

    /// <summary>
    /// Saves the service levels set below full service, by category id
    /// (<see cref="ServiceLevels.Write"/>). A save without it opens with every
    /// category at full service.
    /// </summary>
    [SaveSection]
    public sealed class ServiceLevelSaveSection : SaveSection
    {
        public override string Id => "services.levels";
        public override int Version => 1;

        /// <summary>Right after the service buildings (430).</summary>
        public override int Order => 431;

        public override void Write(SaveWriter w) => ServiceLevelStore.Of(w.EntityManager).Write(w.Out);

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            ServiceLevelStore.Replace(r.EntityManager, ServiceLevels.Read(i));
        }

        public override void ReadMissing(SaveReader r) => ServiceLevelStore.Replace(r.EntityManager, new ServiceLevels());
    }
}
