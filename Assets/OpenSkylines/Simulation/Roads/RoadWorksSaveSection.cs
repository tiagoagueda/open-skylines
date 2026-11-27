using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// The works under way on road segments (<see cref="RoadWorks"/>, #152): by
    /// segment, their kind, start, days, whether phased and the half being
    /// worked on. After the roads, whose segments it refers to. Saves from
    /// before it have no works: their roads are open. What the works close is
    /// derived again (<see cref="RoadWorksSystem.Closures"/>).
    /// </summary>
    [SaveSection]
    public sealed class RoadWorksSaveSection : SaveSection
    {
        public override string Id => "core.roadworks";
        public override int Version => 1;
        public override int Order => 106;

        public override void Write(SaveWriter w)
        {
            List<Entity> segments = w.Owned(ComponentType.ReadOnly<RoadWorks>());
            w.Out.Write(segments.Count);
            foreach (Entity segment in segments)
            {
                RoadWorks works = w.EntityManager.GetComponentData<RoadWorks>(segment);
                w.WriteEntity(segment);
                w.Out.Write((byte)works.Kind);
                w.Out.Write(works.StartMs);
                w.Out.Write(works.Days);
                w.Out.Write(works.Phased);
                w.Out.Write(works.Phase);
            }
        }

        public override void Read(SaveReader r)
        {
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity segment = r.ReadEntity();
                var works = new RoadWorks
                {
                    Kind = (RoadWorksKind)r.In.ReadByte(),
                    StartMs = r.In.ReadInt64(),
                    Days = r.In.ReadInt32(),
                    Phased = r.In.ReadBoolean(),
                    Phase = r.In.ReadByte(),
                };

                if (segment != Entity.Null && r.EntityManager.Exists(segment) && works.Days > 0)
                {
                    r.EntityManager.AddComponentData(segment, works);
                }
            }
        }
    }
}
