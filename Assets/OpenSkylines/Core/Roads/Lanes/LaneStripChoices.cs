using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Roads.Lanes
{
    /// <summary>How a strip is drawn in the lane strip: its colour family (a USS class in the UI).</summary>
    public enum LaneLook : byte
    {
        Carriageway,
        Bus,
        Cycle,
        Walk,
        Parking,
        Green,
        Divider,
        Track,
        Works,
    }

    /// <summary>
    /// What the lane editor (issue #159) offers for each strip of a road, and
    /// the pictograms and names it shows: the types a strip can be made, the
    /// directions, surfaces and turn markings that make sense for a type, and
    /// the width steps. Free of Unity, so it is tested in plain .NET; the edits
    /// themselves are <see cref="CrossSectionEdits"/>. Pictograms are Lucide or
    /// game icon names (UI/Common/GameIcons.cs); names are English, marked for
    /// translation and translated when shown.
    /// </summary>
    public static class LaneStripChoices
    {
        /// <summary>Width step of the lane editor's narrower and wider buttons, metres.</summary>
        public const float WidthStep = 0.25f;

        /// <summary>The widest the lane editor makes a strip, as a multiple of its type's usual width.</summary>
        public const float MaxWidthFactor = 3f;

        /// <summary>
        /// The types a strip can be made or added as, in the order the editor shows
        /// them. Roadworks are the simulation's own (closed strips), and railway
        /// track is laid with the railway presets, so neither is offered.
        /// </summary>
        public static readonly LaneType[] Palette =
        {
            LaneType.Driving, LaneType.Bus, LaneType.Biking, LaneType.Parking, LaneType.Sidewalk,
            LaneType.SharedLeftTurn, LaneType.LightRail, LaneType.Median, LaneType.Planting, LaneType.Buffer,
            LaneType.Shoulder,
        };

        /// <summary>Turn markings offered on a lane, left to right as painted.</summary>
        public static readonly TurnMask[] Turns =
        {
            TurnMask.UTurn, TurnMask.Left, TurnMask.SlightLeft, TurnMask.Straight, TurnMask.SlightRight, TurnMask.Right,
        };

        /// <summary>Whether the editor offers the type (strips of other types are shown but not offered).</summary>
        public static bool Offered(LaneType type) => System.Array.IndexOf(Palette, type) >= 0;

        /// <summary>Whether a strip of this type runs one way (and so needs Forward or Backward).</summary>
        public static bool Directed(LaneType type) => type.IsForMovingVehicles() || type == LaneType.Parking;

        /// <summary>The directions a strip of this type may have: one way or the other when directed, else both ways.</summary>
        public static IReadOnlyList<LaneDirection> Directions(LaneType type) =>
            type == LaneType.Rail ? new[] { LaneDirection.Forward, LaneDirection.Backward, LaneDirection.Both }
            : Directed(type) ? new[] { LaneDirection.Forward, LaneDirection.Backward }
            : new[] { LaneDirection.Both };

        /// <summary>Whether turn markings mean anything on the type: lanes road vehicles drive along.</summary>
        public static bool HasTurns(LaneType type) =>
            type == LaneType.Driving || type == LaneType.Bus || type == LaneType.Biking;

        /// <summary>The surfaces the editor offers for the type, its default among them; never grass or ballast for road vehicles.</summary>
        public static IReadOnlyList<Surface> Surfaces(LaneType type) => type switch
        {
            LaneType.Sidewalk => new[] { Surface.Pavers, Surface.Calcada, Surface.Concrete, Surface.Asphalt, Surface.Setts, Surface.Gravel },
            LaneType.Median or LaneType.Planting => new[] { Surface.Grass, Surface.Concrete, Surface.Pavers, Surface.Gravel },
            LaneType.Buffer => new[] { Surface.Concrete, Surface.Grass, Surface.Asphalt },
            LaneType.LightRail => new[] { Surface.Setts, Surface.Asphalt, Surface.Concrete, Surface.Grass, Surface.Ballast },
            LaneType.Rail => new[] { Surface.Ballast, Surface.Concrete },
            LaneType.Shoulder => new[] { Surface.Asphalt, Surface.Gravel, Surface.Concrete },
            LaneType.Biking => new[] { Surface.Asphalt, Surface.Concrete, Surface.Pavers },
            _ => new[] { Surface.Asphalt, Surface.Concrete, Surface.Setts, Surface.Pavers, Surface.Gravel, Surface.Dirt },
        };

        /// <summary>The widest the editor makes a strip of the type, metres.</summary>
        public static float MaxWidth(LaneType type) => type.DefaultWidth() * MaxWidthFactor;

        /// <summary>
        /// One width step narrower or wider, on the step grid, kept between the
        /// type's minimum and <see cref="MaxWidth"/>.
        /// </summary>
        public static float StepWidth(LaneType type, float width, bool wider)
        {
            float steps = width / WidthStep;
            float snapped = (wider ? (float)System.Math.Floor(steps + 1e-3f) + 1f : (float)System.Math.Ceiling(steps - 1e-3f) - 1f) * WidthStep;
            return System.Math.Clamp(snapped, type.MinWidth(), MaxWidth(type));
        }

        /// <summary>The colour family of a strip.</summary>
        public static LaneLook Look(LaneType type) => type switch
        {
            LaneType.Driving or LaneType.SharedLeftTurn => LaneLook.Carriageway,
            LaneType.Bus => LaneLook.Bus,
            LaneType.Biking => LaneLook.Cycle,
            LaneType.Sidewalk or LaneType.Shoulder => LaneLook.Walk,
            LaneType.Parking => LaneLook.Parking,
            LaneType.Median or LaneType.Planting => LaneLook.Green,
            LaneType.Buffer => LaneLook.Divider,
            LaneType.LightRail or LaneType.Rail => LaneLook.Track,
            _ => LaneLook.Works,
        };

        /// <summary>Pictogram of a strip type.</summary>
        public static string Icon(LaneType type) => type switch
        {
            LaneType.Driving => "car",
            LaneType.Parking => "square-parking",
            LaneType.Sidewalk => "footprints",
            LaneType.Shoulder => "square-dashed",
            LaneType.Biking => "bike",
            LaneType.Bus => "bus-front",
            LaneType.SharedLeftTurn => "arrow-left-right",
            LaneType.Construction => "construction",
            LaneType.Buffer => "fence",
            LaneType.Median => "rectangle-vertical",
            LaneType.LightRail => "tram-front",
            LaneType.Planting => "trees",
            LaneType.Rail => "train-front",
            _ => "circle",
        };

        /// <summary>English name of a strip type (translated by the UI).</summary>
        public static string Name(LaneType type) => type switch
        {
            LaneType.Driving => Translations.Mark("General traffic lane"),
            LaneType.Parking => Translations.Mark("Parking lane"),
            LaneType.Sidewalk => Translations.Mark("Pavement"),
            LaneType.Shoulder => Translations.Mark("Shoulder"),
            LaneType.Biking => Translations.Mark("Cycle lane"),
            LaneType.Bus => Translations.Mark("Bus lane"),
            LaneType.SharedLeftTurn => Translations.Mark("Shared turning lane"),
            LaneType.Construction => Translations.Mark("Roadworks"),
            LaneType.Buffer => Translations.Mark("Kerb or buffer"),
            LaneType.Median => Translations.Mark("Median"),
            LaneType.LightRail => Translations.Mark("Tram track"),
            LaneType.Planting => Translations.Mark("Trees and verge"),
            LaneType.Rail => Translations.Mark("Railway track"),
            _ => type.ToString(),
        };

        /// <summary>Pictogram of a direction: an arrow along the road as the strip is drawn (Start at the bottom).</summary>
        public static string DirectionIcon(LaneDirection direction) => direction switch
        {
            LaneDirection.Forward => "os-lane-forward",
            LaneDirection.Backward => "os-lane-backward",
            _ => "os-lane-both",
        };

        /// <summary>English name of a direction (translated by the UI).</summary>
        public static string DirectionName(LaneDirection direction) => direction switch
        {
            LaneDirection.Forward => Translations.Mark("Runs the way the road was drawn"),
            LaneDirection.Backward => Translations.Mark("Runs against the way the road was drawn"),
            _ => Translations.Mark("Both ways"),
        };

        /// <summary>Pictogram of one turn marking.</summary>
        public static string TurnIcon(TurnMask turn) => turn switch
        {
            TurnMask.Straight => "os-turn-straight",
            TurnMask.Left => "os-turn-left",
            TurnMask.Right => "os-turn-right",
            TurnMask.SlightLeft => "os-turn-slight-left",
            TurnMask.SlightRight => "os-turn-slight-right",
            TurnMask.UTurn => "os-turn-u",
            _ => "circle-off",
        };

        /// <summary>English name of one turn marking (translated by the UI).</summary>
        public static string TurnName(TurnMask turn) => turn switch
        {
            TurnMask.Straight => Translations.Mark("Straight on"),
            TurnMask.Left => Translations.Mark("Turn left"),
            TurnMask.Right => Translations.Mark("Turn right"),
            TurnMask.SlightLeft => Translations.Mark("Bear left"),
            TurnMask.SlightRight => Translations.Mark("Bear right"),
            TurnMask.UTurn => Translations.Mark("U-turn"),
            _ => Translations.Mark("No markings: every movement the junction offers"),
        };

        /// <summary>Pictogram of a surface.</summary>
        public static string SurfaceIcon(Surface surface) => surface switch
        {
            Surface.Asphalt => "rectangle-horizontal",
            Surface.Concrete => "blocks",
            Surface.Setts => "grid-3x3",
            Surface.Calcada => "layout-grid",
            Surface.Gravel => "circle-dashed",
            Surface.Dirt => "mountain",
            Surface.Pavers => "brick-wall",
            Surface.Grass => "sprout",
            Surface.Ballast => "circle-dot",
            _ => "circle",
        };

        /// <summary>English name of a surface (translated by the UI).</summary>
        public static string SurfaceName(Surface surface) => surface switch
        {
            Surface.Asphalt => Translations.Mark("Asphalt"),
            Surface.Concrete => Translations.Mark("Concrete"),
            Surface.Setts => Translations.Mark("Setts (cobbles)"),
            Surface.Calcada => Translations.Mark("Portuguese pavement"),
            Surface.Gravel => Translations.Mark("Gravel"),
            Surface.Dirt => Translations.Mark("Dirt"),
            Surface.Pavers => Translations.Mark("Block pavers"),
            Surface.Grass => Translations.Mark("Grass"),
            Surface.Ballast => Translations.Mark("Ballast"),
            _ => surface.ToString(),
        };
    }
}
