using System.Collections.Generic;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Public transport in motion in saved games: every vehicle of every line
    /// (on its way, as a trip of the saved traffic, or standing at a stop or
    /// the depot), its riders and the track it holds, the people waiting at
    /// the stops, and the trip each rider stands for, so they are reported
    /// home when they arrive (<see cref="BusService.WriteState"/>). Read after
    /// <see cref="Traffic.TrafficSaveSection"/>, which put the traffic back and
    /// built the lines on it. The stops, depots and lines themselves are in
    /// <see cref="TransportSaveSection"/>. A save without this section opens
    /// with every vehicle at its depot and nobody waiting. Version 2 (#194)
    /// adds, at the end of the lines' block, the stop bays: the bay totals and
    /// each vehicle's bay and wait for one (<see cref="BusService"/>,
    /// BusService.Bays.cs); a version 1 save reads with every bus out of a bay.
    /// Version 3 (#211) adds, after the bays, the totals of passengers to and
    /// from beyond the map (<see cref="BusStats.OutsideIn"/>); their groups on
    /// board are riders like any other. Older saves read with none so far.
    /// Version 4 (#207) adds, at the end, the goods of the freight trains
    /// (<see cref="Core.Transit.RailFreightBook"/>: waiting at the yards and the
    /// map edge, aboard each train, on lorries to the yards); older saves read
    /// with none. Version 5 (#567) adds, at the end, the lines' and the mode
    /// split's statistics of today and yesterday (<see cref="TransitStatsBook.Write"/>)
    /// and the service level the player was last told of (budget cuts,
    /// <see cref="ServiceCuts"/>); older saves read with none so far and the full
    /// service told.
    /// </summary>
    [SaveSection]
    public sealed class TransitRunsSaveSection : SaveSection
    {
        public override string Id => "transport.runs";
        public override int Version => 5;

        /// <summary>After the traffic (520).</summary>
        public override int Order => 530;

        public override void Write(SaveWriter w)
        {
            World world = w.EntityManager.World;
            TransportSystem transport = TransportSystem.Of(world);
            w.Out.Write(transport != null);
            if (transport == null)
            {
                return;
            }

            transport.WriteState(w);
            List<Rider> riders = transport.Buses.WriteState(w.Out);

            // Who each rider is, in rider order.
            var index = new Dictionary<Rider, int>();
            for (int i = 0; i < riders.Count; i++) index[riders[i]] = i;
            var riding = new List<(int rider, TripRequest trip)>();
            TransitDemandSystem demand = world.GetExistingSystemManaged<TransitDemandSystem>();
            if (demand != null)
            {
                foreach (KeyValuePair<Rider, TripRequest> kv in demand.RidingTrips)
                {
                    if (index.TryGetValue(kv.Key, out int i)) riding.Add((i, kv.Value));
                }
            }

            riding.Sort((a, b) => a.rider.CompareTo(b.rider));
            w.Out.Write(riding.Count);
            foreach ((int rider, TripRequest t) in riding)
            {
                w.Out.Write(rider);
                w.Out.Write(t.TripId);
                w.WriteEntity(t.Household);
                w.Out.Write(t.HouseholdId);
                w.Out.Write(t.PersonId);
                w.Out.Write(t.DepartCalendarMs);
                WritePlace(w, t.From);
                WritePlace(w, t.To);
                w.Out.Write((int)t.Purpose);
                w.Out.Write(t.CarAvailable);
                w.Out.Write((int)t.Mode);
                w.Out.Write(t.Weight);
            }

            // Since version 4 (#207): the freight trains' goods.
            Traffic.TrafficFreightCarrier freight = world.GetExistingSystemManaged<Traffic.TrafficSystem>()?.Freight;
            w.Out.Write(freight != null);
            freight?.WriteRail(w.Out);

            // Since version 5 (#567): the day's statistics and the service level told.
            transport.Buses.Book.Write(w.Out);
            w.Out.Write(transport.NoticedServiceLevelBp);
        }

        public override void Read(SaveReader r)
        {
            World world = r.EntityManager.World;
            TransportSystem transport = TransportSystem.Of(world);
            if (!r.In.ReadBoolean() || transport == null)
            {
                Forget(world);
                return;
            }

            transport.ReadState(r);
            List<Rider> riders = transport.Buses.ReadState(r.In);
            int count = r.ReadCount(64, what: "the riders");
            var riding = new List<(Rider rider, TripRequest trip)>(count);
            for (int i = 0; i < count; i++)
            {
                int rider = r.In.ReadInt32();
                var t = new TripRequest
                {
                    TripId = r.In.ReadUInt64(),
                    Household = r.ReadEntity(),
                    HouseholdId = r.In.ReadUInt32(),
                    PersonId = r.In.ReadUInt64(),
                    DepartCalendarMs = r.In.ReadInt64(),
                    From = ReadPlace(r),
                    To = ReadPlace(r),
                    Purpose = (TripPurpose)r.In.ReadInt32(),
                    CarAvailable = r.In.ReadByte(),
                    Mode = (TravelMode)r.In.ReadInt32(),
                    Weight = r.In.ReadUInt16(),
                };
                if (rider >= 0 && rider < riders.Count) riding.Add((riders[rider], t));
            }

            world.GetExistingSystemManaged<TransitDemandSystem>()?.RestoreRiding(riding);

            // Version 4 (#207): the freight trains' goods; an older save has none waiting or aboard.
            Traffic.TrafficFreightCarrier freight = world.GetExistingSystemManaged<Traffic.TrafficSystem>()?.Freight;
            if (r.Version >= 4 && r.In.ReadBoolean())
            {
                if (freight != null)
                {
                    freight.ReadRail(r.In);
                }
                else
                {
                    new Core.Transit.RailFreightBook().Read(r.In);
                }
            }

            // Version 5 (#567): the day's statistics, read last so they are the saved ones; an older save starts them afresh.
            if (r.Version >= 5)
            {
                transport.Buses.Book.Read(r.In);
                transport.NoticedServiceLevelBp = ServiceCuts.LevelBp(r.In.ReadInt32());
            }
            else
            {
                transport.Buses.Book.Clear();
                transport.NoticedServiceLevelBp = ServiceCuts.FullBp;
            }
        }

        /// <summary>
        /// A save without this section opens with nobody waiting or aboard: the riders of
        /// the game played before the load are forgotten, as in a fresh process (#534).
        /// </summary>
        public override void ReadMissing(SaveReader r) => Forget(r.EntityManager.World);

        static void Forget(World world)
        {
            TransportSystem transport = TransportSystem.Of(world);
            transport?.Buses.DropRiders();
            transport?.Buses.Book.Clear();
            if (transport != null) transport.NoticedServiceLevelBp = ServiceCuts.FullBp;
            world.GetExistingSystemManaged<TransitDemandSystem>()?.RestoreRiding(new List<(Rider rider, TripRequest trip)>());
        }

        static void WritePlace(SaveWriter w, PlaceRef p)
        {
            w.Out.Write((int)p.Kind);
            w.Out.Write(p.Id);
            w.Write(p.Position);
        }

        static PlaceRef ReadPlace(SaveReader r)
        {
            var kind = (PlaceKind)r.In.ReadInt32();
            int id = r.In.ReadInt32();
            return new PlaceRef(kind, id, r.ReadFloat3());
        }
    }
}
