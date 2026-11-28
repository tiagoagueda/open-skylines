using System;
using System.Collections.Generic;
using System.Globalization;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>How far the city restricts the use of drinking water when its reservoirs run low (issue #397); kept in saves, so values never change.</summary>
    public enum RationingStage : byte
    {
        /// <summary>No restrictions.</summary>
        None = 0,

        /// <summary>No garden watering, car washing or filling of pools.</summary>
        Restrictions = 1,

        /// <summary>Also lower pressure at night and appeals to save: well before the taps run dry.</summary>
        Severe = 2,
    }

    /// <summary>The city's drought policy for drinking water (issue #397); kept in saves, so values never change.</summary>
    public enum RationingPolicy : byte
    {
        /// <summary>The stage follows the reservoirs: restrictions when their water would last under half a year, severe under two months; and a declared drought (issue #351): restrictions in a severe one, severe in an extreme one.</summary>
        Automatic = 1,

        /// <summary>Never restricts: the taps run dry when the reservoirs do.</summary>
        Off = 2,

        /// <summary>Restrictions in force whatever the reservoirs hold.</summary>
        Restrictions = 3,

        /// <summary>Severe restrictions in force whatever the reservoirs hold.</summary>
        Severe = 4,
    }

    /// <summary>
    /// Drinking water from a dam's reservoir (issue #397): an intake tower
    /// (<c>water.reservoir_intake</c>, or a lake intake standing on a dam's
    /// reservoir) draws raw water through the dam's water account
    /// (<see cref="Dam.SetDraw"/>, <see cref="DamPurpose.Drinking"/>), which
    /// shares short water in the dam's order of purposes. The tower has
    /// offtakes every <see cref="OfftakeSpacingM"/> metres from its lowest
    /// (the chosen intake level, or the dead storage's); it draws from the
    /// highest one well under the surface and stops when the water falls
    /// below the lowest. A reservoir is found by ground it covers when
    /// full, so a tower out in the water keeps drawing as the level falls. What it may give in a solve is what the network
    /// asks, up to its capacity and what stands above its lowest offtake.
    /// Also: the supply a reservoir can keep up through a dry year, and the
    /// city's rationing stage from how long its reservoirs would last. Pure;
    /// the game's side is <c>ReservoirWaterSession</c>.
    /// </summary>
    public static class ReservoirIntakes
    {
        /// <summary>How far from a facility's edge the reservoir (or the dam's wall) it draws on may be, metres.</summary>
        public const float SiteReachM = 150f;

        /// <summary>Spacing of the tower's offtakes above the lowest, metres.</summary>
        public const float OfftakeSpacingM = 5f;

        /// <summary>The offtake in use is at least this far under the surface (warm surface water, algae and floating debris are kept out), metres.</summary>
        public const float OfftakeCoverM = 2f;

        /// <summary>The draw keys of drinking water intakes start with this.</summary>
        public const string KeyPrefix = "water@";

        /// <summary>A dry year's dry season, days: the stored water must carry the town through it.</summary>
        public const double DryDays = 183d;

        /// <summary>Evaporation assumed through the dry season, mm a day.</summary>
        public const double DryEvaporationMmPerDay = 5d;

        /// <summary>Automatic rationing: restrictions when the reservoirs' water would last fewer days than this, severe under <see cref="SevereDays"/>.</summary>
        public const double RestrictionDays = 180d;

        public const double SevereDays = 60d;

        /// <summary>A stage is lifted only once the water would last this many times its threshold (so it does not flicker).</summary>
        public const double LiftFactor = 1.5d;

        /// <summary>Whether a facility type draws on a dam's reservoir when it stands at one.</summary>
        public static bool DrawsOnReservoir(FacilityType type) =>
            type != null && type.Kind == UtilityKind.Water && type.Role == FacilityRole.Producer &&
            (type.Site == SiteRequirement.Reservoir || type.Output == OutputProfile.LakeLevel);

        /// <summary>The draw key of an intake standing at a point: its position, which a save keeps.</summary>
        public static string DrawKey(float x, float z) =>
            KeyPrefix + Math.Round(x).ToString("0", CultureInfo.InvariantCulture) + "," + Math.Round(z).ToString("0", CultureInfo.InvariantCulture);

        /// <summary>
        /// The dam an intake at a point draws on: one whose wall passes within
        /// <paramref name="within"/>, else the one whose reservoir lies nearest
        /// within it (its body in <paramref name="water"/>); null when none.
        /// </summary>
        public static Dam Find(DamWorks works, PlayWater water, float x, float z, float within)
        {
            if (works == null || works.Dams.Count == 0) return null;
            Dam wall = works.At(x, z, within);
            if (wall != null) return wall;
            if (water == null) return null;

            var byBody = new Dictionary<int, Dam>();
            foreach (Dam d in works.Dams)
            {
                if (d.BodyId != 0) byBody[d.BodyId] = d;
            }

            if (byBody.Count == 0) return null;
            int r = (int)Math.Ceiling(within / water.CellSize);
            int ci = (int)Math.Round((x - water.OriginX) / water.CellSize);
            int cj = (int)Math.Round((z - water.OriginZ) / water.CellSize);
            double best = (double)within * within;
            Dam found = null;
            for (int dj = -r; dj <= r; dj++)
            {
                int j = cj + dj;
                if (j < 0 || j >= water.SamplesZ) continue;
                for (int di = -r; di <= r; di++)
                {
                    int i = ci + di;
                    if (i < 0 || i >= water.SamplesX) continue;
                    double dx = i * water.CellSize + water.OriginX - x, dz = j * water.CellSize + water.OriginZ - z;
                    double d2 = dx * dx + dz * dz;
                    if (d2 > best) continue;
                    // Ground the reservoir covers when full counts: a tower stands out in the water when the level is low.
                    float fill = water.FillLevelAt(i, j, out int body);
                    if (body == 0 || !byBody.TryGetValue(body, out Dam d)) continue;
                    WaterBody wb = water.Get(body);
                    if (wb == null || !(fill < wb.FullLevel)) continue;
                    // Ties go to the lower id, so the answer does not depend on the order of the search.
                    if (d2 < best || found == null || d.Id < found.Id)
                    {
                        best = d2;
                        found = d;
                    }
                }
            }

            return found;
        }

        /// <summary>The water an intake cannot reach, m³: below its lowest offtake (<paramref name="intakeLevel"/>, NaN for the dead storage's), never less than the dead storage.</summary>
        public static double FloorVolumeM3(Dam d, LevelVolumeTable table, float intakeLevel) =>
            float.IsNaN(intakeLevel) || table == null ? d.DeadVolumeM3 : Math.Max(d.DeadVolumeM3, table.VolumeAt(intakeLevel));

        /// <summary>The level of the lowest offtake, metres: the chosen one, else the dead storage's level.</summary>
        public static float LowestOfftake(Dam d, LevelVolumeTable table, float intakeLevel)
        {
            if (!float.IsNaN(intakeLevel)) return intakeLevel;
            return table != null ? table.LevelAt(d.DeadVolumeM3) : d.BedLevel;
        }

        /// <summary>The offtake drawn from with the surface at <paramref name="surface"/>: the highest at least <see cref="OfftakeCoverM"/> under it; the lowest when the water is shallower; NaN when the water is below the lowest.</summary>
        public static float ActiveOfftake(float lowest, float surface)
        {
            if (float.IsNaN(lowest) || float.IsNaN(surface) || surface < lowest) return float.NaN;
            float room = surface - OfftakeCoverM - lowest;
            if (room <= 0f) return lowest;
            return lowest + (float)Math.Floor(room / OfftakeSpacingM) * OfftakeSpacingM;
        }

        /// <summary>
        /// What an intake may give in a solve, millilitres a second: its
        /// capacity, as far as the water above its lowest offtake lasts over
        /// <paramref name="solveSeconds"/>; nothing while the dam is being
        /// built or emptied, or when the water has fallen below the intake.
        /// </summary>
        public static long AvailableMlPerS(Dam d, WaterBody body, float intakeLevel, long capacityMlPerS, double solveSeconds)
        {
            if (d == null || body == null || capacityMlPerS <= 0 || !d.Built || d.Stage == DamStage.Emptying) return 0;
            if (!float.IsNaN(intakeLevel) && body.Level < intakeLevel) return 0;
            double above = d.VolumeM3 - FloorVolumeM3(d, body.Table, intakeLevel);
            if (above <= 1e-6) return 0;
            double m3s = above / Math.Max(1d, solveSeconds);
            return (long)Math.Min(capacityMlPerS, Math.Floor(m3s * 1e6d));
        }

        /// <summary>
        /// The drinking water a reservoir can keep up through a dry year, m³/s:
        /// the river's lowest flow less the minimum flow it must pass on, plus
        /// its active storage (full less dead) spread over
        /// <see cref="DryDays"/>, less evaporation from its surface and the
        /// irrigation it also serves. A first estimate for the preview and the
        /// info panel, not a simulation of a dry year.
        /// </summary>
        public static double FirmYieldM3s(double fullVolumeM3, double deadVolumeM3, double fullAreaM2,
            double lowestInflowM3s, double meanInflowM3s, double minimumFlowShare, double irrigationM3s = 0)
        {
            double inflow = Math.Max(0, lowestInflowM3s);
            double minimum = Math.Min(inflow, Math.Max(0, minimumFlowShare) * Math.Max(0, meanInflowM3s));
            double seconds = DryDays * 86_400d;
            double storage = Math.Max(0, fullVolumeM3 - deadVolumeM3) / seconds;
            double evaporation = DryEvaporationMmPerDay / 1000d * Math.Max(0, fullAreaM2) * 0.7d / 86_400d;   // a lower level's smaller surface
            return Math.Max(0, inflow - minimum + storage - evaporation - Math.Max(0, irrigationM3s));
        }

        /// <summary>The firm yield of a built dam (<see cref="FirmYieldM3s(double,double,double,double,double,double,double)"/>) from its reservoir's table and its river.</summary>
        public static double FirmYieldM3s(Dam d, WaterBody body, double lowestInflowM3s, double meanInflowM3s, double minimumFlowShare)
        {
            if (d == null || body == null) return 0;
            double area = body.Table.AreaAt(body.FullLevel);
            return FirmYieldM3s(d.FullVolumeM3, d.DeadVolumeM3, area, lowestInflowM3s, meanInflowM3s, minimumFlowShare, d.DemandOf(DamPurpose.Irrigation));
        }

        /// <summary>
        /// The rationing stage one reservoir calls for under the automatic
        /// policy, from how long its water would last at the last step's use
        /// (<see cref="Dam.DaysOfSupply"/>) and its drought warning; a stage
        /// in force (<paramref name="current"/>) is lifted only once the water
        /// would last <see cref="LiftFactor"/> times its threshold. Only a
        /// working dam with drinking water draws counts.
        /// </summary>
        public static RationingStage StageFor(Dam d, RationingStage current)
        {
            if (d == null || d.Stage != DamStage.Operating || d.DemandOf(DamPurpose.Drinking) <= 0) return RationingStage.None;
            double days = d.DaysOfSupply;
            double severe = current >= RationingStage.Severe ? SevereDays * LiftFactor : SevereDays;
            double restrict = current >= RationingStage.Restrictions ? RestrictionDays * LiftFactor : RestrictionDays;
            if (days < severe) return RationingStage.Severe;
            if (days < restrict || d.Drought) return RationingStage.Restrictions;
            return RationingStage.None;
        }

        /// <summary>The stage in force under a policy, given what the reservoirs call for.</summary>
        public static RationingStage Decide(RationingPolicy policy, RationingStage fromReservoirs) => policy switch
        {
            RationingPolicy.Off => RationingStage.None,
            RationingPolicy.Restrictions => fromReservoirs > RationingStage.Restrictions ? fromReservoirs : RationingStage.Restrictions,
            RationingPolicy.Severe => RationingStage.Severe,
            _ => fromReservoirs,
        };

        /// <summary>
        /// What buildings use under a stage, thousandths of their usual
        /// demand: a garden watering ban saves about a tenth, lower night
        /// pressure and appeals a quarter in all.
        /// </summary>
        public static int DemandPermille(RationingStage stage) => stage switch
        {
            RationingStage.Restrictions => 900,
            RationingStage.Severe => 750,
            _ => 1000,
        };

        public static string StageName(RationingStage stage) => stage switch
        {
            RationingStage.Restrictions => Translations.Mark("restrictions (no garden watering)"),
            RationingStage.Severe => Translations.Mark("severe restrictions (lower pressure at night)"),
            _ => Translations.Mark("none"),
        };

        public static string PolicyName(RationingPolicy policy) => policy switch
        {
            RationingPolicy.Off => Translations.Mark("never"),
            RationingPolicy.Restrictions => Translations.Mark("restrictions always"),
            RationingPolicy.Severe => Translations.Mark("severe restrictions always"),
            _ => Translations.Mark("automatic"),
        };
    }
}
