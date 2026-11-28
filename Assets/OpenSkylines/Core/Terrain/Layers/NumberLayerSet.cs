using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// A map's number layers by name (<c>TerrainMap.NumberLayers</c>).
    /// Systems ask for theirs with <see cref="GetOrCreate"/> whenever they need
    /// it (no registration step, no load order): a saved layer a save brought
    /// back is handed over as it was, a missing one is made empty. The
    /// <see cref="NumberLayerKind.Saved"/> layers are written by
    /// <c>core.number-layers</c> (<see cref="Write"/> / <see cref="Read"/>);
    /// derived ones never are. Plain C#, main thread only.
    /// </summary>
    public sealed class NumberLayerSet
    {
        readonly Dictionary<string, NumberLayer> m_Layers = new Dictionary<string, NumberLayer>(StringComparer.Ordinal);

        public readonly float OriginX, OriginZ, Width, Length, MapCellSize;

        /// <summary>Raised when a layer is made or replaced (views showing the old one switch to it).</summary>
        public event Action<NumberLayer> Added;

        public NumberLayerSet(float originX, float originZ, float width, float length, float mapCellSize)
        {
            OriginX = originX;
            OriginZ = originZ;
            Width = width;
            Length = length;
            MapCellSize = mapCellSize;
        }

        /// <summary>The layer of that name, or null.</summary>
        public NumberLayer Get(string name) => name != null && m_Layers.TryGetValue(name, out NumberLayer layer) ? layer : null;

        /// <summary>Every layer, by name (ordinal).</summary>
        public IEnumerable<NumberLayer> All
        {
            get
            {
                var names = new List<string>(m_Layers.Keys);
                names.Sort(StringComparer.Ordinal);
                foreach (string name in names) yield return m_Layers[name];
            }
        }

        public int Count => m_Layers.Count;

        /// <summary>
        /// The layer of that name, made empty if there is none. When one exists
        /// with other settings (a newer version of its system changed the cell
        /// size or range), it is replaced by one with these settings holding
        /// the old values resampled. Ask with the same settings every time.
        /// </summary>
        public NumberLayer GetOrCreate(
            string name, NumberLayerKind kind, int cellShift,
            float baseline = 0f, float min = float.NegativeInfinity, float max = float.PositiveInfinity, float negligible = 1e-4f)
        {
            if (m_Layers.TryGetValue(name ?? string.Empty, out NumberLayer old) && Matches(old, kind, cellShift, baseline, min, max, negligible))
            {
                return old;
            }

            var layer = new NumberLayer(name, kind, OriginX, OriginZ, Width, Length, MapCellSize, cellShift, baseline, min, max, negligible);
            if (old != null) layer.CopyFrom(old);
            m_Layers[name] = layer;
            Added?.Invoke(layer);
            return layer;
        }

        /// <summary><see cref="GetOrCreate"/> with the cell size given in metres (the nearest power of two of the terrain's, at least 1 m).</summary>
        public NumberLayer GetOrCreateMetres(
            string name, NumberLayerKind kind, float cellMetres,
            float baseline = 0f, float min = float.NegativeInfinity, float max = float.PositiveInfinity, float negligible = 1e-4f) =>
            GetOrCreate(name, kind, NumberLayer.CellShiftFor(MapCellSize, cellMetres), baseline, min, max, negligible);

        /// <summary>Drops a layer. Returns whether there was one.</summary>
        public bool Remove(string name) => name != null && m_Layers.Remove(name);

        /// <summary>Drops every layer (the map closes, or a save is opened without any).</summary>
        public void Clear() => m_Layers.Clear();

        /// <summary>
        /// Writes every saved layer that holds something, by name. An empty one is left out: a layer
        /// emptied in play still reads back empty (<see cref="Read"/> empties saved layers the save does not
        /// have), and the bytes do not depend on which empty layers some system happened to make already,
        /// so a game loaded into a world that had others writes as the one it was saved from (#373).
        /// </summary>
        public void Write(BinaryWriter writer)
        {
            var saved = new List<NumberLayer>();
            foreach (NumberLayer layer in All)
            {
                if (layer.Kind == NumberLayerKind.Saved && !layer.WritesNoTiles) saved.Add(layer);
            }

            writer.Write(saved.Count);
            foreach (NumberLayer layer in saved) layer.Write(writer);
        }

        /// <summary>
        /// Reads what <see cref="Write"/> wrote: the saved layers then hold
        /// exactly what the save has (a saved layer not in it is emptied).
        /// Layers that exist with the same settings are filled in place, so
        /// references to them stay good; others are made (and <see cref="Added"/>
        /// raised). Derived layers are left alone: their owners rebuild them
        /// from the loaded state.
        /// </summary>
        public void Read(BinaryReader reader)
        {
            var read = new HashSet<string>(StringComparer.Ordinal);
            int count = reader.ReadInt32();
            for (int n = 0; n < count; n++)
            {
                NumberLayer.Header h = NumberLayer.ReadHeader(reader);
                read.Add(h.Name);

                // A layer already made with the same settings is filled in place, so its owner's reference stays good.
                if (m_Layers.TryGetValue(h.Name, out NumberLayer layer) && Matches(layer, h.Kind, h.CellShift, h.Baseline, h.Min, h.Max, h.Negligible))
                {
                    layer.ReadCells(reader, h);
                    continue;
                }

                layer = new NumberLayer(h.Name, h.Kind, OriginX, OriginZ, Width, Length, MapCellSize, h.CellShift, h.Baseline, h.Min, h.Max, h.Negligible);
                layer.ReadCells(reader, h);
                m_Layers[layer.Name] = layer;
                Added?.Invoke(layer);
            }

            // Saved layers the save does not have are emptied (kept, so references stay good).
            foreach (NumberLayer layer in All)
            {
                if (layer.Kind == NumberLayerKind.Saved && !read.Contains(layer.Name)) layer.Clear();
            }
        }

        static bool Matches(NumberLayer layer, NumberLayerKind kind, int cellShift, float baseline, float min, float max, float negligible) =>
            layer.Kind == kind && layer.CellShift == cellShift && layer.Baseline.Equals(baseline) && layer.Min.Equals(min) && layer.Max.Equals(max) &&
            layer.Negligible.Equals(negligible);

        /// <summary>Empties every saved layer (a save without <c>core.number-layers</c> was opened); the layers stay, so references stay good.</summary>
        public void ClearSaved()
        {
            foreach (NumberLayer layer in All)
            {
                if (layer.Kind == NumberLayerKind.Saved) layer.Clear();
            }
        }
    }
}
