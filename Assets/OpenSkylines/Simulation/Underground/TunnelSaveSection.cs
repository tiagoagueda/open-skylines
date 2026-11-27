using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Underground;
using Unity.Entities;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// How each road tunnel was built (<see cref="RoadTunnel"/>): its dig
    /// method and bore layout, by segment. After the roads, whose segments it
    /// refers to.
    /// </summary>
    [SaveSection]
    public sealed class TunnelSaveSection : SaveSection
    {
        public override string Id => "core.tunnels";
        // v3: RoadTunnel.Stretch (the segment split from its approaches at the portals).
        // v4: RoadTunnel.WorksStartMs and WorksDays (construction over time).
        public override int Version => 4;
        public override int Order => 105;

        public override void Write(SaveWriter w)
        {
            List<Entity> segments = w.Owned(ComponentType.ReadOnly<RoadTunnel>());
            w.Out.Write(segments.Count);
            foreach (Entity segment in segments)
            {
                RoadTunnel t = w.EntityManager.GetComponentData<RoadTunnel>(segment);
                w.WriteEntity(segment);
                w.Out.Write((byte)t.Method);
                w.Out.Write((byte)t.Layout);
                w.Out.Write(t.UpkeepPerYearCents);
                w.Out.Write(t.LoadKw);
                w.Out.Write(t.Stretch);
                w.Out.Write(t.WorksStartMs);
                w.Out.Write(t.WorksDays);
            }
        }

        public override void Read(SaveReader r)
        {
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity segment = r.ReadEntity();
                var t = new RoadTunnel { Method = (DigMethod)r.In.ReadByte(), Layout = (TunnelLayout)r.In.ReadByte() };
                if (r.Version >= 2)
                {
                    t.UpkeepPerYearCents = r.In.ReadInt64();
                    t.LoadKw = r.In.ReadSingle();
                }

                if (r.Version >= 3)
                {
                    t.Stretch = r.In.ReadBoolean();
                }

                if (r.Version >= 4)
                {
                    // Older tunnels were built at once: open.
                    t.WorksStartMs = r.In.ReadInt64();
                    t.WorksDays = r.In.ReadInt32();
                }

                if (segment != Entity.Null && r.EntityManager.Exists(segment))
                {
                    r.EntityManager.AddComponentData(segment, t);
                }
            }
        }
    }
}
