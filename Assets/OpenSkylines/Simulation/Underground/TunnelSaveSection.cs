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
        public override int Version => 2;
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

                if (segment != Entity.Null && r.EntityManager.Exists(segment))
                {
                    r.EntityManager.AddComponentData(segment, t);
                }
            }
        }
    }
}
