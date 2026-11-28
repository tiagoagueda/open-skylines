using System.Collections.Generic;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Depots per system (issue #433): main-line trains, metro trains, light
    /// rail, rack railways, maglevs and vacuum-tube pods differ in gauge,
    /// loading gauge, power and maintenance gear, so each system has depots of
    /// its own. A rail depot type names the kinds of line its yards serve
    /// (<see cref="TransportFacilityType.Yards"/>) and, optionally, the trains
    /// each holds (<see cref="TransportFacilityType.YardBays"/>). A combined
    /// site lists several segregated yards (a metro yard beside a light-rail
    /// yard, or beside a tram yard on street track, its trams in <see cref="TransportFacilityType.TramBays"/>); each counts as a depot of its own system and a line uses only
    /// its own system's yard. A depot type without yards (a modded one from
    /// before) runs every train, as rail depots did. Pure, so tested in .NET.
    /// </summary>
    public static class DepotYards
    {
        /// <summary>The place in the depot's yards of the yard for a kind of line, or -1 when it has none (or no yards).</summary>
        public static int IndexOf(TransportFacilityType depot, TransitMode mode)
        {
            if (depot?.Yards == null)
            {
                return -1;
            }

            for (int i = 0; i < depot.Yards.Length; i++)
            {
                if (LineKinds.TryParse(depot.Yards[i], out TransitMode yard) && yard == mode)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// The vehicles of a kind of line the depot can hold: its yard's bays
        /// (all its bays when the yards share them, or it has no yards), 0 when
        /// it has no yard for that kind.
        /// </summary>
        public static int BaysFor(TransportFacilityType depot, TransitMode mode)
        {
            if (depot == null)
            {
                return 0;
            }

            if (depot.Yards == null)
            {
                return depot.LineBays;
            }

            int i = IndexOf(depot, mode);
            if (i < 0)
            {
                return 0;
            }

            return depot.YardBays != null && i < depot.YardBays.Length ? depot.YardBays[i] : depot.LineBays;
        }

        /// <summary>The kinds of line a depot runs, in the line tool's order (its yards' for a depot with yards).</summary>
        public static List<TransitMode> KindsOf(TransportFacilityType depot)
        {
            var kinds = new List<TransitMode>();
            if (depot == null || !depot.IsDepot) return kinds;
            foreach (TransitMode m in LineKinds.All)
            {
                if (LineKinds.RunsFrom(m, depot)) kinds.Add(m);
            }

            return kinds;
        }

        /// <summary>The depot types (of <paramref name="types"/>, in their order) a line of this kind can run from: what the line tool suggests when the depot under the cursor cannot.</summary>
        public static List<TransportFacilityType> DepotsFor(TransitMode mode, IEnumerable<TransportFacilityType> types)
        {
            var depots = new List<TransportFacilityType>();
            if (types == null) return depots;
            foreach (TransportFacilityType t in types)
            {
                if (t != null && t.IsDepot && LineKinds.RunsFrom(mode, t)) depots.Add(t);
            }

            return depots;
        }

        /// <summary>Height of a depot's noise over its ground (wheels on the yard's tight curves, the wash, roof fans), metres.</summary>
        public const float NoiseHeightM = 2f;

        /// <summary>
        /// A surface depot as a source of noise (issue #433): a line along its
        /// length (the model's X, across its front) carrying its type's sound
        /// power, spread over the line.
        /// </summary>
        public static Traffic.NoiseLine NoiseOf(TransportFacilityType type, float x, float groundY, float z, float yaw)
        {
            float half = System.Math.Max(5f, type.Width * 0.5f);
            float ax = (float)System.Math.Cos(yaw) * half, az = -(float)System.Math.Sin(yaw) * half;
            float y = groundY + NoiseHeightM;
            return new Traffic.NoiseLine(x - ax, y, z - az, x + ax, y, z + az, type.NoiseDb - 10f * (float)System.Math.Log10(2f * half));
        }

        /// <summary>
        /// Whether a line of this kind runs from a depot that has yards but none
        /// for it: one made before depots were per system (a metro line from
        /// the train depot), which keeps running and is pointed out after a load.
        /// </summary>
        public static bool SharesDepot(TransitMode mode, TransportFacilityType depot) =>
            depot?.Yards != null && TrainRoutes.KindOf(mode) != null && IndexOf(depot, mode) < 0;

        /// <summary>The kind of track of the depot's first yard (its main system), or null for a depot without yards or of no rail kind.</summary>
        public static RailKind? MainSystem(TransportFacilityType depot)
        {
            if (depot?.Yards == null)
            {
                return null;
            }

            foreach (string word in depot.Yards)
            {
                if (LineKinds.TryParse(word, out TransitMode mode) && TrainRoutes.KindOf(mode) is RailKind kind)
                {
                    return kind;
                }
            }

            return null;
        }

        /// <summary>
        /// Problems with a type's yards, for the content check: yards only on
        /// a rail depot, each a train kind of line named once, and the bays
        /// (when given) one per yard, adding up to at most the depot's trains.
        /// </summary>
        public static void Check(TransportFacilityType t, List<string> problems)
        {
            if (t.Yards == null)
            {
                if (t.YardBays != null) problems.Add("'yard_bays' needs 'yards'");
                return;
            }

            if (t.Kind != TransportFacilityKind.RailDepot)
            {
                problems.Add("only a rail depot has 'yards'");
                return;
            }

            if (t.Yards.Length == 0)
            {
                problems.Add("'yards' must name at least one kind of line");
            }

            var seen = new HashSet<TransitMode>();
            foreach (string word in t.Yards)
            {
                if (!LineKinds.TryParse(word, out TransitMode mode) || (TrainRoutes.KindOf(mode) == null && mode != TransitMode.Tram))
                {
                    problems.Add($"'yards' must name kinds of train or tram line (metro, light_rail, tram, commuter, intercity, high_speed, rack, maglev, vacuum_tube), not \"{word}\"");
                }
                else if (!seen.Add(mode))
                {
                    problems.Add($"'yards' names \"{word}\" twice");
                }
            }

            if (t.YardBays != null)
            {
                if (t.YardBays.Length != t.Yards.Length)
                {
                    problems.Add("'yard_bays' must give one number for each yard");
                }

                long sum = 0;
                foreach (int b in t.YardBays) sum += b;
                if (sum > t.LineBays)
                {
                    problems.Add("'yard_bays' must add up to at most the depot's bays ('train_bays' and 'tram_bays')");
                }
            }
        }
    }
}
