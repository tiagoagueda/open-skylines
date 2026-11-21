using OpenSkylines.Core.Geology;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// Groundwater from the map's geology: the water table, recharge and well
    /// yields of the ground column at each point (see docs/GEOLOGY.md).
    /// Keeps the last column it read, since the field asks several questions
    /// of each point in a row.
    /// </summary>
    public sealed class GeologyGroundwater : IGroundwaterGeology
    {
        public readonly GeologyModel Model;

        GroundColumn m_Last;
        float m_LastX = float.NaN, m_LastZ = float.NaN;

        public GeologyGroundwater(GeologyModel model)
        {
            Model = model;
        }

        GroundColumn Column(float x, float z)
        {
            if (m_Last == null || x != m_LastX || z != m_LastZ)
            {
                m_Last = Model.ColumnAt(x, z);
                m_LastX = x;
                m_LastZ = z;
            }

            return m_Last;
        }

        public long GroundMm(float x, float z) => Millimetres(Column(x, z).SurfaceY);

        public long NaturalTableMm(float x, float z) => Millimetres(Column(x, z).WaterTableY);

        /// <summary>The geology's sustainable yield of one well that deep, cubic metres a day as millilitres per second.</summary>
        public long BoreholeYieldMlPerS(float x, float z, int depthM) => Column(x, z).WellYieldM3PerDay(depthM) * 1_000_000L / 86_400;

        public int RechargePermille(float x, float z) => Column(x, z).RechargePermille;

        static long Millimetres(float metres) => (long)System.Math.Round(metres * 1000.0);
    }
}
