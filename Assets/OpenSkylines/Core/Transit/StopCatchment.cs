using System.Collections.Generic;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Who lives within a walk of the stops of a line being drawn (issue #724):
    /// what the line tool shows before the line is opened. A home is in a
    /// stop's catchment within the straight-line walking reach of the line's
    /// mode (<see cref="TransitModes.WalkReachMetres"/>, as the journey planner
    /// measures it), and <em>new</em> when no stop of a line already open
    /// reaches it. It only reads.
    /// </summary>
    public sealed class StopCatchment
    {
        /// <summary>A stop of a line already open, with how far people walk to it.</summary>
        public struct Served
        {
            public float X;
            public float Z;
            public float Reach;

            public Served(float x, float z, float reach)
            {
                X = x;
                Z = z;
                Reach = reach;
            }
        }

        /// <summary>The homes in a catchment that no open line's stop reaches.</summary>
        public readonly List<ServiceSite> Newly = new List<ServiceSite>();

        /// <summary>Households within reach of the stops; a home near several counts once.</summary>
        public int Households { get; private set; }

        /// <summary>Residents of <see cref="Households"/>.</summary>
        public long Residents { get; private set; }

        /// <summary>Of <see cref="Households"/>, those no open line reaches yet.</summary>
        public int NewHouseholds { get; private set; }

        /// <summary>Of <see cref="Residents"/>, those no open line reaches yet.</summary>
        public long NewResidents { get; private set; }

        /// <summary>Counts the homes within <paramref name="reach"/> metres of <paramref name="stops"/>.</summary>
        public void Count(IReadOnlyList<(float x, float z)> stops, float reach, IReadOnlyList<Served> served, IReadOnlyList<ServiceSite> sites)
        {
            Newly.Clear();
            Households = NewHouseholds = 0;
            Residents = NewResidents = 0;
            if (stops == null || stops.Count == 0 || sites == null || !(reach > 0f)) return;
            foreach (ServiceSite site in sites)
            {
                bool near = false;
                for (int i = 0; i < stops.Count && !near; i++) near = Within(stops[i].x - site.X, stops[i].z - site.Z, reach);
                if (!near) continue;
                Households += site.Households;
                Residents += site.Residents;

                bool already = false;
                for (int i = 0; served != null && i < served.Count && !already; i++) already = Within(served[i].X - site.X, served[i].Z - site.Z, served[i].Reach);
                if (already) continue;
                NewHouseholds += site.Households;
                NewResidents += site.Residents;
                Newly.Add(site);
            }
        }

        static bool Within(float dx, float dz, float reach) => dx * dx + dz * dz <= reach * reach;
    }
}
