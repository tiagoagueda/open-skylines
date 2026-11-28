using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// The epidemic disaster (issue #353, docs/design/SERVICES.md "Epidemics"):
    /// a new disease reported abroad that reaches the city after the warning
    /// phase and spreads through the disease model (#290) until it dies out.
    /// It does no physical damage (<see cref="IntensityAt"/> is 0 everywhere):
    /// its toll is the dead, reported to the scheduler as they die. The
    /// disease itself lives in the world's <see cref="Epidemics"/>
    /// (<see cref="EpidemicLog"/>), which <see cref="Diseases"/> points to.
    /// <list type="bullet">
    /// <item>Scheduled: 70 % influenza, 30 % cholera (<see cref="EpidemicRules.InfluenzaPercent"/>),
    /// severity 1 to 3 from the drawn 0 to 1; the national health authority's
    /// report warns the city at once (<see cref="DisasterScheduler.Warn"/>).</item>
    /// <item>Warning: 14 days (<see cref="EpidemicRules.DisasterWarningDays"/>) while it comes.</item>
    /// <item>Impact: from the first cases until it has died out (at most
    /// <see cref="EpidemicRules.MaxDays"/>); then the disaster ends.</item>
    /// </list>
    /// </summary>
    public sealed class EpidemicDisaster : DisasterKind
    {
        /// <summary>The world's diseases, set by the disease system while a game runs; null without one (the disaster then ends at once).</summary>
        public static Epidemics Diseases { get; set; }

        public override string Id => DisasterIds.Epidemic;

        public override string Name => Translations.Mark("Epidemic");

        public override DisasterHazard Hazards => DisasterHazard.Disease;

        /// <summary>A pandemic or a cholera outbreak bad enough to reach a European city: about three a century.</summary>
        public override double YearlyRate => 1d / 30;

        public override IReadOnlyList<string> Needs => new[] { DisasterFeatures.People };

        public override long LeadTimeMs(double severity) => EpidemicRules.DisasterWarningDays * DisasterTime.Day;

        public override long ImpactMs(double severity) => (long)EpidemicRules.MaxDays * DisasterTime.Day;

        public override long AftermathMs(double severity) => 0;

        /// <summary>The whole town.</summary>
        public override float RadiusM(double severity) => 10_000f;

        /// <summary>No physical footprint: nothing to damage, evacuate or dig out.</summary>
        public override float IntensityAt(Disaster d, float x, float z, long nowMs) => 0f;

        /// <summary>The disease system tells of the report, the first cases and the end.</summary>
        public override bool PostsOwnNotices => true;

        /// <summary>The epidemic a disaster brought, or null.</summary>
        public static Epidemic EpidemicOf(Disaster d) =>
            d?.Data is int number && Diseases != null ? Diseases.Outbreaks.Find(number) : null;

        static int Today(long nowMs) => (int)GameCalendar.DayNumber(nowMs);

        public override void OnScheduled(Disaster d, DisasterContext ctx)
        {
            Epidemics diseases = Diseases;
            if (diseases == null)
            {
                d.Data = 0;
                return;
            }

            DisasterRandom random = ctx.Random(d, 0x353);
            EpidemicType type = random.NextInt(100) < EpidemicRules.InfluenzaPercent ? EpidemicType.Influenza : EpidemicType.Cholera;
            long lead = d.ImpactMs - ctx.NowMs;
            int warningDays = (int)System.Math.Max(0, (lead + DisasterTime.Day - 1) / DisasterTime.Day);
            Epidemic e = diseases.Outbreaks.Start(diseases, type, EpidemicRules.SeverityOf(d.Severity), Today(ctx.NowMs),
                ctx.Scheduler?.Seed ?? 0, warningDays, d.Id);
            d.Data = e.Number;
            if (lead > 0) ctx.Scheduler?.Warn(d, ctx.NowMs);
        }

        public override void OnStep(Disaster d, DisasterContext ctx)
        {
            Epidemic e = EpidemicOf(d);
            if (e != null) ReportDeaths(d, e, ctx);
            if (e == null || e.Phase == EpidemicPhase.Over) ctx.Scheduler?.End(d.Id, ctx.NowMs);
        }

        public override void OnOver(Disaster d, DisasterContext ctx)
        {
            Epidemic e = EpidemicOf(d);
            if (e == null) return;

            // Ended by hand before it died out: it stops now.
            if (e.Phase != EpidemicPhase.Over) Diseases.Outbreaks.Stop(Diseases, e.Number, Today(ctx.NowMs));
            ReportDeaths(d, e, ctx);
        }

        static void ReportDeaths(Disaster d, Epidemic e, DisasterContext ctx)
        {
            int more = e.Totals.Deaths - d.Toll.Deaths;
            if (more > 0) ctx.Scheduler?.Report(d, new DisasterToll { Deaths = more }, ctx.NowMs);
        }

        public override void WriteData(Disaster d, BinaryWriter w) => w.Write(d.Data is int n ? n : 0);

        public override void ReadData(Disaster d, BinaryReader r, int length) => d.Data = length >= 4 ? r.ReadInt32() : 0;
    }
}
