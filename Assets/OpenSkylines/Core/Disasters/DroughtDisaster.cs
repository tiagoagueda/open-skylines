using System;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// The drought as a disaster kind (issue #351, through the disasters'
    /// scheduler #342): when it strikes, a dry spell of months sets in over
    /// the whole map (<see cref="Drought.StartSpell"/>); it strikes for the
    /// spell's length and its aftermath lasts while the rivers, aquifers and
    /// reservoirs come back. Nobody sees a drought coming, so there is no
    /// warning phase: the drought monitor (<see cref="Drought.Level"/>) is
    /// the warning, and it posts its own notices as the rain falls short.
    /// Ended early (the console, a scenario), the spell breaks up over
    /// <see cref="Sky.ClimateSettings.DryRampDays"/>.
    /// </summary>
    public sealed class DroughtDisaster : DisasterKind
    {
        /// <summary>The aftermath: soils, rivers and aquifers take a season to come back.</summary>
        public const int AftermathDays = 90;

        public override string Id => DisasterIds.Drought;

        public override string Name => Translations.Mark("Drought");

        public override DisasterHazard Hazards => DisasterHazard.Dryness;

        public override double YearlyRate => Drought.SpellsPerYear;

        /// <summary>More often in drier climates (<see cref="Drought.SpellsPerYearFor"/> of the map's yearly rain).</summary>
        public override double RateAt(DisasterSite site) =>
            !GodModeOnly && AllowedAt(site) ? Drought.SpellsPerYearFor(DroughtSession.AnnualRainMm) : 0d;

        /// <summary>Mild ones are common, the worst (a year and a half at a fifth of the rain) rare.</summary>
        public override double DrawSeverity(ref DisasterRandom random) => Math.Pow(random.NextDouble(), 1.5);

        /// <summary>The whole map: its centre, reaching every corner.</summary>
        public override bool TryPlace(DisasterSite site, double severity, ref DisasterRandom random, out DisasterPlace place)
        {
            if (site == null || site.MaxX <= site.MinX || site.MaxZ <= site.MinZ)
            {
                place = new DisasterPlace(0f, 0f, RadiusM(severity));
                return true;
            }

            float w = site.MaxX - site.MinX, l = site.MaxZ - site.MinZ;
            place = new DisasterPlace((site.MinX + site.MaxX) * 0.5f, (site.MinZ + site.MaxZ) * 0.5f, 0.5f * (float)Math.Sqrt(w * w + l * l));
            return true;
        }

        public override float RadiusM(double severity) => 100_000f;

        public override long LeadTimeMs(double severity) => 0;

        public override long ImpactMs(double severity) => Drought.SpellDaysFor(severity) * DisasterTime.Day;

        public override long AftermathMs(double severity) => AftermathDays * DisasterTime.Day;

        /// <summary>The same everywhere: the strength of the drought declared now, while it strikes and after.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs) =>
            d != null && (d.Phase == DisasterPhase.Impact || d.Phase == DisasterPhase.Aftermath) ? DroughtSession.Current.Strength : 0f;

        public override bool PostsOwnNotices => true;

        public override void OnImpact(Disaster d, DisasterContext ctx)
        {
            long day = GameCalendar.FloorDiv(ctx.NowMs, GameCalendar.MsPerDay);
            DroughtSession.Current.StartSpell(day, Drought.SpellDaysFor(d.Severity), Drought.SpellStrengthFor(d.Severity),
                d.Origin == DisasterOrigin.Natural ? DroughtOrigin.Natural : DroughtOrigin.Triggered);
        }

        /// <summary>Ended before its time: the spell breaks up (at its natural end it has already eased off).</summary>
        public override void OnAftermath(Disaster d, DisasterContext ctx) =>
            DroughtSession.Current.EndSpell(GameCalendar.FloorDiv(ctx.NowMs, GameCalendar.MsPerDay));
    }

    /// <summary>
    /// The game's drought (issue #351): its one <see cref="Drought"/>, which
    /// the weather (<c>SkySession.Settings</c>), the rivers, the groundwater
    /// and the drinking water restrictions read, and which the simulation's
    /// drought system feeds the rain and saves. Main thread.
    /// </summary>
    public static class DroughtSession
    {
        static Drought s_Current;

        /// <summary>The drought monitor and dry spell of the game in progress.</summary>
        public static Drought Current => s_Current ??= new Drought();

        /// <summary>The map's climate's yearly rain, mm, for how often droughts come (set by the drought system from the map's climate).</summary>
        public static double AnnualRainMm { get; set; } = Drought.ReferenceRainMm;

        /// <summary>Puts a drought read from a save in place (null: a fresh one).</summary>
        public static void Set(Drought drought) => s_Current = drought ?? new Drought();

        /// <summary>Back to no drought (a new game, tests).</summary>
        public static void Reset()
        {
            s_Current = null;
            AnnualRainMm = Drought.ReferenceRainMm;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }
}
