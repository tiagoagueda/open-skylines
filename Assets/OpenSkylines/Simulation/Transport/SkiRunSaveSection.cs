using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Ski runs (issue #426): the network's version and next number, then every
    /// run by persistent id with its number, snowmaking, grade, length, cost
    /// and its points as laid. A save without the section opens with none.
    /// </summary>
    [SaveSection]
    public sealed class SkiRunSaveSection : SaveSection
    {
        public override string Id => "transport.skiruns";
        public override int Version => 1;

        /// <summary>After the transport facilities (160) and the cable cars (161).</summary>
        public override int Order => 174;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<SkiRun>() };

        /// <summary>Most points a run read back may have: a hostile or broken file cannot ask for more.</summary>
        const int MaxPointsRead = 64;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            SkiRunNetwork network = SkiRunEditor.GetNetwork(em);
            w.Out.Write(network.Version);
            w.Out.Write(network.NextNumber);

            List<Entity> runs = w.Owned(ComponentType.ReadOnly<SkiRun>());
            w.Out.Write(runs.Count);
            foreach (Entity e in runs)
            {
                SkiRun run = em.GetComponentData<SkiRun>(e);
                w.WriteOwned(e);
                w.Out.Write(run.Number);
                w.Out.Write(run.Snowmaking);
                w.Out.Write(run.Grade);
                w.Out.Write(run.LengthMetres);
                w.Out.Write(run.CostCents);
                DynamicBuffer<SkiRunPoint> points = em.GetBuffer<SkiRunPoint>(e, true);
                w.Out.Write(points.Length);
                foreach (SkiRunPoint p in points)
                {
                    w.Write(p.Position);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity network = SkiRunEditor.GetOrCreateNetwork(em);
            em.SetComponentData(network, new SkiRunNetwork { Version = r.In.ReadUInt32(), NextNumber = r.In.ReadInt32() });

            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new SkiRun
                {
                    Number = r.In.ReadInt32(),
                    Snowmaking = r.In.ReadBoolean(),
                    Grade = r.In.ReadByte(),
                    LengthMetres = r.In.ReadSingle(),
                    CostCents = r.In.ReadInt64(),
                });
                int points = r.In.ReadInt32();
                if (points < 0 || points > MaxPointsRead)
                {
                    throw new System.IO.InvalidDataException($"transport.skiruns: a run with {points} points");
                }

                DynamicBuffer<SkiRunPoint> buffer = em.AddBuffer<SkiRunPoint>(e);
                for (int p = 0; p < points; p++)
                {
                    buffer.Add(new SkiRunPoint { Position = r.ReadFloat3() });
                }
            }

            RopewaySystem.Of(em.World)?.Invalidate();
        }

        public override void ReadMissing(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            em.SetComponentData(SkiRunEditor.GetOrCreateNetwork(em), new SkiRunNetwork { NextNumber = 1 });
        }
    }
}
