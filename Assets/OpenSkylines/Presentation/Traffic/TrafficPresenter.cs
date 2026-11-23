using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// Draws the traffic: vehicles and pedestrians as instanced boxes, the lanes of
    /// a network that has no road meshes of its own (the demo grid), and the
    /// signal heads. Reads the simulation only.
    /// </summary>
    public sealed class TrafficPresenter : MonoBehaviour
    {
        const int Batch = 1023;

        static readonly Color CarColor = new(0.85f, 0.25f, 0.2f);
        static readonly Color CarEventColor = new(0.85f, 0.55f, 0.2f);
        static readonly Color PedestrianColor = new(0.2f, 0.35f, 0.85f);
        static readonly Color LaneColor = new(0.25f, 0.25f, 0.27f);
        static readonly Color SidewalkColor = new(0.7f, 0.7f, 0.68f);

        readonly List<Matrix4x4> m_Cars = new();
        readonly List<Matrix4x4> m_EventCars = new();
        readonly List<Matrix4x4> m_People = new();
        readonly List<Matrix4x4> m_Green = new();
        readonly List<Matrix4x4> m_Amber = new();
        readonly List<Matrix4x4> m_Red = new();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[Batch];

        Mesh m_Cube;
        readonly Dictionary<AgentProfile, CatalogAsset[]> m_Models = new();
        int m_ModelsFor = -1;
        CatalogAsset[] m_Electric;
        Simulation.Transport.ParkingTraffic m_Parking;
        TrafficNetwork m_MeshNetwork;
        Mesh m_LaneMesh;
        Mesh m_SidewalkMesh;


        void Awake()
        {
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        void OnDestroy()
        {
            Destroy(m_LaneMesh);
            Destroy(m_SidewalkMesh);
        }

        void LateUpdate()
        {
            TrafficSystem system = World.DefaultGameObjectInjectionWorld?.GetExistingSystemManaged<TrafficSystem>();
            TrafficSim sim = system?.Sim;
            if (sim == null)
            {
                return;
            }

            m_Parking = World.DefaultGameObjectInjectionWorld.GetExistingSystemManaged<Simulation.Transport.TransportSystem>()?.Parking;

            // The player's roads draw themselves; only the demo grid needs its lanes drawn.
            if (system.DemoActive)
            {
                DrawNetwork(sim.Network);
            }

            m_Cars.Clear();
            m_EventCars.Clear();
            m_People.Clear();
            foreach (int id in sim.Active)
            {
                TrafficAgent agent = sim.Agents[id];
                if (agent.Finished)
                {
                    continue;
                }

                sim.GetPose(agent, out float3 position, out float3 direction);
                // On the ground, follow it; up on a viaduct, the lane's own height.
                float ground = MapSession.GroundHeight(position.x, position.z);
                position.y = position.y - ground > RoadEngineering.ViaductFrom * 0.5f ? position.y : ground;
                var heading = Quaternion.LookRotation(new Vector3(direction.x, 0f, direction.z).normalized + new Vector3(0f, 0f, 1e-4f));
                if (agent.IsVehicle)
                {
                    // A package model of the right kind; a box while none fits or it loads.
                    if (DrawModel(agent, position, direction)) continue;
                    var size = new Vector3(1.8f, 1.5f, agent.Profile.Length);
                    Vector3 centre = (Vector3)position - heading * Vector3.forward * (agent.Profile.Length * 0.5f) + Vector3.up * 0.75f;
                    (agent.Ticked ? m_Cars : m_EventCars).Add(Matrix4x4.TRS(centre, heading, size));
                }
                else
                {
                    m_People.Add(Matrix4x4.TRS((Vector3)position + Vector3.up * 0.9f, heading, new Vector3(0.5f, 1.8f, 0.5f)));
                }
            }

            Draw(m_Cars, CityMaterials.Lit(CarColor));
            Draw(m_EventCars, CityMaterials.Lit(CarEventColor));
            Draw(m_People, CityMaterials.Lit(PedestrianColor));
            DrawSignals(sim);
        }

        /// <summary>
        /// Draws a vehicle as a package model of the right kind (<see cref="RoleFor"/>)
        /// at its real size, its front at the agent's front. The model is picked from the
        /// agent's id, so a car keeps its look for the whole trip. False when no model
        /// fits or it is still loading: the caller draws the stand-in box.
        /// </summary>
        bool DrawModel(TrafficAgent agent, float3 front, float3 direction)
        {
            if (m_ModelsFor != AssetCatalog.Generation)
            {
                m_Models.Clear();
                m_Electric = null;
                m_ModelsFor = AssetCatalog.Generation;
            }

            if (agent.Profile.AssetKey != null && AssetCatalog.Current.Find(agent.Profile.AssetKey) is CatalogAsset exact)
            {
                float3 f = math.normalizesafe(new float3(direction.x, 0f, direction.z), new float3(0f, 0f, 1f));
                float3 c = front - f * (float)(exact.Definition.DepthMetres * 0.5);
                return AssetModels.Draw(exact.Key, new Vector3(c.x, front.y, c.z), AssetModels.YawOf(f.xz));
            }

            if (!m_Models.TryGetValue(agent.Profile, out CatalogAsset[] models))
            {
                m_Models[agent.Profile] = models = ModelsFor(agent.Profile);
            }

            // Electric cars on their battery (see ParkingTraffic) are drawn as battery cars.
            if (agent.Profile == AgentProfile.Car && m_Parking != null && m_Parking.IsElectric(agent.Id))
            {
                m_Electric ??= System.Array.FindAll(models, m => m.Definition.Spec != null && m.Definition.Spec.Primary == EnergySource.Battery);
                if (m_Electric.Length > 0)
                {
                    models = m_Electric;
                }
            }

            if (models.Length == 0) return false;
            CatalogAsset model = models[(int)(math.hash(new int2(agent.Id, 0x5EED)) % (uint)models.Length)];
            float3 forward = math.normalizesafe(new float3(direction.x, 0f, direction.z), new float3(0f, 0f, 1f));
            float3 centre = front - forward * (float)(model.Definition.DepthMetres * 0.5);
            float yaw = AssetModels.YawOf(forward.xz);
            return AssetModels.Draw(model.Key, new Vector3(centre.x, front.y, centre.z), yaw);
        }

        /// <summary>
        /// What a traffic agent is, as vehicle roles: buses, lorries and vans for freight,
        /// bicycles, private cars. Trams and trolleybuses carry their role (or their exact model) in the profile their line gives them.
        /// </summary>
        public static string[] RoleFor(AgentProfile profile) =>
            profile.Role != null ? new[] { profile.Role }
            : profile == AgentProfile.Bus ? new[] { "bus" }
            : profile == AgentProfile.Truck ? new[] { "lorry", "van" }
            : profile == AgentProfile.Bike ? new[] { "bicycle" }
            : new[] { "car" };

        /// <summary>Road vehicles of the agent's roles that fit the lane space it takes (its length, with a little slack), in catalog order.</summary>
        public static CatalogAsset[] ModelsFor(AgentProfile profile)
        {
            float longest = profile.Length * 1.1f + 0.5f;
            var result = new List<CatalogAsset>();
            foreach (string role in RoleFor(profile))
            {
                foreach (CatalogAsset v in AssetCatalog.Current.VehiclesFor(role))
                {
                    if (v.Definition.DepthMetres <= longest) result.Add(v);
                }
            }

            return result.ToArray();
        }

        // The traffic signal model (core.europe-city/traffic-signal, Tools/assets/europe_city.py):
        // a post, its head facing +Z, lamps 0.1 m across at these heights, 0.37 m in front of the post.
        const float RedLamp = 3.25f, AmberLamp = 2.95f, GreenLamp = 2.65f, LampForward = 0.42f, LampSize = 0.2f;

        /// <summary>How far beyond the outermost lane's centre the post stands, on the kerb side.</summary>
        const float PostFromLane = 2.6f;

        readonly Dictionary<long, (float3 end, float2 heading, float side, bool go)> m_Approaches = new();
        CatalogAsset m_Signal;
        int m_SignalFor = -1;

        /// <summary>
        /// One traffic signal per road arriving at a signalled junction: the
        /// package's model on the kerb side of the outermost lane, at the stop
        /// line, facing the drivers, with the lamp of its phase lit (green or
        /// amber if any lane of the road may go, else red). While no model is
        /// loaded, a coloured box stands in where the head would be.
        /// </summary>
        void DrawSignals(TrafficSim sim)
        {
            m_Green.Clear();
            m_Amber.Clear();
            m_Red.Clear();
            if (m_SignalFor != AssetCatalog.Generation)
            {
                m_Signal = AssetCatalog.Current.FindLoose("traffic-signal");
                m_SignalFor = AssetCatalog.Generation;
            }

            bool driveOnLeft = Core.Setup.GameSetup.Current.TrafficSides.Road == Core.Setup.TrafficSide.Left;
            TrafficNetwork network = sim.Network;
            foreach (Intersection node in network.Intersections)
            {
                if (node.Control != IntersectionControl.Signal)
                {
                    continue;
                }

                (int stage, SignalPhase phase, _) = node.Signals.StateAt(sim.Tick);
                m_Approaches.Clear();
                foreach (int laneId in network.IncomingLanes(node.Id))
                {
                    Lane lane = network.Lanes[laneId];
                    if (lane.IsWalkway || lane.Kind == LaneKind.Parking)
                    {
                        continue;
                    }

                    bool go = false;
                    foreach (int turn in lane.TurnsAtEnd)
                    {
                        go |= node.Signals.Allows(stage, turn, out _);
                    }

                    // The kerb side of travel: right where traffic keeps right.
                    float2 heading = math.normalizesafe(lane.Path.EndHeading, new float2(0f, 1f));
                    float2 kerb = driveOnLeft ? new float2(-heading.y, heading.x) : new float2(heading.y, -heading.x);
                    float side = math.dot(lane.Path.End.xz, kerb);
                    // The post goes by the lane nearest the kerb; the road may go if any of its lanes may.
                    if (m_Approaches.TryGetValue(lane.RoadId, out var approach))
                    {
                        go |= approach.go;
                        if (side <= approach.side)
                        {
                            m_Approaches[lane.RoadId] = (approach.end, approach.heading, approach.side, go);
                            continue;
                        }
                    }

                    m_Approaches[lane.RoadId] = (lane.Path.End, heading, side, go);
                }

                foreach ((float3 end, float2 heading, float _, bool go) in m_Approaches.Values)
                {
                    float2 kerb = driveOnLeft ? new float2(-heading.y, heading.x) : new float2(heading.y, -heading.x);
                    float2 xz = end.xz + kerb * PostFromLane;
                    var post = new Vector3(xz.x, MapSession.GroundHeight(xz.x, xz.y), xz.y);
                    float2 facing = -heading;   // towards the drivers
                    Quaternion turn = Quaternion.Euler(0f, AssetModels.YawOf(facing), 0f);
                    List<Matrix4x4> lit = phase == SignalPhase.Amber && go ? m_Amber : phase == SignalPhase.Green && go ? m_Green : m_Red;
                    float lampHeight = lit == m_Green ? GreenLamp : lit == m_Amber ? AmberLamp : RedLamp;

                    if (m_Signal != null && AssetModels.Draw(m_Signal.Key, post, AssetModels.YawOf(facing)))
                    {
                        lit.Add(Matrix4x4.TRS(post + turn * new Vector3(0f, lampHeight, LampForward), turn, Vector3.one * LampSize));
                    }
                    else
                    {
                        lit.Add(Matrix4x4.TRS(post + Vector3.up * (RedLamp + 0.2f), turn, Vector3.one * 0.6f));
                    }
                }
            }

            Draw(m_Green, CityMaterials.Unlit(new Color(0.1f, 0.9f, 0.2f)));
            Draw(m_Amber, CityMaterials.Unlit(new Color(1f, 0.7f, 0.1f)));
            Draw(m_Red, CityMaterials.Unlit(new Color(0.95f, 0.1f, 0.1f)));
        }

        void Draw(List<Matrix4x4> matrices, Material material)
        {
            var parameters = new RenderParams(material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On, receiveShadows = true };
            for (int start = 0; start < matrices.Count; start += Batch)
            {
                int count = Mathf.Min(Batch, matrices.Count - start);
                matrices.CopyTo(start, m_Buffer, 0, count);
                Graphics.RenderMeshInstanced(parameters, m_Cube, 0, m_Buffer, count);
            }
        }

        void DrawNetwork(TrafficNetwork network)
        {
            if (m_MeshNetwork != network)
            {
                Destroy(m_LaneMesh);
                Destroy(m_SidewalkMesh);
                m_LaneMesh = BuildStrips(network, false, 3.5f);
                m_SidewalkMesh = BuildStrips(network, true, 2.5f);
                m_MeshNetwork = network;
            }

            Graphics.RenderMesh(new RenderParams(CityMaterials.Lit(LaneColor)), m_LaneMesh, 0, Matrix4x4.identity);
            Graphics.RenderMesh(new RenderParams(CityMaterials.Lit(SidewalkColor)), m_SidewalkMesh, 0, Matrix4x4.identity);
        }

        static Mesh BuildStrips(TrafficNetwork network, bool walkways, float width)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            void Strip(Polyline path, float w)
            {
                int first = vertices.Count;
                for (int i = 0; i < path.PointCount; i++)
                {
                    float3 p = path[i];
                    float3 dir = math.normalizesafe(path[math.min(i + 1, path.PointCount - 1)] - path[math.max(i - 1, 0)]);
                    float3 side = new float3(dir.z, 0f, -dir.x) * (w * 0.5f);
                    float y = MapSession.GroundHeight(p.x, p.z) + (walkways ? 0.2f : 0.12f);
                    vertices.Add(new Vector3(p.x + side.x, y, p.z + side.z));
                    vertices.Add(new Vector3(p.x - side.x, y, p.z - side.z));
                    if (i > 0)
                    {
                        int a = first + (i - 1) * 2;
                        triangles.AddRange(new[] { a, a + 1, a + 2, a + 1, a + 3, a + 2 });
                    }
                }
            }

            foreach (Lane lane in network.Lanes)
            {
                if (lane.IsWalkway == walkways)
                {
                    Strip(lane.Path, width);
                }
            }

            foreach (Turn turn in network.Turns)
            {
                if (turn.IsWalking == walkways)
                {
                    Strip(turn.Path, walkways ? 2f : width);
                }
            }

            var mesh = new Mesh { name = walkways ? "Traffic sidewalks" : "Traffic lanes", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
