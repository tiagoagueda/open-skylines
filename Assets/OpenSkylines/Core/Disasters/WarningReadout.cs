using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// One area of a warning still to be reached (issue #766), drawn on the
    /// map: where it is, how far it reaches, and how long until the hazard gets
    /// there, ms of the warning's clock. One per warning is
    /// <see cref="Labelled"/> (the soonest), with the name and the time left.
    /// </summary>
    public struct WarningCountdown
    {
        public int WarningId;
        public string Kind;
        public float X, Z, RadiusM;
        public long LeftMs;
        public bool Labelled;
    }

    /// <summary>
    /// The warned areas and their countdowns (issue #766), from the warnings
    /// that are out: the area each threatens until the hazard strikes it, and
    /// the places a travelling hazard (a dam's wave) has still to reach.
    /// Nothing for a warning not yet out, over, or already there. Unity-free.
    /// </summary>
    public static class WarningCountdowns
    {
        /// <summary>The smallest area drawn, metres.</summary>
        public const float MinRadiusM = 100f;

        public static void Collect(IReadOnlyList<DisasterWarning> warnings, long calendarMs, long movementMs, List<WarningCountdown> into)
        {
            into.Clear();
            if (warnings == null) return;
            foreach (DisasterWarning w in warnings)
            {
                if (!w.WasIssued || w.Stage == WarningStage.Over) continue;
                long now = w.Clock == WarningClock.Movement ? movementMs : calendarMs;
                int soonest = -1;
                void Add(float x, float z, float radius, long arrivalMs)
                {
                    long left = arrivalMs - now;
                    if (left <= 0) return;
                    if (soonest < 0 || left < into[soonest].LeftMs) soonest = into.Count;
                    into.Add(new WarningCountdown { WarningId = w.Id, Kind = w.Kind, X = x, Z = z, RadiusM = Math.Max(MinRadiusM, radius), LeftMs = left });
                }

                Add(w.X, w.Z, w.RadiusM, w.ImpactMs);
                foreach (WarningPoint p in w.Path) Add(p.X, p.Z, p.RadiusM, w.ImpactMs + p.AfterMs);
                if (soonest < 0) continue;
                WarningCountdown first = into[soonest];
                first.Labelled = true;
                into[soonest] = first;
            }
        }

        /// <summary>The label on the map: the hazard and the time left ("Storm: 5 hours left").</summary>
        public static string Text(in WarningCountdown c) =>
            Translations.T("{0}: {1} left", WarningReadout.KindName(c.Kind), WarningReadout.Duration(c.LeftMs / 1000d));
    }

    /// <summary>
    /// What the warnings say (issue #357): lead times in words, a warning
    /// facility's lines for the service building inspector, and the notices'
    /// texts. Translated; Unity-free so it can be tested.
    /// </summary>
    public static class WarningReadout
    {
        /// <summary>A lead time in words, rounded to its largest unit ("10 seconds", "20 minutes", "6 hours", "3 days").</summary>
        public static string Duration(double seconds)
        {
            if (seconds < 0 || double.IsNaN(seconds)) seconds = 0;
            if (seconds < 90) return Translations.T("{0} seconds", (int)Math.Round(seconds));
            if (seconds < 90 * 60) return Translations.T("{0} minutes", (int)Math.Round(seconds / 60));
            if (seconds < 36 * 3600) return Translations.T("{0} hours", (int)Math.Round(seconds / 3600));
            return Translations.T("{0} days", (int)Math.Round(seconds / 86400));
        }

        /// <summary>The kind's name, translated.</summary>
        public static string KindName(string kind) => Translations.T(WarningRules.KindName(kind));

        /// <summary>What a warning facility does, a line each: what it detects and the lead it gives, its sirens, a centre's alerts.</summary>
        public static List<string> FacilityLines(WarningSpec spec)
        {
            var lines = new List<string>();
            if (spec == null) return lines;
            foreach (string kind in HazardKinds.All)
            {
                if (!spec.SensesKind(kind) || !WarningRules.Applies(kind)) continue;
                int sensed = WarningRules.SensedLeadSeconds(kind), notice = WarningRules.NoticeLeadSeconds(kind);
                lines.Add(notice > 0
                    ? Translations.T("{0} within {1}: warned {2} ahead instead of {3}", KindName(kind), DisplayUnits.Length(spec.SenseMetres), Duration(sensed), Duration(notice))
                    : Translations.T("{0} within {1}: warned {2} ahead instead of not at all", KindName(kind), DisplayUnits.Length(spec.SenseMetres), Duration(sensed)));
            }

            if (spec.SirenMetres > 0) lines.Add(Translations.T("Sirens heard within {0}: everyone there is warned", DisplayUnits.Length(spec.SirenMetres)));
            if (spec.Centre)
                lines.Add(Translations.T("Alerts on radio, television and phones reach {0}% of those beyond the sirens, instead of {1}%",
                    WarningRules.CentreBroadcastBp / 100, WarningRules.BroadcastBp / 100));
            return lines;
        }

        /// <summary>The notice's title when a warning goes out ("Flood warning").</summary>
        public static string IssuedTitle(DisasterWarning w) => Translations.T("{0} warning", KindName(w.Kind));

        /// <summary>The notice's text when a warning goes out: the lead, who detected it, the sirens and the alerts.</summary>
        public static string IssuedBody(DisasterWarning w)
        {
            string text = w.SensorId > 0
                ? Translations.T("The city's warning systems detected it: it is expected in {0}.", Duration(w.LeadSeconds))
                : w.SensorId < 0
                    ? Translations.T("The alarm was raised at the source: it is expected in {0}.", Duration(w.LeadSeconds))
                    : Translations.T("The national services gave notice: it is expected in {0}.", Duration(w.LeadSeconds));
            text += " " + (w.Sirens.Count > 0
                ? Translations.T("{0} sirens sounded; alerts reach {1}% of the rest.", w.Sirens.Count, w.BroadcastBp / 100)
                : Translations.T("No sirens are heard there; alerts reach {0}% of the people.", w.BroadcastBp / 100));
            return text;
        }

        /// <summary>The notice's text when a hazard struck with no warning, with what would have warned of it.</summary>
        public static string UnwarnedBody(DisasterWarning w)
        {
            int sensed = WarningRules.SensedLeadSeconds(w.Kind);
            return sensed > 0
                ? Translations.T("{0} struck without warning. A warning facility that detects it would have given {1}.", KindName(w.Kind), Duration(sensed))
                : Translations.T("{0} struck without warning: nothing can foresee it.", KindName(w.Kind));
        }
    }
}
