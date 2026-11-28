using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// Railway signals: one at the entrance of every block (each railway lane,
    /// a little way in from where it starts), beside the track on the right of
    /// the trains that come up to it, facing them. It shows red while a train
    /// holds its block, amber while the block is free but the next one is held,
    /// and green otherwise (<see cref="BusService.BlockOf"/>). The model is
    /// core.europe-railways' rail-signal; the lit lamp glows in front of its lens.
    /// Reads the simulation only.
    /// </summary>
    public sealed class RailSignalPresenter : MonoBehaviour
    {
        public const string SignalModel = "core.europe-railways/rail-signal";

        /// <summary>How far into its block a signal stands, and how far beside the track's centre, metres.</summary>
        const float Inset = 6f, Aside = 2.6f;

        /// <summary>The lamps' heights on the model (green, amber, red), and how far in front of the post they are.</summary>
        static readonly float[] LampHeights = { 4.95f, 4.61f, 4.27f };
        const float LampForward = 0.26f;

        static readonly Color Green = new(0.25f, 1f, 0.45f), Amber = new(1f, 0.72f, 0.15f), Red = new(1f, 0.15f, 0.12f);

        struct Signal
        {
            public int Lane;
            public float3 Position;
            public float3 Facing;
            public float Yaw;
        }

        readonly List<Signal> m_Signals = new();
        TrafficNetwork m_For;
        Mesh m_Cube;
        readonly List<Matrix4x4>[] m_Lit = { new(), new(), new() };
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[1023];

        void Awake() => m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            TrafficSim sim = TrafficSystem.Of(world);
            BusService trains = TransportSystem.Of(world)?.Buses;
            if (sim == null || trains == null)
            {
                return;
            }

            if (sim.Network != m_For)
            {
                Place(sim.Network);
            }

            CatalogAsset model = AssetCatalog.Current?.Find(SignalModel);
            foreach (List<Matrix4x4> list in m_Lit) list.Clear();
            foreach (Signal s in m_Signals)
            {
                if (model != null)
                {
                    AssetModels.Draw(model.Key, s.Position, s.Yaw);
                }

                int aspect = AspectOf(sim.Network, trains, s.Lane);
                float3 lamp = s.Position + s.Facing * LampForward + new float3(0f, LampHeights[aspect], 0f);
                m_Lit[aspect].Add(Matrix4x4.TRS(lamp, Quaternion.identity, Vector3.one * 0.2f));
            }

            Draw(m_Lit[0], Green);
            Draw(m_Lit[1], Amber);
            Draw(m_Lit[2], Red);
        }

        /// <summary>0 green, 1 amber, 2 red for the signal at the entrance of <paramref name="lane"/>.</summary>
        static int AspectOf(TrafficNetwork network, BusService trains, int lane)
        {
            if (trains.BlockHeld(BusService.BlockOf(network.Lanes[lane])))
            {
                return 2;
            }

            foreach (int turn in network.Lanes[lane].TurnsAtEnd)
            {
                Lane next = network.Lanes[network.Turns[turn].ToLane];
                if (next.Kind == LaneKind.Rail && trains.BlockHeld(BusService.BlockOf(next)))
                {
                    return 1;
                }
            }

            return 0;
        }

        void Place(TrafficNetwork network)
        {
            m_For = network;
            m_Signals.Clear();
            foreach (Lane lane in network.Lanes)
            {
                if (lane.Kind != LaneKind.Rail || lane.Length < Inset * 2f)
                {
                    continue;
                }

                float3 at = lane.Path.PointAt(Inset);
                float3 d = math.normalizesafe(new float3(lane.Path.DirectionAt(Inset).x, 0f, lane.Path.DirectionAt(Inset).z), new float3(0f, 0f, 1f));
                float3 right = new float3(d.z, 0f, -d.x);
                float3 p = at + right * Aside;
                p.y = MapSession.GroundHeight(p.x, p.z);
                // The model's lamps face its -X: turn it so -X looks back down the track at the trains coming (its +X along d).
                m_Signals.Add(new Signal { Lane = lane.Id, Position = p, Facing = -d, Yaw = AssetModels.YawOf(new float2(-d.z, d.x)) });
            }
        }

        void Draw(List<Matrix4x4> matrices, Color color)
        {
            if (matrices.Count == 0) return;
            var parameters = new RenderParams(CityMaterials.Unlit(color)) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            for (int start = 0; start < matrices.Count; start += m_Buffer.Length)
            {
                int count = Mathf.Min(m_Buffer.Length, matrices.Count - start);
                matrices.CopyTo(start, m_Buffer, 0, count);
                parameters.worldBounds = InstanceBounds.Of(m_Cube, m_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, m_Cube, 0, m_Buffer, count);
            }
        }
    }
}
