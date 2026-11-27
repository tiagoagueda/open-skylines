using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Roads
{
    /// <summary>
    /// The decks carried by another segment's bridge or tunnel (issue #34,
    /// <see cref="SharedStructure"/>): each deck's segment, the segment whose
    /// structure carries it, its level and its offset. After the roads, whose
    /// segments it refers to. A save from before has none.
    /// </summary>
    [SaveSection]
    public sealed class SharedStructureSaveSection : SaveSection
    {
        public override string Id => "roads.shared-structures";
        public override int Version => 1;

        /// <summary>After the roads and the tunnels.</summary>
        public override int Order => 106;

        public override void Write(SaveWriter w)
        {
            List<Entity> decks = w.Owned(ComponentType.ReadOnly<SharedStructure>());
            w.Out.Write(decks.Count);
            foreach (Entity deck in decks)
            {
                SharedStructure s = w.EntityManager.GetComponentData<SharedStructure>(deck);
                w.WriteEntity(deck);
                w.WriteEntity(w.EntityManager.Exists(s.Host) ? s.Host : Entity.Null);
                w.Out.Write((byte)s.Level);
                w.Out.Write(s.Offset);
            }
        }

        public override void Read(SaveReader r)
        {
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity deck = r.ReadEntity();
                Entity host = r.ReadEntity();
                var s = new SharedStructure { Host = host, Level = (StructureLevel)r.In.ReadByte(), Offset = r.In.ReadSingle() };
                if (deck != Entity.Null && r.EntityManager.Exists(deck))
                {
                    r.EntityManager.AddComponentData(deck, s);
                }
            }
        }
    }
}
