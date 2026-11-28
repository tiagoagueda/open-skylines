using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Ferry lines (issue #215): the network's version, next line number and
    /// the month its riders are counted for, then every line by persistent id
    /// with its number, type, colour, cost, riders, cars and fares this month
    /// and last, the cars booked this hour, its way over the water as built
    /// (points, piers marked, with the port berth a pier is at) and its timetable's periods. Vessels are not
    /// saved: where they are follows from the clock. A save without the
    /// section opens with none.
    /// </summary>
    [SaveSection]
    public sealed class FerrySaveSection : SaveSection
    {
        public override string Id => "transport.ferries";
        public override int Version => 1;

        /// <summary>After the transport facilities and the other people movers.</summary>
        public override int Order => 164;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<FerryLine>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            FerryNetwork network = FerryEditor.GetNetwork(em);
            w.Out.Write(network.Version);
            w.Out.Write(network.NextNumber);
            w.Out.Write(network.Month);

            List<Entity> lines = w.Owned(ComponentType.ReadOnly<FerryLine>());
            w.Out.Write(lines.Count);
            foreach (Entity e in lines)
            {
                FerryLine line = em.GetComponentData<FerryLine>(e);
                w.WriteOwned(e);
                w.Out.Write(line.Number);
                w.Out.Write(line.Type.ToString());
                w.Out.Write(line.Colour);
                w.Out.Write(line.CostCents);
                w.Out.Write(line.RidersThisMonth);
                w.Out.Write(line.RidersLastMonth);
                w.Out.Write(line.FaresThisMonthCents);
                w.Out.Write(line.FaresLastMonthCents);
                w.Out.Write(line.CarsThisMonth);
                w.Out.Write(line.CarsLastMonth);
                w.Out.Write(line.CarFaresThisMonthCents);
                w.Out.Write(line.CarFaresLastMonthCents);
                w.Out.Write(line.CarHour);
                w.Out.Write(line.CarsThisHour);

                DynamicBuffer<FerryRoutePoint> points = em.GetBuffer<FerryRoutePoint>(e, true);
                w.Out.Write(points.Length);
                foreach (FerryRoutePoint p in points)
                {
                    w.Out.Write(p.Position.x);
                    w.Out.Write(p.Position.y);
                    w.Out.Write(p.Pier);
                    w.Out.Write(p.Berth);
                }

                if (em.HasBuffer<BusLinePeriod>(e))
                {
                    DynamicBuffer<BusLinePeriod> periods = em.GetBuffer<BusLinePeriod>(e, true);
                    w.Out.Write(periods.Length);
                    foreach (BusLinePeriod p in periods)
                    {
                        w.Out.Write(p.Day);
                        w.Out.Write(p.ClockFace);
                        w.Out.Write(p.StartMinute);
                        w.Out.Write(p.EndMinute);
                        w.Out.Write(p.HeadwaySeconds);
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
            Entity network = FerryEditor.GetOrCreateNetwork(em);
            em.SetComponentData(network, new FerryNetwork
            {
                Version = r.In.ReadUInt32(),
                NextNumber = r.In.ReadInt32(),
                Month = r.In.ReadInt64(),
            });

            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new FerryLine
                {
                    Number = r.In.ReadInt32(),
                    Type = new FixedString32Bytes(r.In.ReadString()),
                    Colour = r.In.ReadInt32(),
                    CostCents = r.In.ReadInt64(),
                    RidersThisMonth = r.In.ReadInt32(),
                    RidersLastMonth = r.In.ReadInt32(),
                    FaresThisMonthCents = r.In.ReadInt64(),
                    FaresLastMonthCents = r.In.ReadInt64(),
                    CarsThisMonth = r.In.ReadInt32(),
                    CarsLastMonth = r.In.ReadInt32(),
                    CarFaresThisMonthCents = r.In.ReadInt64(),
                    CarFaresLastMonthCents = r.In.ReadInt64(),
                    CarHour = r.In.ReadInt64(),
                    CarsThisHour = r.In.ReadInt32(),
                });

                int points = r.In.ReadInt32();
                DynamicBuffer<FerryRoutePoint> route = em.AddBuffer<FerryRoutePoint>(e);
                for (int p = 0; p < points; p++)
                {
                    float x = r.In.ReadSingle(), z = r.In.ReadSingle();
                    bool pier = r.In.ReadBoolean();
                    route.Add(new FerryRoutePoint { Position = new float2(x, z), Pier = pier, Berth = r.In.ReadInt64() });
                }

                int periods = r.In.ReadInt32();
                DynamicBuffer<BusLinePeriod> timetable = em.AddBuffer<BusLinePeriod>(e);
                for (int p = 0; p < periods; p++)
                {
                    timetable.Add(new BusLinePeriod
                    {
                        Day = r.In.ReadByte(),
                        ClockFace = r.In.ReadBoolean(),
                        StartMinute = r.In.ReadUInt16(),
                        EndMinute = r.In.ReadUInt16(),
                        HeadwaySeconds = r.In.ReadInt32(),
                    });
                }
            }

            FerrySystem.Of(em.World)?.Invalidate();
        }

        public override void ReadMissing(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            em.SetComponentData(FerryEditor.GetOrCreateNetwork(em), new FerryNetwork { NextNumber = 1 });
            FerrySystem.Of(em.World)?.Invalidate();
        }
    }
}
