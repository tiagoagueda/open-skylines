using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The groundwater: what play did to the water table and how polluted it
    /// is, in the stored tiles of the 64 m layer (<see cref="GroundwaterField.Write"/>).
    /// The natural table is not saved; it comes from the map's geology again
    /// on load. A save made on a grid of another size (the map changed) starts
    /// from the natural table.
    ///
    /// Version 1 (before the groundwater was a map layer) held every cell of a
    /// 500 m grid; it is read onto the 64 m cells (<see cref="GroundwaterField.ImportCoarse"/>).
    /// </summary>
    [SaveSection]
    public sealed class GroundwaterSaveSection : SaveSection
    {
        /// <summary>The cell size of version 1 saves.</summary>
        const int Version1CellSizeM = 500;

        public override string Id => "utilities.groundwater";
        public override int Version => 2;

        /// <summary>After the utility networks.</summary>
        public override int Order => 155;

        public override void Write(SaveWriter w) => GroundwaterSession.Field.Write(w.Out);

        public override void Read(SaveReader r)
        {
            GroundwaterSession.Reset();
            if (r.Version >= 2)
            {
                if (!GroundwaterSession.Field.Read(r.In))
                {
                    r.Warnings?.Add("The groundwater was saved for a map of another size; it starts again from the natural water table.");
                }

                return;
            }

            float minX = r.In.ReadSingle();
            float minZ = r.In.ReadSingle();
            int width = r.In.ReadInt32();
            int height = r.In.ReadInt32();
            if (width < 0 || height < 0) throw new System.IO.InvalidDataException("The save is damaged (a groundwater grid of negative size).");
            long area = (long)width * height;
            r.CheckCount(area, 16, BoundedRead.MaxItems, "the groundwater grid");
            int cells = (int)area;
            var table = new long[cells];
            var pollution = new long[cells];
            for (int i = 0; i < cells; i++)
            {
                table[i] = r.In.ReadInt64();
                pollution[i] = r.In.ReadInt64();
            }

            GroundwaterSession.Field.ImportCoarse(minX, minZ, Version1CellSizeM, width, height, table, pollution);
        }

        public override void ReadMissing(SaveReader r) => GroundwaterSession.Reset();
    }
}
