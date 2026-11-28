using System.Collections.Generic;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// Saves the state of the bridges (<see cref="BridgeUpkeepSession"/>, #153):
    /// the day last stepped, what inspections and repairs have cost, and each
    /// bridged segment (built day, last inspection, decay, repairs called for,
    /// works under way) in persistent-id order. The works themselves are road
    /// works, saved with them. A save from before has bridges as new as the day
    /// it is loaded.
    /// </summary>
    [SaveSection]
    public sealed class BridgeUpkeepSaveSection : SaveSection
    {
        public override string Id => "roads.bridges";
        public override int Version => 1;

        /// <summary>After the roads and their wear.</summary>
        public override int Order => 159;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            w.Out.Write(BridgeUpkeepSession.LastDay);
            w.Out.Write(BridgeUpkeepSession.PaidCents);

            var bridges = new List<(ulong id, Entity e)>();
            foreach (Entity e in BridgeUpkeepSession.Cells.Keys)
            {
                if (em.Exists(e))
                {
                    bridges.Add((PersistentIds.Of(em, e), e));
                }
            }

            bridges.Sort((a, b) => a.id != b.id ? a.id.CompareTo(b.id) : a.e.Index.CompareTo(b.e.Index));
            w.Out.Write(bridges.Count);
            foreach ((ulong _, Entity e) in bridges)
            {
                BridgeUpkeepSession.TryGet(e, out BridgeCell c);
                w.WriteEntity(e);
                w.Out.Write(c.BuiltDay);
                w.Out.Write(c.InspectedDay);
                w.Out.Write(c.Decay);
                w.Out.Write(c.RepairFound);
                w.Out.Write((byte)c.Works);
            }
        }

        public override void Read(SaveReader r)
        {
            BridgeUpkeepSession.Reset();
            long lastDay = r.In.ReadInt64();
            long paid = r.In.ReadInt64();
            int count = r.ReadCount(8 + 8 + 8 + 4 + 1 + 1, what: "the bridges");
            var cells = new Dictionary<Entity, BridgeCell>(count);
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var c = new BridgeCell
                {
                    BuiltDay = r.In.ReadInt64(),
                    InspectedDay = r.In.ReadInt64(),
                    Decay = r.In.ReadSingle(),
                    RepairFound = r.In.ReadBoolean(),
                    Works = (BridgeWorksKind)r.In.ReadByte(),
                };
                if (e != Entity.Null)
                {
                    cells[e] = c;
                }
            }

            BridgeUpkeepSession.Set(cells);
            BridgeUpkeepSession.LastDay = lastDay;
            BridgeUpkeepSession.PaidCents = paid;
        }

        public override void ReadMissing(SaveReader r) => BridgeUpkeepSession.Reset();
    }
}
