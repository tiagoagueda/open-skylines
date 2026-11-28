using System;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>How a building's base meets sloping ground (<see cref="SlopedSite"/>).</summary>
    public enum SlopeBase : byte
    {
        /// <summary>Level enough: the ground floor sits on the ground.</summary>
        None = 0,

        /// <summary>A low plinth fills the fall under the ground floor.</summary>
        Plinth = 1,

        /// <summary>
        /// The base steps down the slope in strips, each down to its own
        /// ground; where a strip shows a full storey or more on the low side,
        /// those are lower-ground floors with windows.
        /// </summary>
        Stepped = 2,
    }

    /// <summary>
    /// The ground under a building's footprint: heights at its four corners
    /// and its centre, in the footprint's own axes (x across, y along
    /// Forward, which points to the street). Corners in the order of
    /// <c>Rect2.Corners</c>: back left (-x, -y), back right (+x, -y),
    /// front right (+x, +y), front left (-x, +y).
    /// </summary>
    public readonly struct SlopeSurvey
    {
        public readonly float BackLeft;
        public readonly float BackRight;
        public readonly float FrontRight;
        public readonly float FrontLeft;
        public readonly float Centre;

        /// <summary>Footprint width (across) and depth (along Forward), metres.</summary>
        public readonly float Width;
        public readonly float Depth;

        public SlopeSurvey(float backLeft, float backRight, float frontRight, float frontLeft, float centre, float width, float depth)
        {
            BackLeft = backLeft;
            BackRight = backRight;
            FrontRight = frontRight;
            FrontLeft = frontLeft;
            Centre = centre;
            Width = Math.Max(0.1f, width);
            Depth = Math.Max(0.1f, depth);
        }

        /// <summary>A survey of level ground at one height.</summary>
        public static SlopeSurvey Level(float height, float width, float depth) =>
            new SlopeSurvey(height, height, height, height, height, width, depth);

        public float Highest => Math.Max(Math.Max(Math.Max(BackLeft, BackRight), Math.Max(FrontRight, FrontLeft)), Centre);
        public float Lowest => Math.Min(Math.Min(Math.Min(BackLeft, BackRight), Math.Min(FrontRight, FrontLeft)), Centre);

        /// <summary>The pavement side: the higher front corner, so the ground floor is never below the street at either end.</summary>
        public float Front => Math.Max(FrontLeft, FrontRight);

        /// <summary>The ground in front of the entrance, at the middle of the street side.</summary>
        public float FrontMiddle => (FrontLeft + FrontRight) * 0.5f;

        /// <summary>Rise per metre from left to right (positive: the right side is higher).</summary>
        public float GradientAcross => ((BackRight + FrontRight) - (BackLeft + FrontLeft)) * 0.5f / Width;

        /// <summary>Rise per metre from back to front (positive: the ground rises towards the street).</summary>
        public float GradientAlong => ((FrontLeft + FrontRight) - (BackLeft + BackRight)) * 0.5f / Depth;

        /// <summary>The steepest fall across the footprint, rise over run (0.1 is 10 %).</summary>
        public float Slope => MathF.Sqrt(GradientAcross * GradientAcross + GradientAlong * GradientAlong);

        /// <summary>The ground between the corners (bilinear), u from left (0) to right (1), v from back (0) to front (1).</summary>
        public float At(float u, float v) =>
            Lerp(Lerp(BackLeft, BackRight, u), Lerp(FrontLeft, FrontRight, u), v);

        static float Lerp(float a, float b, float t) => a + (b - a) * t;
    }

    /// <summary>One strip of a stepped base: from <see cref="From"/> to <see cref="To"/> (0 to 1) along an axis of the footprint, down to <see cref="Bottom"/>.</summary>
    public struct BaseStep
    {
        /// <summary>True when the strips run along the depth (front to back), false across the width.</summary>
        public bool AlongDepth;
        public float From;
        public float To;

        /// <summary>The lowest ground under the strip, world Y.</summary>
        public float Bottom;
    }

    /// <summary>
    /// Buildings on sloping plots (issue #262, docs/design/LAND.md "Slopes"):
    /// how steep a plot each kind of building takes, where its ground floor
    /// goes (the entrance level with the street, dug at most a storey into
    /// the hill behind), the plinth or stepped base that fills the fall
    /// below it, the steps up to the door, and the earth pad graded into the
    /// plot (layer 1). Pure numbers, so the same plot gives the same building
    /// on every machine.
    /// </summary>
    public static class SlopedSite
    {
        /// <summary>
        /// The steepest plot each main use builds on, rise over run, indexed by
        /// <see cref="BuildingUse"/>: houses and flats step up hillsides
        /// (35 %), shops and offices want easier ground, sheds and factories
        /// need near-level floors for their loading bays.
        /// </summary>
        public static readonly float[] MaxSlopeByUse =
        {
            0.35f, // Housing
            0.20f, // Shops
            0.25f, // Offices
            0.10f, // Industry
            0.18f, // Farming
        };

        /// <summary>The steepest plot a building whose main use is <paramref name="use"/> (a <see cref="BuildingUse"/> value) takes.</summary>
        public static float MaxSlope(int use) => use >= 0 && use < MaxSlopeByUse.Length ? MaxSlopeByUse[use] : MaxSlopeByUse[0];

        /// <summary>Furthest the ground floor is dug into the hill behind it, metres: about a storey, with a retaining wall.</summary>
        public const float MaxCut = 3f;

        /// <summary>A fall under the ground floor above this gets a stepped base instead of a plain plinth, metres.</summary>
        public const float SteppedFrom = 1.5f;

        /// <summary>Height of a lower-ground storey in a stepped base, metres.</summary>
        public const float LowerStorey = 3f;

        /// <summary>Most strips a stepped base is cut into.</summary>
        public const int MaxSteps = 6;

        /// <summary>Entrance steps: rise and tread of one step, metres.</summary>
        public const float Riser = 0.17f;
        public const float Tread = 0.3f;

        /// <summary>Highest the ground is raised under and around a building pad, metres; more fall is left to the plinth.</summary>
        public const float MaxPadFill = 1f;

        /// <summary>Batters of a pad beyond the footprint: metres of height per metre sideways (1:1.5, as roads).</summary>
        public const float PadBatter = 1f / 1.5f;

        /// <summary>Earth a site crew moves in a day on a building plot, cubic metres; the pad adds these days to the build.</summary>
        public const float EarthworksPerDay = 250f;

        /// <summary>Whether the plot is gentle enough for the building.</summary>
        public static bool Fits(in SlopeSurvey ground, float maxSlope) => ground.Slope <= maxSlope + 1e-4f;

        /// <summary>
        /// The ground floor's level: the entrance level with the street (the
        /// higher front corner), unless that would dig the building more than
        /// <see cref="MaxCut"/> into the hill behind it, when it rises to
        /// stay within that and the entrance gets steps.
        /// </summary>
        public static float GroundLevel(in SlopeSurvey ground) => Math.Max(ground.Front, ground.Highest - MaxCut);

        /// <summary>What fills the fall between the ground floor and the lowest ground.</summary>
        public static SlopeBase BaseFor(in SlopeSurvey ground, float groundLevel)
        {
            float drop = groundLevel - ground.Lowest;
            if (drop <= 0.05f) return SlopeBase.None;
            return drop <= SteppedFrom ? SlopeBase.Plinth : SlopeBase.Stepped;
        }

        /// <summary>
        /// Cuts a stepped base into strips across the steeper fall, each down
        /// to the lowest ground under it, so the base follows the slope. A plain
        /// plinth or level ground is one strip. Returns the number of strips
        /// written (at most <see cref="MaxSteps"/>, at most the span's length).
        /// </summary>
        public static int Steps(in SlopeSurvey ground, float groundLevel, Span<BaseStep> steps)
        {
            if (steps.Length == 0) return 0;
            bool alongDepth = Math.Abs(ground.GradientAlong) >= Math.Abs(ground.GradientAcross);
            int count = 1;
            if (BaseFor(ground, groundLevel) == SlopeBase.Stepped)
            {
                float fall = ground.Highest - ground.Lowest;
                count = Math.Clamp((int)MathF.Ceiling(fall / LowerStorey) + 1, 2, Math.Min(MaxSteps, steps.Length));
            }

            for (int k = 0; k < count; k++)
            {
                float from = k / (float)count, to = (k + 1) / (float)count;
                float bottom = alongDepth
                    ? Math.Min(Math.Min(ground.At(0f, from), ground.At(1f, from)), Math.Min(ground.At(0f, to), ground.At(1f, to)))
                    : Math.Min(Math.Min(ground.At(from, 0f), ground.At(from, 1f)), Math.Min(ground.At(to, 0f), ground.At(to, 1f)));
                if (count == 1) bottom = Math.Min(bottom, ground.Centre);
                steps[k] = new BaseStep { AlongDepth = alongDepth, From = from, To = to, Bottom = Math.Min(bottom, groundLevel) };
            }

            return count;
        }

        /// <summary>Full lower-ground storeys a strip shows above its ground (0 when it is only a plinth).</summary>
        public static int LowerFloors(in BaseStep step, float groundLevel) =>
            Math.Max(0, (int)MathF.Floor((groundLevel - step.Bottom + 0.2f) / LowerStorey));

        /// <summary>
        /// Steps from the pavement up to the entrance: as many as the rise
        /// needs, as fit in <paramref name="room"/> metres in front of the
        /// building. 0 when the door is level with the street.
        /// </summary>
        public static int EntranceSteps(in SlopeSurvey ground, float groundLevel, float room)
        {
            float rise = groundLevel - ground.FrontMiddle;
            if (rise < Riser * 0.5f) return 0;
            int wanted = (int)MathF.Ceiling(rise / Riser);
            int fit = (int)MathF.Floor(Math.Max(0f, room) / Tread);
            return Math.Min(wanted, fit);
        }

        /// <summary>
        /// The graded height of one terrain sample for a building pad: level
        /// with the ground floor under the footprint, with 1:1.5 batters
        /// back to the natural ground beyond it, never outside the plot. Cut
        /// at most <see cref="MaxCut"/> and filled at most
        /// <see cref="MaxPadFill"/>; the plinth takes the rest.
        /// </summary>
        /// <param name="ground">The sample's ground now.</param>
        /// <param name="groundLevel">The building's ground floor level.</param>
        /// <param name="outside">How far the sample is outside the footprint, metres (0 or less: under it).</param>
        /// <param name="inPlot">Whether the sample is inside the plot.</param>
        public static float PadHeight(float ground, float groundLevel, float outside, bool inPlot) => PadHeight(ground, groundLevel, outside, inPlot, false);

        /// <summary>A pad cut this far or more into the hill behind it (ground floor below the highest ground) is held by retaining walls at the plot's edge (issue #571), metres.</summary>
        public const float PadWallsFrom = 1f;

        /// <summary>Whether a building's pad is cut deep enough into its plot to be held by retaining walls (<see cref="PadWallsFrom"/>).</summary>
        public static bool WallsFor(in SlopeSurvey ground, float groundLevel) => ground.Highest - groundLevel >= PadWallsFrom;

        /// <summary>
        /// As <see cref="PadHeight(float, float, float, bool)"/>; with
        /// <paramref name="walled"/> (issue #571) the cut is level with the
        /// ground floor across the whole plot, down to <see cref="MaxCut"/>,
        /// and a retaining wall at the plot's edge holds the step instead of a
        /// batter. The fill side keeps its batters.
        /// </summary>
        public static float PadHeight(float ground, float groundLevel, float outside, bool inPlot, bool walled)
        {
            if (!inPlot) return ground;
            if (walled && ground > groundLevel) return Math.Max(groundLevel, ground - MaxCut);
            float slack = Math.Max(0f, outside) * PadBatter;
            float graded = Math.Clamp(ground, groundLevel - slack, groundLevel + slack);
            return Math.Clamp(graded, ground - MaxCut, ground + MaxPadFill);
        }

        /// <summary>
        /// Extra days of work the earth moved for a pad adds to a build, cubic
        /// metres; harder or wetter ground (<paramref name="digCostBp"/>, as in
        /// <see cref="EarthworksCost"/>) is slower to dig.
        /// </summary>
        public static int EarthworksDays(double volume, int digCostBp = 10_000) =>
            volume <= 0.0 ? 0 : (int)MathF.Ceiling((float)(volume * Math.Max(1, digCostBp) / 10_000.0 / EarthworksPerDay));

        /// <summary>
        /// What earthworks cost a developer: cut priced by how hard the ground
        /// is to dig (<paramref name="digCostBp"/>, basis points of dry firm
        /// clay or sand, 10 000 = ordinary; <c>Geology.Excavation.DigCostBp</c>),
        /// fill at the ordinary price. <c>Geology.Groundworks</c> feeds it the
        /// plot's ground column (issue #232).
        /// </summary>
        public static double EarthworksCost(double cutM3, double fillM3, int digCostBp = 10_000, double pricePerCubicMetre = 12.0) =>
            (cutM3 * digCostBp / 10_000.0 + fillM3) * pricePerCubicMetre;
    }
}
