using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Saves the wear on the roads (<see cref="RoadWearSession"/>): the hour
    /// last stepped, what repairs have cost, and each worn road or road being
    /// repaired (its wear, whether it is being repaired, and since version 2 the ground
    /// settlement class its surface has taken, #572), in persistent-id
    /// order, so a loaded city wears and repairs on exactly as the saved one
    /// would. The repair works themselves are road works, saved with them
    /// (<see cref="RoadWorks"/>). A save from before has new roads.
    /// </summary>
    [SaveSection]
    public sealed class RoadWearSaveSection : SaveSection
    {
        public override string Id => "roads.wear";
        /// <summary>1: wear and repairs; 2 (#572): and the settlement class each road's surface has taken.</summary>
        public override int Version => 2;

        /// <summary>After the roads, before the traffic (which puts the wear on the lanes).</summary>
        public override int Order => 159;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            w.Out.Write(RoadWearSession.LastHour);
            w.Out.Write(RoadWearSession.RepairsPaidCents);

            var roads = new List<(ulong id, Entity e)>();
            foreach (Entity e in RoadWearSession.Cells.Keys)
            {
                if (em.Exists(e))
                {
                    roads.Add((PersistentIds.Of(em, e), e));
                }
            }

            roads.Sort((a, b) => a.id.CompareTo(b.id));
            w.Out.Write(roads.Count);
            foreach ((ulong _, Entity e) in roads)
            {
                RoadWearCell c = RoadWearSession.CellOf(e);
                w.WriteEntity(e);
                w.Out.Write(c.Wear);
                w.Out.Write(c.Repairing);
                w.Out.Write(c.SettledClass); // version 2 (#572)
            }
        }

        public override void Read(SaveReader r)
        {
            RoadWearSession.Reset();
            long lastHour = r.In.ReadInt64();
            long paid = r.In.ReadInt64();
            int count = r.ReadCount(8 + 4 + 1 + (r.Version >= 2 ? 1 : 0), what: "the worn roads");
            var cells = new Dictionary<Entity, RoadWearCell>(count);
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var c = new RoadWearCell
                {
                    Wear = r.In.ReadSingle(),
                    Repairing = r.In.ReadBoolean(),
                };
                if (r.Version >= 2)
                {
                    byte settled = r.In.ReadByte(); // #572; older saves: none taken yet
                    c.SettledClass = settled <= 4 ? settled : (byte)4;
                }

                if (e != Entity.Null)
                {
                    cells[e] = c;
                }
            }

            RoadWearSession.Set(cells);
            RoadWearSession.LastHour = lastHour;
            RoadWearSession.RepairsPaidCents = paid;
        }

        public override void ReadMissing(SaveReader r) => RoadWearSession.Reset();
    }
}
