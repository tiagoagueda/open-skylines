using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The drawn utility networks: points, lines and facilities (with reservoir
    /// levels and the stand-in consumers' demand and outage times), and who
    /// runs each municipal layer. Cables and mains under roads are saved with
    /// the roads. Graphs and results are derived and rebuilt by the next solve.
    /// </summary>
    [SaveSection]
    public sealed class UtilitySaveSection : SaveSection
    {
        public override string Id => "utilities.networks";

        /// <summary>
        /// Version 2 (issue #254): the gas pipeline and the mains join only
        /// through a regulating station. The format is unchanged; reading a
        /// version 1 save places a station wherever the two met.
        /// </summary>
        public override int Version => 2;

        /// <summary>After the roads, whose junctions points refer to.</summary>
        public override int Order => 150;

        public override ComponentType[] OwnedComponents => new[]
        {
            ComponentType.ReadOnly<UtilityPoint>(),
            ComponentType.ReadOnly<UtilityLine>(),
            ComponentType.ReadOnly<UtilityFacility>(),
        };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            UtilityNetworks networks = UtilityEditor.GetNetworks(em);
            w.Out.Write(networks.Version);
            w.Out.Write(networks.ConcessionBits);
            w.Out.Write(networks.OperatorChosenBits);

            List<Entity> facilities = w.Owned(ComponentType.ReadOnly<UtilityFacility>());
            w.Out.Write(facilities.Count);
            foreach (Entity e in facilities)
            {
                UtilityFacility f = em.GetComponentData<UtilityFacility>(e);
                w.WriteOwned(e);
                w.Out.Write(f.Type.ToString());
                w.Write(f.Position);
                w.Out.Write(f.Yaw);
                w.WriteEntity(f.PointA);
                w.WriteEntity(f.PointB);
                w.Out.Write(f.CapacityOverride);
                w.Out.Write(f.StoredLitres);

                bool consumer = em.HasComponent<UtilityConsumer>(e);
                w.Out.Write(consumer);
                if (consumer)
                {
                    WriteConsumer(w, em.GetComponentData<UtilityConsumer>(e),
                        em.HasComponent<UtilityService>(e) ? em.GetComponentData<UtilityService>(e) : default);
                }
            }

            List<Entity> points = w.Owned(ComponentType.ReadOnly<UtilityPoint>());
            w.Out.Write(points.Count);
            foreach (Entity e in points)
            {
                UtilityPoint p = em.GetComponentData<UtilityPoint>(e);
                w.WriteOwned(e);
                w.Write(p.Position);
                w.Out.Write((byte)p.Kind);
                w.Out.Write(p.Rating);
                w.WriteEntity(p.RoadNode);
                w.WriteEntity(p.Facility);
                w.Out.Write(p.Side);
            }

            List<Entity> lines = w.Owned(ComponentType.ReadOnly<UtilityLine>());
            w.Out.Write(lines.Count);
            foreach (Entity e in lines)
            {
                UtilityLine l = em.GetComponentData<UtilityLine>(e);
                w.WriteOwned(e);
                w.WriteEntity(l.A);
                w.WriteEntity(l.B);
                w.Out.Write(l.Type.ToString());
                w.Out.Write(l.Length);
            }
        }

        static void WriteConsumer(SaveWriter w, in UtilityConsumer c, in UtilityService s)
        {
            w.Write(c.Position);
            w.Out.Write((byte)c.Category);
            w.Out.Write(c.Units);
            w.Out.Write(c.Floors);
            w.Out.Write(c.Priority);
            w.Out.Write(s.PowerOutageSinceMs);
            w.Out.Write(s.WaterOutageSinceMs);
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity networks = UtilityEditor.GetOrCreateNetworks(em);
            em.SetComponentData(networks, new UtilityNetworks
            {
                Version = r.In.ReadUInt32(),
                ConcessionBits = r.In.ReadUInt32(),
                OperatorChosenBits = r.In.ReadUInt32(),
            });

            int facilities = r.In.ReadInt32();
            for (int i = 0; i < facilities; i++)
            {
                Entity e = r.ReadEntity();
                var f = new UtilityFacility
                {
                    Type = new FixedString64Bytes(r.In.ReadString()),
                    Position = r.ReadFloat3(),
                    Yaw = r.In.ReadSingle(),
                    PointA = r.ReadEntity(),
                    PointB = r.ReadEntity(),
                    CapacityOverride = r.In.ReadInt64(),
                    StoredLitres = r.In.ReadInt64(),
                };
                em.AddComponentData(e, f);

                if (r.In.ReadBoolean())
                {
                    var c = new UtilityConsumer
                    {
                        Position = r.ReadFloat3(),
                        Category = (ConsumerCategory)r.In.ReadByte(),
                        Units = r.In.ReadInt32(),
                        Floors = r.In.ReadInt32(),
                        Priority = r.In.ReadInt32(),
                    };
                    var s = new UtilityService { PowerOutageSinceMs = r.In.ReadInt64(), WaterOutageSinceMs = r.In.ReadInt64() };
                    em.AddComponentData(e, c);
                    em.AddComponentData(e, s);
                }
            }

            int points = r.In.ReadInt32();
            for (int i = 0; i < points; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new UtilityPoint
                {
                    Position = r.ReadFloat3(),
                    Kind = (UtilityKind)r.In.ReadByte(),
                    Rating = r.In.ReadUInt16(),
                    RoadNode = r.ReadEntity(),
                    Facility = r.ReadEntity(),
                    Side = r.In.ReadByte(),
                });
            }

            int lines = r.In.ReadInt32();
            for (int i = 0; i < lines; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new UtilityLine
                {
                    A = r.ReadEntity(),
                    B = r.ReadEntity(),
                    Type = new FixedString64Bytes(r.In.ReadString()),
                    Length = r.In.ReadSingle(),
                });
            }

            // Before gas pressure tiers, a pipeline and a main joined wherever they met: keep those towns' gas flowing.
            if (r.Version < 2)
            {
                PlaceRegulatorsWherePressuresMeet(em);
            }
        }

        /// <summary>
        /// Places a pressure regulating station (<see cref="GasPressure.RegulatorTypeId"/>)
        /// at every joint or road junction where the gas pipeline meets a main
        /// and no gas source or station stands, so a network laid before
        /// pressure tiers (issue #254) still joins there. The station takes the
        /// joint itself for both its ends (removing it leaves the lines).
        /// Deterministic: joints are taken by persistent id. Returns how many it placed.
        /// </summary>
        public static int PlaceRegulatorsWherePressuresMeet(EntityManager em)
        {
            FacilityType regulator = UtilityCatalog.Facility(GasPressure.RegulatorTypeId);
            if (regulator == null)
            {
                return 0;
            }

            // A joint is the road junction a point stands on, or else the point itself.
            var points = new Dictionary<Entity, UtilityPoint>();
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityPoint>()))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            using (NativeArray<UtilityPoint> data = q.ToComponentDataArray<UtilityPoint>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    if (data[i].Kind == UtilityKind.Gas) points[entities[i]] = data[i];
                }
            }

            Entity JointOf(Entity point) =>
                points.TryGetValue(point, out UtilityPoint p) && p.RoadNode != Entity.Null && em.Exists(p.RoadNode) ? p.RoadNode : point;

            var tiers = new Dictionary<Entity, (bool high, bool low, bool station, Entity highPoint)>();
            void Mark(Entity joint, GasPressureTier tier, Entity point)
            {
                tiers.TryGetValue(joint, out var t);
                if (tier == GasPressureTier.Transmission)
                {
                    t.high = true;
                    if (point != Entity.Null && (t.highPoint == Entity.Null || PersistentIds.Of(em, point) < PersistentIds.Of(em, t.highPoint))) t.highPoint = point;
                }
                else
                {
                    t.low = true;
                }

                tiers[joint] = t;
            }

            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityLine>()))
            using (NativeArray<UtilityLine> lines = q.ToComponentDataArray<UtilityLine>(Allocator.Temp))
            {
                foreach (UtilityLine l in lines)
                {
                    LineType type = UtilityCatalog.Line(l.Type.ToString());
                    if (type == null || type.Kind != UtilityKind.Gas) continue;
                    GasPressureTier tier = GasPressure.TierOf(type);
                    foreach (Entity end in new[] { l.A, l.B })
                    {
                        if (points.ContainsKey(end)) Mark(JointOf(end), tier, end);
                    }
                }
            }

            // Mains (or a pipeline) under roads meet at the junctions at their ends.
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<SegmentUndergroundModule>()))
            using (NativeArray<Entity> segments = q.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity s in segments)
                {
                    RoadSegment seg = em.GetComponentData<RoadSegment>(s);
                    DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(s, true);
                    for (int m = 0; m < modules.Length; m++)
                    {
                        if (modules[m].Module.Kind != UtilityKind.Gas) continue;
                        LineType type = UtilityCatalog.ForModule(UtilityKind.Gas, modules[m].Module.Rating);
                        if (type == null) continue;
                        Mark(seg.Start, GasPressure.TierOf(type), Entity.Null);
                        Mark(seg.End, GasPressure.TierOf(type), Entity.Null);
                    }
                }
            }

            // Where a gas source or a station already stands, the two pressures join there anyway.
            using (EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>()))
            using (NativeArray<UtilityFacility> facilities = q.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
            {
                foreach (UtilityFacility f in facilities)
                {
                    FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                    if (!GasPressure.IsSource(type) && !GasPressure.IsRegulator(type)) continue;
                    foreach (Entity point in new[] { f.PointA, f.PointB })
                    {
                        if (point == Entity.Null || !points.ContainsKey(point)) continue;
                        Entity joint = JointOf(point);
                        tiers.TryGetValue(joint, out var t);
                        t.station = true;
                        tiers[joint] = t;
                    }
                }
            }

            var wanted = new List<Entity>();
            foreach (KeyValuePair<Entity, (bool high, bool low, bool station, Entity highPoint)> kv in tiers)
            {
                if (kv.Value.high && kv.Value.low && !kv.Value.station && kv.Value.highPoint != Entity.Null)
                {
                    wanted.Add(kv.Value.highPoint);
                }
            }

            wanted.Sort((a, b) => PersistentIds.Of(em, a).CompareTo(PersistentIds.Of(em, b)));
            foreach (Entity point in wanted)
            {
                UtilityPoint p = points[point];
                Entity e = em.CreateEntity(typeof(UtilityFacility));
                PersistentIds.Assign(em, e);
                em.SetComponentData(e, new UtilityFacility
                {
                    Type = new FixedString64Bytes(regulator.Id),
                    Position = p.Position,
                    PointA = point,
                    PointB = point,
                });
            }

            return wanted.Count;
        }

        public override void ReadMissing(SaveReader r) => UtilityEditor.GetOrCreateNetworks(r.EntityManager);
    }
}
