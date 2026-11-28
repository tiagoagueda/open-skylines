using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Balloon fields and airship masts (issue #222): the network's version,
    /// next site number and the month its counts are for, then every site by
    /// persistent id with its number, type, position, heading, cost, the
    /// tourists it has served, its last round and its counts this month and
    /// last, and the craft in the air (take-off on both clocks, craft,
    /// passengers, the wind). A save without the section opens with none.
    /// </summary>
    [SaveSection]
    public sealed class AirTourSaveSection : SaveSection
    {
        public override string Id => "transport.air_tours";
        public override int Version => 1;

        /// <summary>After the cable cars.</summary>
        public override int Order => 162;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<AirTourSite>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            AirTourNetwork network = AirTourEditor.GetNetwork(em);
            w.Out.Write(network.Version);
            w.Out.Write(network.NextNumber);
            w.Out.Write(network.Month);

            List<Entity> sites = w.Owned(ComponentType.ReadOnly<AirTourSite>());
            w.Out.Write(sites.Count);
            foreach (Entity e in sites)
            {
                AirTourSite s = em.GetComponentData<AirTourSite>(e);
                w.WriteOwned(e);
                w.Out.Write(s.Number);
                w.Out.Write(s.Type.ToString());
                w.Write(s.Position);
                w.Out.Write(s.Heading);
                w.Out.Write(s.CostCents);
                w.Out.Write(s.TouristsSeen);
                w.Out.Write(s.LastVerdict);
                w.Out.Write(s.LastSlotMs);
                w.Out.Write(s.FlightsThisMonth);
                w.Out.Write(s.FlightsLastMonth);
                w.Out.Write(s.GroundedThisMonth);
                w.Out.Write(s.GroundedLastMonth);
                w.Out.Write(s.PassengersThisMonth);
                w.Out.Write(s.PassengersLastMonth);
                w.Out.Write(s.TurnedAwayThisMonth);
                w.Out.Write(s.TurnedAwayLastMonth);
                w.Out.Write(s.TicketsThisMonthCents);
                w.Out.Write(s.TicketsLastMonthCents);
                w.Out.Write(s.PassengersTotal);

                List<AirTourFlight> flights = AirTourEditor.Flights(em, e);
                w.Out.Write(flights.Count);
                foreach (AirTourFlight f in flights)
                {
                    w.Out.Write(f.LaunchMs);
                    w.Out.Write(f.LaunchSeconds);
                    w.Out.Write(f.Craft);
                    w.Out.Write(f.Passengers);
                    w.Out.Write(f.WindFrom);
                    w.Out.Write(f.WindSpeed);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            Entity network = AirTourEditor.GetOrCreateNetwork(em);
            em.SetComponentData(network, new AirTourNetwork
            {
                Version = r.In.ReadUInt32(),
                NextNumber = r.In.ReadInt32(),
                Month = r.In.ReadInt64(),
            });

            int count = r.In.ReadInt32();
            if (count < 0 || count > 100_000)
            {
                throw new System.IO.InvalidDataException("air tours: bad site count");
            }

            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new AirTourSite
                {
                    Number = r.In.ReadInt32(),
                    Type = new FixedString32Bytes(r.In.ReadString()),
                    Position = r.ReadFloat3(),
                    Heading = r.In.ReadSingle(),
                    CostCents = r.In.ReadInt64(),
                    TouristsSeen = r.In.ReadInt64(),
                    LastVerdict = r.In.ReadByte(),
                    LastSlotMs = r.In.ReadInt64(),
                    FlightsThisMonth = r.In.ReadInt32(),
                    FlightsLastMonth = r.In.ReadInt32(),
                    GroundedThisMonth = r.In.ReadInt32(),
                    GroundedLastMonth = r.In.ReadInt32(),
                    PassengersThisMonth = r.In.ReadInt32(),
                    PassengersLastMonth = r.In.ReadInt32(),
                    TurnedAwayThisMonth = r.In.ReadInt32(),
                    TurnedAwayLastMonth = r.In.ReadInt32(),
                    TicketsThisMonthCents = r.In.ReadInt64(),
                    TicketsLastMonthCents = r.In.ReadInt64(),
                    PassengersTotal = r.In.ReadInt64(),
                });

                int flights = r.In.ReadInt32();
                if (flights < 0 || flights > 10_000)
                {
                    throw new System.IO.InvalidDataException("air tours: bad flight count");
                }

                DynamicBuffer<AirTourFlightElement> buffer = em.AddBuffer<AirTourFlightElement>(e);
                for (int f = 0; f < flights; f++)
                {
                    buffer.Add(new AirTourFlightElement
                    {
                        Flight = new AirTourFlight
                        {
                            LaunchMs = r.In.ReadInt64(),
                            LaunchSeconds = r.In.ReadDouble(),
                            Craft = r.In.ReadByte(),
                            Passengers = r.In.ReadInt16(),
                            WindFrom = r.In.ReadSingle(),
                            WindSpeed = r.In.ReadSingle(),
                        },
                    });
                }
            }

            AirTourSystem.Of(em.World)?.Invalidate();
        }

        public override void ReadMissing(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            em.SetComponentData(AirTourEditor.GetOrCreateNetwork(em), new AirTourNetwork { NextNumber = 1 });
            AirTourSystem.Of(em.World)?.Invalidate();
        }
    }
}
