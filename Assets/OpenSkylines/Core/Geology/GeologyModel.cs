using System;
using System.Collections.Generic;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Geology
{
    /// <summary>
    /// The ground of the open map: answers what lies under any point. Built from
    /// three things the terrain code supplies: the geology unit of a cell (the
    /// map's "geology" layer, which the scenario editor can repaint), the
    /// original ground height (layer 0) and the current ground height. Layer
    /// thicknesses, the water table and deposits vary smoothly within a unit,
    /// deterministically from the map's seed; the scenario editor can set the
    /// layer thickness and the water table per cell instead
    /// (<see cref="StrataScaleAt"/>, <see cref="WaterTableDepthAt"/>).
    ///
    /// Main thread only (it reads the map's tile caches). Deterministic: same
    /// map, seed and edits give the same answers on every machine.
    /// </summary>
    public sealed class GeologyModel : IGroundModel
    {
        public delegate float HeightFunc(float x, float z);
        public delegate GeologyUnit UnitFunc(float x, float z);

        public readonly uint Seed;
        public readonly float SeaLevel;
        readonly UnitFunc m_Unit;
        readonly HeightFunc m_Original;
        readonly HeightFunc m_Current;

        /// <summary>Width of the smooth variation of layer thickness and water table within a unit, metres.</summary>
        public const double VariationScale = 2_500.0;

        /// <summary>Width of deposit patches, metres.</summary>
        public const double DepositScale = 3_000.0;

        public GeologyModel(uint seed, float seaLevel, UnitFunc unit, HeightFunc originalHeight, HeightFunc currentHeight = null)
        {
            Seed = seed;
            SeaLevel = seaLevel;
            m_Unit = unit ?? throw new ArgumentNullException(nameof(unit));
            m_Original = originalHeight ?? throw new ArgumentNullException(nameof(originalHeight));
            m_Current = currentHeight ?? originalHeight;
        }

        /// <summary>
        /// The scenario editor's strata depth override at a point: how much every
        /// layer but the last is thickened, in place of the unit's own variation;
        /// 0 or less where not overridden. Null: never (see <see cref="GeologyOverrides"/>).
        /// </summary>
        public HeightFunc StrataScaleAt { get; set; }

        /// <summary>
        /// The scenario editor's natural water table override at a point, metres
        /// below the original ground; NaN where not overridden. Null: never.
        /// </summary>
        public HeightFunc WaterTableDepthAt { get; set; }

        public GeologyUnit UnitAt(float x, float z) => m_Unit(x, z);

        // IGroundModel, read by the underground tools.
        public DigClass DigClassAt(float x, float z, float depthBelowSurface) => ColumnAt(x, z).HardnessAtDepth(depthBelowSurface);

        public float WaterTableDepth(float x, float z) => ColumnAt(x, z).WaterTableDepth;

        /// <summary>Everything under a point.</summary>
        public GroundColumn ColumnAt(float x, float z)
        {
            GeologyUnit unit = m_Unit(x, z);
            GeologyUnitDef def = GeologyUnits.Get(unit);
            float original = m_Original(x, z);
            float current = m_Current(x, z);
            double vx = x / VariationScale, vz = z / VariationScale;
            uint unitSeed = GeoNoise.Hash(Seed, (int)def.Id, 0x6E01);

            // Layers of the unit from the original surface down, each thickened
            // or thinned by 0.6x to 1.4x, or all by the editor's scale.
            float scale = StrataScaleAt?.Invoke(x, z) ?? 0f;
            var strata = new List<Stratum>(def.Strata.Length + 1);
            var tops = new float[def.Strata.Length];
            var bottoms = new float[def.Strata.Length];
            float y = original;
            for (int i = 0; i < def.Strata.Length; i++)
            {
                StratumTemplate t = def.Strata[i];
                float bottom = t.Thickness <= 0f
                    ? GroundColumn.DeepY
                    : y - t.Thickness * (scale > 0f ? scale : (float)(0.6 + 0.8 * GeoNoise.Value(GeoNoise.Hash(unitSeed, i, 1), vx, vz)));
                tops[i] = y;
                bottoms[i] = bottom;
                AddClipped(strata, t.Material, y, bottom, current);
                y = bottom;
            }

            if (current > original)
            {
                strata.Insert(0, new Stratum(GroundMaterial.MadeGround, current, original));
            }

            if (strata.Count == 0)
            {
                strata.Add(new Stratum(def.Strata[def.Strata.Length - 1].Material, current, GroundColumn.DeepY));
            }

            // The editor's water table is taken as set: no coast or polder rule.
            float set = WaterTableDepthAt?.Invoke(x, z) ?? float.NaN;
            float water = float.IsNaN(set) ? WaterTable(def, unitSeed, vx, vz, original) : original - Math.Max(0f, set);
            return new GroundColumn(x, z, def.Id, original, current, water, strata.ToArray(), Deposits(def, x, z, original, tops, bottoms));
        }

        static void AddClipped(List<Stratum> strata, GroundMaterial material, float top, float bottom, float surface)
        {
            top = Math.Min(top, surface);
            if (top > bottom)
            {
                strata.Add(new Stratum(material, top, bottom));
            }
        }

        float WaterTable(GeologyUnitDef def, uint unitSeed, double vx, double vz, float original)
        {
            float above = Math.Max(0f, original - SeaLevel);
            float jitter = (float)(0.7 + 0.6 * GeoNoise.Value(GeoNoise.Hash(unitSeed, 99, 2), vx, vz));
            float depth = (def.WaterTableBase + def.WaterTableRisePer100m * above / 100f) * jitter;
            depth = Math.Max(0.3f, Math.Min(depth, 150f));
            float y = original - depth;
            // Near the coast the fresh water table does not fall below the sea;
            // land below sea level (polders) is kept drained a little below its surface.
            return Math.Max(y, Math.Min(original - 0.3f, SeaLevel));
        }

        uint DepositSeed(GeologyUnitDef def, int index) => GeoNoise.Hash(Seed, ((int)def.Id << 8) | index, 0xDE90);

        static bool Present(in DepositTemplate d, uint seed, double dx, double dz) =>
            GeoNoise.Uniformish(seed, dx, dz) * 1000.0 < d.AreaPermille;

        /// <summary>
        /// Which kinds of deposit lie under a point, as bits (1 &lt;&lt; (int)kind),
        /// without building the whole column: cheap enough for a map overlay.
        /// </summary>
        public uint ResourceMask(float x, float z)
        {
            GeologyUnitDef def = GeologyUnits.Get(m_Unit(x, z));
            uint mask = 0;
            double dx = x / DepositScale, dz = z / DepositScale;
            for (int i = 0; i < def.Deposits.Length; i++)
            {
                DepositTemplate d = def.Deposits[i];
                if ((mask & (1u << (int)d.Kind)) == 0 && Present(d, DepositSeed(def, i), dx, dz))
                {
                    mask |= 1u << (int)d.Kind;
                }
            }

            return mask;
        }

        /// <summary>The deposit the resources map shows at a point: the most valuable present, or None.</summary>
        public ResourceKind PrimaryResource(float x, float z) => GeologyUnits.Primary(ResourceMask(x, z));

        Deposit[] Deposits(GeologyUnitDef def, float x, float z, float original, float[] tops, float[] bottoms)
        {
            if (def.Deposits.Length == 0)
            {
                return Array.Empty<Deposit>();
            }

            var list = new List<Deposit>();
            double dx = x / DepositScale, dz = z / DepositScale;
            for (int i = 0; i < def.Deposits.Length; i++)
            {
                DepositTemplate d = def.Deposits[i];
                uint seed = DepositSeed(def, i);
                if (!Present(d, seed, dx, dz))
                {
                    continue;
                }

                int grade = 300 + (int)(700.0 * GeoNoise.Value(seed ^ 0x51ED27u, dx * 1.7, dz * 1.7));
                float top, bottom;
                if (d.InStrata)
                {
                    int first = Math.Min(d.FirstStratum, tops.Length - 1);
                    int last = Math.Min(d.LastStratum, tops.Length - 1);
                    top = tops[first];
                    bottom = bottoms[last] <= GroundColumn.DeepY ? tops[last] - d.Thickness : bottoms[last];
                }
                else
                {
                    top = original - d.TopDepth;
                    bottom = top - d.Thickness;
                }

                list.Add(new Deposit(d.Kind, top, bottom, grade));
            }

            return list.ToArray();
        }
    }

    /// <summary>
    /// The geology of the open map, set when a map opens (null with no map).
    /// Not called "Geology" so it never clashes with this namespace.
    /// </summary>
    public static class MapGeology
    {
        public static GeologyModel Current { get; set; }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Current = null;
    }
}
