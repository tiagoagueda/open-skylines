using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Cable cars (issue #196): the network's version, next line number and
    /// the month its riders are counted for, then every line by persistent id
    /// with its number, type, colour, cost, riders and fares this month and
    /// last, and its stations and towers as built. Cabins are not saved: where
    /// they are follows from the clock. A save without the section opens with none.
    /// </summary>
    [SaveSection]
    public sealed class RopewaySaveSection : SaveSection
    {
        public override string Id => "transport.ropeways";
        public override int Version => 1;

        /// <summary>After the transport facilities.</summary>
        public override int Order => 161;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<CableCarLine>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            RopewayNetwork network = RopewayEditor.GetNetwork(em);
            w.Out.Write(network.Version);
            w.Out.Write(network.NextNumber);
            w.Out.Write(network.Month);

            List<Entity> lines = w.Owned(ComponentType.ReadOnly<CableCarLine>());
            w.Out.Write(lines.Count);
            foreach (Entity e in lines)
            {
                CableCarLine line = em.GetComponentData<CableCarLine>(e);
                w.WriteOwned(e);
                w.Out.Write(line.Number);
                w.Out.Write(line.Type.ToString());
                w.Out.Write(line.Colour);
                w.Out.Write(line.CostCents);
                w.Out.Write(line.RidersThisMonth);
                w.Out.Write(line.RidersLastMonth);
                w.Out.Write(line.FaresThisMonthCents);
                w.Out.Write(line.FaresLastMonthCents);
                DynamicBuffer<CableCarSupport> supports = em.GetBuffer<CableCarSupport>(e, true);
                w.Out.Write(supports.Length);
                foreach (CableCarSupport s in supports)
                {
                    w.Write(s.Position);
                    w.Out.Write(s.Station);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity network = RopewayEditor.GetOrCreateNetwork(em);
            em.SetComponentData(network, new RopewayNetwork
            {
                Version = r.In.ReadUInt32(),
                NextNumber = r.In.ReadInt32(),
                Month = r.In.ReadInt64(),
            });

            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new CableCarLine
                {
                    Number = r.In.ReadInt32(),
                    Type = new FixedString32Bytes(r.In.ReadString()),
                    Colour = r.In.ReadInt32(),
                    CostCents = r.In.ReadInt64(),
                    RidersThisMonth = r.In.ReadInt32(),
                    RidersLastMonth = r.In.ReadInt32(),
                    FaresThisMonthCents = r.In.ReadInt64(),
                    FaresLastMonthCents = r.In.ReadInt64(),
                });
                int supports = r.In.ReadInt32();
                DynamicBuffer<CableCarSupport> buffer = em.AddBuffer<CableCarSupport>(e);
                for (int s = 0; s < supports; s++)
                {
                    buffer.Add(new CableCarSupport { Position = r.ReadFloat3(), Station = r.In.ReadBoolean() });
                }
            }

            RopewaySystem.Of(em.World)?.Invalidate();
        }

        public override void ReadMissing(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            em.SetComponentData(RopewayEditor.GetOrCreateNetwork(em), new RopewayNetwork { NextNumber = 1 });
            RopewaySystem.Of(em.World)?.Invalidate();
        }
    }
}
