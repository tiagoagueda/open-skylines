using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Reads and changes what the player set at junctions. Every change bumps the
    /// road network version, so the lane network and traffic rebuild with it.
    /// </summary>
    public static class JunctionEditor
    {
        /// <summary>The node's settings, <see cref="JunctionSettings.Auto"/> when the player set none.</summary>
        public static JunctionSettings Get(EntityManager em, Entity node) =>
            em.HasComponent<RoadJunctionSettings>(node) ? em.GetComponentData<RoadJunctionSettings>(node).Settings : JunctionSettings.Auto;

        /// <summary>The setting for one road at the node; default (auto) when none.</summary>
        public static ArmSettings GetArm(EntityManager em, Entity node, Entity segment)
        {
            if (!em.HasBuffer<JunctionArmSetting>(node))
            {
                return default;
            }

            foreach (JunctionArmSetting a in em.GetBuffer<JunctionArmSetting>(node, isReadOnly: true))
            {
                if (a.Segment == segment)
                {
                    return a.Arm;
                }
            }

            return default;
        }

        /// <summary>Sets the node's settings. Returns false when the node does not exist.</summary>
        public static bool Set(EntityManager em, Entity node, JunctionSettings settings)
        {
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<RoadNode>(node))
            {
                return false;
            }

            settings = settings.Clamped();
            if (em.HasComponent<RoadJunctionSettings>(node))
            {
                em.SetComponentData(node, new RoadJunctionSettings { Settings = settings });
            }
            else
            {
                em.AddComponentData(node, new RoadJunctionSettings { Settings = settings });
            }

            RoadNetworkEditor.Touch(em, node);
            return true;
        }

        /// <summary>Sets one road's priority and crossing at the node. Returns false when the road does not meet the node.</summary>
        public static bool SetArm(EntityManager em, Entity node, Entity segment, ArmSettings arm)
        {
            if (node == Entity.Null || !em.Exists(node) || !Meets(em, node, segment))
            {
                return false;
            }

            DynamicBuffer<JunctionArmSetting> buffer = em.HasBuffer<JunctionArmSetting>(node)
                ? em.GetBuffer<JunctionArmSetting>(node)
                : em.AddBuffer<JunctionArmSetting>(node);
            Prune(em, buffer);
            int index = -1;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i].Segment == segment)
                {
                    index = i;
                }
            }

            if (arm.IsAuto)
            {
                if (index >= 0)
                {
                    buffer.RemoveAt(index);
                }
            }
            else if (index >= 0)
            {
                buffer[index] = new JunctionArmSetting { Segment = segment, Arm = arm };
            }
            else
            {
                buffer.Add(new JunctionArmSetting { Segment = segment, Arm = arm });
            }

            RoadNetworkEditor.Touch(em, node);
            return true;
        }

        /// <summary>Back to the game's choices for the node and every road at it.</summary>
        public static bool Reset(EntityManager em, Entity node)
        {
            if (node == Entity.Null || !em.Exists(node))
            {
                return false;
            }

            if (em.HasComponent<RoadJunctionSettings>(node))
            {
                em.RemoveComponent<RoadJunctionSettings>(node);
            }

            if (em.HasBuffer<JunctionArmSetting>(node))
            {
                em.RemoveComponent<JunctionArmSetting>(node);
            }

            RoadNetworkEditor.Touch(em, node);
            return true;
        }

        /// <summary>The segment at the node whose direction from the node is closest to <paramref name="towards"/> (on XZ).</summary>
        public static Entity ArmTowards(EntityManager em, Entity node, float3 towards)
        {
            float3 centre = em.GetComponentData<RoadNode>(node).Position;
            float2 wanted = math.normalizesafe((towards - centre).xz);
            Entity best = Entity.Null;
            float bestDot = -2f;
            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
            {
                RoadSegment data = em.GetComponentData<RoadSegment>(s.Segment);
                float2 direction = math.normalizesafe(RoadGeometry.ArmDirection(data.Curve, data.Start == node).xz);
                float d = math.dot(direction, wanted);
                if (d > bestDot)
                {
                    bestDot = d;
                    best = s.Segment;
                }
            }

            return best;
        }

        /// <summary>The node's settings in the lane network builder's form, keyed by segment index; null when all are automatic.</summary>
        public static JunctionInput ReadInput(EntityManager em, Entity node, Dictionary<Entity, int> segmentIndex)
        {
            bool hasSettings = em.HasComponent<RoadJunctionSettings>(node);
            bool hasArms = em.HasBuffer<JunctionArmSetting>(node) && em.GetBuffer<JunctionArmSetting>(node, isReadOnly: true).Length > 0;
            if (!hasSettings && !hasArms)
            {
                return null;
            }

            var input = new JunctionInput { Settings = Get(em, node) };
            if (hasArms)
            {
                foreach (JunctionArmSetting a in em.GetBuffer<JunctionArmSetting>(node, isReadOnly: true))
                {
                    if (segmentIndex.TryGetValue(a.Segment, out int index))
                    {
                        input.Arms[index] = a.Arm;
                    }
                }
            }

            return input;
        }

        static bool Meets(EntityManager em, Entity node, Entity segment)
        {
            if (segment == Entity.Null || !em.HasBuffer<NodeSegment>(node))
            {
                return false;
            }

            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
            {
                if (s.Segment == segment)
                {
                    return true;
                }
            }

            return false;
        }

        // Settings for roads that are gone are dropped when the node is next edited.
        static void Prune(EntityManager em, DynamicBuffer<JunctionArmSetting> buffer)
        {
            for (int i = buffer.Length - 1; i >= 0; i--)
            {
                if (!em.Exists(buffer[i].Segment))
                {
                    buffer.RemoveAt(i);
                }
            }
        }
    }
}
