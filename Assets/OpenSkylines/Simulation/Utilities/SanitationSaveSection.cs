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
        /// <summary>Version 2 (issue #240): the water standing in junctions, after the field.</summary>
        public override int Version => 2;

        /// <summary>After the roads and the groundwater.</summary>
        public override int Order => 156;

        public override void Write(SaveWriter w)
        {
            WriteDepths(w, StreetWater.DepthsUm);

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

            WriteDepths(w, StreetWater.JunctionDepthsUm);
        }

        /// <summary>Water on streets or in junctions, by persistent id.</summary>
        static void WriteDepths(SaveWriter w, IReadOnlyDictionary<Entity, long> depthsUm)
        {
            EntityManager em = w.EntityManager;
            var wet = new List<(ulong id, Entity e, long um)>();
            foreach (KeyValuePair<Entity, long> kv in depthsUm)
            {
                if (em.Exists(kv.Key))
                {
                    wet.Add((PersistentIds.Of(em, kv.Key), kv.Key, kv.Value));
                }
            }

            wet.Sort((a, b) => a.id.CompareTo(b.id));
            w.Out.Write(wet.Count);
            foreach ((ulong _, Entity e, long um) in wet)
            {
                w.WriteEntity(e);
                w.Out.Write(um);
            }
        }

        static Dictionary<Entity, long> ReadDepths(SaveReader r)
        {
            int count = r.ReadCount(16, what: "the junction water");
            var depths = new Dictionary<Entity, long>(count);
            for (int i = 0; i < count; i++)
            {
                Entity e = r.ReadEntity();
                long um = r.In.ReadInt64();
                if (e != Entity.Null)
                {
                    depths[e] = um;
                }
            }

            return depths;
        }

        public override void Read(SaveReader r)
        {
            SanitationSession.Reset();
            SanitationField field = SanitationSession.Field;

            Dictionary<Entity, long> depths = ReadDepths(r);

            int nuisances = r.In.ReadInt32();
            if (nuisances < 0 || nuisances > 256) throw new System.IO.InvalidDataException($"The save is damaged ({nuisances} nuisances).");
            int cells = r.ReadCount(8 + 4 * nuisances, what: "the sanitation cells");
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

            // Version 1 had no water in junctions: they are dry until the next utility solve.
            StreetWater.Set(depths, r.Version >= 2 ? ReadDepths(r) : null);
        }

        public override void ReadMissing(SaveReader r) => SanitationSession.Reset();
    }
}
