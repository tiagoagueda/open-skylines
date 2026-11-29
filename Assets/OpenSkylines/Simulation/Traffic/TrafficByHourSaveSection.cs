using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Each road's traffic by hour of the day (issue #731,
    /// <see cref="TrafficByHourSystem"/>): the movement tick of the measure
    /// counted last, then the record (<see cref="TrafficByHour{TKey}.Write"/>),
    /// roads in persistent-id order. After the roads. A game saved before it
    /// starts with no hours watched.
    /// </summary>
    [SaveSection]
    public sealed class TrafficByHourSaveSection : SaveSection
    {
        public override string Id => "traffic.by-hour";
        public override int Version => 1;
        public override int Order => 170;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            TrafficByHourSystem system = em.World.GetExistingSystemManaged<TrafficByHourSystem>();
            w.Out.Write(system != null);
            if (system == null)
            {
                return;
            }

            w.Out.Write(system.CountedTick);
            TrafficByHour<Entity> hours = system.Hours;
            var order = new List<(ulong id, Entity road)>();
            var seen = new HashSet<Entity>();
            foreach (Entity road in hours.Days.Keys)
            {
                if (em.Exists(road) && seen.Add(road)) order.Add((PersistentIds.Of(em, road), road));
            }

            foreach (Entity road in hours.Pending.Keys)
            {
                if (em.Exists(road) && seen.Add(road)) order.Add((PersistentIds.Of(em, road), road));
            }

            order.Sort((a, b) => a.id.CompareTo(b.id));
            var roads = new List<Entity>(order.Count);
            foreach ((ulong _, Entity road) in order) roads.Add(road);
            hours.Write(w.Out, roads, w.WriteEntity);
        }

        public override void Read(SaveReader r)
        {
            TrafficByHourSystem system = r.EntityManager.World.GetExistingSystemManaged<TrafficByHourSystem>();
            bool saved = r.In.ReadBoolean();
            if (!saved)
            {
                Forget(system);
                return;
            }

            ulong counted = r.In.ReadUInt64();
            TrafficByHour<Entity> hours = system != null ? system.Hours : new TrafficByHour<Entity>();
            hours.Read(r.In, () =>
            {
                Entity road = r.ReadEntity();
                return (road != Entity.Null && r.EntityManager.Exists(road), road);
            });
            if (system != null) system.CountedTick = counted;
        }

        public override void ReadMissing(SaveReader r) => Forget(r.EntityManager.World.GetExistingSystemManaged<TrafficByHourSystem>());

        static void Forget(TrafficByHourSystem system)
        {
            if (system == null) return;
            system.Hours.Clear();
            system.CountedTick = 0;
        }
    }
}
