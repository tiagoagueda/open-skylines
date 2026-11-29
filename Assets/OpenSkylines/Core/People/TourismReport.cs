using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.People
{
    /// <summary>An attraction with what it has drawn so far.</summary>
    public struct AttractionRow
    {
        public Attraction Attraction;
        public AttractionTotals Totals;
    }

    /// <summary>A hotel's rooms and guests tonight.</summary>
    public struct HotelRow
    {
        public int FirmId;
        public MapPoint Position;
        public int Rooms;
        public int Taken;
        public int Guests;
    }

    /// <summary>A month's visitors against an average day's, thousandths: the mean of its days'.</summary>
    public struct SeasonMonth
    {
        public int LeisurePermille;
        public int BusinessPermille;
    }

    /// <summary>
    /// What the tourism panel lists (issue #752, docs/ECONOMY.md "Tourism
    /// panel"), worked out from the tourism log, the economy's hotels and the
    /// season's rules. It only reads: nothing in the simulation uses it.
    /// </summary>
    public static class TourismReport
    {
        /// <summary>The attractions, most visited first; those not yet visited by what they draw.</summary>
        public static List<AttractionRow> Attractions(IReadOnlyList<Attraction> attractions, TourismLog log)
        {
            var rows = new List<AttractionRow>();
            if (attractions == null) return rows;
            foreach (Attraction a in attractions) rows.Add(new AttractionRow { Attraction = a, Totals = log?.Of(a.Key) ?? default });
            rows.Sort((x, y) =>
            {
                int by = y.Totals.Visitors.CompareTo(x.Totals.Visitors);
                if (by != 0) return by;
                by = (y.Attraction.Spec?.Points ?? 0).CompareTo(x.Attraction.Spec?.Points ?? 0);
                return by != 0 ? by : x.Attraction.Key.CompareTo(y.Attraction.Key);
            });
            return rows;
        }

        /// <summary>The hotels open for business, with the rooms taken the night that starts on <paramref name="day"/>; the largest first.</summary>
        public static List<HotelRow> Hotels(EconomyWorld economy, int day)
        {
            var rows = new List<HotelRow>();
            if (economy == null) return rows;
            foreach (Firm f in economy.Firms)
            {
                if (f == null || f.State != FirmState.Active || !economy.IsHotel(f.Industry)) continue;
                rows.Add(new HotelRow
                {
                    FirmId = f.Id, Position = f.Position, Rooms = economy.HotelRooms(f),
                    Taken = economy.HotelRoomsTaken(f.Id, day), Guests = economy.HotelGuests(f.Id, day),
                });
            }

            rows.Sort((x, y) => x.Rooms != y.Rooms ? y.Rooms.CompareTo(x.Rooms) : x.FirmId.CompareTo(y.FirmId));
            return rows;
        }

        /// <summary>
        /// The twelve months of <paramref name="year"/>, January first: holiday
        /// and business visitors (<see cref="TourismSeason"/>) with the city's
        /// climate, hemisphere, school holidays and beaches.
        /// </summary>
        public static SeasonMonth[] Year(int year, Climate climate, bool southern, Func<int, bool> schoolHoliday, int beachPermille)
        {
            var months = new SeasonMonth[12];
            for (int m = 0; m < 12; m++)
            {
                int first = (int)GameCalendar.DayNumber(GameCalendar.ToMilliseconds(year, m + 1, 1));
                int next = (int)GameCalendar.DayNumber(GameCalendar.ToMilliseconds(m == 11 ? year + 1 : year, m == 11 ? 1 : m + 2, 1));
                long leisure = 0, business = 0;
                for (int day = first; day < next; day++)
                {
                    leisure += TourismSeason.LeisurePermille(day, climate, southern, schoolHoliday != null && schoolHoliday(day), beachPermille);
                    business += TourismSeason.BusinessPermille(day, southern);
                }

                int days = next - first;
                months[m] = new SeasonMonth { LeisurePermille = (int)(leisure / days), BusinessPermille = (int)(business / days) };
            }

            return months;
        }
    }
}
