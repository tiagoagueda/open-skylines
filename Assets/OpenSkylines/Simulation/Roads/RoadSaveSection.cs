using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// The road graph: nodes with their segment lists, segments with their
    /// curves, trims, cross-sections and underground modules, junction outlines,
    /// and the network version. The lane network and meshes are derived data and
    /// are rebuilt after a load.
    ///
    /// Version 2 adds each segment's cross-section (preset id, class, speed limit,
    /// lanes) and each node's junction outline. Version 1 roads load as the
    /// default local street. Version 3 adds each segment's vertical mode (follow
    /// the terrain, constant slope graded or elevated); older roads follow the terrain.
    /// Version 4 adds each segment's bridge spans (curve parameters, type, arch
    /// over the deck); elevated roads saved before get their bridges designed
    /// afresh when drawn. Version 5 adds when each segment was built (-1
    /// unknown), for demolition refunds. Version 6 ends with whether the
    /// network singleton exists: a city that never had one loads without one
    /// (older saves always get one), so a loaded game has the same lanes and
    /// traffic as the one that ran on (issue #373). Version 7 adds, after
    /// each segment's build date, what its owner paid for it and over how
    /// many metres (issue #543); older roads' is not known, refunded from the price.
    /// Version 8 adds each lane's lane-change ban (OSM's change:lanes, issue #566);
    /// older lanes ban none.
    /// </summary>
    [SaveSection]
    public sealed class RoadSaveSection : SaveSection
    {
        public override string Id => "core.roads";
        public override int Version => 8;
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

                if (em.HasBuffer<JunctionOutline>(node))
                {
                    DynamicBuffer<JunctionOutline> outline = em.GetBuffer<JunctionOutline>(node, isReadOnly: true);
                    w.Out.Write(outline.Length);
                    foreach (JunctionOutline p in outline)
                    {
                        w.Write(p.Point);
                    }
                }
                else
                {
                    w.Out.Write(0);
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

                CrossSection section = SegmentCrossSection.Read(em, segment);
                w.Out.Write(section.Id ?? string.Empty);
                w.Out.Write((byte)section.Class);
                w.Out.Write(section.SpeedLimit);
                w.Out.Write(section.Lanes.Count);
                foreach (LaneSpec lane in section.Lanes)
                {
                    w.Out.Write((byte)lane.Type);
                    w.Out.Write((byte)lane.Direction);
                    w.Out.Write(lane.Width);
                    w.Out.Write((byte)lane.Surface);
                    w.Out.Write((byte)lane.Turns);
                    w.Out.Write((byte)lane.Change); // version 8 (issue #566)
                }

                w.Out.Write((byte)s.Vertical);

                if (em.HasBuffer<RoadBridgeSpan>(segment))
                {
                    DynamicBuffer<RoadBridgeSpan> spans = em.GetBuffer<RoadBridgeSpan>(segment, isReadOnly: true);
                    w.Out.Write(spans.Length);
                    foreach (RoadBridgeSpan span in spans)
                    {
                        w.Out.Write(span.T0);
                        w.Out.Write(span.T1);
                        w.Out.Write((byte)span.Type);
                        w.Out.Write(span.Above);
                    }
                }
                else
                {
                    w.Out.Write(-1);
                }

                RoadBuilt dated = em.HasComponent<RoadBuilt>(segment) ? em.GetComponentData<RoadBuilt>(segment) : new RoadBuilt { CalendarMs = -1L, PaidCents = -1L };
                w.Out.Write(dated.CalendarMs);
                // Version 7: what was paid for it, over how many metres (issue #543).
                w.Out.Write(dated.PaidCents);
                w.Out.Write(dated.PaidMetres);
            }

            // Version 6: whether the road network exists at all. A city that never built a road has
            // none, so it has no lane network and no traffic; a load must not make an empty one (#373).
            using EntityQuery networks = em.CreateEntityQuery(typeof(RoadNetwork));
            w.Out.Write(!networks.IsEmpty);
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
                int count = r.ReadCount(sizeof(ulong), 4096, "a node's segments");
                var segments = new Entity[count];
                for (int k = 0; k < count; k++)
                {
                    segments[k] = r.ReadEntity();
                }

                var outline = new List<JunctionOutline>();
                if (r.Version >= 2)
                {
                    int points = r.In.ReadInt32();
                    for (int k = 0; k < points; k++)
                    {
                        outline.Add(new JunctionOutline { Point = r.ReadFloat2() });
                    }
                }

                em.AddComponentData(node, data);
                DynamicBuffer<NodeSegment> buffer = em.AddBuffer<NodeSegment>(node);
                foreach (Entity s in segments)
                {
                    buffer.Add(new NodeSegment { Segment = s });
                }

                DynamicBuffer<JunctionOutline> outlineBuffer = em.AddBuffer<JunctionOutline>(node);
                foreach (JunctionOutline p in outline)
                {
                    outlineBuffer.Add(p);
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
                var list = new List<UndergroundModule>();
                for (int k = 0; k < modules; k++)
                {
                    list.Add(new UndergroundModule(
                        (UtilityKind)r.In.ReadByte(), r.In.ReadUInt16(), r.In.ReadSingle(), r.In.ReadSingle()));
                }

                CrossSection section;
                if (r.Version >= 2)
                {
                    section = new CrossSection { Id = r.In.ReadString(), Class = (RoadClass)r.In.ReadByte(), SpeedLimit = r.In.ReadSingle() };
                    int lanes = r.In.ReadInt32();
                    for (int k = 0; k < lanes; k++)
                    {
                        var lane = new LaneSpec
                        {
                            Type = (LaneType)r.In.ReadByte(),
                            Direction = (LaneDirection)r.In.ReadByte(),
                            Width = r.In.ReadSingle(),
                            Surface = (Surface)r.In.ReadByte(),
                            Turns = (TurnMask)r.In.ReadByte(),
                        };

                        // Version 8: the lane changes it bans (issue #566); older lanes ban none.
                        if (r.Version >= 8)
                        {
                            lane.Change = (LaneChangeBan)(r.In.ReadByte() & (byte)LaneChangeBan.Both);
                        }

                        section.Lanes.Add(lane);
                    }
                }
                else
                {
                    section = RoadPresets.Get(RoadPresets.Default);
                }

                section.Modules.AddRange(list);
                SegmentCrossSection.Write(em, segment, section);

                if (r.Version >= 3)
                {
                    data.Vertical = (RoadVerticalMode)r.In.ReadByte();
                    em.SetComponentData(segment, data);
                }

                if (r.Version >= 4)
                {
                    int spans = r.In.ReadInt32();
                    if (spans >= 0)
                    {
                        DynamicBuffer<RoadBridgeSpan> buffer = em.AddBuffer<RoadBridgeSpan>(segment);
                        for (int k = 0; k < spans; k++)
                        {
                            buffer.Add(new RoadBridgeSpan
                            {
                                T0 = r.In.ReadSingle(),
                                T1 = r.In.ReadSingle(),
                                Type = (Core.Roads.Bridges.BridgeType)r.In.ReadByte(),
                                Above = r.In.ReadByte(),
                            });
                        }
                    }
                }

                if (r.Version >= 5)
                {
                    long built = r.In.ReadInt64();
                    // Version 7 keeps what was paid; older roads' is not known (-1: refunded from the price, as they were).
                    long paid = r.Version >= 7 ? r.In.ReadInt64() : -1L;
                    float paidMetres = r.Version >= 7 ? r.In.ReadSingle() : 0f;
                    if (built >= 0)
                    {
                        em.AddComponentData(segment, new RoadBuilt { CalendarMs = built, PaidCents = paid, PaidMetres = paidMetres });
                    }
                }
            }

            // Version 6: a city saved without a road network loads without one, exactly as it ran
            // (an empty one would start an empty traffic and lane network the saved city did not have).
            // Older saves always had one made here, as before.
            if (r.Version >= 6 && !r.In.ReadBoolean())
            {
                em.DestroyEntity(network);
            }
        }

        public override void ReadMissing(SaveReader r)
        {
            Entity network = RoadNetworkEditor.GetOrCreateNetwork(r.EntityManager);
            r.EntityManager.SetComponentData(network, new RoadNetwork { Version = 0 });
        }
    }
}
