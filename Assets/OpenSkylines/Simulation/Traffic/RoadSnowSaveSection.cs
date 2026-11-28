using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Sky;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Saves the snow on the roads (<see cref="RoadSnowSession"/>): the winter
    /// service level, the hour last stepped, and each road with snow, salt or
    /// ice on it (its cell and the speed it takes), in persistent-id order, so
    /// a loaded city ploughs on exactly as the saved one would. A save from
    /// before has clear roads and the default service.
    /// </summary>
    [SaveSection]
    public sealed class RoadSnowSaveSection : SaveSection
    {
        public override string Id => "traffic.road-snow";
        public override int Version => 1;

        /// <summary>After the roads and the weather.</summary>
        public override int Order => 158;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            w.Out.Write((byte)RoadSnowSession.Level);
            w.Out.Write(RoadSnowSession.LastHour);

            var roads = new List<(ulong id, Entity e)>();
            var seen = new HashSet<Entity>();
            foreach (Entity e in RoadSnowSession.Cells.Keys)
            {
                if (em.Exists(e) && seen.Add(e))
                {
                    roads.Add((PersistentIds.Of(em, e), e));
                }
            }

            foreach (Entity e in RoadSnowSession.LossKeys)
            {
                if (em.Exists(e) && seen.Add(e))
                {
                    roads.Add((PersistentIds.Of(em, e), e));
                }
            }

            roads.Sort((a, b) => a.id.CompareTo(b.id));
            w.Out.Write(roads.Count);
            foreach ((ulong _, Entity e) in roads)
            {
                RoadSnowSession.Cells.TryGetValue(e, out RoadSnowCell c);
                w.WriteEntity(e);
                w.Out.Write(c.Snow);
                w.Out.Write(c.Packed);
                w.Out.Write(c.GritHours);
                w.Out.Write((short)RoadSnowSession.SpeedLossPermilleOf(e));
            }
        }

        public override void Read(SaveReader r)
        {
            RoadSnowSession.Reset();
            byte level = r.In.ReadByte();
            long lastHour = r.In.ReadInt64();
            int count = r.ReadCount(8 + 4 + 4 + 1 + 2, what: "the snowy roads");
            var cells = new Dictionary<Entity, RoadSnowCell>(count);
            var loss = new Dictionary<Entity, short>(count);
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                var c = new RoadSnowCell
                {
                    Snow = r.In.ReadSingle(),
                    Packed = r.In.ReadSingle(),
                    GritHours = r.In.ReadByte(),
                };
                short permille = r.In.ReadInt16();
                if (e != Entity.Null)
                {
                    cells[e] = c;
                    loss[e] = permille;
                }
            }

            RoadSnowSession.Set(cells, loss);
            RoadSnowSession.Level = level <= (byte)WinterServiceLevel.Full ? (WinterServiceLevel)level : RoadSnowSession.DefaultLevel;
            RoadSnowSession.LastHour = lastHour;
        }

        public override void ReadMissing(SaveReader r) => RoadSnowSession.Reset();
    }
}
