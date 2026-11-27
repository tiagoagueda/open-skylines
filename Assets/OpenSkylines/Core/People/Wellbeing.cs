using System;
using System.Collections.Generic;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Core.People
{
    /// <summary>The parts of the wellbeing index (<see cref="Wellbeing"/>), in the order the legend lists them.</summary>
    public enum WellbeingPart : byte
    {
        /// <summary>Noise, dirty air, contaminated ground and sewage in the water nearby.</summary>
        Environment = 0,
        /// <summary>Everyday needs within a walk (walkability, #117).</summary>
        Access = 1,
        /// <summary>Schools, healthcare, leisure and other public services reaching the place.</summary>
        Services = 2,
        /// <summary>Crime (#287).</summary>
        Safety = 3,
        /// <summary>Green space around (#115) and nature reserves near (#118).</summary>
        Green = 4,
        /// <summary>The urban heat island (#116).</summary>
        Heat = 5,
        /// <summary>How satisfied the households living around are.</summary>
        Households = 6,
    }

    /// <summary>A household at its home, for the wellbeing map: where, how many people, how satisfied (0 to 100).</summary>
    public readonly struct WellbeingHome
    {
        public readonly float X, Z;
        public readonly int People;
        public readonly int Satisfaction;

        public WellbeingHome(float x, float z, int people, int satisfaction)
        {
            X = x;
            Z = z;
            People = people;
            Satisfaction = satisfaction;
        }
    }

    /// <summary>
    /// What the wellbeing map reads besides the map's number layers: the
    /// households, the public services' points at a place, and whether a
    /// nature reserve is near. Each may be missing (null), and then counts as
    /// neutral.
    /// </summary>
    public sealed class WellbeingInputs
    {
        /// <summary>The map's number layers (noise, air, crime, ...), read by name; any missing one is neutral.</summary>
        public NumberLayerSet Layers;

        /// <summary>The city's households (not the homeless: they have no home to be well in).</summary>
        public IReadOnlyList<WellbeingHome> Homes;

        /// <summary>Public services' points at a place, 0 to 100; NaN where the city has none of them. Null: no services counted.</summary>
        public Func<float, float, float> ServicesAt;

        /// <summary>Whether a nature reserve is near a place (#118). Null: none counted.</summary>
        public Func<float, float, bool> NatureNear;
    }

    /// <summary>The wellbeing at one place, part by part (<see cref="Wellbeing"/>).</summary>
    public sealed class WellbeingBreakdown
    {
        /// <summary>Each part's grade, -1 (very bad) to +1 (very good), 0 neutral; by <see cref="WellbeingPart"/>.</summary>
        public readonly float[] Grades = new float[Wellbeing.PartCount];

        /// <summary>Whether each part had something to read (a missing layer leaves it out, at 0).</summary>
        public readonly bool[] Present = new bool[Wellbeing.PartCount];

        /// <summary>The index, 0 to 100, 50 neutral (<see cref="Wellbeing.IndexOf"/>).</summary>
        public float Index;

        // What the grades were made from (NaN where missing), for the legend.
        public float NoiseDb, AirMicrograms, Contamination, WaterPpm, Walkability, ServicePoints, CrimeIndex, GreenShare, HeatDegrees, Satisfaction;
        public bool NatureNear;

        public float Grade(WellbeingPart part) => Grades[(int)part];

        public bool Has(WellbeingPart part) => Present[(int)part];

        internal void Reset()
        {
            Array.Clear(Grades, 0, Grades.Length);
            Array.Clear(Present, 0, Present.Length);
            Index = 50f;
            NoiseDb = AirMicrograms = Contamination = WaterPpm = Walkability = ServicePoints = CrimeIndex = GreenShare = HeatDegrees = Satisfaction = float.NaN;
            NatureNear = false;
        }
    }

    /// <summary>
    /// Wellbeing (issue #126): how good a place is to live, an index from 0
    /// to 100 (50 neutral) blended from the environment (noise, air, ground
    /// and water), access (walkability), public services, safety (crime),
    /// green space, the heat island, and how satisfied the households living
    /// around are. Each part is graded -1 to +1 (<see cref="Grade"/>), a part
    /// whose layer is missing counts as 0, and the index is 50 plus 50 times
    /// the parts' weighted mean (<see cref="Weights"/>).
    /// <para>
    /// It is derived for the map mode and the household inspector only: the
    /// simulation does not read it (each cause already acts on households
    /// through its own effect), so it is never saved and needs no determinism.
    /// The <see cref="LayerName"/> layer covers places where people live or
    /// could (near homes, or building land: where <c>land-value</c> is set);
    /// elsewhere it stays blank.
    /// </para>
    /// Plain C#; <c>WellbeingSession</c> gathers the inputs in the game.
    /// </summary>
    public sealed class Wellbeing
    {
        public const string LayerName = "wellbeing";

        /// <summary>Cell size of the layer, metres.</summary>
        public const float CellMetres = 32f;

        /// <summary>Cell size the services are read at, metres (each read asks every serving building, so it is kept coarse).</summary>
        public const float ServiceCellMetres = 128f;

        /// <summary>How far a household's satisfaction is blended around its home, metres.</summary>
        public const float HomeRadius = 120f;

        /// <summary>People (blended) a cell needs to count as lived in.</summary>
        public const float MinPeople = 0.25f;

        /// <summary>Half the side of the square green space is averaged over, metres (a short walk).</summary>
        public const float GreenRadius = 100f;

        /// <summary>How far round a place sewage in the water is looked for, metres (a riverside home).</summary>
        public const float ShoreReach = 32f;

        /// <summary>Grade added to green space with a nature reserve near.</summary>
        public const float NatureBonus = 0.25f;

        public const int PartCount = 7;

        /// <summary>Each part's weight in the index, by <see cref="WellbeingPart"/>.</summary>
        public static readonly float[] Weights = { 2f, 1f, 1f, 1.5f, 1f, 0.5f, 2f };

        /// <summary>The layer (made empty when missing): derived, never saved.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: 100f, negligible: 1e-3f);

        /// <summary>The layer if it has been built.</summary>
        public static NumberLayer Existing(NumberLayerSet layers) => layers?.Get(LayerName);

        /// <summary>The map ramp: red at 0, pale at the neutral 50, green at 100; blank cells (0) show the ground.</summary>
        public static NumberRamp Ramp() => NumberRamp.Of(0.5f, (1f, 0xB2182B), (30f, 0xEF8A62), (50f, 0xF4F1E4), (70f, 0x91CF60), (100f, 0x1A7837));

        /// <summary>
        /// A grade from -1 to +1: +1 at or past <paramref name="good"/>, 0 at
        /// <paramref name="neutral"/>, -1 at or past <paramref name="bad"/>,
        /// straight between; works either way round (bad above or below good).
        /// NaN reads 0.
        /// </summary>
        public static float Grade(float value, float good, float neutral, float bad)
        {
            if (float.IsNaN(value)) return 0f;
            if (bad < good)
            {
                value = -value;
                good = -good;
                neutral = -neutral;
                bad = -bad;
            }

            if (value <= good) return 1f;
            if (value >= bad) return -1f;
            if (value <= neutral) return neutral > good ? (neutral - value) / (neutral - good) : 0f;
            return bad > neutral ? -(value - neutral) / (bad - neutral) : 0f;
        }

        /// <summary>The index from the parts' grades: 50 + 50 x the weighted mean, all parts counted (a missing one at 0).</summary>
        public static float IndexOf(float[] grades)
        {
            double sum = 0, weights = 0;
            for (int p = 0; p < PartCount; p++)
            {
                float g = Math.Max(-1f, Math.Min(1f, grades[p]));
                sum += Weights[p] * g;
                weights += Weights[p];
            }

            return (float)(50.0 + 50.0 * sum / weights);
        }

        /// <summary>A grade in words (marked for translation): very good, good, average, poor, very poor.</summary>
        public static string GradeLabel(float grade) =>
            grade >= 0.5f ? Translations.Mark("Very good")
            : grade >= 0.15f ? Translations.Mark("Good")
            : grade > -0.15f ? Translations.Mark("Average")
            : grade > -0.5f ? Translations.Mark("Poor")
            : Translations.Mark("Very poor");

        /// <summary>A part's name (marked for translation).</summary>
        public static string PartLabel(WellbeingPart part) => part switch
        {
            WellbeingPart.Environment => Translations.Mark("Environment"),
            WellbeingPart.Access => Translations.Mark("Access on foot"),
            WellbeingPart.Services => Translations.Mark("Public services"),
            WellbeingPart.Safety => Translations.Mark("Safety"),
            WellbeingPart.Green => Translations.Mark("Green space"),
            WellbeingPart.Heat => Translations.Mark("Heat"),
            _ => Translations.Mark("Neighbours' satisfaction"),
        };

        /// <summary>An index in words (marked for translation).</summary>
        public static string IndexLabel(float index) => GradeLabel((index - 50f) / 50f);

        // ------------------------------------------------------------ the map

        readonly WellbeingInputs m_Inputs;
        readonly NumberLayer m_People, m_Satisfaction, m_Services;
        readonly NumberLayer m_Noise, m_NoiseNear, m_Air, m_Ground, m_Water, m_Walk, m_Crime, m_Green, m_Heat, m_LandValue;
        readonly WellbeingBreakdown m_Scratch = new WellbeingBreakdown();

        /// <summary>The people living around each place and their blended satisfaction, ready to read with <see cref="At"/>.</summary>
        public Wellbeing(WellbeingInputs inputs)
        {
            m_Inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
            NumberLayerSet set = inputs.Layers ?? throw new ArgumentException("The inputs need the map's number layers.", nameof(inputs));

            m_Noise = Present(set.Get(TrafficNoise.LayerName));
            m_NoiseNear = Present(set.Get(TrafficNoise.NearLayerName));
            m_Air = set.Get(AirPollution.LayerName);
            m_Ground = set.Get(GroundContamination.LayerName);
            m_Water = set.Get(SurfaceWaterPollution.LayerName);
            m_Walk = Present(set.Get(AccessibilityLayers.Walkability));
            m_Crime = set.Get(Crime.LayerName);
            m_Green = Present(set.Get(GreenCover.GreenSpaceLayer));
            m_Heat = set.Get(HeatIsland.LayerName);
            m_LandValue = Present(set.Get(LandValue.LayerName));

            int shift = NumberLayer.CellShiftFor(set.MapCellSize, CellMetres);
            m_People = new NumberLayer("wellbeing-people", NumberLayerKind.Derived, set.OriginX, set.OriginZ, set.Width, set.Length, set.MapCellSize, shift, 0f, 0f);
            m_Satisfaction = new NumberLayer("wellbeing-satisfaction", NumberLayerKind.Derived, set.OriginX, set.OriginZ, set.Width, set.Length, set.MapCellSize, shift, 0f, 0f);
            if (inputs.Homes != null)
            {
                foreach (WellbeingHome h in inputs.Homes)
                {
                    if (h.People <= 0) continue;
                    m_People.Splat(h.X, h.Z, HomeRadius, h.People, NumberFalloff.Smooth);
                    m_Satisfaction.Splat(h.X, h.Z, HomeRadius, h.People * (float)Math.Max(0, Math.Min(100, h.Satisfaction)), NumberFalloff.Smooth);
                }
            }

            // Services on coarse cells, only where people live or could.
            if (inputs.ServicesAt != null)
            {
                m_Services = new NumberLayer("wellbeing-services", NumberLayerKind.Derived, set.OriginX, set.OriginZ, set.Width, set.Length, set.MapCellSize,
                    NumberLayer.CellShiftFor(set.MapCellSize, ServiceCellMetres), -1f, -1f, 100f, 1e-3f);
                float half = m_Services.CellSize * 0.5f;
                m_Services.Fill((x, z) =>
                {
                    var area = new LayerArea(x - half, z - half, x + half, z + half);
                    bool place = (!m_People.IsEmpty && m_People.Mean(area) > 0f) || (m_LandValue != null && m_LandValue.Mean(area) > 0f);
                    if (!place) return -1f;
                    float points = inputs.ServicesAt(x, z);
                    return float.IsNaN(points) ? -1f : Math.Max(0f, Math.Min(100f, points));
                });
            }
        }

        static NumberLayer Present(NumberLayer layer) => layer != null && !layer.IsEmpty ? layer : null;

        /// <summary>Whether people live at a place or could (building land): the cells the layer covers.</summary>
        public bool IsPlace(float x, float z) =>
            m_People.Sample(x, z) >= MinPeople || (m_LandValue != null && m_LandValue.Sample(x, z) > 0f);

        /// <summary>People blended around a place (from <see cref="HomeRadius"/>).</summary>
        public float PeopleAt(float x, float z) => m_People.Sample(x, z);

        /// <summary>The wellbeing at a place, part by part, into <paramref name="into"/> (a new one when null).</summary>
        public WellbeingBreakdown At(float x, float z, WellbeingBreakdown into = null)
        {
            WellbeingBreakdown b = into ?? new WellbeingBreakdown();
            b.Reset();

            // Environment: the worse of noise and air, less what dirty ground and water take off.
            bool env = false;
            float best = float.NaN;
            if (m_Noise != null || m_NoiseNear != null)
            {
                b.NoiseDb = TrafficNoise.LevelAt(m_Inputs.Layers, x, z);
                best = Grade(b.NoiseDb, 45f, 55f, 70f);
                env = true;
            }

            if (m_Air != null)
            {
                b.AirMicrograms = m_Air.Sample(x, z);
                float air = Grade(b.AirMicrograms, 2f, AirPollution.HarmlessUpTo, 35f);
                best = env ? Math.Min(best, air) : air;
                env = true;
            }

            float envGrade = env ? best : 0f;
            if (m_Ground != null)
            {
                b.Contamination = m_Ground.Sample(x, z);
                envGrade += Math.Min(0f, Grade(b.Contamination, GroundContamination.Target, GroundContamination.Target, GroundContamination.Intervention));
                env = true;
            }

            if (m_Water != null)
            {
                float ppm = m_Water.Sample(x, z);
                ppm = Math.Max(ppm, m_Water.Sample(x - ShoreReach, z));
                ppm = Math.Max(ppm, m_Water.Sample(x + ShoreReach, z));
                ppm = Math.Max(ppm, m_Water.Sample(x, z - ShoreReach));
                ppm = Math.Max(ppm, m_Water.Sample(x, z + ShoreReach));
                b.WaterPpm = ppm;
                envGrade -= SurfaceWaterPollution.ShoreNuisancePermille(ppm) / 1000f;
                env = true;
            }

            Put(b, WellbeingPart.Environment, env, envGrade);

            if (m_Walk != null)
            {
                b.Walkability = m_Walk.Sample(x, z);
                Put(b, WellbeingPart.Access, true, Grade(b.Walkability, 0.8f, 0.4f, 0f));
            }

            if (m_Services != null)
            {
                float points = m_Services.Nearest(x, z);
                if (points >= 0f)
                {
                    b.ServicePoints = points;
                    Put(b, WellbeingPart.Services, true, Grade(points, 80f, 30f, 0f));
                }
            }

            if (m_Crime != null)
            {
                b.CrimeIndex = m_Crime.Sample(x, z);
                Put(b, WellbeingPart.Safety, true, Grade(b.CrimeIndex, 5f, 20f, 60f));
            }

            bool nature = m_Inputs.NatureNear != null && m_Inputs.NatureNear(x, z);
            b.NatureNear = nature;
            if (m_Green != null || nature)
            {
                float green = 0f;
                if (m_Green != null)
                {
                    b.GreenShare = m_Green.Mean(new LayerArea(x - GreenRadius, z - GreenRadius, x + GreenRadius, z + GreenRadius));
                    green = Grade(b.GreenShare, 0.5f, 0.2f, 0f);
                }

                Put(b, WellbeingPart.Green, true, green + (nature ? NatureBonus : 0f));
            }

            if (m_Heat != null)
            {
                b.HeatDegrees = m_Heat.Sample(x, z);
                Put(b, WellbeingPart.Heat, true, Grade(b.HeatDegrees, 0.5f, 2f, 6f));
            }

            float people = m_People.Sample(x, z);
            if (people >= MinPeople)
            {
                b.Satisfaction = m_Satisfaction.Sample(x, z) / people;
                Put(b, WellbeingPart.Households, true, Grade(b.Satisfaction, 80f, 50f, 20f));
            }

            b.Index = IndexOf(b.Grades);
            return b;
        }

        static void Put(WellbeingBreakdown b, WellbeingPart part, bool present, float grade)
        {
            b.Present[(int)part] = present;
            b.Grades[(int)part] = present ? Math.Max(-1f, Math.Min(1f, grade)) : 0f;
        }

        /// <summary>The index at a place, 1 to 100; 0 where nobody lives or could (the layer's blank).</summary>
        public float IndexAt(float x, float z)
        {
            if (!IsPlace(x, z)) return 0f;
            return Math.Max(1f, Math.Min(100f, At(x, z, m_Scratch).Index));
        }

        /// <summary>Rebuilds the layer (<see cref="Layer"/>) from these inputs; returns the cells set.</summary>
        public int Paint(NumberLayer layer)
        {
            if (layer == null) throw new ArgumentNullException(nameof(layer));
            if (m_People.IsEmpty && m_LandValue == null)
            {
                layer.Clear();
                return 0;
            }

            int cells = 0;
            layer.Fill((x, z) =>
            {
                float v = IndexAt(x, z);
                if (v > 0f) cells++;
                return v;
            });
            return cells;
        }

        /// <summary>
        /// The mean index over the households' homes, weighted by people (0 when
        /// none): the city's wellbeing as its people live it. Worked out once
        /// per map (the inputs do not change under it).
        /// </summary>
        public float MeanAtHomes()
        {
            if (!m_MeanAtHomes.HasValue) m_MeanAtHomes = WorkOutMeanAtHomes();
            return m_MeanAtHomes.Value;
        }

        float? m_MeanAtHomes;

        float WorkOutMeanAtHomes()
        {
            if (m_Inputs.Homes == null) return 0f;
            double sum = 0;
            long people = 0;
            foreach (WellbeingHome h in m_Inputs.Homes)
            {
                if (h.People <= 0) continue;
                sum += (double)At(h.X, h.Z, m_Scratch).Index * h.People;
                people += h.People;
            }

            return people > 0 ? (float)(sum / people) : 0f;
        }
    }
}
