using System;
using System.Collections.Generic;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The water standing on the streets and the sanitation field (how sewage
    /// and floods have treated each part of the map lately). Both change
    /// slowly and steer traffic and households, so a loaded game must carry
    /// on with them exactly. Streets are written in persistent-id order.
    /// </summary>
    [SaveSection]
    public sealed class SanitationSaveSection : SaveSection
    {
        public override string Id => "utilities.sanitation";
        public override int Version => 1;

        /// <summary>After the roads and the groundwater.</summary>
        public override int Order => 156;

        public override void Write(SaveWriter w)
        {
            EntityManager em = w.EntityManager;
            var streets = new List<(ulong id, Entity e, long um)>();
            foreach (KeyValuePair<Entity, long> kv in StreetWater.DepthsUm)
            {
                if (em.Exists(kv.Key))
                {
                    streets.Add((PersistentIds.Of(em, kv.Key), kv.Key, kv.Value));
                }
            }

            streets.Sort((a, b) => a.id.CompareTo(b.id));
            w.Out.Write(streets.Count);
            foreach ((ulong _, Entity e, long um) in streets)
            {
                w.WriteEntity(e);
                w.Out.Write(um);
            }

            SanitationSession.Field.Export(out long[] keys, out int[][] levels);
            w.Out.Write(SanitationField.NuisanceCount);
            w.Out.Write(keys.Length);
            for (int i = 0; i < keys.Length; i++)
            {
                w.Out.Write(keys[i]);
                for (int n = 0; n < SanitationField.NuisanceCount; n++)
                {
                    w.Out.Write(levels[i][n]);
                }
            }
        }

        public override void Read(SaveReader r)
        {
            SanitationSession.Reset();
            SanitationField field = SanitationSession.Field;

            int streets = r.In.ReadInt32();
            var depths = new Dictionary<Entity, long>(streets);
            for (int i = 0; i < streets; i++)
            {
                Entity e = r.ReadEntity();
                long um = r.In.ReadInt64();
                if (e != Entity.Null)
                {
                    depths[e] = um;
                }
            }

            int nuisances = r.In.ReadInt32();
            int cells = r.In.ReadInt32();
            var keys = new long[cells];
            var levels = new int[cells][];
            for (int i = 0; i < cells; i++)
            {
                keys[i] = r.In.ReadInt64();
                levels[i] = new int[Math.Max(nuisances, SanitationField.NuisanceCount)];
                for (int n = 0; n < nuisances; n++)
                {
                    levels[i][n] = r.In.ReadInt32();
                }
            }

            field.Import(keys, levels);
            StreetWater.Set(depths);
        }

        public override void ReadMissing(SaveReader r) => SanitationSession.Reset();
    }
}
