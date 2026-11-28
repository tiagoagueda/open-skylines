using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Monorails (issue #199): the network's version, next line number and
    /// the month its riders are counted for, then every line by persistent id
    /// with its number, type, colour, trains, cost, riders, fares and running
    /// costs this month and last, and its beam as built (stations, piers and
    /// points of curves). Trains' places are not saved: they follow from the
    /// clock. A save without the section opens with none.
    /// </summary>
    [SaveSection]
    public sealed class MonorailSaveSection : SaveSection
    {
        public override string Id => "transport.monorails";
        public override int Version => 1;

        /// <summary>After the transport facilities (160) and the cable cars (161).</summary>
        public override int Order => 163;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<MonorailLine>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            MonorailNetwork network = MonorailEditor.GetNetwork(em);
            w.Out.Write(network.Version);
            w.Out.Write(network.NextNumber);
            w.Out.Write(network.Month);

            List<Entity> lines = w.Owned(ComponentType.ReadOnly<MonorailLine>());
            w.Out.Write(lines.Count);
            foreach (Entity e in lines)
            {
                MonorailLine line = em.GetComponentData<MonorailLine>(e);
                w.WriteOwned(e);
                w.Out.Write(line.Number);
                w.Out.Write(line.Type.ToString());
                w.Out.Write(line.Colour);
                w.Out.Write(line.Trains);
                w.Out.Write(line.CostCents);
                w.Out.Write(line.RidersThisMonth);
                w.Out.Write(line.RidersLastMonth);
                w.Out.Write(line.FaresThisMonthCents);
                w.Out.Write(line.FaresLastMonthCents);
                w.Out.Write(line.RunningThisMonthCents);
                w.Out.Write(line.RunningLastMonthCents);
                DynamicBuffer<MonorailBeamPoint> beam = em.GetBuffer<MonorailBeamPoint>(e, true);
                w.Out.Write(beam.Length);
                foreach (MonorailBeamPoint p in beam)
                {
                    w.Write(p.Position);
                    w.Out.Write(p.Station);
                    w.Out.Write(p.Pier);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity network = MonorailEditor.GetOrCreateNetwork(em);
            em.SetComponentData(network, new MonorailNetwork
            {
                Version = r.In.ReadUInt32(),
                NextNumber = r.In.ReadInt32(),
                Month = r.In.ReadInt64(),
            });

            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new MonorailLine
                {
                    Number = r.In.ReadInt32(),
                    Type = new FixedString32Bytes(r.In.ReadString()),
                    Colour = r.In.ReadInt32(),
                    Trains = r.In.ReadInt32(),
                    CostCents = r.In.ReadInt64(),
                    RidersThisMonth = r.In.ReadInt32(),
                    RidersLastMonth = r.In.ReadInt32(),
                    FaresThisMonthCents = r.In.ReadInt64(),
                    FaresLastMonthCents = r.In.ReadInt64(),
                    RunningThisMonthCents = r.In.ReadInt64(),
                    RunningLastMonthCents = r.In.ReadInt64(),
                });
                int points = r.In.ReadInt32();
                DynamicBuffer<MonorailBeamPoint> buffer = em.AddBuffer<MonorailBeamPoint>(e);
                for (int p = 0; p < points; p++)
                {
                    buffer.Add(new MonorailBeamPoint { Position = r.ReadFloat3(), Station = r.In.ReadBoolean(), Pier = r.In.ReadBoolean() });
                }
            }

            MonorailSystem.Of(em.World)?.Invalidate();
        }

        public override void ReadMissing(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            em.SetComponentData(MonorailEditor.GetOrCreateNetwork(em), new MonorailNetwork { NextNumber = 1 });
            MonorailSystem.Of(em.World)?.Invalidate();
        }
    }
}
