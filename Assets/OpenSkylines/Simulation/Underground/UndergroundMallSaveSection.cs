using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// Underground shopping malls (<see cref="UndergroundMall"/>): type, place,
    /// levels and price, and each shop unit's firm site id and the firm in it.
    /// The link to a station is derived again from where the stations are.
    /// After the transport facilities (the stations); a save without it opens
    /// with no malls.
    /// </summary>
    [SaveSection]
    public sealed class UndergroundMallSaveSection : SaveSection
    {
        public override string Id => "underground.malls";
        public override int Version => 1;
        public override int Order => 165;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<UndergroundMall>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> malls = w.Owned(ComponentType.ReadOnly<UndergroundMall>());
            w.Out.Write(malls.Count);
            foreach (Entity e in malls)
            {
                UndergroundMall m = em.GetComponentData<UndergroundMall>(e);
                w.WriteOwned(e);
                w.Out.Write(m.Type.ToString());
                w.Write(m.Position);
                w.Out.Write(m.Yaw);
                w.Out.Write(m.Levels);
                w.Out.Write(m.CostCents);
                if (em.HasBuffer<MallUnit>(e))
                {
                    DynamicBuffer<MallUnit> units = em.GetBuffer<MallUnit>(e, true);
                    w.Out.Write(units.Length);
                    foreach (MallUnit u in units)
                    {
                        w.Out.Write(u.SiteId);
                        w.Out.Write(u.FirmId);
                    }
                }
                else
                {
                    w.Out.Write(0);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new UndergroundMall
                {
                    Type = new FixedString64Bytes(r.In.ReadString()),
                    Position = r.ReadFloat3(),
                    Yaw = r.In.ReadSingle(),
                    Levels = r.In.ReadByte(),
                    CostCents = r.In.ReadInt64(),
                });
                int units = r.In.ReadInt32();
                var read = new MallUnit[units];
                for (int u = 0; u < units; u++)
                {
                    read[u] = new MallUnit { SiteId = r.In.ReadInt32(), FirmId = r.In.ReadInt32() };
                }

                DynamicBuffer<MallUnit> buffer = em.AddBuffer<MallUnit>(e);
                foreach (MallUnit u in read)
                {
                    buffer.Add(u);
                }
            }
        }
    }
}
