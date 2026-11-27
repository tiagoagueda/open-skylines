using System;

namespace OpenSkylines.Core.Setup
{
    /// <summary>
    /// How far a new game's import of the existing city has got (issue #151;
    /// <see cref="GameSetup.ImportExistingCity"/>): its stages in the order
    /// they run, each with a number of units (street pieces, buildings, one
    /// for the population) and a weight per unit, roughly the time one takes,
    /// so the bar moves evenly. A stage counts once it is planned; one that
    /// turns out to be empty is planned with no units.
    /// </summary>
    public sealed class CityImportProgress
    {
        public enum Stage : byte
        {
            Streets,
            Buildings,
            Population,
        }

        /// <summary>Weights per unit: a street piece goes through the road editor; a building is one entity.</summary>
        public const float StreetPieceWeight = 20f;
        public const float BuildingWeight = 1f;

        /// <summary>The population is settled in one go, weighed as this many buildings, at least <see cref="MinPopulationWeight"/>.</summary>
        public const float PopulationShareOfBuildings = 0.25f;
        public const float MinPopulationWeight = 50f;

        public static readonly int StageCount = Enum.GetValues(typeof(Stage)).Length;

        readonly long[] m_Total = new long[StageCount];
        readonly long[] m_Done = new long[StageCount];
        readonly float[] m_Weight = new float[StageCount];
        readonly bool[] m_Planned = new bool[StageCount];

        /// <summary>The stage being worked on: the first not finished; past the last when all are.</summary>
        public Stage Current
        {
            get
            {
                for (int s = 0; s < StageCount; s++)
                {
                    if (!m_Planned[s] || m_Done[s] < m_Total[s]) return (Stage)s;
                }

                return (Stage)StageCount;
            }
        }

        public bool IsFinished => (int)Current >= StageCount;

        public void Plan(Stage stage, long units, float weightPerUnit)
        {
            int s = (int)stage;
            m_Total[s] = Math.Max(0, units);
            m_Done[s] = Math.Min(m_Done[s], m_Total[s]);
            m_Weight[s] = Math.Max(0f, weightPerUnit);
            m_Planned[s] = true;
        }

        public void Advance(Stage stage, long units)
        {
            int s = (int)stage;
            m_Done[s] = Math.Min(m_Total[s], m_Done[s] + Math.Max(0, units));
        }

        /// <summary>Marks a stage done whatever is left (stopped short, or nothing to do).</summary>
        public void Finish(Stage stage)
        {
            int s = (int)stage;
            if (!m_Planned[s]) Plan(stage, 0, 0f);
            m_Done[s] = m_Total[s];
        }

        public bool IsPlanned(Stage stage) => m_Planned[(int)stage];

        public long Done(Stage stage) => m_Done[(int)stage];

        public long Total(Stage stage) => m_Total[(int)stage];

        /// <summary>Weighted share done, 0 to 1, of the stages planned so far; 0 before any is.</summary>
        public float Fraction
        {
            get
            {
                double all = 0, done = 0;
                for (int s = 0; s < StageCount; s++)
                {
                    if (!m_Planned[s]) continue;
                    all += m_Total[s] * (double)m_Weight[s];
                    done += m_Done[s] * (double)m_Weight[s];
                }

                if (all <= 0) return IsFinished ? 1f : 0f;
                return (float)Math.Min(1.0, done / all);
            }
        }

        /// <summary>The weight per unit of the population stage for a number of buildings imported.</summary>
        public static float PopulationWeight(long buildings) => Math.Max(MinPopulationWeight, buildings * PopulationShareOfBuildings * BuildingWeight);
    }
}
