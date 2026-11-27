using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transport;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// What the player set on roads beyond their shape and lanes: junction control,
    /// right of way, crossings, signal timings and tolls per node, and the wires
    /// over each segment, the gauge of its tram track (version 2) and the layout
    /// and reserved bays of its kerb parking (version 3) and its noise walls
    /// (version 4, issue #111). Kept apart from core.roads so each can change on its own;
    /// read after it, since it refers to its nodes and segments.
    /// </summary>
    [SaveSection]
    public sealed class JunctionSaveSection : SaveSection
    {
        public override string Id => "core.junctions";
        public override int Version => 4;
        public override int Order => 101;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            var nodes = new List<Entity>();
            foreach (Entity node in w.Owned(ComponentType.ReadOnly<RoadNode>()))
            {
                if (em.HasComponent<RoadJunctionSettings>(node) || em.HasBuffer<JunctionArmSetting>(node))
                {
                    nodes.Add(node);
                }
            }

            w.Out.Write(nodes.Count);
            foreach (Entity node in nodes)
            {
                w.WriteEntity(node);
                JunctionSettings s = JunctionEditor.Get(em, node);
                w.Out.Write(s.Override);
                w.Out.Write((byte)s.Control);
                w.Out.Write(s.GreenMs);
                w.Out.Write(s.OffsetMs);
                w.Out.Write(s.TollCents);
                w.Out.Write(s.TollServiceMs);

                var arms = new List<JunctionArmSetting>();
                if (em.HasBuffer<JunctionArmSetting>(node))
                {
                    foreach (JunctionArmSetting a in em.GetBuffer<JunctionArmSetting>(node, isReadOnly: true))
                    {
                        if (em.Exists(a.Segment) && em.HasComponent<RoadSegment>(a.Segment))
                        {
                            arms.Add(a);
                        }
                    }
                }

                w.Out.Write(arms.Count);
                foreach (JunctionArmSetting a in arms)
                {
                    w.WriteEntity(a.Segment);
                    w.Out.Write(a.Arm.OverrideRule);
                    w.Out.Write((byte)a.Arm.Rule);
                    w.Out.Write((byte)a.Arm.Crossing);
                }
            }

            var wired = new List<Entity>();
            foreach (Entity segment in w.Owned(ComponentType.ReadOnly<RoadSegment>()))
            {
                if (em.HasComponent<RoadCrossSectionInfo>(segment))
                {
                    RoadCrossSectionInfo info = em.GetComponentData<RoadCrossSectionInfo>(segment);
                    if (info.Overhead != OverheadWires.None || info.TrackGaugeMm != 0 || !info.Kerb.Equals(default(KerbParking)) ||
                        info.NoiseWalls != NoiseWallSides.None)
                    {
                        wired.Add(segment);
                    }
                }
            }

            w.Out.Write(wired.Count);
            foreach (Entity segment in wired)
            {
                w.WriteEntity(segment);
                RoadCrossSectionInfo info = em.GetComponentData<RoadCrossSectionInfo>(segment);
                w.Out.Write((byte)info.Overhead);
                w.Out.Write(info.TrackGaugeMm);
                w.Out.Write((byte)info.Kerb.Layout);
                w.Out.Write(info.Kerb.Disabled);
                w.Out.Write(info.Kerb.EvCharging);
                w.Out.Write(info.Kerb.Loading);
                w.Out.Write(info.Kerb.Taxi);
                w.Out.Write(info.Kerb.Police);
                w.Out.Write(info.Kerb.Ambulance);
                w.Out.Write((byte)info.Kerb.Charger);
                w.Out.Write((byte)info.NoiseWalls);
                w.Out.Write(info.NoiseWallHeight);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int nodes = r.In.ReadInt32();
            for (int i = 0; i < nodes; i++)
            {
                Entity node = r.ReadEntity();
                var s = new JunctionSettings
                {
                    Override = r.In.ReadBoolean(),
                    Control = (IntersectionControl)r.In.ReadByte(),
                    GreenMs = r.In.ReadInt32(),
                    OffsetMs = r.In.ReadInt32(),
                    TollCents = r.In.ReadInt32(),
                    TollServiceMs = r.In.ReadInt32(),
                };

                if (!s.IsAuto)
                {
                    em.AddComponentData(node, new RoadJunctionSettings { Settings = s });
                }

                int arms = r.In.ReadInt32();
                DynamicBuffer<JunctionArmSetting> buffer = arms > 0 ? em.AddBuffer<JunctionArmSetting>(node) : default;
                for (int k = 0; k < arms; k++)
                {
                    var a = new JunctionArmSetting
                    {
                        Segment = r.ReadEntity(),
                        Arm = new ArmSettings
                        {
                            OverrideRule = r.In.ReadBoolean(),
                            Rule = (ApproachRule)r.In.ReadByte(),
                            Crossing = (CrossingRule)r.In.ReadByte(),
                        },
                    };
                    buffer.Add(a);
                }
            }

            int wired = r.In.ReadInt32();
            for (int i = 0; i < wired; i++)
            {
                Entity segment = r.ReadEntity();
                var wires = (OverheadWires)r.In.ReadByte();
                ushort gauge = r.Version >= 2 ? r.In.ReadUInt16() : (ushort)0;
                KerbParking kerb = default;
                if (r.Version >= 3)
                {
                    kerb = new KerbParking
                    {
                        Layout = (ParkingLayout)r.In.ReadByte(),
                        Disabled = r.In.ReadByte(),
                        EvCharging = r.In.ReadByte(),
                        Loading = r.In.ReadByte(),
                        Taxi = r.In.ReadByte(),
                        Police = r.In.ReadByte(),
                        Ambulance = r.In.ReadByte(),
                        Charger = (ChargerKind)r.In.ReadByte(),
                    };
                }

                NoiseWallSides walls = NoiseWallSides.None;
                float wallHeight = 0f;
                if (r.Version >= 4)
                {
                    walls = (NoiseWallSides)r.In.ReadByte();
                    wallHeight = r.In.ReadSingle();
                }

                if (em.HasComponent<RoadCrossSectionInfo>(segment))
                {
                    RoadCrossSectionInfo info = em.GetComponentData<RoadCrossSectionInfo>(segment);
                    info.Overhead = wires;
                    info.Kerb = kerb;
                    info.TrackGaugeMm = gauge;
                    info.NoiseWalls = walls;
                    info.NoiseWallHeight = wallHeight;
                    em.SetComponentData(segment, info);
                }
            }

            // Lanes are derived: drop them so they rebuild from what was loaded. The road
            // version is saved state, so it must stay as core.roads read it.
            using EntityQuery lanes = em.CreateEntityQuery(typeof(LaneNetworkSingleton));
            em.DestroyEntity(lanes);
        }
    }
}
