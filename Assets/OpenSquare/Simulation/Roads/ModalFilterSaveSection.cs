using System.Collections.Generic;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Saving;
using Unity.Entities;

namespace OpenSquare.Simulation.Roads
{
    /// <summary>
    /// Modal filters (issue #168, <see cref="RoadModalFilter"/>): by segment, the vehicles the
    /// filter at its start and at its end stops. After the roads and junctions, whose segments
    /// it refers to. Saves from before it have no filters. The lanes are derived: the junctions'
    /// section already drops them, so they rebuild with the filters read here.
    /// </summary>
    [SaveSection]
    public sealed class ModalFilterSaveSection : SaveSection
    {
        public override string Id => "core.modal-filters";
        public override int Version => 1;
        public override int Order => 102;

        public override void Write(SaveWriter w)
        {
            List<Entity> segments = w.Owned(ComponentType.ReadOnly<RoadModalFilter>());
            w.Out.Write(segments.Count);
            foreach (Entity segment in segments)
            {
                RoadModalFilter filter = w.EntityManager.GetComponentData<RoadModalFilter>(segment);
                w.WriteEntity(segment);
                w.Out.Write((byte)filter.AtStart);
                w.Out.Write((byte)filter.AtEnd);
            }
        }

        public override void Read(SaveReader r)
        {
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity segment = r.ReadEntity();
                var filter = new RoadModalFilter
                {
                    AtStart = (VehicleMask)r.In.ReadByte(),
                    AtEnd = (VehicleMask)r.In.ReadByte(),
                };

                if (segment != Entity.Null && r.EntityManager.Exists(segment) && r.EntityManager.HasComponent<RoadSegment>(segment))
                {
                    ModalFilterEditor.Write(r.EntityManager, segment, filter);
                }
            }
        }
    }
}
