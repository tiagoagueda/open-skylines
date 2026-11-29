using System.Collections.Generic;
using OpenSkylines.Core.Disasters;

namespace OpenSkylines.Core.People
{
    /// <summary>What a notice offers to do about evacuating (<see cref="EvacuationNotices.For"/>).</summary>
    public enum NoticeEvacuationKind : byte
    {
        /// <summary>The notice is about no area to evacuate.</summary>
        None,

        /// <summary>Order the warning's zone.</summary>
        Evacuate,

        /// <summary>Lift the order in force there.</summary>
        Lift,
    }

    /// <summary>The evacuation action of one notice.</summary>
    public struct NoticeEvacuation
    {
        public NoticeEvacuationKind Kind;

        /// <summary>The warning the notice is about, or null (an order with no warning out any more).</summary>
        public DisasterWarning Warning;

        /// <summary>The order in force there, to lift; null otherwise.</summary>
        public EvacuationZone Zone;
    }

    /// <summary>
    /// The "Evacuate" action of a warning's notice (issue #615). A notice
    /// keeps only where it happened, so it is about the warning out that
    /// starts there (every disaster posts its notices at its own place),
    /// when that is of a kind people leave for
    /// (<see cref="EvacuationWarnings.Evacuates"/>). Pure.
    /// </summary>
    public static class EvacuationNotices
    {
        /// <summary>How near a notice lies to a warning's origin (or an order's centre) to be about it, metres.</summary>
        public const float SamePlaceM = 50f;

        /// <summary>The nearest warning not over, of a kind that evacuates, starting at (x, z); of two as near, the newer. Null when there is none.</summary>
        public static DisasterWarning WarningAt(IReadOnlyList<DisasterWarning> warnings, float x, float z)
        {
            DisasterWarning best = null;
            double bestSq = (double)SamePlaceM * SamePlaceM;
            if (warnings == null) return null;
            foreach (DisasterWarning w in warnings)
            {
                if (w == null || w.Stage == WarningStage.Over || !EvacuationWarnings.Evacuates(w.Kind)) continue;
                double sq = DistanceSq(w.X, w.Z, x, z);
                if (!(sq <= bestSq) || (best != null && sq == bestSq && w.Id < best.Id)) continue; // a notice with no place (NaN) is about none
                best = w;
                bestSq = sq;
            }

            return best;
        }

        /// <summary>The order in force over a warning's zone, the city's own or the player's, or null.</summary>
        public static EvacuationZone OrderFor(EvacuationLedger ledger, int warningId)
        {
            if (ledger == null || warningId <= 0) return null;
            foreach (EvacuationZone z in ledger.Zones)
            {
                if (z.InForce && z.SourceId == warningId && (z.Source == EvacuationSource.Warning || z.Source == EvacuationSource.Order)) return z;
            }

            return null;
        }

        /// <summary>
        /// The player's order of a warning's zone: its area and path, heard by
        /// everyone (the mayor's order goes out by every means), until lifted.
        /// </summary>
        public static EvacuationZone PlayerZone(DisasterWarning warning)
        {
            EvacuationZone zone = EvacuationWarnings.ZoneFor(warning);
            zone.Source = EvacuationSource.Order;
            zone.ReachBp = 10_000;
            zone.Sirens.Clear();
            return zone;
        }

        /// <summary>The order in force centred (or first drawn) at (x, z), or null: what an evacuation's own notice is about.</summary>
        public static EvacuationZone OrderAt(EvacuationLedger ledger, float x, float z)
        {
            if (ledger == null) return null;
            const double reach = (double)SamePlaceM * SamePlaceM;
            foreach (EvacuationZone zone in ledger.Zones)
            {
                if (!zone.InForce || zone.Circles.Count == 0) continue;
                (float cx, float cz) = zone.Centre;
                if (DistanceSq(cx, cz, x, z) <= reach || DistanceSq(zone.Circles[0].X, zone.Circles[0].Z, x, z) <= reach) return zone;
            }

            return null;
        }

        /// <summary>What the notice at (x, z) offers: lift the order there, else order the zone of the warning there.</summary>
        public static NoticeEvacuation For(IReadOnlyList<DisasterWarning> warnings, EvacuationLedger ledger, float x, float z)
        {
            var action = new NoticeEvacuation();
            if (ledger == null) return action;
            action.Warning = WarningAt(warnings, x, z);
            action.Zone = (action.Warning != null ? OrderFor(ledger, action.Warning.Id) : null) ?? OrderAt(ledger, x, z);
            if (action.Zone != null) action.Kind = NoticeEvacuationKind.Lift;
            else if (action.Warning != null) action.Kind = NoticeEvacuationKind.Evacuate;
            return action;
        }

        static double DistanceSq(float ax, float az, float bx, float bz)
        {
            double dx = ax - (double)bx, dz = az - (double)bz;
            return dx * dx + dz * dz;
        }
    }
}
