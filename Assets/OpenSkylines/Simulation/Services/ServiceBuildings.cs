using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// A public service building in the city: a school, a clinic, a police
    /// station. What it does is its <see cref="ServiceType"/> (data, from
    /// <see cref="ServiceRegistry"/>); this is the building's own state. Saved
    /// with a persistent id by <see cref="ServiceBuildingSaveSection"/>.
    /// See docs/design/SERVICES.md.
    /// </summary>
    public struct ServiceBuilding : IComponentData
    {
        /// <summary>Never reused, so commands, the UI and households (a pupil's school) can name it.</summary>
        public int Id;

        /// <summary><see cref="ServiceType.Key"/> of its type.</summary>
        public uint TypeKey;

        /// <summary><see cref="AssetCatalog.KeyOf"/> of the asset it shows, 0 for none.</summary>
        public uint AssetKey;

        /// <summary>Map position (x, z), centimetre precision.</summary>
        public float2 Position;

        /// <summary>Degrees clockwise from north, a tenth of a degree precision.</summary>
        public float Yaw;

        /// <summary>Closed buildings serve nobody and cost nothing.</summary>
        public bool Open;

        /// <summary>Share of its staff at work, 0 to 10 000, set monthly from the services budget.</summary>
        public int StaffingBp;

        /// <summary>Workers at work now (its type's staff times <see cref="StaffingBp"/>).</summary>
        public int Staffed;

        /// <summary>Clients it took at the last monthly assignment, counted as its type's demand says.</summary>
        public int Load;

        /// <summary>Game day it was built.</summary>
        public int BuiltDay;
    }

    /// <summary>Singleton: <see cref="Version"/> changes whenever a service building is added, removed, opened or closed.</summary>
    public struct ServiceBuildingRegistry : IComponentData
    {
        public uint Version;
        public int NextId;
    }

    /// <summary>
    /// Singleton holding who is served by what (<see cref="ServiceCoverageMap"/>),
    /// one per world. Replaced, never changed in place.
    /// </summary>
    public sealed class ServiceCoverageState : IComponentData
    {
        public ServiceCoverageMap Map;

        /// <summary><see cref="ServiceBuildingRegistry.Version"/> and <see cref="ServiceRegistry.Version"/> the map's buildings were taken at.</summary>
        public uint BuildingsVersion;
        public int RegistryVersion;
    }

    /// <summary>
    /// Adds, removes and finds service buildings. Only commands change them
    /// (<c>Commands/ServiceCommands.cs</c>); the placement tool (issue #278)
    /// issues those commands.
    /// </summary>
    public static class ServiceBuildings
    {
        /// <summary>The reach the world's coverage uses: <see cref="ServiceReachSystem"/> puts its <see cref="TravelTimeReach"/> here (issue #280).</summary>
        public static IServiceReach Reach = StraightLineReach.Instance;

        public static uint Version(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuildingRegistry));
            return q.TryGetSingleton(out ServiceBuildingRegistry r) ? r.Version : 0u;
        }

        internal static Entity Registry(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuildingRegistry));
            if (q.TryGetSingletonEntity<ServiceBuildingRegistry>(out Entity e)) return e;
            e = em.CreateEntity(typeof(ServiceBuildingRegistry));
            em.SetName(e, "ServiceBuildingRegistry"); // i18n-ignore: entity name for the debugger
            em.SetComponentData(e, new ServiceBuildingRegistry { NextId = 1 });
            return e;
        }

        internal static void Bump(EntityManager em)
        {
            Entity e = Registry(em);
            ServiceBuildingRegistry r = em.GetComponentData<ServiceBuildingRegistry>(e);
            r.Version++;
            if (r.NextId <= 0) r.NextId = 1;
            em.SetComponentData(e, r);
        }

        /// <summary>Puts up a building of a service type, open and fully staffed until the month's staffing; returns its id.</summary>
        public static int Place(EntityManager em, ServiceType type, uint assetKey, float2 position, float yaw, int today)
        {
            Entity reg = Registry(em);
            ServiceBuildingRegistry r = em.GetComponentData<ServiceBuildingRegistry>(reg);
            int id = math.max(1, r.NextId);
            Entity e = em.CreateEntity(typeof(ServiceBuilding));
            em.SetComponentData(e, new ServiceBuilding
            {
                Id = id,
                TypeKey = type.Key,
                AssetKey = assetKey,
                Position = math.round(position * 100f) / 100f,
                Yaw = SnapYaw(yaw),
                Open = true,
                StaffingBp = Core.Economy.EconomyMath.BasisPoints,
                Staffed = type.Staff,
                BuiltDay = today,
            });
            PersistentIds.Assign(em, e);
            r.NextId = id + 1;
            r.Version++;
            em.SetComponentData(reg, r);
            return id;
        }

        static float SnapYaw(float yaw)
        {
            float y = math.round(yaw * 10f) / 10f % 360f;
            return y < 0f ? y + 360f : y;
        }

        public static bool TryFind(EntityManager em, int id, out Entity entity, out ServiceBuilding building)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            using NativeArray<ServiceBuilding> all = q.ToComponentDataArray<ServiceBuilding>(Allocator.Temp);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].Id != id) continue;
                entity = entities[i];
                building = all[i];
                return true;
            }

            entity = Entity.Null;
            building = default;
            return false;
        }

        /// <summary>Removes a building; false when there is none with that id.</summary>
        public static bool Remove(EntityManager em, int id)
        {
            if (!TryFind(em, id, out Entity e, out _)) return false;
            em.DestroyEntity(e);
            Bump(em);
            return true;
        }

        /// <summary>Opens or closes a building; false when there is none with that id.</summary>
        public static bool SetOpen(EntityManager em, int id, bool open)
        {
            if (!TryFind(em, id, out Entity e, out ServiceBuilding b)) return false;
            if (b.Open == open) return true;
            b.Open = open;
            em.SetComponentData(e, b);
            Bump(em);
            return true;
        }

        /// <summary>Every service building, by id.</summary>
        public static List<ServiceBuilding> All(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding));
            using NativeArray<ServiceBuilding> all = q.ToComponentDataArray<ServiceBuilding>(Allocator.Temp);
            var list = new List<ServiceBuilding>(all.ToArray());
            list.Sort((a, b) => a.Id.CompareTo(b.Id));
            return list;
        }

        /// <summary>The buildings as coverage sees them, by id.</summary>
        public static List<ServicePoint> Points(EntityManager em)
        {
            var points = new List<ServicePoint>();
            foreach (ServiceBuilding b in All(em))
            {
                points.Add(new ServicePoint { Id = b.Id, TypeKey = b.TypeKey, X = b.Position.x, Z = b.Position.y, StaffingBp = b.StaffingBp, Open = b.Open });
            }

            return points;
        }

        /// <summary>
        /// The world's coverage, its buildings brought up to date when they
        /// changed since (who serves which home stays as assigned at the start
        /// of the month).
        /// </summary>
        public static ServiceCoverageMap Coverage(EntityManager em) => Refresh(em, State(em), Version(em));

        /// <summary><see cref="Coverage"/> with the state and the buildings' version already in hand (<see cref="ServiceCityLife"/> asks once per household).</summary>
        internal static ServiceCoverageMap Refresh(EntityManager em, ServiceCoverageState state, uint version)
        {
            int registryVersion = ServiceRegistry.Current.Version;
            if (state.Map == null || state.Map.Registry != ServiceRegistry.Current)
            {
                state.Map = ServiceCoverageMap.Empty(ServiceRegistry.Current, Points(em), Reach);
            }
            else if (state.BuildingsVersion != version || state.RegistryVersion != registryVersion || state.Map.Reach != Reach)
            {
                state.Map = state.Map.Reach == Reach ? state.Map.WithPoints(Points(em)) : ServiceCoverageMap.Empty(ServiceRegistry.Current, Points(em), Reach);
            }
            else
            {
                return state.Map;
            }

            state.BuildingsVersion = version;
            state.RegistryVersion = registryVersion;
            return state.Map;
        }

        /// <summary>Replaces the world's coverage (the monthly assignment, a loaded game).</summary>
        public static void SetCoverage(EntityManager em, ServiceCoverageMap map)
        {
            ServiceCoverageState state = State(em);
            state.Map = map;
            state.BuildingsVersion = Version(em);
            state.RegistryVersion = ServiceRegistry.Current.Version;
        }

        internal static ServiceCoverageState State(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceCoverageState));
            if (!q.IsEmpty) return em.GetComponentData<ServiceCoverageState>(q.GetSingletonEntity());
            Entity e = em.CreateEntity();
            em.SetName(e, "ServiceCoverage"); // i18n-ignore: entity name for the debugger
            var state = new ServiceCoverageState();
            em.AddComponentData(e, state);
            return state;
        }
    }

    /// <summary>
    /// Saves the service buildings: each one's type (by id, so a renamed key
    /// or a missing package is caught), asset, position, heading, whether it
    /// is open, staffing, load and the day it was built; then who is served
    /// by what (<see cref="ServiceCoverageMap.Write"/>), so a loaded game goes
    /// on with the month's assignment. A building whose type no loaded
    /// package declares stays, closed to nothing, and comes back with its package.
    /// </summary>
    [SaveSection]
    public sealed class ServiceBuildingSaveSection : SaveSection
    {
        public override string Id => "services.buildings";
        public override int Version => 1;

        /// <summary>After the zoned buildings (410), before the households (450).</summary>
        public override int Order => 430;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<ServiceBuilding>() };

        public override void Write(SaveWriter w)
        {
            BinaryWriter o = w.Out;
            EntityManager em = w.EntityManager;
            using (EntityQuery reg = em.CreateEntityQuery(typeof(ServiceBuildingRegistry)))
            {
                o.Write(reg.TryGetSingleton(out ServiceBuildingRegistry r) ? r.NextId : 1);
            }

            List<Entity> owned = w.Owned(ComponentType.ReadOnly<ServiceBuilding>());
            o.Write(owned.Count);
            foreach (Entity e in owned)
            {
                ServiceBuilding b = em.GetComponentData<ServiceBuilding>(e);
                w.WriteOwned(e);
                o.Write(b.Id);
                o.Write(ServiceRegistry.Current.Find(b.TypeKey)?.Id ?? string.Empty);
                o.Write(b.TypeKey);
                o.Write(b.AssetKey);
                o.Write(b.Position.x);
                o.Write(b.Position.y);
                o.Write(b.Yaw);
                o.Write(b.Open);
                o.Write(b.StaffingBp);
                o.Write(b.Staffed);
                o.Write(b.Load);
                o.Write(b.BuiltDay);
            }

            ServiceBuildings.Coverage(em).Write(o);
        }

        public override void Read(SaveReader r)
        {
            BinaryReader i = r.In;
            EntityManager em = r.EntityManager;
            int nextId = i.ReadInt32();
            int count = i.ReadInt32();
            var missing = new SortedSet<string>(System.StringComparer.Ordinal);
            for (int k = 0; k < count; k++)
            {
                Entity e = r.ReadEntity();
                var b = new ServiceBuilding { Id = i.ReadInt32() };
                string typeId = i.ReadString();
                b.TypeKey = i.ReadUInt32();
                ServiceType type = ServiceRegistry.Current.Find(typeId);
                if (type != null) b.TypeKey = type.Key;
                else missing.Add(typeId.Length > 0 ? typeId : b.TypeKey.ToString("x8"));
                b.AssetKey = i.ReadUInt32();
                b.Position = new float2(i.ReadSingle(), i.ReadSingle());
                b.Yaw = i.ReadSingle();
                b.Open = i.ReadBoolean();
                b.StaffingBp = i.ReadInt32();
                b.Staffed = i.ReadInt32();
                b.Load = i.ReadInt32();
                b.BuiltDay = i.ReadInt32();
                if (e == Entity.Null) e = em.CreateEntity();
                em.AddComponentData(e, b);
            }

            using (EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuildingRegistry)))
            {
                Entity regEntity = q.TryGetSingletonEntity<ServiceBuildingRegistry>(out Entity found) ? found : em.CreateEntity(typeof(ServiceBuildingRegistry));
                ServiceBuildingRegistry reg = em.GetComponentData<ServiceBuildingRegistry>(regEntity);
                reg.NextId = nextId;
                reg.Version++;
                em.SetComponentData(regEntity, reg);
            }

            ServiceBuildings.SetCoverage(em, ServiceCoverageMap.Read(i, ServiceRegistry.Current, ServiceBuildings.Points(em), ServiceBuildings.Reach));
            foreach (string id in missing)
            {
                r.Warnings.Add($"service '{id}' is not declared by the loaded packages; its buildings serve nobody until its package is back");
            }
        }

        public override void ReadMissing(SaveReader r)
        {
            ServiceBuildings.SetCoverage(r.EntityManager, ServiceCoverageMap.Empty(ServiceRegistry.Current, null, ServiceBuildings.Reach));
        }
    }
}
