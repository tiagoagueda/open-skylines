using System.Collections.Generic;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Traffic;
using OpenSquare.Presentation.Assets;
using OpenSquare.Simulation.Roads;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSquare.Presentation.Roads
{
    /// <summary>
    /// What the player set at junctions, drawn where it stands (#563, #564):
    /// <list type="bullet">
    /// <item>a sign about turning on red at each approach whose
    /// <see cref="ArmSettings.TurnOnRed"/> is set, beside the kerb the traffic
    /// comes up on, facing it: the green arrow where it is allowed (pointing
    /// to the near side), the struck-through arrow where it is forbidden;</item>
    /// <item>modal filters (<see cref="ModalFilterEditor"/>, issue #168) across
    /// the carriageway a little back from the junction: a row of bollards, a bus
    /// gate (its sign each side, the carriageway open between), or a closure
    /// (bollards closer together, the road-closed sign).</item>
    /// <item>speed limit signs where a limit changes (issue #734).</item>
    /// </list>
    /// Models from core.europe-signs and core.europe-starter; nothing drawn
    /// without them. Placed again when the road network changes. Reads the
    /// simulation only.
    /// </summary>
    public sealed class JunctionFurniturePresenter : MonoBehaviour
    {
        public const string TurnOnRedModel = "core.europe-signs/turn-on-red", TurnOnRedLeftModel = "core.europe-signs/turn-on-red-lh";
        public const string NoTurnOnRedModel = "core.europe-signs/no-turn-on-red", BusGateModel = "core.europe-signs/bus-gate";
        public const string RoadClosedModel = "core.europe-signs/road-closed", BollardModel = "core.europe-starter/bollard";

        /// <summary>Speed limit signs, followed by the limit in km/h (the first style of <see cref="SpeedSignStyles"/>).</summary>
        public const string SpeedLimitModel = "core.europe-signs/speed-limit-";

        /// <summary>How far back from the junction's mouth signs and filters stand, metres, and how far outside the carriageway a sign's post is.</summary>
        const float SignBack = 3f, FilterBack = 2f, SignAside = 0.5f;

        /// <summary>Bollards' spacing across the carriageway, metres: wide enough for a bicycle, closer for a closure.</summary>
        const float BollardSpacing = 1.6f, ClosedSpacing = 1.1f;

        readonly ModelSet m_Models = new();
        uint m_BuiltVersion = uint.MaxValue;
        int m_BuiltCatalog = -1;
        World m_World;
        EntityQuery m_Network;

        /// <summary>Signs and filters placed, for the debug overlay and tests.</summary>
        public int SignCount { get; private set; }
        public int FilterCount { get; private set; }

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            EntityManager em = world.EntityManager;
            if (world != m_World)
            {
                m_World = world;
                m_Network = em.CreateEntityQuery(typeof(RoadNetwork));
                m_BuiltVersion = uint.MaxValue;
            }

            if (m_Network.TryGetSingleton(out RoadNetwork network) && (network.Version != m_BuiltVersion || AssetCatalog.Generation != m_BuiltCatalog))
            {
                m_BuiltVersion = network.Version;
                m_BuiltCatalog = AssetCatalog.Generation;
                Build(em);
            }

            m_Models.Draw();
        }

        static uint Key(string fullId) => AssetCatalog.Current?.Find(fullId)?.Key ?? 0;

        void Build(EntityManager em)
        {
            m_Models.Clear();
            SignCount = FilterCount = 0;
            bool leftHand = Core.Setup.GameSetup.Current?.TrafficSides.Road == Core.Setup.TrafficSide.Left;
            uint allowed = Key(leftHand ? TurnOnRedLeftModel : TurnOnRedModel), forbidden = Key(NoTurnOnRedModel);
            uint busGate = Key(BusGateModel), closed = Key(RoadClosedModel), bollard = Key(BollardModel);

            // Turning on red: per approach, from the junctions' arm settings.
            using (EntityQuery nodes = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNode>(), ComponentType.ReadOnly<JunctionArmSetting>()))
            using (NativeArray<Entity> entities = nodes.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity node in entities)
                {
                    foreach (JunctionArmSetting a in em.GetBuffer<JunctionArmSetting>(node, isReadOnly: true))
                    {
                        if (a.Arm.TurnOnRed == TurnOnRedSign.None || !Mouth(em, node, a.Segment, out Approach ap)) continue;
                        uint key = a.Arm.TurnOnRed == TurnOnRedSign.Allowed ? allowed : forbidden;
                        if (key == 0) continue;
                        // Traffic comes up on its right (left, where it keeps left): the sign stands outside that edge, facing it.
                        float offset = leftHand ? ap.Carriageway.y + SignAside : ap.Carriageway.x - SignAside;
                        AddSign(key, ap.End + ap.Away * SignBack + ap.Right * offset, ap.Away);
                    }
                }
            }

            // Modal filters: across the carriageway, a little back from the junction.
            foreach ((Entity segment, Entity node, VehicleMask stopped) in ModalFilterEditor.All(em))
            {
                ModalFilterKind kind = ModalFilters.KindOf(stopped);
                if (kind == ModalFilterKind.None || !Mouth(em, node, segment, out Approach ap)) continue;
                float3 at = ap.End + ap.Away * FilterBack;
                FilterCount++;
                if (kind == ModalFilterKind.BusGate)
                {
                    // A bus gate: its sign at both kerbs, the carriageway left open for the buses.
                    if (busGate == 0) continue;
                    AddSign(busGate, at + ap.Right * (ap.Carriageway.x - SignAside), ap.Away);
                    AddSign(busGate, at + ap.Right * (ap.Carriageway.y + SignAside), -ap.Away);
                    continue;
                }

                // Bollards (and a closure, closer together under the road-closed sign), people and bicycles between.
                float spacing = kind == ModalFilterKind.Closed ? ClosedSpacing : BollardSpacing;
                float width = ap.Carriageway.y - ap.Carriageway.x;
                int count = math.max(2, (int)math.floor(width / spacing) + 1);
                if (bollard != 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        float o = math.lerp(ap.Carriageway.x + 0.3f, ap.Carriageway.y - 0.3f, i / (float)(count - 1));
                        float3 p = at + ap.Right * o;
                        p.y = MapSession.GroundHeight(p.x, p.z);
                        m_Models.Add(bollard, (Vector3)p, AssetModels.YawOf(ap.Away.xz));
                    }
                }

                if (kind == ModalFilterKind.Closed && closed != 0) AddSign(closed, at + ap.Right * (ap.Carriageway.x - SignAside), ap.Away);
            }

            PlaceSpeedSigns(em, leftHand);
        }

        /// <summary>
        /// Speed limit signs (issue #734), from the roads as they are: at a
        /// junction, a road whose limit none of the others there has is signed
        /// for the traffic turning into it (<see cref="SpeedZones.NeedsSign"/>).
        /// The look of the signs follows the player's units (<see cref="SpeedSignStyles"/>); nothing is drawn for a limit the style has no model of.
        /// </summary>
        void PlaceSpeedSigns(EntityManager em, bool leftHand)
        {
            var keys = new Dictionary<string, uint>();
            SpeedSignStyle style = SpeedSignStyles.For(Core.Setup.DisplayUnits.System);
            var arms = new List<(Entity segment, CrossSection section)>();
            var others = new List<float>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadNode>(), ComponentType.ReadOnly<NodeSegment>());
            using NativeArray<Entity> nodes = query.ToEntityArray(Allocator.Temp);
            foreach (Entity node in nodes)
            {
                DynamicBuffer<NodeSegment> buffer = em.GetBuffer<NodeSegment>(node, isReadOnly: true);
                if (buffer.Length < 2) continue;
                arms.Clear();
                for (int i = 0; i < buffer.Length; i++)
                {
                    Entity segment = buffer[i].Segment;
                    if (!em.Exists(segment)) continue;
                    CrossSection section = SegmentCrossSection.Read(em, segment);
                    if (section != null && section.Network == TrackNetwork.Road && section.Class != RoadClass.Footway) arms.Add((segment, section));
                }

                for (int i = 0; i < arms.Count; i++)
                {
                    others.Clear();
                    for (int j = 0; j < arms.Count; j++)
                    {
                        if (j != i) others.Add(arms[j].section.SpeedLimit);
                    }

                    float limit = arms[i].section.SpeedLimit;
                    if (!SpeedZones.NeedsSign(limit, others)) continue;
                    // Entering a zone with a plate of its own is signed with it; any other limit with the style's round or rectangular sign.
                    string model = style.ZoneModelFor(limit, others) ?? style.ModelFor(limit);
                    if (model == null) continue;
                    if (!keys.TryGetValue(model, out uint key)) keys[model] = key = Key(model);
                    if (key == 0 || !Mouth(em, node, arms[i].segment, out Approach ap) || !MayEnter(em, node, arms[i].segment, arms[i].section)) continue;
                    // Traffic turning in heads away from the junction on its right (left, where it keeps left): the sign stands there, facing it.
                    float offset = leftHand ? ap.Carriageway.x - SignAside : ap.Carriageway.y + SignAside;
                    AddSign(key, ap.End + ap.Away * SignBack + ap.Right * offset, -ap.Away);
                }
            }
        }

        /// <summary>Whether some lane of the road leaves the junction: no sign for those who may not turn in (a one-way street's far end).</summary>
        static bool MayEnter(EntityManager em, Entity node, Entity segment, CrossSection section)
        {
            bool atStart = em.GetComponentData<RoadSegment>(segment).Start == node;
            foreach (LaneSpec lane in section.Lanes)
            {
                if ((lane.Type == LaneType.Driving || lane.Type == LaneType.Bus) &&
                    lane.Direction != (atStart ? LaneDirection.Backward : LaneDirection.Forward))
                {
                    return true;
                }
            }

            return false;
        }

        void AddSign(uint key, float3 at, float3 facing)
        {
            at.y = MapSession.GroundHeight(at.x, at.z);
            // A sign's face is its +Z: turned to the drivers who come up to it.
            m_Models.Add(key, (Vector3)at, AssetModels.YawOf(math.normalizesafe(facing.xz, new float2(0f, 1f))));
            SignCount++;
        }

        /// <summary>Where a road meets a junction, looking away from it: its end, which way it leaves, its right, and its carriageway's edges across it.</summary>
        struct Approach
        {
            public float3 End, Away, Right;
            public float2 Carriageway;
        }

        static bool Mouth(EntityManager em, Entity node, Entity segment, out Approach ap)
        {
            ap = default;
            if (segment == Entity.Null || !em.Exists(segment) || !em.HasComponent<RoadSegment>(segment)) return false;
            RoadSegment s = em.GetComponentData<RoadSegment>(segment);
            if (s.Start != node && s.End != node) return false;
            CrossSection section = SegmentCrossSection.Read(em, segment);
            if (section == null || section.Network != TrackNetwork.Road) return false;
            bool atStart = s.Start == node;
            float2 cw = section.CarriagewayEdges();
            if (math.all(cw == float2.zero)) return false;
            float3 d = RoadGeometry.ArmDirection(s.Curve, atStart);
            ap.Away = math.normalizesafe(new float3(d.x, 0f, d.z), new float3(0f, 0f, 1f));
            ap.Right = Bezier3.RightOf(ap.Away);
            ap.End = s.Curve.Position(atStart ? s.StartT : s.EndT);
            // Looking away from the junction, a segment's right side is its left at its End.
            ap.Carriageway = atStart ? cw : -cw.yx;
            return true;
        }
    }
}
