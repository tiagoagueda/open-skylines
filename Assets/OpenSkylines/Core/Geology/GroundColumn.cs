using System;
using System.Collections.Generic;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Core.Geology
{
    /// <summary>One layer of the ground at a point, between two absolute elevations (metres, Y up).</summary>
    public readonly struct Stratum
    {
        public readonly GroundMaterial Material;
        public readonly float TopY;

        /// <summary>Bottom elevation; the deepest layer ends at <see cref="GroundColumn.DeepY"/>.</summary>
        public readonly float BottomY;

        public Stratum(GroundMaterial material, float topY, float bottomY)
        {
            Material = material;
            TopY = topY;
            BottomY = bottomY;
        }

        public float Thickness => TopY - BottomY;
        public MaterialProps Props => GroundMaterials.Props(Material);
    }

    /// <summary>A deposit under a point, between two absolute elevations.</summary>
    public readonly struct Deposit
    {
        public readonly ResourceKind Kind;
        public readonly float TopY;
        public readonly float BottomY;

        /// <summary>How rich it is, per mille (300 poor to 1000 rich).</summary>
        public readonly int GradePermille;

        public Deposit(ResourceKind kind, float topY, float bottomY, int gradePermille)
        {
            Kind = kind;
            TopY = topY;
            BottomY = bottomY;
            GradePermille = gradePermille;
        }

        public float Thickness => TopY - BottomY;
    }

    /// <summary>The saturated, permeable part of a layer: where a well draws water.</summary>
    public readonly struct Aquifer
    {
        public readonly GroundMaterial Material;
        public readonly float TopY;
        public readonly float BottomY;

        /// <summary>Hydraulic conductivity times saturated thickness, square metres a day.</summary>
        public readonly float TransmissivityM2PerDay;

        public Aquifer(GroundMaterial material, float topY, float bottomY, float transmissivity)
        {
            Material = material;
            TopY = topY;
            BottomY = bottomY;
            TransmissivityM2PerDay = transmissivity;
        }
    }

    /// <summary>
    /// The ground under one point of the map, from the surface down: layers,
    /// water table and deposits, all at true elevations in metres. Made by
    /// <see cref="GeologyModel.ColumnAt"/>. A value to read; it does not change
    /// when the ground does, so ask again after terraforming.
    /// </summary>
    public sealed class GroundColumn
    {
        /// <summary>How far down the deepest layer is drawn, metres below sea level. Nothing the game builds goes deeper.</summary>
        public const float DeepY = -5_000f;

        public readonly float X, Z;
        public readonly GeologyUnit Unit;

        /// <summary>Ground before any terraforming (layer 0).</summary>
        public readonly float OriginalSurfaceY;

        /// <summary>Ground now. Above the original, the difference is made ground; below, the top layers are gone.</summary>
        public readonly float SurfaceY;

        /// <summary>Elevation of the natural water table. Terraforming does not move it.</summary>
        public readonly float WaterTableY;

        /// <summary>Share of rain that soaks down to the water table here, per mille.</summary>
        public readonly int RechargePermille;

        readonly Stratum[] m_Strata;
        readonly Deposit[] m_Deposits;

        public GroundColumn(float x, float z, GeologyUnit unit, float originalSurfaceY, float surfaceY, float waterTableY,
            Stratum[] strata, Deposit[] deposits)
        {
            X = x;
            Z = z;
            Unit = unit;
            OriginalSurfaceY = originalSurfaceY;
            SurfaceY = surfaceY;
            WaterTableY = waterTableY;
            m_Strata = strata ?? throw new ArgumentNullException(nameof(strata));
            m_Deposits = deposits ?? Array.Empty<Deposit>();
            RechargePermille = ComputeRecharge();
        }

        /// <summary>Layers from the surface down, touching, the last ending at <see cref="DeepY"/>.</summary>
        public IReadOnlyList<Stratum> Strata => m_Strata;

        public IReadOnlyList<Deposit> Deposits => m_Deposits;

        /// <summary>Water table depth below the current surface, metres (negative where the surface is below it: a pond or a flooded dig).</summary>
        public float WaterTableDepth => SurfaceY - WaterTableY;

        public float DepthBelowSurface(float y) => SurfaceY - y;

        /// <summary>The layer at an elevation, or the deepest layer below it. Null above the surface.</summary>
        public Stratum? StratumAt(float y)
        {
            if (y > SurfaceY)
            {
                return null;
            }

            foreach (Stratum s in m_Strata)
            {
                if (y >= s.BottomY)
                {
                    return s;
                }
            }

            return m_Strata[m_Strata.Length - 1];
        }

        public GroundMaterial MaterialAt(float y) => StratumAt(y)?.Material ?? GroundMaterial.None;

        public GroundMaterial MaterialAtDepth(float depth) => MaterialAt(SurfaceY - depth);

        public DigClass HardnessAtDepth(float depth) => GroundMaterials.Props(MaterialAtDepth(Math.Max(0f, depth))).Hardness;

        public bool IsSaturated(float y) => y < WaterTableY;

        /// <summary>Depth below the surface of the first layer of rock (soft or hard), or of hard rock only.</summary>
        public float DepthToRock(bool hardOnly = false)
        {
            foreach (Stratum s in m_Strata)
            {
                DigClass h = s.Props.Hardness;
                if (hardOnly ? h == DigClass.HardRock : h != DigClass.Soil)
                {
                    return SurfaceY - s.TopY;
                }
            }

            return SurfaceY - DeepY;
        }

        /// <summary>The saturated permeable layers, from the water table down to a depth below the surface.</summary>
        public List<Aquifer> Aquifers(float maxDepth = 300f)
        {
            var list = new List<Aquifer>();
            float floor = SurfaceY - maxDepth;
            foreach (Stratum s in m_Strata)
            {
                float top = Math.Min(s.TopY, WaterTableY);
                float bottom = Math.Max(s.BottomY, floor);
                if (top <= bottom || !s.Props.IsPermeable)
                {
                    continue;
                }

                list.Add(new Aquifer(s.Material, top, bottom, (top - bottom) * s.Props.ConductivityMmPerDay * 0.001f));
            }

            return list;
        }

        /// <summary>Sum of the transmissivity of every aquifer down to a depth, m² a day.</summary>
        public float TransmissivityM2PerDay(float maxDepth)
        {
            float t = 0f;
            foreach (Aquifer a in Aquifers(maxDepth))
            {
                t += a.TransmissivityM2PerDay;
            }

            return t;
        }

        /// <summary>Largest a single well yields here, cubic metres a day.</summary>
        public const int MaxWellYieldM3PerDay = 5_000;

        /// <summary>
        /// What a single well drilled to a depth can pump for good, cubic metres a
        /// day: about four times the transmissivity it reaches (Thiem's equation
        /// with a few metres of drawdown), less where little saturated ground is
        /// left to draw down. Clay and sound granite give next to nothing; a
        /// gravel valley or karst limestone gives thousands.
        /// </summary>
        public int WellYieldM3PerDay(float wellDepth)
        {
            float saturated = Math.Max(0f, WaterTableY - (SurfaceY - wellDepth));
            if (saturated <= 0f)
            {
                return 0;
            }

            float q = 4f * TransmissivityM2PerDay(wellDepth) * Math.Min(1f, saturated / 10f);
            return (int)Math.Min(MaxWellYieldM3PerDay, Math.Round(q));
        }

        int ComputeRecharge()
        {
            // The top two metres of natural ground decide how much rain soaks in.
            float k = 0f, depth = 0f;
            foreach (Stratum s in m_Strata)
            {
                float top = Math.Min(s.TopY, SurfaceY);
                float bottom = Math.Max(s.BottomY, SurfaceY - 2f);
                if (top <= bottom)
                {
                    continue;
                }

                // The least permeable layer governs, so average the resistance.
                k += (top - bottom) / Math.Max(1f, s.Props.ConductivityMmPerDay);
                depth += top - bottom;
                if (bottom <= SurfaceY - 2f)
                {
                    break;
                }
            }

            if (depth <= 0f)
            {
                return 0;
            }

            float conductivity = depth / k; // mm a day
            // Clay ~50 ‰, loam and topsoil ~200 ‰, sand ~350 ‰, gravel and karst ~450 ‰.
            float r = conductivity >= 10_000f ? 400f : conductivity >= 1_000f ? 350f : conductivity >= 300f ? 220f : conductivity >= 50f ? 150f : conductivity >= 5f ? 90f : 50f;
            return (int)r;
        }

        public override string ToString()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(GeologyUnits.Label(Unit)).Append(": surface ").Append(SurfaceY.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))
                .Append(" m, water table ").Append(WaterTableDepth.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)).Append(" m down");
            foreach (Stratum s in m_Strata)
            {
                sb.Append("; ").Append(GroundMaterials.Label(s.Material)).Append(' ');
                sb.Append(s.BottomY <= DeepY ? "below" : (SurfaceY - s.BottomY).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m");
            }

            return sb.ToString();
        }
    }
}
