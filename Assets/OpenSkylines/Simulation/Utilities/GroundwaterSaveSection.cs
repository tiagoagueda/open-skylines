using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The groundwater: what play did to the water table and how polluted it
    /// is, cell by cell. The natural table is not saved; it comes from the
    /// map's geology again on load. A save made on a grid of another size (the
    /// map changed) starts from the natural table.
    /// </summary>
    [SaveSection]
    public sealed class GroundwaterSaveSection : SaveSection
    {
        public override string Id => "utilities.groundwater";
        public override int Version => 1;

        /// <summary>After the utility networks.</summary>
        public override int Order => 155;

        public override void Write(SaveWriter w)
        {
            GroundwaterField field = GroundwaterSession.Field;
            field.Export(out long[] table, out long[] pollution);
            w.Out.Write(field.MinX);
            w.Out.Write(field.MinZ);
            w.Out.Write(field.Width);
            w.Out.Write(field.Height);
            for (int i = 0; i < table.Length; i++)
            {
                w.Out.Write(table[i]);
                w.Out.Write(pollution[i]);
            }
        }

        public override void Read(SaveReader r)
        {
            GroundwaterSession.Reset();
            r.In.ReadSingle();
            r.In.ReadSingle();
            int width = r.In.ReadInt32();
            int height = r.In.ReadInt32();
            int cells = width * height;
            var table = new long[cells];
            var pollution = new long[cells];
            for (int i = 0; i < cells; i++)
            {
                table[i] = r.In.ReadInt64();
                pollution[i] = r.In.ReadInt64();
            }

            if (!GroundwaterSession.Field.Import(table, pollution))
            {
                r.Warnings?.Add("The groundwater was saved for a map of another size; it starts again from the natural water table.");
            }
        }

        public override void ReadMissing(SaveReader r) => GroundwaterSession.Reset();
    }
}
