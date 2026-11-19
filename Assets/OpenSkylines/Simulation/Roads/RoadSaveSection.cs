using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// The road graph: nodes with their segment lists, segments with their
    /// curves, trims and underground modules, and the network version. Lanes and
    /// meshes are derived data and are rebuilt after a load.
    /// </summary>
    [SaveSection]
    public sealed class RoadSaveSection : SaveSection
    {
        public override string Id => "core.roads";
        public override int Version => 1;
        public override int Order => 100;

        public override ComponentType[] OwnedComponents => new[]
        {
            ComponentType.ReadOnly<RoadNode>(),
            ComponentType.ReadOnly<RoadSegment>(),
        };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            w.Out.Write(RoadNetworkEditor.GetVersion(em));

            List<Entity> nodes = w.Owned(ComponentType.ReadOnly<RoadNode>());
            w.Out.Write(nodes.Count);
            foreach (Entity node in nodes)
            {
                RoadNode n = em.GetComponentData<RoadNode>(node);
                w.WriteOwned(node);
                w.Write(n.Position);
                w.Out.Write(n.Revision);
                DynamicBuffer<NodeSegment> segments = em.GetBuffer<NodeSegment>(node, isReadOnly: true);
                w.Out.Write(segments.Length);
                foreach (NodeSegment s in segments)
                {
                    w.WriteEntity(s.Segment);
                }
            }

            List<Entity> list = w.Owned(ComponentType.ReadOnly<RoadSegment>());
            w.Out.Write(list.Count);
            foreach (Entity segment in list)
            {
                RoadSegment s = em.GetComponentData<RoadSegment>(segment);
                w.WriteOwned(segment);
                w.WriteEntity(s.Start);
                w.WriteEntity(s.End);
                w.Write(s.Curve.A);
                w.Write(s.Curve.B);
                w.Write(s.Curve.C);
                w.Write(s.Curve.D);
                w.Out.Write(s.Length);
                w.Out.Write(s.StartTrim);
                w.Out.Write(s.EndTrim);
                w.Out.Write(s.Revision);

                if (em.HasBuffer<SegmentUndergroundModule>(segment))
                {
                    DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(segment, isReadOnly: true);
                    w.Out.Write(modules.Length);
                    foreach (SegmentUndergroundModule m in modules)
                    {
                        w.Out.Write((byte)m.Module.Kind);
                        w.Out.Write(m.Module.Rating);
                        w.Out.Write(m.Module.Offset);
                        w.Out.Write(m.Module.Depth);
                    }
                }
                else
                {
                    w.Out.Write(-1);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            uint version = r.In.ReadUInt32();
            Entity network = RoadNetworkEditor.GetOrCreateNetwork(em);
            em.SetComponentData(network, new RoadNetwork { Version = version });

            int nodeCount = r.In.ReadInt32();
            for (int i = 0; i < nodeCount; i++)
            {
                Entity node = r.ReadEntity();
                var data = new RoadNode { Position = r.ReadFloat3(), Revision = r.In.ReadUInt32() };
                int count = r.In.ReadInt32();
                var segments = new Entity[count];
                for (int k = 0; k < count; k++)
                {
                    segments[k] = r.ReadEntity();
                }

                em.AddComponentData(node, data);
                DynamicBuffer<NodeSegment> buffer = em.AddBuffer<NodeSegment>(node);
                foreach (Entity s in segments)
                {
                    buffer.Add(new NodeSegment { Segment = s });
                }
            }

            int segmentCount = r.In.ReadInt32();
            for (int i = 0; i < segmentCount; i++)
            {
                Entity segment = r.ReadEntity();
                var data = new RoadSegment
                {
                    Start = r.ReadEntity(),
                    End = r.ReadEntity(),
                    Curve = new Bezier3(r.ReadFloat3(), r.ReadFloat3(), r.ReadFloat3(), r.ReadFloat3()),
                    Length = r.In.ReadSingle(),
                    StartTrim = r.In.ReadSingle(),
                    EndTrim = r.In.ReadSingle(),
                    Revision = r.In.ReadUInt32(),
                };
                em.AddComponentData(segment, data);

                int modules = r.In.ReadInt32();
                if (modules >= 0)
                {
                    var list = new SegmentUndergroundModule[modules];
                    for (int k = 0; k < modules; k++)
                    {
                        list[k] = new SegmentUndergroundModule(new UndergroundModule(
                            (UtilityKind)r.In.ReadByte(), r.In.ReadUInt16(), r.In.ReadSingle(), r.In.ReadSingle()));
                    }

                    DynamicBuffer<SegmentUndergroundModule> buffer = em.AddBuffer<SegmentUndergroundModule>(segment);
                    foreach (SegmentUndergroundModule m in list)
                    {
                        buffer.Add(m);
                    }
                }
            }
        }

        public override void ReadMissing(SaveReader r)
        {
            Entity network = RoadNetworkEditor.GetOrCreateNetwork(r.EntityManager);
            r.EntityManager.SetComponentData(network, new RoadNetwork { Version = 0 });
        }
    }
}
