using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Underground
{
    /// <summary>
    /// Utility galleries (<see cref="UtilityGallery"/>: type, ends, length and
    /// what each cost) and which drawn lines are laid in them
    /// (<see cref="InGallery"/>). After the utility networks, whose lines it
    /// refers to. A save without it has no galleries.
    /// </summary>
    [SaveSection]
    public sealed class GallerySaveSection : SaveSection
    {
        public override string Id => "utilities.galleries";
        public override int Version => 1;
        public override int Order => 160;

        public override ComponentType[] OwnedComponents => new[] { ComponentType.ReadOnly<UtilityGallery>() };

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            List<Entity> galleries = w.Owned(ComponentType.ReadOnly<UtilityGallery>());
            w.Out.Write(galleries.Count);
            foreach (Entity e in galleries)
            {
                UtilityGallery g = em.GetComponentData<UtilityGallery>(e);
                w.WriteOwned(e);
                w.Out.Write(g.Type.ToString());
                w.Write(g.A);
                w.Write(g.B);
                w.Out.Write(g.Length);
                w.Out.Write(g.BuildCents);
            }

            List<Entity> lines = w.Owned(ComponentType.ReadOnly<InGallery>());
            w.Out.Write(lines.Count);
            foreach (Entity line in lines)
            {
                w.WriteEntity(line);
                w.WriteEntity(em.GetComponentData<InGallery>(line).Gallery);
            }
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int galleries = r.In.ReadInt32();
            for (int i = 0; i < galleries; i++)
            {
                Entity e = r.ReadEntity();
                em.AddComponentData(e, new UtilityGallery
                {
                    Type = new FixedString32Bytes(r.In.ReadString()),
                    A = r.ReadFloat3(),
                    B = r.ReadFloat3(),
                    Length = r.In.ReadSingle(),
                    BuildCents = r.In.ReadInt64(),
                });
            }

            int lines = r.In.ReadInt32();
            for (int i = 0; i < lines; i++)
            {
                Entity line = r.ReadEntity();
                Entity gallery = r.ReadEntity();
                if (line != Entity.Null && gallery != Entity.Null && em.Exists(line) && em.Exists(gallery))
                {
                    em.AddComponentData(line, new InGallery { Gallery = gallery });
                }
            }

            UtilityGalleryEditor.Touch();
        }

        public override void ReadMissing(SaveReader r) => UtilityGalleryEditor.Touch();
    }
}
