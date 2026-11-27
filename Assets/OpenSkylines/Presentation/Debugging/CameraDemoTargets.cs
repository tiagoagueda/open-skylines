using System.Collections.Generic;
using OpenSkylines.Core.Cameras;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Debugging
{
    /// <summary>
    /// Stand-in things to follow on an empty map (the real city's are in
    /// UI/Camera/CityCameraTargets.cs): cars that drive
    /// round the demo town, people who walk its pavements, and one tower block.
    /// A developer tool (<c>-oscamerademo</c> or the console's <c>camera demo</c>);
    /// it is also the smallest example of an <see cref="ICameraTargetSource"/>.
    /// </summary>
    public sealed class CameraDemoTargets : MonoBehaviour, ICameraTargetSource
    {
        /// <summary>A thing moving round a closed loop of corners at a steady speed.</summary>
        sealed class Mover : ICameraTarget
        {
            public string Name { get; set; }
            public CameraTargetKind Kind { get; set; }
            public bool IsValid => Body != null;
            public float3 Position { get; set; }
            public float3 Forward { get; set; }
            public float Height { get; set; }
            public float EyeHeight { get; set; }

            public float2[] Loop;
            public float Speed;
            public float Travelled;
            public Transform Body;

            public void Step(float dt)
            {
                Travelled += Speed * dt;
                float total = 0f;
                for (int i = 0; i < Loop.Length; i++) total += math.distance(Loop[i], Loop[(i + 1) % Loop.Length]);
                float along = Travelled % total;
                for (int i = 0; i < Loop.Length; i++)
                {
                    float2 a = Loop[i], b = Loop[(i + 1) % Loop.Length];
                    float length = math.distance(a, b);
                    if (along <= length)
                    {
                        float2 p = math.lerp(a, b, along / length);
                        float2 dir = math.normalizesafe(b - a);
                        Position = new float3(p.x, MapSession.GroundHeight(p.x, p.y), p.y);
                        Forward = new float3(dir.x, 0f, dir.y);
                        break;
                    }

                    along -= length;
                }

                if (Body != null)
                {
                    Body.SetPositionAndRotation(Position + new float3(0f, Height * 0.5f, 0f), Quaternion.LookRotation(Forward, Vector3.up));
                }
            }
        }

        readonly List<ICameraTarget> m_Targets = new List<ICameraTarget>();
        readonly List<Mover> m_Movers = new List<Mover>();
        Cameras.RtsCameraController m_Camera;

        public static CameraDemoTargets Spawn(float3 centre)
        {
            var existing = FindAnyObjectByType<CameraDemoTargets>();
            if (existing != null)
            {
                return existing;
            }

            var host = new GameObject("Camera demo targets");
            var demo = host.AddComponent<CameraDemoTargets>();
            demo.Build(centre);
            return demo;
        }

        void Build(float3 centre)
        {
            float2 c = centre.xz;

            // Cars on the outer ring road of the demo grid (±180 m), keeping to the right.
            float2[] ring = Square(c, 176f, clockwise: false);
            Color[] paint = { new Color(0.75f, 0.12f, 0.1f), new Color(0.1f, 0.3f, 0.7f), new Color(0.9f, 0.85f, 0.8f) };
            for (int i = 0; i < 3; i++)
            {
                AddMover(Translations.Mark("Demo car"), CameraTargetKind.Vehicle, ring, 11f + i * 2f, i * 480f,
                    new Vector3(1.8f, 1.5f, 4.4f), paint[i], height: 1.5f, eyes: 1.2f);
            }

            // People on the pavements round the middle block.
            float2[] pavement = Square(c, 66f, clockwise: true);
            Color[] clothes = { new Color(0.85f, 0.55f, 0.2f), new Color(0.3f, 0.6f, 0.35f), new Color(0.55f, 0.35f, 0.6f), new Color(0.2f, 0.2f, 0.25f) };
            for (int i = 0; i < 4; i++)
            {
                AddMover(Translations.Mark("Demo resident"), CameraTargetKind.Citizen, pavement, 1.3f + 0.1f * i, i * 130f,
                    new Vector3(0.5f, 1.75f, 0.35f), clothes[i], height: 1.75f, eyes: 1.65f);
            }

            // A tower block in the middle of the town.
            float3 lot = new float3(c.x, MapSession.GroundHeight(c.x, c.y), c.y);
            GameObject tower = GameObject.CreatePrimitive(PrimitiveType.Cube);
            tower.name = "Demo tower";
            tower.transform.SetParent(transform, false);
            tower.transform.SetPositionAndRotation(lot + new float3(0f, 18f, 0f), Quaternion.identity);
            tower.transform.localScale = new Vector3(30f, 36f, 30f);
            Paint(tower, new Color(0.7f, 0.68f, 0.62f));
            m_Targets.Add(new FixedCameraTarget { Name = Translations.Mark("Tower block"), Kind = CameraTargetKind.Building, Position = lot, Height = 36f });
        }

        void AddMover(string name, CameraTargetKind kind, float2[] loop, float speed, float start, Vector3 size, Color color, float height, float eyes)
        {
            GameObject body = GameObject.CreatePrimitive(kind == CameraTargetKind.Citizen ? PrimitiveType.Capsule : PrimitiveType.Cube);
            body.name = name;
            body.transform.SetParent(transform, false);
            body.transform.localScale = kind == CameraTargetKind.Citizen ? new Vector3(size.x, size.y * 0.5f, size.x) : size;
            Paint(body, color);
            var mover = new Mover
            {
                Name = name, Kind = kind, Loop = loop, Speed = speed, Travelled = start,
                Height = height, EyeHeight = eyes, Body = body.transform,
            };
            mover.Step(0f);
            m_Movers.Add(mover);
            m_Targets.Add(mover);
        }

        static void Paint(GameObject go, Color color)
        {
            Destroy(go.GetComponent<Collider>());
            go.GetComponent<Renderer>().sharedMaterial = CityMaterials.Lit(color);
        }

        static float2[] Square(float2 c, float half, bool clockwise)
        {
            var corners = new[]
            {
                c + new float2(-half, -half), c + new float2(-half, half), c + new float2(half, half), c + new float2(half, -half),
            };
            if (!clockwise)
            {
                System.Array.Reverse(corners);
            }

            return corners;
        }

        void OnEnable() => CameraTargets.Register(this);

        void OnDisable() => CameraTargets.Unregister(this);

        void Update()
        {
            // Demo movers keep the game's speed: they stop when it is paused.
            float dt = Time.deltaTime * (GameSpeed.Paused ? 0f : GameSpeed.Multiplier);
            if (m_Camera == null)
            {
                m_Camera = FindAnyObjectByType<Cameras.RtsCameraController>();
            }

            // Through someone's eyes, their own body would fill the view: hide it.
            ICameraTarget eyes = m_Camera != null && m_Camera.View == Cameras.FollowView.Eyes ? m_Camera.Target : null;
            foreach (Mover mover in m_Movers)
            {
                mover.Step(dt);
                if (mover.Body != null)
                {
                    mover.Body.GetComponent<Renderer>().enabled = !ReferenceEquals(mover, eyes);
                }
            }
        }

        public bool TryPick(float3 origin, float3 direction, float maxDistance, out ICameraTarget target, out float distanceAlongRay)
        {
            target = null;
            distanceAlongRay = float.PositiveInfinity;
            foreach (ICameraTarget t in m_Targets)
            {
                float3 centre = t.Position + new float3(0f, t.Height * 0.5f, 0f);
                float radius = t.Kind == CameraTargetKind.Building ? 22f : math.max(2.5f, t.Height);
                float off = CameraTargets.DistanceToRay(centre, origin, direction, out float along);

                // Small things are hard to hit from far away: let the pick radius grow with distance.
                radius = math.max(radius, along * 0.01f);
                if (off <= radius && along > 0f && along < maxDistance && along < distanceAlongRay)
                {
                    distanceAlongRay = along;
                    target = t;
                }
            }

            return target != null;
        }

        public ICameraTarget Any(CameraTargetKind kind, float3 near, uint seed)
        {
            var matching = m_Targets.FindAll(t => t.Kind == kind);
            return matching.Count == 0 ? null : matching[(int)(seed % (uint)matching.Count)];
        }
    }
}
