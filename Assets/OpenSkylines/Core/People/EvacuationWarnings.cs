using System.Collections.Generic;
using OpenSkylines.Core.Disasters;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// Evacuations ordered by the city's warnings (issues #357 and #358):
    /// when a warning of a hazard people should leave goes out, its area
    /// (and the places a travelling hazard reaches, a dam break's valley, a
    /// tsunami's coast) is evacuated; those its sirens or alerts reach hear
    /// the order. All clear lifts it. Hazards people shelter from where they
    /// are (an earthquake, a storm, a tornado) and slow ones (an epidemic, a
    /// drought) order none. Pure.
    /// </summary>
    public static class EvacuationWarnings
    {
        /// <summary>Whether a warning of this hazard kind orders an evacuation.</summary>
        public static bool Evacuates(string kind) =>
            kind != null && (kind == HazardKinds.Flood || kind.StartsWith(HazardKinds.Flood + ".", System.StringComparison.Ordinal)) // river and coastal floods
            || kind == HazardKinds.DamBreak || kind == HazardKinds.Tsunami
            || kind == HazardKinds.Wildfire || kind == HazardKinds.Volcano || kind == HazardKinds.Landslide
            || kind == HazardKinds.Meteor || kind == HazardKinds.SeaCreature;

        /// <summary>The zone a warning orders: its area and path, who its alerts reach, where its sirens sounded.</summary>
        public static EvacuationZone ZoneFor(DisasterWarning w)
        {
            var zone = new EvacuationZone
            {
                Reason = WarningRules.KindName(w.Kind),
                Source = EvacuationSource.Warning,
                SourceId = w.Id,
                ReachBp = w.BroadcastBp,
            };
            zone.Circles.Add(new EvacuationCircle(w.X, w.Z, w.RadiusM));
            foreach (WarningPoint p in w.Path) zone.Circles.Add(new EvacuationCircle(p.X, p.Z, p.RadiusM));
            foreach (WarningSiren s in w.Sirens) zone.Sirens.Add(new EvacuationCircle(s.X, s.Z, s.Metres));
            return zone;
        }

        /// <summary>
        /// Follows the warnings: orders a zone for each warning out (issued, or
        /// struck and still out) of a kind that evacuates and not followed yet,
        /// and lifts the zones of warnings that are over or gone. Returns how
        /// many zones it ordered or lifted.
        /// </summary>
        public static int Follow(EvacuationLedger ledger, IReadOnlyList<DisasterWarning> active, long nowMs)
        {
            if (ledger == null) return 0;
            if ((active == null || active.Count == 0) && !ledger.Busy) return 0;   // nothing to follow (each step: no garbage)
            int changes = 0;
            var outNow = new HashSet<int>();
            if (active != null)
            {
                foreach (DisasterWarning w in active)
                {
                    if (w == null || !w.WasIssued || w.Clock != WarningClock.Calendar) continue;
                    if (w.Stage != WarningStage.Issued && w.Stage != WarningStage.Struck) continue;
                    if (!Evacuates(w.Kind)) continue;
                    outNow.Add(w.Id);
                    if (ledger.FindFrom(EvacuationSource.Warning, w.Id) != null) continue;   // followed already (or lifted by hand)
                    if (ledger.FindFrom(EvacuationSource.Order, w.Id) != null) continue;     // the player's order of its zone stands, lifted or not (#615)
                    if (ledger.Order(ZoneFor(w), nowMs) > 0) changes++;
                }
            }

            var lift = new List<int>();
            foreach (EvacuationZone z in ledger.Zones)
            {
                // Only the warnings' own zones (positive ids): a river's plain or a dam's valley (negative ids) is lifted by whoever ordered it.
                if (z.InForce && z.Source == EvacuationSource.Warning && z.SourceId > 0 && !outNow.Contains(z.SourceId)) lift.Add(z.Id);
            }

            foreach (int id in lift)
            {
                if (ledger.Lift(id, nowMs)) changes++;
            }

            return changes;
        }
    }
}
