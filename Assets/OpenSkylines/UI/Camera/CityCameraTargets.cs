using System;
using System.Collections.Generic;
using OpenSkylines.Core.Cameras;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Traffic;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The real city's things for the camera to follow (issue #92): vehicles in
    /// traffic and lines' vehicles (<see cref="VehicleCameraTarget"/>), people
    /// (pedestrians, and residents on a household trip by bike or car:
    /// <see cref="PersonCameraTarget"/>) and buildings
    /// (<see cref="BuildingCameraTarget"/>). Each is an
    /// <see cref="ICameraTargetSource"/>, registered when the game starts, so the
    /// camera's follow button and F, the citizen cam (C) and the <c>follow</c>
    /// command work on the city as it runs. Picking reuses the inspectors' own
    /// hit tests, so what the camera follows is what a click would inspect.
    /// Reads the simulation only.
    /// </summary>
    public static class CityCameraTargets
    {
        public static readonly ICameraTargetSource Vehicles = new VehicleSource();
        public static readonly ICameraTargetSource People = new PeopleSource();
        public static readonly ICameraTargetSource Buildings = new BuildingSource();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void RegisterAll()
        {
            CameraTargets.Register(Vehicles);
            CameraTargets.Register(People);
            CameraTargets.Register(Buildings);
        }

        /// <summary>The simulation world, or null while there is none.</summary>
        internal static World CityWorld
        {
            get
            {
                World world = World.DefaultGameObjectInjectionWorld;
                return world != null && world.IsCreated ? world : null;
            }
        }

        /// <summary>Where a ray meets the ground (or <paramref name="far"/>): things behind a hill are not picked.</summary>
        static float GroundAlong(Ray ray, float far) => InspectPanel.GroundDistance(ray, far, out _);

        /// <summary>
        /// Targets made so far, by what they follow, so asking twice for the same
        /// thing gives the same object (the citizen cam compares them). Dropped when
        /// the world changes; the gone ones are let go now and then.
        /// </summary>
        sealed class Cache<TKey, TTarget> where TTarget : class, ICameraTarget
        {
            const int PruneFrom = 64;
            readonly Dictionary<TKey, TTarget> m_Targets = new Dictionary<TKey, TTarget>();
            readonly List<TKey> m_Gone = new List<TKey>();
            World m_World;

            public TTarget Get(World world, TKey key, Func<TTarget> make)
            {
                if (!ReferenceEquals(world, m_World))
                {
                    m_Targets.Clear();
                    m_World = world;
                }

                if (m_Targets.TryGetValue(key, out TTarget target))
                {
                    return target;
                }

                target = make();
                if (target == null)
                {
                    return null;
                }

                if (m_Targets.Count >= PruneFrom)
                {
                    Prune();
                }

                m_Targets[key] = target;
                return target;
            }

            void Prune()
            {
                m_Gone.Clear();
                foreach (KeyValuePair<TKey, TTarget> pair in m_Targets)
                {
                    if (!pair.Value.IsValid) m_Gone.Add(pair.Key);
                }

                foreach (TKey key in m_Gone) m_Targets.Remove(key);
            }
        }

        /// <summary>Vehicles: what the vehicle inspector picks, and any vehicle on the road near the view.</summary>
        sealed class VehicleSource : ICameraTargetSource
        {
            readonly Cache<long, VehicleCameraTarget> m_Cache = new Cache<long, VehicleCameraTarget>();
            readonly List<int> m_Ids = new List<int>();
            readonly List<float> m_Distances = new List<float>();

            public bool TryPick(float3 origin, float3 direction, float maxDistance, out ICameraTarget target, out float distanceAlongRay)
            {
                target = null;
                distanceAlongRay = float.PositiveInfinity;
                World world = CityWorld;
                if (world == null || TrafficSystem.Of(world) == null)
                {
                    return false;
                }

                var ray = new Ray(origin, math.normalizesafe(direction));
                if (!VehicleInspector.Instance.TryPick(world.EntityManager, ray, GroundAlong(ray, maxDistance), out InspectTarget hit, out float along)
                    || along > maxDistance)
                {
                    return false;
                }

                target = Get(world, hit.Id);
                distanceAlongRay = along;
                return target != null;
            }

            public ICameraTarget Any(CameraTargetKind kind, float3 near, uint seed)
            {
                World world = CityWorld;
                TrafficSim sim = TrafficSystem.Of(world);
                if (kind != CameraTargetKind.Vehicle || sim == null)
                {
                    return null;
                }

                m_Ids.Clear();
                m_Distances.Clear();
                foreach (int id in sim.Active)
                {
                    TrafficAgent agent = sim.Agents[id];
                    if (agent.Finished || !agent.IsVehicle || agent.Route == null)
                    {
                        continue;
                    }

                    sim.GetDrawPose(agent, out float3 p, out _); // each queue worked out once a frame (#554)
                    m_Ids.Add(id);
                    m_Distances.Add(math.distancesq(p.xz, near.xz));
                }

                int pick = CameraTargetChoice.Pick(m_Distances, seed);
                if (pick < 0)
                {
                    return null;
                }

                // A line's vehicle is followed by its run, which keeps it from stop to stop.
                int agentId = m_Ids[pick];
                BusService buses = TransportSystem.Of(world)?.Buses;
                long targetId = buses != null && buses.TryRunOf(agentId, out BusService.Line line, out int run)
                    ? VehicleFacts.RunTarget(line.Number, run)
                    : agentId;
                return Get(world, targetId);
            }

            VehicleCameraTarget Get(World world, long id) => m_Cache.Get(world, id, () =>
                VehicleInspector.Locate(world, id, out VehicleInspector.Spot spot) && !spot.InDepot
                    ? new VehicleCameraTarget(id, VehicleFacts.Name(VehicleInspector.KindOf(world, spot)))
                    : null);
        }

        /// <summary>People: pedestrians in traffic, and residents on their way by bike or car.</summary>
        sealed class PeopleSource : ICameraTargetSource
        {
            /// <summary>A person is a thin target: picked within this many metres of the ray, more far away.</summary>
            const float PickRadius = 1.2f;

            readonly Cache<int, PersonCameraTarget> m_Cache = new Cache<int, PersonCameraTarget>();
            readonly List<int> m_Ids = new List<int>();
            readonly List<float> m_Distances = new List<float>();

            public bool TryPick(float3 origin, float3 direction, float maxDistance, out ICameraTarget target, out float distanceAlongRay)
            {
                target = null;
                distanceAlongRay = float.PositiveInfinity;
                World world = CityWorld;
                TrafficSim sim = TrafficSystem.Of(world);
                if (sim == null)
                {
                    return false;
                }

                // Riders and drivers are picked with their vehicles; here the people on foot.
                direction = math.normalizesafe(direction);
                float ground = math.min(maxDistance, GroundAlong(new Ray(origin, direction), maxDistance));
                int best = -1;
                foreach (int id in sim.Active)
                {
                    TrafficAgent agent = sim.Agents[id];
                    if (agent.Finished || agent.IsVehicle || agent.Route == null)
                    {
                        continue;
                    }

                    sim.GetDrawPose(agent, out float3 p, out _); // each queue worked out once a frame (#554)
                    float3 centre = VehicleInspector.OnGround(p) + new float3(0f, PersonCameraTarget.WalkerHeight * 0.5f, 0f);
                    float off = CameraTargets.DistanceToRay(centre, origin, direction, out float along);
                    if (along > 0f && InspectMaths.InFrontOfGround(along, ground) && along < distanceAlongRay
                        && off <= math.max(PickRadius, along * 0.01f))
                    {
                        distanceAlongRay = along;
                        best = id;
                    }
                }

                target = best >= 0 ? Get(world, sim, best) : null;
                return target != null;
            }

            public ICameraTarget Any(CameraTargetKind kind, float3 near, uint seed)
            {
                World world = CityWorld;
                TrafficSim sim = TrafficSystem.Of(world);
                if (kind != CameraTargetKind.Citizen || sim == null)
                {
                    return null;
                }

                HouseholdTraffic households = HouseholdTrafficSystem.Of(world);
                m_Ids.Clear();
                m_Distances.Clear();
                foreach (int id in sim.Active)
                {
                    TrafficAgent agent = sim.Agents[id];
                    if (agent.Finished || agent.Route == null || !IsPerson(agent, households))
                    {
                        continue;
                    }

                    sim.GetDrawPose(agent, out float3 p, out _); // each queue worked out once a frame (#554)
                    m_Ids.Add(id);
                    m_Distances.Add(math.distancesq(p.xz, near.xz));
                }

                int pick = CameraTargetChoice.Pick(m_Distances, seed);
                return pick < 0 ? null : Get(world, sim, m_Ids[pick]);
            }

            /// <summary>Someone the citizen cam can ride with: on foot, or a resident on a household trip by bike or car.</summary>
            static bool IsPerson(TrafficAgent agent, HouseholdTraffic households) =>
                !agent.IsVehicle
                || ((agent.Mode == TravelMode.Bike || agent.Mode == TravelMode.Car) && households != null && households.IsHouseholdTrip(agent.Id));

            PersonCameraTarget Get(World world, TrafficSim sim, int id) => m_Cache.Get(world, id, () =>
            {
                bool resident = HouseholdTrafficSystem.Of(world)?.IsHouseholdTrip(id) ?? false;
                string name = resident ? Translations.Mark("Resident") : Translations.Mark("Pedestrian");
                return new PersonCameraTarget(id, name, !sim.Agents[id].IsVehicle);
            });
        }

        /// <summary>Buildings: what the building inspector picks, and the buildings nearest the view.</summary>
        sealed class BuildingSource : ICameraTargetSource
        {
            readonly Cache<Entity, BuildingCameraTarget> m_Cache = new Cache<Entity, BuildingCameraTarget>();
            readonly List<float> m_Distances = new List<float>();

            public bool TryPick(float3 origin, float3 direction, float maxDistance, out ICameraTarget target, out float distanceAlongRay)
            {
                target = null;
                distanceAlongRay = float.PositiveInfinity;
                World world = CityWorld;
                if (world == null)
                {
                    return false;
                }

                var ray = new Ray(origin, math.normalizesafe(direction));
                if (!BuildingInspector.Instance.TryPick(world.EntityManager, ray, GroundAlong(ray, maxDistance), out InspectTarget hit, out float along)
                    || along > maxDistance)
                {
                    return false;
                }

                target = Get(world, hit.Entity);
                distanceAlongRay = along;
                return target != null;
            }

            public ICameraTarget Any(CameraTargetKind kind, float3 near, uint seed)
            {
                World world = CityWorld;
                if (kind != CameraTargetKind.Building || world == null)
                {
                    return null;
                }

                EntityManager em = world.EntityManager;
                using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
                using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
                using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
                m_Distances.Clear();
                for (int i = 0; i < buildings.Length; i++)
                {
                    m_Distances.Add(math.distancesq(buildings[i].Footprint.Centre, near.xz));
                }

                int pick = CameraTargetChoice.Pick(m_Distances, seed);
                return pick < 0 ? null : Get(world, entities[pick]);
            }

            BuildingCameraTarget Get(World world, Entity entity) => m_Cache.Get(world, entity, () =>
            {
                EntityManager em = world.EntityManager;
                if (!em.Exists(entity) || !em.HasComponent<Building>(entity))
                {
                    return null;
                }

                ZoneRules zone = ZoneCatalog.FromValue(em.GetComponentData<Building>(entity).Zone);
                return new BuildingCameraTarget(world, entity, zone != null ? zone.Name : Translations.Mark("Building"));
            });
        }
    }

    /// <summary>
    /// A person the camera follows: a pedestrian, or a resident riding or
    /// driving on a household trip, found again every frame by the traffic
    /// agent carrying them. Gone when that agent's trip ends (a car trip that
    /// cruises for a space goes on as another agent: the camera lets go there).
    /// </summary>
    public sealed class PersonCameraTarget : ICameraTarget, ITrafficAgentTarget
    {
        /// <summary>A person's height and eyes, metres.</summary>
        public const float WalkerHeight = 1.75f, WalkerEyes = 1.65f;

        public readonly int Id;
        readonly string m_Name;
        readonly bool m_OnFoot;
        int m_Frame = -1;
        bool m_Valid;
        float3 m_Position;
        float3 m_Forward = new float3(0f, 0f, 1f);
        float m_Height = WalkerHeight;
        float m_Eyes = WalkerEyes;

        public PersonCameraTarget(int agentId, string englishName, bool onFoot)
        {
            Id = agentId;
            m_Name = englishName;
            m_OnFoot = onFoot;
        }

        public string Name => m_Name;
        public CameraTargetKind Kind => CameraTargetKind.Citizen;

        public bool IsValid
        {
            get
            {
                Refresh();
                return m_Valid;
            }
        }

        public float3 Position
        {
            get
            {
                Refresh();
                return m_Position;
            }
        }

        public float3 Forward
        {
            get
            {
                Refresh();
                return m_Forward;
            }
        }

        public float Height
        {
            get
            {
                Refresh();
                return m_Height;
            }
        }

        public float EyeHeight
        {
            get
            {
                Refresh();
                return m_Eyes;
            }
        }

        public int TrafficAgent => IsValid ? Id : -1;

        void Refresh()
        {
            if (m_Frame == Time.frameCount)
            {
                return;
            }

            m_Frame = Time.frameCount;
            World world = CityCameraTargets.CityWorld;
            TrafficSim sim = TrafficSystem.Of(world);
            m_Valid = false;
            if (sim == null || Id < 0 || Id >= sim.Agents.Count)
            {
                return;
            }

            Simulation.Traffic.TrafficAgent agent = sim.Agents[Id];
            if (agent.Finished || agent.Route == null)
            {
                return;
            }

            if (m_OnFoot)
            {
                sim.GetPose(agent, out float3 p, out float3 dir);
                m_Position = VehicleInspector.OnGround(p);
                m_Forward = VehicleInspector.Level(dir);
                m_Height = WalkerHeight;
                m_Eyes = WalkerEyes;
                m_Valid = true;
                return;
            }

            // On a bike or at the wheel: the vehicle's middle, the rider's or driver's eyes.
            if (!VehicleInspector.Locate(world, Id, out VehicleInspector.Spot s))
            {
                return;
            }

            m_Position = s.Centre;
            m_Forward = s.Forward;
            (_, float height) = VehicleInspector.SizeOf(s.Profile, s.Mode);
            m_Height = height;
            m_Eyes = s.Mode == TravelMode.Bike ? 1.6f : 1.2f;
            m_Valid = true;
        }
    }

    /// <summary>A building the camera circles: the middle of its footprint at ground level, as tall as it stands now. Gone when demolished.</summary>
    public sealed class BuildingCameraTarget : ICameraTarget
    {
        /// <summary>A site just started still has something to frame: at least this tall, metres.</summary>
        const float MinHeight = 4f;

        public readonly Entity Entity;
        readonly World m_World;
        readonly string m_Name;
        int m_Frame = -1;
        bool m_Valid;
        float3 m_Position;
        float m_Height = MinHeight;

        public BuildingCameraTarget(World world, Entity entity, string englishName)
        {
            m_World = world;
            Entity = entity;
            m_Name = englishName;
        }

        public string Name => m_Name;
        public CameraTargetKind Kind => CameraTargetKind.Building;

        public bool IsValid
        {
            get
            {
                Refresh();
                return m_Valid;
            }
        }

        public float3 Position
        {
            get
            {
                Refresh();
                return m_Position;
            }
        }

        public float3 Forward => float3.zero;

        public float Height
        {
            get
            {
                Refresh();
                return m_Height;
            }
        }

        /// <summary>From its roof.</summary>
        public float EyeHeight => Height;

        void Refresh()
        {
            if (m_Frame == Time.frameCount)
            {
                return;
            }

            m_Frame = Time.frameCount;
            m_Valid = m_World != null && m_World.IsCreated && ReferenceEquals(m_World, CityCameraTargets.CityWorld)
                && m_World.EntityManager.Exists(Entity) && m_World.EntityManager.HasComponent<Building>(Entity);
            if (!m_Valid)
            {
                return;
            }

            Building b = m_World.EntityManager.GetComponentData<Building>(Entity);
            m_Position = new float3(b.Footprint.Centre.x, b.GroundLevel, b.Footprint.Centre.y);
            m_Height = math.max(b.Height, MinHeight);
        }
    }
}
