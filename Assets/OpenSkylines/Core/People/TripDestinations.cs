using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using Unity.Collections;
using Unity.Mathematics;

namespace OpenSkylines.Core.People
{
    /// <summary>
    /// Sends the day's shopping and going-out trips to real places (issue
    /// #297). <see cref="DayPlanner"/> plans them to the household's places
    /// (<see cref="Household.Shops"/>, <see cref="Household.Leisure"/>: the
    /// stand-in's shops and the park serving the home); this pass, run once
    /// the day's trips are sorted, moves each to a firm of the economy that is
    /// open when the person gets there (<see cref="TripVenues.TryPick"/>), and
    /// the trip home after it leaves from there:
    /// <list type="bullet">
    /// <item>Shopping: a shop that sells to households.</item>
    /// <item>Night outs (leaving from 22:00, or before 06:00): a bar or club, else a restaurant still open.</item>
    /// <item>Evening outings (from 18:00): half of them (<see cref="EveningOutPercent"/>, a draw by person and day)
    /// to a restaurant, else a bar; the other half to the park as before.</item>
    /// <item>Daytime outings keep the park serving the home.</item>
    /// </list>
    /// Where none is open and within reach the trip keeps the household's
    /// place, so a city without shops or bars behaves as before. School
    /// trips already go to the school building assigned to each child
    /// (<see cref="Person.School"/>). The trips are saved with the schedule,
    /// so nothing else is.
    /// </summary>
    public static class TripDestinations
    {
        /// <summary>Stream of the draw that sends an evening outing to a restaurant rather than the park.</summary>
        public const uint StreamId = 0x50454F11u;

        public const int EveningMinute = 18 * 60;
        public const int NightMinute = 22 * 60;

        /// <summary>Night outs leaving before this minute (after midnight) count as night outs too.</summary>
        public const int EarlyMorningMinute = 6 * 60;

        /// <summary>Share of evening outings that go to a restaurant or bar rather than the park.</summary>
        public const int EveningOutPercent = 50;

        /// <summary>
        /// Rewrites the shopping and leisure trips of <paramref name="trips"/>
        /// (sorted by <see cref="DayPlanner.DepartureOrder"/>, so the picks and
        /// the venues' load never depend on job order) and their trips home.
        /// Returns how many outbound trips moved.
        /// </summary>
        public static int Resolve(NativeArray<TripRequest> trips, TripVenues venues, uint worldSeed)
        {
            if (venues == null || trips.Length == 0
                || venues.Count(VenueKind.Shop) + venues.Count(VenueKind.Eatery) + venues.Count(VenueKind.Nightlife) == 0)
            {
                return 0;
            }

            var pending = new Dictionary<(ulong, uint, PlaceKind), PlaceRef>();
            int moved = 0;
            for (int i = 0; i < trips.Length; i++)
            {
                TripRequest t = trips[i];
                if (t.Purpose == TripPurpose.Home)
                {
                    var back = (t.PersonId, t.HouseholdId, t.From.Kind);
                    if ((t.From.Kind == PlaceKind.Shops || t.From.Kind == PlaceKind.Leisure) && pending.TryGetValue(back, out PlaceRef from))
                    {
                        t.From = from;
                        trips[i] = t;
                        pending.Remove(back);
                    }

                    continue;
                }

                bool shopping = t.Purpose == TripPurpose.Shopping && t.To.Kind == PlaceKind.Shops;
                bool leisure = t.Purpose == TripPurpose.Leisure && t.To.Kind == PlaceKind.Leisure;
                if (!shopping && !leisure) continue;

                var key = (t.PersonId, t.HouseholdId, t.To.Kind);
                if (TryVenue(t, venues, worldSeed, out PlaceRef place))
                {
                    t.To = place;
                    trips[i] = t;
                    pending[key] = place;
                    moved++;
                }
                else
                {
                    pending.Remove(key);
                }
            }

            return moved;
        }

        /// <summary>The real place for one outbound shopping or leisure trip, or false to keep the household's.</summary>
        public static bool TryVenue(in TripRequest t, TripVenues venues, uint worldSeed, out PlaceRef place)
        {
            place = default;
            long day = GameCalendar.DayNumber(t.DepartCalendarMs);
            int minute = (int)((t.DepartCalendarMs - day * GameCalendar.MsPerDay) / GameCalendar.MsPerMinute);
            var home = new MapPoint((int)math.round(t.From.Position.x), (int)math.round(t.From.Position.z));
            bool car = t.CarAvailable != 0;
            int weight = math.max(1, (int)t.Weight);
            Venue v;
            if (t.Purpose == TripPurpose.Shopping)
            {
                if (!venues.TryPick(VenueKind.Shop, home, t.DepartCalendarMs, car, t.PersonId, worldSeed, weight, out v)) return false;
                place = new PlaceRef(PlaceKind.Shops, v.FirmId, new float3(v.Position.X, 0f, v.Position.Z));
                return true;
            }

            VenueKind first, second;
            if (minute >= NightMinute || minute < EarlyMorningMinute)
            {
                first = VenueKind.Nightlife;
                second = VenueKind.Eatery;
            }
            else if (minute >= EveningMinute)
            {
                Random draw = SimRandom.ForKey(worldSeed, StreamId, day, t.PersonId);
                if (draw.NextInt(0, 100) >= EveningOutPercent) return false;
                first = VenueKind.Eatery;
                second = VenueKind.Nightlife;
            }
            else
            {
                return false;
            }

            if (!venues.TryPick(first, home, t.DepartCalendarMs, car, t.PersonId, worldSeed, weight, out v)
                && !venues.TryPick(second, home, t.DepartCalendarMs, car, t.PersonId, worldSeed, weight, out v))
            {
                return false;
            }

            place = new PlaceRef(PlaceKind.Leisure, v.FirmId, new float3(v.Position.X, 0f, v.Position.Z));
            return true;
        }
    }
}
