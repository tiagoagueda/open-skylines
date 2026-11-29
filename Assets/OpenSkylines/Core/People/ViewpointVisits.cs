using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using Unity.Collections;
using Unity.Mathematics;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// Residents visit the city's viewpoints (issue #790). Run on the day's
    /// sorted trips after <see cref="TripDestinations.Resolve"/>: some daytime
    /// outings, which would go to the household's park, go to a viewpoint
    /// within reach of home instead (<see cref="Viewpoints.VisitPercent"/>, a
    /// draw by person and day), and the trip home leaves from there. Evenings
    /// and nights go on to restaurants and bars as before. The trips are saved
    /// with the schedule.
    /// </summary>
    public static class ViewpointVisits
    {
        /// <summary>Random stream of who goes to see a view.</summary>
        public const uint StreamId = 0x50454F13u;

        /// <summary>
        /// Sends outings to <paramref name="viewpoints"/> (those people can get
        /// to, in a fixed order). Returns how many outings moved.
        /// </summary>
        public static int Resolve(NativeArray<TripRequest> trips, IReadOnlyList<Viewpoint> viewpoints, uint worldSeed)
        {
            if (viewpoints == null || viewpoints.Count == 0 || trips.Length == 0) return 0;

            var pending = new Dictionary<(ulong, uint), PlaceRef>();
            var reach = new List<int>();
            int moved = 0;
            for (int i = 0; i < trips.Length; i++)
            {
                TripRequest t = trips[i];
                var key = (t.PersonId, t.HouseholdId);
                if (t.Purpose == TripPurpose.Home)
                {
                    if (t.From.Kind == PlaceKind.Leisure && pending.TryGetValue(key, out PlaceRef from))
                    {
                        t.From = from;
                        trips[i] = t;
                        pending.Remove(key);
                    }

                    continue;
                }

                if (t.Purpose != TripPurpose.Leisure || t.To.Kind != PlaceKind.Leisure) continue;
                pending.Remove(key); // a later outing's trip home is its own

                long day = GameCalendar.DayNumber(t.DepartCalendarMs);
                int minute = (int)((t.DepartCalendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
                if (minute < TripDestinations.EarlyMorningMinute || minute >= TripDestinations.EveningMinute || t.From.Kind != PlaceKind.Home) continue;

                Random draw = SimRandom.ForKey(worldSeed, StreamId, day, t.PersonId);
                if (draw.NextInt(0, 100) >= Viewpoints.VisitPercent) continue;
                Viewpoints.WithinReach(viewpoints, t.From.Position.x, t.From.Position.z, t.CarAvailable != 0, reach);
                if (reach.Count == 0) continue;

                Viewpoint v = viewpoints[reach[draw.NextInt(0, reach.Count)]];
                // Id 0: no firm or service building takes the visit.
                var place = new PlaceRef(PlaceKind.Leisure, 0, new float3(v.X, v.Y, v.Z));
                t.To = place;
                trips[i] = t;
                pending[key] = place;
                moved++;
            }

            return moved;
        }
    }
}
