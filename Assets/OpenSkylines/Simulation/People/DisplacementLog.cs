using System.Collections.Generic;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>One household displaced from one home (<see cref="DisplacementEvent"/>), on the people singleton, oldest first.</summary>
    [InternalBufferCapacity(0)]
    public struct DisplacedHousehold : IBufferElementData
    {
        public int Day;
        public float2 Position;
        public DisplacementKind Kind;
    }

    /// <summary>
    /// The households displaced in the past year (issue #754): a move for a
    /// cheaper home (<c>HouseholdMonthSystem.MoveHomes</c>), a departure while
    /// paying more than it can afford (the month's leavers) and a home lost
    /// (<c>HouseholdOps.LoseHome</c>). The displacement map mode reads it;
    /// nothing in the simulation does.
    /// </summary>
    public static class DisplacementLog
    {
        /// <summary>Records a household pushed out of the home at <paramref name="position"/> on <paramref name="day"/>.</summary>
        public static void Record(EntityManager em, int day, float3 position, DisplacementKind kind)
        {
            DynamicBuffer<DisplacedHousehold> log = em.GetBuffer<DisplacedHousehold>(PeopleWorld.Ensure(em));
            int drop = Expired(log, day, 1);
            if (drop > 0) log.RemoveRange(0, drop);
            log.Add(new DisplacedHousehold { Day = day, Position = position.xz, Kind = kind });
        }

        static int Expired(DynamicBuffer<DisplacedHousehold> log, int today, int adding) =>
            DisplacementHistory.Expired(log.Length, i => log[i].Day, today, adding);

        /// <summary>The events kept, oldest first; empty in a world without people. Those older than a year may still be among them.</summary>
        public static List<DisplacementEvent> Events(EntityManager em)
        {
            var list = new List<DisplacementEvent>();
            using EntityQuery query = em.CreateEntityQuery(typeof(PeopleSingleton));
            if (!query.TryGetSingletonEntity<PeopleSingleton>(out Entity e) || !em.HasBuffer<DisplacedHousehold>(e)) return list;
            DynamicBuffer<DisplacedHousehold> log = em.GetBuffer<DisplacedHousehold>(e, true);
            for (int i = 0; i < log.Length; i++)
            {
                DisplacedHousehold d = log[i];
                list.Add(new DisplacementEvent(d.Day, d.Position.x, d.Position.y, d.Kind));
            }

            return list;
        }

        /// <summary>Replaces the log (a load).</summary>
        public static void Set(EntityManager em, IReadOnlyList<DisplacementEvent> events)
        {
            DynamicBuffer<DisplacedHousehold> log = em.GetBuffer<DisplacedHousehold>(PeopleWorld.Ensure(em));
            log.Clear();
            foreach (DisplacementEvent d in events)
            {
                log.Add(new DisplacedHousehold { Day = d.Day, Position = new float2(d.X, d.Z), Kind = d.Kind });
            }
        }
    }

    /// <summary>The households displaced in the past year, in saved games (issue #754). A save without it opens with none recorded.</summary>
    [SaveSection]
    public sealed class DisplacementSaveSection : SaveSection
    {
        public override string Id => "people.displacement";
        public override int Version => 1;

        /// <summary>After the households (450), which make the people singleton.</summary>
        public override int Order => 452;

        public override void Write(SaveWriter w) => DisplacementHistory.Write(w.Out, DisplacementLog.Events(w.EntityManager));

        public override void Read(SaveReader r) => DisplacementLog.Set(r.EntityManager, DisplacementHistory.Read(r.In));

        public override void ReadMissing(SaveReader r) => DisplacementLog.Set(r.EntityManager, System.Array.Empty<DisplacementEvent>());
    }
}
