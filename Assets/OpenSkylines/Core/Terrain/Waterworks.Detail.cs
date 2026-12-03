using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>Optional detail terrain behind the pure waterworks ground interface.</summary>
    public interface IWaterworksDetailGround : IPitGround
    {
        TerrainDetail Detail { get; }
    }

    public sealed partial class Waterworks
    {
        sealed class GroundPatch
        {
            public int Owner;
            public float MinX, MinZ, MaxX, MaxZ;
            public readonly List<(int x, int z, float before, float after)> Coarse = new List<(int, int, float, float)>();
            // Absolute heights, not residuals: undoing a coarse edit must not move
            // a later structure whose residuals were based on that coarse ground.
            public readonly List<(DetailTile before, DetailTile after, DetailTile owned)> Tiles = new List<(DetailTile, DetailTile, DetailTile)>();
        }

        readonly List<GroundPatch> m_Grading = new List<GroundPatch>();
        IPitGround m_GradingGround;

        void GradeWall(int owner, WallPlan plan, IPitGround ground)
        {
            // Concrete flood walls need no earth embankment or terrain undo record.
            if (plan.Kind == WallKind.FloodWall) return;
            float reach = Math.Max(ground.CellSize, plan.EarthBandM);
            if (plan.Kind == WallKind.Levee) reach = WaterworksDesign.LeveeCrestWidthM * .5f + WaterworksDesign.LeveeSlope * plan.MaxHeightM;
            float[] distances = AlongDistances(plan.Xs, plan.Zs);
            Grade(owner, ground, plan.Xs, plan.Zs, reach, 0, 0, plan.Changes, (distance, along, left, before, x, z) =>
            {
                if (distance > reach) return float.NaN;
                float top = plan.Tops == null ? plan.TopY : Interp(plan.Tops, distances, along);
                float foot = plan.Feet == null ? plan.FootY : Interp(plan.Feet, distances, along);
                if (plan.Kind == WallKind.Levee)
                    return Math.Max(before, top - Math.Max(0, distance - WaterworksDesign.LeveeCrestWidthM * .5f) / WaterworksDesign.LeveeSlope);
                bool high = left == plan.HighSideLeft;
                if (plan.Kind == WallKind.Quay)
                    return high ? (distance <= ground.CellSize ? Math.Max(before, top) : float.NaN) : Math.Min(before, foot);
                return high ? top : foot;
            });
        }

        void GradeCanal(int owner, CanalPlan plan, IPitGround ground)
        {
            float half = Max(plan.Widths) * .5f;
            float[] oldWidths = Canal(owner)?.Widths;
            float oldHalf = oldWidths == null ? half : Max(oldWidths) * .5f;
            float[] distances = AlongDistances(plan.Xs, plan.Zs);
            Grade(owner, ground, plan.Xs, plan.Zs, Math.Max(half, oldHalf) + ground.CellSize * 2, Min(plan.Widths) * .5f, half, plan.Changes, (distance, along, left, before, x, z) =>
            {
                float width = Interp(plan.Widths, distances, along) * .5f;
                float depth = Interp(plan.Depths, distances, along);
                float level = plan.Pounds[PoundIndex(plan.Pounds, along)].Level;
                if (distance <= width) return Math.Min(before, level - depth);
                if (oldWidths != null && distance <= Interp(oldWidths, distances, along) * .5f)
                    return Math.Max(before, level + WaterworksDesign.FreeboardM);
                if (distance > width + ground.CellSize) return float.NaN;
                if (plan.BankWaterAt != null && !float.IsNaN(plan.BankWaterAt(
                    CellOf(ground.MinX, ground.CellSize, ground.SamplesX, x),
                    CellOf(ground.MinZ, ground.CellSize, ground.SamplesZ, z)))) return float.NaN;
                float bank = level + WaterworksDesign.FreeboardM;
                if (plan.Bank == CanalBank.Earth) bank -= (distance - width) / WaterworksDesign.LeveeSlope;
                return Math.Max(before, bank);
            });
        }

        static float[] AlongDistances(float[] xs, float[] zs)
        {
            var distances = new float[xs.Length];
            for (int i = 1; i < xs.Length; i++)
                distances[i] = distances[i - 1] + (float)Math.Sqrt((xs[i] - xs[i - 1]) * (double)(xs[i] - xs[i - 1]) + (zs[i] - zs[i - 1]) * (double)(zs[i] - zs[i - 1]));
            return distances;
        }

        static float CoarseAt(IPitGround g, float x, float z)
        {
            float gx = Math.Max(0, Math.Min(g.SamplesX - 1, (x - g.MinX) / g.CellSize));
            float gz = Math.Max(0, Math.Min(g.SamplesZ - 1, (z - g.MinZ) / g.CellSize));
            int i = Math.Min((int)gx, g.SamplesX - 2), j = Math.Min((int)gz, g.SamplesZ - 2);
            float fx = gx - i, fz = gz - j;
            float At(int a, int b) => g.OriginalY(a, b) + g.Delta(a, b);
            float low = At(i, j) * (1 - fx) + At(i + 1, j) * fx;
            float high = At(i, j + 1) * (1 - fx) + At(i + 1, j + 1) * fx;
            return low * (1 - fz) + high * fz;
        }

        void Grade(int owner, IPitGround ground, float[] xs, float[] zs, float reach, float faceMin, float faceMax,
            List<(int i, int j, float delta)> coarse, Func<float, float, bool, float, float, float, float> shape)
        {
            m_GradingGround = ground;
            var patch = new GroundPatch { Owner = owner, MinX = float.MaxValue, MinZ = float.MaxValue, MaxX = float.MinValue, MaxZ = float.MinValue };
            for (int i = 0; i < xs.Length; i++)
            {
                patch.MinX = Math.Min(patch.MinX, xs[i] - reach - ground.CellSize * 2);
                patch.MinZ = Math.Min(patch.MinZ, zs[i] - reach - ground.CellSize * 2);
                patch.MaxX = Math.Max(patch.MaxX, xs[i] + reach + ground.CellSize * 2);
                patch.MaxZ = Math.Max(patch.MaxZ, zs[i] + reach + ground.CellSize * 2);
            }
            foreach (var c in coarse) patch.Coarse.Add((c.i, c.j, ground.Delta(c.i, c.j), c.delta));
            TerrainDetail detail = (ground as IWaterworksDetailGround)?.Detail;
            var targets = new List<(int spacing, int x, int z, float height)>();
            if (detail != null && detail.Allows(1))
            {
                int size = TerrainDetail.TileSize;
                int x0 = Math.Max(0, (int)Math.Floor((patch.MinX - detail.MinX) / size) - 1);
                int z0 = Math.Max(0, (int)Math.Floor((patch.MinZ - detail.MinZ) / size) - 1);
                int x1 = Math.Min(detail.TilesX - 1, (int)Math.Floor((patch.MaxX - detail.MinX) / size) + 1);
                int z1 = Math.Min(detail.TilesZ - 1, (int)Math.Floor((patch.MaxZ - detail.MinZ) / size) + 1);
                var tiles = new List<DetailTile>();
                // Refine first, then sample every resulting tile. This avoids holes where fine and coarse bands share a tile.
                for (int tz = z0; tz <= z1; tz++)
                for (int tx = x0; tx <= x1; tx++)
                {
                    float x = detail.MinX + (tx + .5f) * size, z = detail.MinZ + (tz + .5f) * size;
                    WorksLine.Nearest(xs, zs, x, z, out float distance, out _, out _);
                    // Any width along a varying canal may put a bank in this tile.
                    float faceDistance = Math.Max(faceMin - distance, distance - faceMax);
                    float nearest = Math.Max(0, faceDistance - size * .707107f);
                    if (distance - size * .707107f > reach + ground.CellSize * 2) continue;
                    int spacing = detail.SpacingFor(nearest <= 4 ? 1 : nearest <= 12 ? 2 : 4);
                    tiles.Add(detail.Refine(tx, tz, spacing));
                }
                foreach (DetailTile tile in tiles)
                {
                    int spacing = tile.Spacing, n = tile.SamplesPerSide;
                    var original = new DetailTile(tile.X, tile.Z, spacing);
                    var graded = new DetailTile(tile.X, tile.Z, spacing);
                    var owned = new DetailTile(tile.X, tile.Z, spacing);
                    for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                    {
                        int sx = tile.X * size / spacing + i, sz = tile.Z * size / spacing + j;
                        detail.SamplePosition(spacing, sx, sz, out float x, out float z);
                        float before = CoarseAt(ground, x, z) + detail.ResidualAt(x, z);
                        WorksLine.Nearest(xs, zs, x, z, out float distance, out float along, out bool left);
                        float requested = shape(distance, along, left, before, x, z);
                        float after = float.IsNaN(requested) ? before : requested;
                        int index = j * n + i;
                        original.Residuals[index] = before;
                        graded.Residuals[index] = after;
                        owned.Residuals[index] = float.IsNaN(requested) ? 0 : 1;
                        targets.Add((spacing, sx, sz, after));
                    }
                    patch.Tiles.Add((original, graded, owned));
                }
            }
            // Commit once, after both layers, so water and the renderer never see an intermediate slope.
            foreach (var c in coarse) ground.SetDelta(c.i, c.j, c.delta);
            foreach (var t in targets)
            {
                detail.SamplePosition(t.spacing, t.x, t.z, out float x, out float z);
                detail.SetResidual(t.spacing, t.x, t.z, t.height - CoarseAt(ground, x, z));
            }
            m_Grading.Add(patch);
            ground.Commit(patch.MinX, patch.MinZ, patch.MaxX, patch.MaxZ);
        }

        // Openings cut through the earth bank as well as removing the water crest.
        // Intact elevations stay in the patch for repairs and eventual removal.
        void UpdateLeveeOpening(WaterWall wall)
        {
            if (wall.Kind != WallKind.Levee || !(m_GradingGround is IWaterworksDetailGround ground)) return;
            var targets = new List<(int spacing, int x, int z, float height)>();
            for (int k = 0; k < m_Grading.Count; k++)
            {
                var patch = m_Grading[k];
                if (patch.Owner != wall.Id) continue;
                foreach (var pair in patch.Tiles)
                {
                    int spacing = Math.Min(pair.after.Spacing, ground.Detail.GetTile(pair.after.X, pair.after.Z)?.Spacing ?? pair.after.Spacing);
                    int n = DetailTile.SamplesFor(spacing);
                    for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                    {
                        float u = i * spacing, v = j * spacing;
                        if (pair.owned.Sample(u, v) < .5f) continue;
                        bool newer = false;
                        for (int later = k + 1; later < m_Grading.Count && !newer; later++)
                            newer = m_Grading[later].Tiles.Exists(t => t.after.X == pair.after.X && t.after.Z == pair.after.Z && t.owned.Sample(u, v) >= .5f);
                        if (newer) continue;
                        int sx = pair.after.X * TerrainDetail.TileSize / spacing + i, sz = pair.after.Z * TerrainDetail.TileSize / spacing + j;
                        ground.Detail.SamplePosition(spacing, sx, sz, out float x, out float z);
                        WorksLine.Nearest(wall.Xs, wall.Zs, x, z, out _, out float along, out _);
                        float original = pair.before.Sample(u, v), intact = pair.after.Sample(u, v);
                        float target = Open(wall, along, ground.CellSize) ? original : intact;
                        float current = CoarseAt(ground, x, z) + ground.Detail.ResidualAt(x, z);
                        if (Math.Abs(current - target) < .0001f) continue;
                        if (Math.Abs(current - original) >= .0001f && Math.Abs(current - intact) >= .0001f) continue;
                        targets.Add((spacing, sx, sz, target));
                    }
                }
                foreach (var t in targets)
                {
                    ground.Detail.SamplePosition(t.spacing, t.x, t.z, out float x, out float z);
                    ground.Detail.SetResidual(t.spacing, t.x, t.z, t.height - CoarseAt(ground, x, z));
                }
                if (targets.Count > 0) ground.Commit(patch.MinX, patch.MinZ, patch.MaxX, patch.MaxZ);
                targets.Clear();
            }
        }

        void RestoreGrading(int owner, IPitGround ground)
        {
            if (ground == null) return; // Legacy callers leave their earthworks in place.
            TerrainDetail detail = (ground as IWaterworksDetailGround)?.Detail;
            for (int k = m_Grading.Count - 1; k >= 0; k--)
            {
                GroundPatch patch = m_Grading[k];
                if (patch.Owner != owner) continue;
                var targets = new List<(int spacing, int x, int z, float height)>();
                if (detail != null)
                foreach (var pair in patch.Tiles)
                {
                    int spacing = Math.Min(pair.after.Spacing, detail.GetTile(pair.after.X, pair.after.Z)?.Spacing ?? pair.after.Spacing);
                    int n = DetailTile.SamplesFor(spacing);
                    for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                    {
                        int sx = pair.after.X * TerrainDetail.TileSize / spacing + i;
                        int sz = pair.after.Z * TerrainDetail.TileSize / spacing + j;
                        detail.SamplePosition(spacing, sx, sz, out float x, out float z);
                        float height = CoarseAt(ground, x, z) + detail.ResidualAt(x, z);
                        float u = i * spacing, v = j * spacing;
                        if (pair.owned.Sample(u, v) >= .5f)
                        {
                            float before = pair.before.Sample(u, v), after = pair.after.Sample(u, v);
                            bool dependant = false;
                            for (int later = k + 1; later < m_Grading.Count; later++)
                            {
                                var next = m_Grading[later];
                                int at = next.Tiles.FindIndex(t => t.after.X == pair.after.X && t.after.Z == pair.after.Z);
                                if (at < 0) continue;
                                var nextPair = next.Tiles[at];
                                if (nextPair.owned.Sample(u, v) < .5f) continue;
                                // Transfer the original surface through the undo chain, including
                                // an identical later wall which did not need to move the ground.
                                nextPair.before.Refine(spacing);
                                int ni = (int)u / nextPair.before.Spacing, nj = (int)v / nextPair.before.Spacing;
                                if (Math.Abs(nextPair.before[ni, nj] - after) < .0001f)
                                    nextPair.before.Residuals[nj * nextPair.before.SamplesPerSide + ni] = before;
                                dependant = true;
                                break;
                            }
                            if (!dependant && Math.Abs(height - after) < .0001f) height = before;
                        }
                        targets.Add((spacing, sx, sz, height));
                    }
                }
                foreach (var c in patch.Coarse)
                {
                    bool dependant = false;
                    for (int later = k + 1; later < m_Grading.Count; later++)
                    {
                        var next = m_Grading[later];
                        int at = next.Coarse.FindIndex(v => v.x == c.x && v.z == c.z);
                        if (at < 0) continue;
                        var sample = next.Coarse[at];
                        if (Math.Abs(sample.before - c.after) < .0001f)
                            next.Coarse[at] = (sample.x, sample.z, c.before, sample.after);
                        dependant = true;
                        break;
                    }
                    if (!dependant && Math.Abs(ground.Delta(c.x, c.z) - c.after) < .0001f)
                        ground.SetDelta(c.x, c.z, c.before);
                }
                // Preserve absolute elevations of later work and player edits while
                // rebasing their residuals onto the restored coarse terrain.
                foreach (var t in targets)
                {
                    detail.SamplePosition(t.spacing, t.x, t.z, out float x, out float z);
                    float residual = t.height - CoarseAt(ground, x, z);
                    if (Math.Abs(residual) < .00001f) residual = 0;
                    detail.SetResidual(t.spacing, t.x, t.z, residual);
                }
                m_Grading.RemoveAt(k);
                ground.Commit(patch.MinX, patch.MinZ, patch.MaxX, patch.MaxZ);
            }
        }

        void WriteGrading(BinaryWriter writer)
        {
            writer.Write(m_Grading.Count);
            foreach (GroundPatch p in m_Grading)
            {
                writer.Write(p.Owner); writer.Write(p.MinX); writer.Write(p.MinZ); writer.Write(p.MaxX); writer.Write(p.MaxZ);
                writer.Write(p.Coarse.Count);
                foreach (var c in p.Coarse) { writer.Write(c.x); writer.Write(c.z); writer.Write(c.before); writer.Write(c.after); }
                writer.Write(p.Tiles.Count);
                foreach (var pair in p.Tiles) { WriteTile(writer, pair.before); WriteTile(writer, pair.after); WriteTile(writer, pair.owned); }
            }
        }

        static void WriteTile(BinaryWriter writer, DetailTile tile)
        {
            writer.Write(tile != null);
            if (tile == null) return;
            writer.Write(tile.X); writer.Write(tile.Z); writer.Write(tile.Spacing);
            foreach (float residual in tile.Residuals) writer.Write(residual);
        }

        static DetailTile ReadTile(BinaryReader reader)
        {
            if (!reader.ReadBoolean()) return null;
            int x = reader.ReadInt32(), z = reader.ReadInt32(), spacing = reader.ReadInt32();
            if (x < 0 || z < 0 || (spacing != 1 && spacing != 2 && spacing != 4)) throw new InvalidDataException("Invalid waterworks detail tile");
            int n = DetailTile.SamplesFor(spacing);
            var values = new float[n * n];
            for (int i = 0; i < values.Length; i++) values[i] = reader.ReadSingle();
            return new DetailTile(x, z, spacing, values);
        }

        void ReadGrading(BinaryReader reader, int version)
        {
            m_Grading.Clear();
            if (version < 4) return;
            int count = BoundedRead.Count(reader, 28, what: "waterworks ground patches");
            for (int k = 0; k < count; k++)
            {
                var p = new GroundPatch { Owner = reader.ReadInt32(), MinX = reader.ReadSingle(), MinZ = reader.ReadSingle(), MaxX = reader.ReadSingle(), MaxZ = reader.ReadSingle() };
                int coarse = BoundedRead.Count(reader, 16, what: "waterworks coarse samples");
                for (int i = 0; i < coarse; i++) p.Coarse.Add((reader.ReadInt32(), reader.ReadInt32(), reader.ReadSingle(), reader.ReadSingle()));
                int tiles = BoundedRead.Count(reader, 3 * (13 + 4 * 17 * 17), what: "waterworks detail backups");
                for (int i = 0; i < tiles; i++)
                {
                    DetailTile before = ReadTile(reader), after = ReadTile(reader), owned = ReadTile(reader);
                    if (before == null || after == null || owned == null || before.X != after.X || before.Z != after.Z || owned.X != after.X || owned.Z != after.Z)
                        throw new InvalidDataException("Invalid waterworks detail backup");
                    p.Tiles.Add((before, after, owned));
                }
                m_Grading.Add(p);
            }
        }
    }
}
