using System;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Services
{
    /// <summary>What kind of sight an attraction is (issue #308): for the planner's mix and the weather.</summary>
    public enum AttractionKind : byte
    {
        /// <summary>A landmark to see: a cathedral, a castle, a bridge, a tower.</summary>
        Landmark,
        Museum,
        Park,
        Beach,

        /// <summary>A venue with tours or shows between its events (a stadium, an opera house).</summary>
        Venue,
        Other,
    }

    /// <summary>Who runs an attraction or the businesses in an asset (#418, with #330's owners).</summary>
    public enum AttractionOwner : byte
    {
        /// <summary>The city: its tickets and rents go to the city's budget.</summary>
        Municipal,
        /// <summary>The state: its takings go to the state, not the city.</summary>
        State,
        /// <summary>A private owner: its takings are its own.</summary>
        Private,
    }

    /// <summary>
    /// What makes a place worth visiting for people from beyond the
    /// neighbours (issue #308, docs/ECONOMY.md "Tourists and attractions"):
    /// how much it draws (<see cref="Points"/>, which also bring more hotel
    /// guests to town, <see cref="DrawPermille"/>), how many visitors it
    /// takes a day, when it is open, what a ticket costs and how long a
    /// visit lasts. From a service type's <c>attraction = { ... }</c>
    /// (<see cref="ServiceContentReader"/>), or <see cref="ForLandmark"/> for
    /// a placed landmark asset. Whole numbers only.
    /// </summary>
    public sealed class AttractionSpec
    {
        public AttractionKind Kind = AttractionKind.Other;

        /// <summary>How much it draws, 1 to <see cref="MaxPoints"/>: a town park about 25, a cathedral 80, a world-famous landmark 200 or more.</summary>
        public int Points;

        /// <summary>Visitors a day before it is full (hotel guests count against it); at least 1.</summary>
        public int CapacityPerDay = 1000;

        /// <summary>When it is open (09:00 to 18:00 every day unless the content says otherwise).</summary>
        public OpeningHours Hours = new OpeningHours(9 * 60, 18 * 60, OpeningHours.EveryDay);

        /// <summary>A ticket for one visitor, cents; 0 for free.</summary>
        public long TicketCents;

        /// <summary>How long a visit lasts, minutes.</summary>
        public int StayMinutes = 90;

        /// <summary>Open air: bad weather keeps some visitors away (<c>WeatherEffects.LeisureTripPercent</c>).</summary>
        public bool Outdoor;

        /// <summary>Who runs it and takes its tickets (#418): the city's budget gets only a municipal attraction's.</summary>
        public AttractionOwner Owner = AttractionOwner.Municipal;

        /// <summary>Closed on a day of storms (#418, #348): an observation deck, a tower's lift; the asset's other roles go on.</summary>
        public bool ClosesInStorms;

        public const int MaxPoints = 1000;

        /// <summary>Null when sound, else why not (for content authors, not translated).</summary>
        public string Check(string owner)
        {
            if (Points < 1 || Points > MaxPoints) return $"{owner}: attraction points must be 1 to {MaxPoints}";
            if (CapacityPerDay < 1) return $"{owner}: attraction capacity must be at least 1";
            if (!Hours.IsSet) return $"{owner}: attraction hours are missing";
            if (TicketCents < 0) return $"{owner}: attraction ticket must not be negative";
            if (StayMinutes < 15 || StayMinutes > 12 * 60) return $"{owner}: attraction stay must be 15 to 720 minutes";
            return null;
        }

        public static bool TryParseKind(string text, out AttractionKind kind)
        {
            switch (text)
            {
                case "landmark": kind = AttractionKind.Landmark; return true;
                case "museum": kind = AttractionKind.Museum; return true;
                case "park": kind = AttractionKind.Park; return true;
                case "beach": kind = AttractionKind.Beach; return true;
                case "venue": kind = AttractionKind.Venue; return true;
                case "other": kind = AttractionKind.Other; return true;
                default: kind = AttractionKind.Other; return false;
            }
        }

        /// <summary>
        /// A placed landmark as an attraction, from its size alone (its asset
        /// says nothing of tourism): 10 points, plus one for every 2 m of
        /// height and every 2 m of the side of its footprint (the square root
        /// of its area), half as much again for a real building (one with a
        /// real name), up to 250. Seen from outside, free, 08:00 to 20:00
        /// every day, an hour's visit; a visitor a day for every 2 m² of
        /// footprint, at least 300.
        /// </summary>
        public static AttractionSpec ForLandmark(double heightMetres, double widthMetres, double depthMetres, bool real)
        {
            double h = double.IsNaN(heightMetres) ? 0 : Math.Max(0, Math.Min(2000, heightMetres));
            double area = Math.Max(0, Math.Min(1e7, (double.IsNaN(widthMetres) ? 0 : widthMetres) * (double.IsNaN(depthMetres) ? 0 : depthMetres)));
            // Whole metres first, so the same asset always gives the same points.
            long hm = (long)Math.Round(h, MidpointRounding.ToEven);
            long side = (long)Math.Round(Math.Sqrt(Math.Round(area, MidpointRounding.ToEven)), MidpointRounding.ToEven);
            long points = 10 + hm / 2 + side / 2;
            if (real) points = points * 3 / 2;
            return new AttractionSpec
            {
                Kind = AttractionKind.Landmark,
                Points = (int)Math.Max(1, Math.Min(250, points)),
                CapacityPerDay = (int)Math.Max(300, Math.Min(100_000, (long)Math.Round(area, MidpointRounding.ToEven) / 2)),
                Hours = new OpeningHours(8 * 60, 20 * 60, OpeningHours.EveryDay),
                TicketCents = 0,
                StayMinutes = 60,
                Outdoor = true,
            };
        }

        /// <summary>
        /// Extra leisure guests what draws visitors brings, thousandths on top
        /// (<c>EconomyWorld.TourismAttractionPermille</c>): the points of the
        /// open attractions together, with diminishing returns, up to
        /// <see cref="MaxDrawPermille"/>: <c>max x points / (points + </c><see cref="HalfDrawPoints"/><c>)</c>.
        /// A cathedral of 80 points brings some 10 % more; ten such sights some 70 %.
        /// </summary>
        public static int DrawPermille(long points)
        {
            if (points <= 0) return 0;
            return (int)(MaxDrawPermille * points / (points + HalfDrawPoints));
        }

        /// <summary>Most extra leisure guests attractions bring, thousandths (three times as many).</summary>
        public const int MaxDrawPermille = 2000;

        /// <summary>Points at which attractions bring half of <see cref="MaxDrawPermille"/>.</summary>
        public const long HalfDrawPoints = 1500;
    }
}
