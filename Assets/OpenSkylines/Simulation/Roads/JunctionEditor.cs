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

            RemoveStages(em, node);
            LaneConnectionEditor.Remove(em, node); // lane connections and turn bans too (issues #160, #161)
            RoadNetworkEditor.Touch(em, node);
            return true;
        }

        /// <summary>Most stages a player's signal plan may have.</summary>
        public const int MaxStages = 12;

        /// <summary>Whether the player set the node's signal stages (issue #162).</summary>
        public static bool HasStages(EntityManager em, Entity node) =>
            em.HasBuffer<JunctionSignalStage>(node) && em.GetBuffer<JunctionSignalStage>(node, isReadOnly: true).Length > 0;

        /// <summary>The player's signal stages at the node and their movements (on roads still there); empty when the game's are used.</summary>
        public static void GetStages(EntityManager em, Entity node, List<JunctionSignalStage> stages, List<JunctionStageMovement> movements)
        {
            stages.Clear();
            movements.Clear();
            if (!HasStages(em, node))
            {
                return;
            }

            foreach (JunctionSignalStage s in em.GetBuffer<JunctionSignalStage>(node, isReadOnly: true))
            {
                stages.Add(s);
            }

            if (em.HasBuffer<JunctionStageMovement>(node))
            {
                foreach (JunctionStageMovement m in em.GetBuffer<JunctionStageMovement>(node, isReadOnly: true))
                {
                    if (m.Stage < stages.Count && em.Exists(m.From) && em.Exists(m.To) && em.HasComponent<RoadSegment>(m.From) && em.HasComponent<RoadSegment>(m.To))
                    {
                        movements.Add(m);
                    }
                }
            }
        }

        /// <summary>
        /// Sets the player's signal stages at the node (issue #162): greens in order, and
        /// the movements of each (<see cref="JunctionStageMovement.Stage"/> indexes
        /// <paramref name="stages"/>). Empty or null stages go back to the game's. Returns
        /// false when the node does not exist, there are too many stages, or a movement
        /// names a stage that is not there or a road that does not meet the node.
        /// </summary>
        public static bool SetStages(EntityManager em, Entity node, IReadOnlyList<JunctionSignalStage> stages, IReadOnlyList<JunctionStageMovement> movements)
        {
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<RoadNode>(node))
            {
                return false;
            }

            int count = stages?.Count ?? 0;
            if (count > MaxStages)
            {
                return false;
            }

            if (count > 0 && movements != null)
            {
                foreach (JunctionStageMovement m in movements)
                {
                    if (m.Stage >= count || !Meets(em, node, m.From) || !Meets(em, node, m.To) || m.Crossing && m.From != m.To)
                    {
                        return false;
                    }
                }
            }

            RemoveStages(em, node);
            if (count > 0)
            {
                DynamicBuffer<JunctionSignalStage> s = em.AddBuffer<JunctionSignalStage>(node);
                for (int i = 0; i < count; i++)
                {
                    JunctionSignalStage stage = stages[i];
                    stage.GreenMs = stage.GreenMs <= 0 ? 0 : math.clamp(stage.GreenMs, JunctionSettings.MinGreenMs, JunctionSettings.MaxGreenMs);
                    s.Add(stage);
                }

                DynamicBuffer<JunctionStageMovement> ms = em.AddBuffer<JunctionStageMovement>(node);
                if (movements != null)
                {
                    foreach (JunctionStageMovement m in movements)
                    {
                        ms.Add(m);
                    }
                }
            }

            RoadNetworkEditor.Touch(em, node);
            return true;
        }

        static void RemoveStages(EntityManager em, Entity node)
        {
            if (em.HasBuffer<JunctionSignalStage>(node))
            {
                em.RemoveComponent<JunctionSignalStage>(node);
            }

            if (em.HasBuffer<JunctionStageMovement>(node))
            {
                em.RemoveComponent<JunctionStageMovement>(node);
            }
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
            bool hasStages = HasStages(em, node);
            List<LaneRule> laneRules = LaneConnectionEditor.ReadInput(em, node, segmentIndex); // issue #160
            if (!hasSettings && !hasArms && !hasStages && laneRules == null)
            {
                return null;
            }

            var input = new JunctionInput { Settings = Get(em, node), LaneRules = laneRules };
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

            if (hasStages)
            {
                // The player's stages (issue #162); movements on roads that are gone are left out.
                input.Stages = new List<SignalStageInput>();
                foreach (JunctionSignalStage s in em.GetBuffer<JunctionSignalStage>(node, isReadOnly: true))
                {
                    input.Stages.Add(new SignalStageInput { GreenMs = s.GreenMs });
                }

                if (em.HasBuffer<JunctionStageMovement>(node))
                {
                    foreach (JunctionStageMovement m in em.GetBuffer<JunctionStageMovement>(node, isReadOnly: true))
                    {
                        if (m.Stage < input.Stages.Count && segmentIndex.TryGetValue(m.From, out int from) && segmentIndex.TryGetValue(m.To, out int to))
                        {
                            input.Stages[m.Stage].Movements.Add(new StageMovementInput { FromSegment = from, ToSegment = to, Crossing = m.Crossing, Yield = m.Yield });
                        }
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
