using System;

namespace OpenSkylines.Core.Geology
{
    /// <summary>What a geology brush stroke changes: the unit, the strata depths or the water table.</summary>
    public enum GeologyEdit : byte
    {
        Unit = 0,

        /// <summary>How thick the unit's layers are (<see cref="GeologyOverrides.StrataLayerName"/>).</summary>
        Strata = 1,

        /// <summary>The natural water table (<see cref="GeologyOverrides.WaterTableLayerName"/>).</summary>
        WaterTable = 2,
    }

    /// <summary>
    /// Per-cell overrides of the geology, set in the scenario editor beside the
    /// unit: how thick the unit's layers are and how deep the natural water
    /// table lies. Each is a byte layer on the geology grid (64 m cells), 0
    /// meaning "as the unit has it"; they save as layer overrides with the
    /// scenario or game, like the unit itself, and <see cref="GeologyModel"/>
    /// applies them, so the groundwater follows. The codes are part of the
    /// save format. See docs/GEOLOGY.md.
    /// </summary>
    public static class GeologyOverrides
    {
        /// <summary>Layer of strata depth codes (<see cref="StrataScale"/>).</summary>
        public const string StrataLayerName = "geology-strata";

        /// <summary>Layer of water table codes (<see cref="WaterTableDepth"/>).</summary>
        public const string WaterTableLayerName = "geology-water";

        /// <summary>The code for "as the unit has it", in both layers.</summary>
        public const byte Natural = 0;

        /// <summary>Largest code (255 is the layers' "not overridden" marker).</summary>
        public const byte MaxCode = 254;

        /// <summary>Strata scales are stored in steps of this.</summary>
        public const float StrataStep = 0.05f;

        /// <summary>Deepest water table the editor sets, metres below the original ground (the unit's own limit).</summary>
        public const float MaxWaterTableDepth = 150f;

        /// <summary>The overridden layer name of an edit; null for <see cref="GeologyEdit.Unit"/>.</summary>
        public static string LayerName(GeologyEdit edit) => edit switch
        {
            GeologyEdit.Strata => StrataLayerName,
            GeologyEdit.WaterTable => WaterTableLayerName,
            _ => null,
        };

        /// <summary>
        /// How much a code thickens (above 1) or thins (below 1) every layer of
        /// the unit but the last, in place of the unit's own variation; 0 for
        /// <see cref="Natural"/>. Steps of 0.05, from 0.05 to 12.7.
        /// </summary>
        public static float StrataScale(byte code) => code == Natural || code > MaxCode ? 0f : code * StrataStep;

        /// <summary>The code of a strata scale (clamped to 0.05 - 12.7); 0 or less gives <see cref="Natural"/>.</summary>
        public static byte StrataCode(float scale)
        {
            if (!(scale > 0f)) return Natural;
            return (byte)Math.Clamp((int)Math.Round(scale / StrataStep), 1, MaxCode);
        }

        /// <summary>
        /// The natural water table depth below the original ground a code sets,
        /// metres; NaN for <see cref="Natural"/>. Codes 1 to 101 are 0 to 10 m
        /// in steps of 10 cm, then whole metres to 150 m.
        /// </summary>
        public static float WaterTableDepth(byte code)
        {
            if (code == Natural || code > MaxCode) return float.NaN;
            float depth = code <= 101 ? (code - 1) * 0.1f : 10f + (code - 101);
            return Math.Min(depth, MaxWaterTableDepth);
        }

        /// <summary>The code of a water table depth (clamped to 0 - 150 m); NaN gives <see cref="Natural"/>.</summary>
        public static byte WaterTableCode(float depth)
        {
            if (float.IsNaN(depth)) return Natural;
            depth = Math.Clamp(depth, 0f, MaxWaterTableDepth);
            int code = depth <= 10f ? 1 + (int)Math.Round(depth * 10f) : 101 + (int)Math.Round(depth - 10f);
            return (byte)Math.Clamp(code, 1, MaxCode);
        }

        /// <summary>The values the editor's steppers go through, after "natural".</summary>
        public static readonly float[] StrataScales = { 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 5f, 10f };

        public static readonly float[] WaterTableDepths = { 0f, 0.5f, 1f, 2f, 3f, 5f, 8f, 12f, 20f, 30f, 50f, 80f, 120f, 150f };

        /// <summary>
        /// The next code up or down the editor's stepper for an edit: from
        /// <see cref="Natural"/> up to the first value, and from the first value
        /// down to natural. Codes between steps go to the neighbouring step.
        /// </summary>
        public static byte Step(GeologyEdit edit, byte code, bool up)
        {
            if (edit == GeologyEdit.Unit) return code;
            bool strata = edit == GeologyEdit.Strata;
            float[] steps = strata ? StrataScales : WaterTableDepths;
            float value = strata ? StrataScale(code) : WaterTableDepth(code);
            bool natural = code == Natural || code > MaxCode;
            byte Code(int i) => strata ? StrataCode(steps[i]) : WaterTableCode(steps[i]);

            if (natural) return up ? Code(0) : Natural;
            if (up)
            {
                for (int i = 0; i < steps.Length; i++)
                {
                    if (steps[i] > value + 1e-4f) return Code(i);
                }

                return Code(steps.Length - 1);
            }

            for (int i = steps.Length - 1; i >= 0; i--)
            {
                if (steps[i] < value - 1e-4f) return Code(i);
            }

            return Natural;
        }
    }
}
