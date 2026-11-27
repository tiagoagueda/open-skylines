using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Car parks, bus depots, bus stops and bus lines. Parked cars are saved
    /// with the traffic (<see cref="Traffic.TrafficSaveSection"/>), the lines'
    /// vehicles, riders and queues in <see cref="TransitRunsSaveSection"/>.
    /// Version 2 adds each line's shape, bus type, operator and timetable
    /// (version 1 lines load as loops of city buses on the standard timetable);
    /// version 3 each line's own timetable, period by period; version 4 each
    /// line's colour (older lines load with none, so they keep their number's);
    /// version 5 the player's fares and fare zones (<see cref="FareState"/>;
    /// older games load with the ruleset's fares and no zones).
    /// </summary>
    [SaveSection]
    public sealed class TransportSaveSection : SaveSection
    {
        public override string Id => "transport.facilities";
        public override int Version => 5;

        /// <summary>After the roads and utilities they stand beside.</summary>
        public override int Order => 160;

        public override ComponentType[] OwnedComponents => new[]
        {
            ComponentType.ReadOnly<TransportFacility>(),
            ComponentType.ReadOnly<BusLine>(),
        };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            TransportNetworks networks = TransportEditor.GetNetworks(em);
            w.Out.Write(networks.Version);
            w.Out.Write(networks.NextLineNumber);

            List<Entity> facilities = w.Owned(ComponentType.ReadOnly<TransportFacility>());
            w.Out.Write(facilities.Count);
            foreach (Entity e in facilities)
            {
                TransportFacility f = em.GetComponentData<TransportFacility>(e);
                w.WriteOwned(e);
                w.Out.Write(f.Type.ToString());
                w.Write(f.Position);
                w.Out.Write(f.Yaw);
                w.Out.Write(f.Levels);
                w.Out.Write(f.CostCents);
            }

            List<Entity> lines = w.Owned(ComponentType.ReadOnly<BusLine>());
            w.Out.Write(lines.Count);
            foreach (Entity e in lines)
            {
                BusLine line = em.GetComponentData<BusLine>(e);
                w.WriteOwned(e);
                w.Out.Write(line.Number);
                w.WriteEntity(line.Depot);
                w.Out.Write(line.Buses);
                w.Out.Write(line.Shape);
                w.Out.Write(line.VehicleType.ToString());
                w.Out.Write(line.Operator.ToString());
                w.Out.Write(line.PeakMinutes);
                w.Out.Write(line.OffPeakMinutes);
                w.Out.Write(line.Colour);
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

                DynamicBuffer<BusLineStop> stops = em.GetBuffer<BusLineStop>(e, true);
                w.Out.Write(stops.Length);
                foreach (BusLineStop s in stops)
                {
                    w.WriteEntity(s.Stop);
                }
            }

            WriteFares(w, em);
        }

        static void WriteFares(SaveWriter w, EntityManager em)
        {
            Core.Transit.FarePolicy fares = FareState.Policy(em);
            w.Out.Write(fares != null);
            if (fares == null)
            {
                return;
            }

            w.Out.Write(fares.Custom);
            w.Out.Write(fares.SingleCents);
            w.Out.Write(fares.MonthlyPassCents);
            w.Out.Write(fares.PerZoneCents);
            w.Out.Write(fares.Zones?.CentreX ?? 0f);
            w.Out.Write(fares.Zones?.CentreZ ?? 0f);
            int rings = fares.Zones?.Rings.Count ?? 0;
            w.Out.Write(rings);
            for (int i = 0; i < rings; i++)
            {
                w.Out.Write(fares.Zones.Rings[i]);
            }
        }

        static void ReadFares(SaveReader r)
        {
            if (!r.In.ReadBoolean())
            {
                return;
            }

            var fares = new Core.Transit.FarePolicy
            {
                Custom = r.In.ReadBoolean(),
                SingleCents = r.In.ReadInt64(),
                MonthlyPassCents = r.In.ReadInt64(),
                PerZoneCents = r.In.ReadInt64(),
            };
            var zones = new Core.Transit.FareZones { CentreX = r.In.ReadSingle(), CentreZ = r.In.ReadSingle() };
            int rings = r.In.ReadInt32();
            for (int i = 0; i < rings; i++)
            {
                zones.Rings.Add(r.In.ReadSingle());
            }

            fares.Zones = rings > 0 ? zones : null;
            FareState.Set(r.EntityManager, fares);
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity networks = TransportEditor.GetOrCreateNetworks(em);
            em.SetComponentData(networks, new TransportNetworks
            {
                Version = r.In.ReadUInt32(),
                NextLineNumber = r.In.ReadInt32(),
            });

            int facilities = r.In.ReadInt32();
            for (int i = 0; i < facilities; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new TransportFacility
                {
                    Type = new FixedString64Bytes(r.In.ReadString()),
                    Position = r.ReadFloat3(),
                    Yaw = r.In.ReadSingle(),
                    Levels = r.In.ReadByte(),
                    CostCents = r.In.ReadInt64(),
                });
            }

            int lines = r.In.ReadInt32();
            for (int i = 0; i < lines; i++)
            {
                Entity e = r.ReadEntity();
                var line = new BusLine { Number = r.In.ReadInt32(), Depot = r.ReadEntity(), Buses = r.In.ReadInt32() };
                if (r.Version >= 2)
                {
                    line.Shape = r.In.ReadByte();
                    line.VehicleType = new FixedString32Bytes(r.In.ReadString());
                    line.Operator = new FixedString32Bytes(r.In.ReadString());
                    line.PeakMinutes = r.In.ReadUInt16();
                    line.OffPeakMinutes = r.In.ReadUInt16();
                }

                if (r.Version >= 4)
                {
                    line.Colour = r.In.ReadInt32();
                }

                em.AddComponentData(e, line);
                if (r.Version >= 3)
                {
                    int periodCount = r.In.ReadInt32();
                    if (periodCount > 0)
                    {
                        DynamicBuffer<BusLinePeriod> periods = em.AddBuffer<BusLinePeriod>(e);
                        for (int p = 0; p < periodCount; p++)
                        {
                            periods.Add(new BusLinePeriod
                            {
                                Day = r.In.ReadByte(),
                                ClockFace = r.In.ReadBoolean(),
                                StartMinute = r.In.ReadUInt16(),
                                EndMinute = r.In.ReadUInt16(),
                                HeadwaySeconds = r.In.ReadInt32(),
                            });
                        }
                    }
                }

                int count = r.In.ReadInt32();
                DynamicBuffer<BusLineStop> stops = em.AddBuffer<BusLineStop>(e);
                for (int s = 0; s < count; s++)
                {
                    stops.Add(new BusLineStop { Stop = r.ReadEntity() });
                }
            }

            // The networks singleton outlives loads: drop the fares of the game before.
            FareState.Clear(em);
            if (r.Version >= 5)
            {
                ReadFares(r);
            }
        }

        public override void ReadMissing(SaveReader r)
        {
            TransportEditor.GetOrCreateNetworks(r.EntityManager);
            FareState.Clear(r.EntityManager);
        }
    }
}
