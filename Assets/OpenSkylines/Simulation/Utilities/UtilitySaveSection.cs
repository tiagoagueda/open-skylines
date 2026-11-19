using System.Collections.Generic;
using OpenSkylines.Core.Networks;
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
        public override int Version => 1;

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
        }

        public override void ReadMissing(SaveReader r) => UtilityEditor.GetOrCreateNetworks(r.EntityManager);
    }
}
