using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Transit
{
    /// <summary>What flies from a launch site (issue #222).</summary>
    public enum AirTourKind : byte
    {
        /// <summary>Hot-air balloons: they go where the wind takes them and land wherever it has.</summary>
        Balloon,

        /// <summary>A sightseeing airship: it flies a round from its mooring mast and back.</summary>
        Airship,
    }

    /// <summary>Why a flight went ahead or not (<see cref="AirTourWeather.Verdict"/>).</summary>
    public enum FlightVerdict : byte
    {
        Fly,
        TooWindy,
        TooGusty,
        Wet,
        PoorVisibility,
        Thunder,

        /// <summary>Nobody booked: the craft stayed on the ground.</summary>
        NoPassengers,
    }

    /// <summary>
    /// A kind of launch site for pleasure flights (issue #222, docs/TRANSIT.md
    /// "Balloons and airships"): a hot-air balloon field or an airship's
    /// mooring mast and hangar. How many craft fly from it and with how many
    /// passengers, when they go up, how long a flight lasts, what weather
    /// grounds them, what a ticket costs and what the site costs to build and
    /// to run. Figures from tourist ballooning (Cappadocia, the Loire, the
    /// Alentejo: about an hour in the air at dawn or before dusk, grounded
    /// above some 4 to 5 m/s at the surface) and the Zeppelin NT's sightseeing
    /// flights from Friedrichshafen (12 passengers, about 70 km/h, 30 to 90
    /// minutes, from a mast beside its hangar).
    /// </summary>
    public sealed class AirTourType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        public AirTourKind Kind;

        /// <summary>Balloons (or airships) the site flies; each goes up when it has passengers.</summary>
        public int Craft;

        /// <summary>Passengers a craft carries, and its crew (pilots), who are not counted as passengers.</summary>
        public int Seats;
        public int Crew;

        /// <summary>Minutes of the calendar a flight lasts, take-off to landing.</summary>
        public int FlightMinutes;

        /// <summary>Minutes after midnight the flights go up, every day, in order.</summary>
        public int[] LaunchMinutes = Array.Empty<int>();

        /// <summary>Height a flight cruises at above its site, metres.</summary>
        public float CruiseAltitude;

        /// <summary>An airship's speed through the air, m/s (a balloon has none: it drifts with the wind).</summary>
        public float Airspeed;

        /// <summary>Radius of an airship's sightseeing round, metres.</summary>
        public float CircuitRadius;

        /// <summary>Flights are grounded at a mean wind 10 m above the ground above this, or gusts above <see cref="MaxGust"/>, m/s.</summary>
        public float MaxWind;
        public float MaxGust;

        /// <summary>Least visibility to fly, metres.</summary>
        public float MinVisibility;

        /// <summary>Most rain (or snow, as water) to fly in, mm an hour.</summary>
        public float MaxPrecipitation;

        /// <summary>A passenger's ticket, cents.</summary>
        public long TicketCents;

        /// <summary>The site's footprint, metres: across and along its heading.</summary>
        public float Width;
        public float Length;

        /// <summary>What the site costs to build (craft included), cents, and to run a year (pilots, fuel or gas, insurance, the chase crews), cents.</summary>
        public long BuildCents;
        public long UpkeepYearCents;

        /// <summary>People who work there.</summary>
        public int Jobs;

        /// <summary>How much it draws tourists (<see cref="AttractionSpec.Points"/>).</summary>
        public int AttractionPoints;

        /// <summary>
        /// Residents who take a flight, one a day for every this many people
        /// in town (a treat now and then, not a commute); 0 for none.
        /// </summary>
        public int ResidentsPerFlyer;

        /// <summary>Year the kind first flew for tourists (the game does not offer it before).</summary>
        public int AvailableYear;

        /// <summary>The package model a craft is drawn with (full asset id), or null for the generated stand-in.</summary>
        public string VehicleAsset;

        /// <summary>Passengers each round of flights can take.</summary>
        public int CapacityPerSlot => Math.Max(0, Craft) * Math.Max(0, Seats);

        /// <summary>Passengers a day can take, every flight full.</summary>
        public int CapacityPerDay => CapacityPerSlot * LaunchMinutes.Length;

        /// <summary>Calendar milliseconds a flight lasts.</summary>
        public long FlightMs => Math.Max(1, FlightMinutes) * GameCalendar.MsPerMinute;

        /// <summary>
        /// The site as a tourist attraction (<see cref="AttractionSpec"/>):
        /// open air, as many visitors a day as its flights take, bookable
        /// 08:00 to 21:00. The ticket is not charged by the visit but when the
        /// flight goes up (<see cref="AirTourSlot"/>), so it is 0 here.
        /// </summary>
        public AttractionSpec Attraction() => new AttractionSpec
        {
            Kind = AttractionKind.Other,
            Points = Math.Max(1, Math.Min(AttractionSpec.MaxPoints, AttractionPoints)),
            CapacityPerDay = Math.Max(1, CapacityPerDay),
            Hours = new OpeningHours(8 * 60, 21 * 60, OpeningHours.EveryDay),
            TicketCents = 0,
            StayMinutes = Math.Max(15, Math.Min(12 * 60, FlightMinutes + 90)),
            Outdoor = true,
        };
    }

    /// <summary>The launch sites of the base game. Content definitions will replace this table, as for the other transport facilities.</summary>
    public static class AirTourCatalog
    {
        public const string BalloonField = "air.balloon-field";
        public const string AirshipMast = "air.airship-mast";

        public static readonly IReadOnlyList<AirTourType> Types = new List<AirTourType>
        {
            new AirTourType
            {
                Id = BalloonField, Name = Translations.Mark("Hot-air balloon field"), Kind = AirTourKind.Balloon,
                Craft = 3, Seats = 4, Crew = 1, FlightMinutes = 60, LaunchMinutes = new[] { 7 * 60, 18 * 60 },
                CruiseAltitude = 450f, Airspeed = 0f, CircuitRadius = 0f,
                MaxWind = 4.5f, MaxGust = 7f, MinVisibility = 5000f, MaxPrecipitation = 0.05f,
                TicketCents = 18_000, Width = 80f, Length = 120f,
                BuildCents = 60_000_000, UpkeepYearCents = 25_000_000, Jobs = 8, AttractionPoints = 45,
                ResidentsPerFlyer = 10_000, AvailableYear = 1960, VehicleAsset = "core.europe-vehicles/hot-air-balloon",
            },
            new AirTourType
            {
                Id = AirshipMast, Name = Translations.Mark("Airship mast and hangar"), Kind = AirTourKind.Airship,
                Craft = 1, Seats = 12, Crew = 2, FlightMinutes = 45,
                LaunchMinutes = new[] { 10 * 60, 11 * 60 + 30, 13 * 60, 14 * 60 + 30, 16 * 60, 17 * 60 + 30 },
                CruiseAltitude = 300f, Airspeed = 19f, CircuitRadius = 1500f,
                MaxWind = 10f, MaxGust = 14f, MinVisibility = 5000f, MaxPrecipitation = 0.5f,
                TicketCents = 35_000, Width = 120f, Length = 200f,
                BuildCents = 2_500_000_000, UpkeepYearCents = 300_000_000, Jobs = 30, AttractionPoints = 90,
                ResidentsPerFlyer = 15_000, AvailableYear = 1997, VehicleAsset = null,
            },
        };

        public static AirTourType Type(string id)
        {
            foreach (AirTourType t in Types)
            {
                if (t.Id == id)
                {
                    return t;
                }
            }

            return null;
        }
    }

    /// <summary>Whether the weather lets a flight go up (issue #222). Plain C#.</summary>
    public static class AirTourWeather
    {
        /// <summary>
        /// Fair weather, for a world with no weather yet (a test world, the
        /// first tick of a game): calm, dry, clear.
        /// </summary>
        public static WeatherState Fair => new WeatherState { Temperature = 15f, Visibility = 30_000f, WindSpeed = 1.5f, WindGust = 3f, WindFrom = 270f, Condition = WeatherCondition.Clear };

        /// <summary>
        /// Whether a flight of <paramref name="type"/> goes up in the hour's
        /// weather, and if not why: thunder first, then rain or snow, fog, the
        /// mean wind and the gusts.
        /// </summary>
        public static FlightVerdict Verdict(AirTourType type, in WeatherState w)
        {
            if (type == null)
            {
                return FlightVerdict.TooWindy;
            }

            if (w.IsStorm || w.LightningStrikes > 0)
            {
                return FlightVerdict.Thunder;
            }

            if (w.PrecipitationKind != PrecipitationKind.None && w.PrecipitationRate > type.MaxPrecipitation)
            {
                return FlightVerdict.Wet;
            }

            if (!(w.Visibility >= type.MinVisibility))
            {
                return FlightVerdict.PoorVisibility;
            }

            if (!(w.WindSpeed <= type.MaxWind))
            {
                return FlightVerdict.TooWindy;
            }

            if (!(Math.Max(w.WindSpeed, w.WindGust) <= type.MaxGust))
            {
                return FlightVerdict.TooGusty;
            }

            return FlightVerdict.Fly;
        }

        /// <summary>The verdict in a few words (English, marked for translation).</summary>
        public static string Describe(FlightVerdict v)
        {
            switch (v)
            {
                case FlightVerdict.Fly: return Translations.Mark("flying");
                case FlightVerdict.TooWindy: return Translations.Mark("grounded: too windy");
                case FlightVerdict.TooGusty: return Translations.Mark("grounded: gusts");
                case FlightVerdict.Wet: return Translations.Mark("grounded: rain");
                case FlightVerdict.PoorVisibility: return Translations.Mark("grounded: poor visibility");
                case FlightVerdict.Thunder: return Translations.Mark("grounded: thunderstorm");
                default: return Translations.Mark("no passengers");
            }
        }

        /// <summary>The wind at a flight's cruising height from the hour's 10 m reading, m/s (log law over open country).</summary>
        public static float CruiseWind(AirTourType type, in WeatherState w) =>
            type == null ? 0f : WeatherEffects.WindAtHeight(w, Math.Max(10f, type.CruiseAltitude), 0.3f);
    }

    /// <summary>
    /// One round of flights at a launch site: who flies, who is turned away.
    /// Tourists who chose the site (the tourism plan's visitors there) wait
    /// for the day's flights; each round takes its share of those still
    /// waiting (the rest wait for a later round), residents besides, up to the
    /// seats. On a grounded round its share goes home disappointed; after the
    /// day's last round nobody waits on. Whole numbers only.
    /// </summary>
    public struct AirTourSlot
    {
        /// <summary>Tourists and residents who fly, craft that go up, the tickets, cents.</summary>
        public int Passengers;
        public int Craft;
        public long TicketCents;

        /// <summary>Tourists taken off the waiting list this round (flown, grounded or turned away).</summary>
        public int TouristsServed;

        /// <summary>People who wanted to fly this round and did not (grounded, or no seat left).</summary>
        public int TurnedAway;

        public FlightVerdict Verdict;

        /// <summary>
        /// The round at <paramref name="slotIndex"/> of the day's
        /// <see cref="AirTourType.LaunchMinutes"/>, with
        /// <paramref name="waitingTourists"/> still waiting, a town of
        /// <paramref name="population"/>, in weather that gave <paramref name="weather"/>.
        /// </summary>
        public static AirTourSlot Plan(AirTourType type, int slotIndex, int waitingTourists, int population, FlightVerdict weather)
        {
            var s = new AirTourSlot { Verdict = weather };
            if (type == null || type.LaunchMinutes.Length == 0)
            {
                return s;
            }

            int slots = type.LaunchMinutes.Length;
            slotIndex = Math.Max(0, Math.Min(slots - 1, slotIndex));
            int left = slots - slotIndex;
            int waiting = Math.Max(0, waitingTourists);
            int tourists = slotIndex == slots - 1 ? waiting : (waiting + left - 1) / left;
            int residents = ResidentsFor(type, slotIndex, population);
            s.TouristsServed = tourists;
            int wanting = tourists + residents;
            if (weather != FlightVerdict.Fly)
            {
                s.TurnedAway = wanting;
                return s;
            }

            int capacity = type.CapacityPerSlot;
            s.Passengers = Math.Min(capacity, wanting);
            s.TurnedAway = wanting - s.Passengers;
            if (s.Passengers <= 0)
            {
                s.Verdict = FlightVerdict.NoPassengers;
                return s;
            }

            int seats = Math.Max(1, type.Seats);
            s.Craft = Math.Min(Math.Max(1, type.Craft), (s.Passengers + seats - 1) / seats);
            s.TicketCents = s.Passengers * type.TicketCents;
            return s;
        }

        /// <summary>
        /// Residents who want this round: a day's <c>population / ResidentsPerFlyer</c>
        /// spread over the day's rounds, the remainder to the first ones.
        /// </summary>
        public static int ResidentsFor(AirTourType type, int slotIndex, int population)
        {
            if (type == null || type.ResidentsPerFlyer <= 0 || population <= 0 || type.LaunchMinutes.Length == 0)
            {
                return 0;
            }

            int day = population / type.ResidentsPerFlyer;
            int slots = type.LaunchMinutes.Length;
            return day / slots + (slotIndex < day % slots ? 1 : 0);
        }
    }

    /// <summary>When a site's rounds of flights go up (issue #222). Plain C#.</summary>
    public static class AirTourSchedule
    {
        /// <summary>
        /// The rounds whose launch time the calendar passed going from
        /// <paramref name="fromMs"/> (exclusive) to <paramref name="toMs"/>
        /// (inclusive), in order: (calendar ms of the launch, index in the
        /// day's rounds). At most two days back, so a long jump does not fly a
        /// year of flights at once.
        /// </summary>
        public static void Crossed(AirTourType type, long fromMs, long toMs, List<(long launchMs, int slot)> into)
        {
            if (type == null || into == null || toMs <= fromMs || type.LaunchMinutes.Length == 0)
            {
                return;
            }

            long last = GameCalendar.DayNumber(toMs);
            long first = Math.Max(GameCalendar.DayNumber(fromMs), last - 2);
            for (long day = first; day <= last; day++)
            {
                for (int i = 0; i < type.LaunchMinutes.Length; i++)
                {
                    long at = day * GameCalendar.MsPerDay + type.LaunchMinutes[i] * GameCalendar.MsPerMinute;
                    if (at > fromMs && at <= toMs)
                    {
                        into.Add((at, i));
                    }
                }
            }
        }

        /// <summary>The next launch at or after <paramref name="calendarMs"/>, calendar ms (long.MaxValue when the site has no rounds).</summary>
        public static long Next(AirTourType type, long calendarMs)
        {
            if (type == null || type.LaunchMinutes.Length == 0)
            {
                return long.MaxValue;
            }

            long day = GameCalendar.DayNumber(calendarMs);
            for (long d = day; d <= day + 1; d++)
            {
                foreach (int m in type.LaunchMinutes)
                {
                    long at = d * GameCalendar.MsPerDay + m * GameCalendar.MsPerMinute;
                    if (at >= calendarMs)
                    {
                        return at;
                    }
                }
            }

            return long.MaxValue;
        }
    }

    /// <summary>
    /// One craft in the air (issue #222): when it went up (calendar and
    /// movement clocks), which of the site's craft it is, its passengers, and
    /// the wind it drifts with (a balloon) or flies its round in (an airship),
    /// fixed at take-off from the hour's weather. Saved with its site.
    /// </summary>
    public struct AirTourFlight
    {
        public long LaunchMs;

        /// <summary>The movement clock's seconds at take-off (<c>SimClock.MovementSeconds</c>).</summary>
        public double LaunchSeconds;

        public byte Craft;
        public short Passengers;

        /// <summary>Where the wind at cruising height blows from, degrees clockwise from north, and its speed, m/s.</summary>
        public float WindFrom;
        public float WindSpeed;

        public readonly long LandMs(AirTourType type) => LaunchMs + (type?.FlightMs ?? 0);

        public readonly bool Airborne(AirTourType type, long calendarMs) => type != null && calendarMs >= LaunchMs && calendarMs < LandMs(type);
    }

    /// <summary>
    /// Where a craft is during its flight (issue #222), from its take-off, the
    /// two clocks and nothing else, so nothing but the flight itself is saved.
    /// The flight lasts its minutes of the calendar (it lands on time at any
    /// pace), and the craft moves at its true speed on the movement clock,
    /// like every vehicle: a balloon drifts downwind at the wind's speed at
    /// its height (each of a field's balloons a little differently, as they
    /// fly at different heights), turning slowly; an airship flies a round
    /// at its airspeed and comes back to its mast for the last fifth of the
    /// flight. Height climbs over the first 15 % of the flight and comes down
    /// over the last 20 %. Plain C#.
    /// </summary>
    public static class AirTourPath
    {
        /// <summary>Metres between a field's balloons at take-off.</summary>
        public const float CraftSpacing = 25f;

        /// <summary>Share of a flight spent climbing, and coming down.</summary>
        public const float Climb = 0.15f, Descent = 0.2f;

        /// <summary>How far through its flight a craft is, 0 to 1.</summary>
        public static float Progress(AirTourType type, in AirTourFlight f, long calendarMs)
        {
            if (type == null)
            {
                return 1f;
            }

            double p = (calendarMs - f.LaunchMs) / (double)type.FlightMs;
            return (float)Math.Max(0.0, Math.Min(1.0, p));
        }

        /// <summary>Share of the cruising height at a point of the flight, 0 to 1: up smoothly, level, down smoothly.</summary>
        public static float HeightShare(float progress)
        {
            float p = Math.Max(0f, Math.Min(1f, float.IsNaN(progress) ? 0f : progress));
            if (p < Climb) return Smooth(p / Climb);
            if (p > 1f - Descent) return Smooth((1f - p) / Descent);
            return 1f;
        }

        static float Smooth(float t) => t * t * (3f - 2f * t);

        /// <summary>
        /// Where craft <paramref name="f"/> of a site at (<paramref name="siteX"/>,
        /// <paramref name="siteZ"/>) is at a moment of both clocks: map position,
        /// height above the site, and heading (radians about the vertical, 0 along +Z).
        /// </summary>
        public static void At(AirTourType type, in AirTourFlight f, float siteX, float siteZ, long calendarMs, double movementSeconds,
            out float x, out float height, out float z, out float yaw)
        {
            x = siteX;
            z = siteZ;
            height = 0f;
            yaw = 0f;
            if (type == null)
            {
                return;
            }

            float progress = Progress(type, f, calendarMs);
            double elapsed = Math.Max(0.0, movementSeconds - f.LaunchSeconds);
            double from = Astronomy.Rad(f.WindFrom);
            float downX = -(float)Math.Sin(from), downZ = -(float)Math.Cos(from);
            int n = Math.Max(1, type.Craft);
            float spread = (f.Craft - (n - 1) * 0.5f);
            if (type.Kind == AirTourKind.Balloon)
            {
                // Lined up across the wind on the field, then each its own way.
                float acrossX = downZ, acrossZ = -downX;
                float sx = siteX + acrossX * spread * CraftSpacing, sz = siteZ + acrossZ * spread * CraftSpacing;
                double turn = Astronomy.Rad(4.0 * spread);
                float dx = (float)(downX * Math.Cos(turn) - downZ * Math.Sin(turn));
                float dz = (float)(downX * Math.Sin(turn) + downZ * Math.Cos(turn));
                double metres = Math.Max(0f, f.WindSpeed) * (1.0 + 0.06 * spread) * elapsed;
                x = sx + dx * (float)metres;
                z = sz + dz * (float)metres;
                height = type.CruiseAltitude * (1f + 0.1f * spread) * HeightShare(progress);
                yaw = (float)((0.02 * elapsed + f.Craft * 1.3) % (2.0 * Math.PI));
                return;
            }

            // An airship: a round of the circuit starting out into the wind, back to the mast at the end.
            float r = Math.Max(100f, type.CircuitRadius);
            float upX = -downX, upZ = -downZ;
            float cx = siteX - downZ * r, cz = siteZ + downX * r;
            double ReturnAt() => progress > 0f ? elapsed * (1.0 - Descent) / progress : 0.0;
            bool back = progress > 1f - Descent;
            double s = type.Airspeed * (back ? ReturnAt() : elapsed);
            double angle = s / r;

            // The site is at angle 0 on the circle, heading upwind there.
            float ox = siteX - cx, oz = siteZ - cz;
            float px = cx + (float)(ox * Math.Cos(angle) + oz * Math.Sin(angle));
            float pz = cz + (float)(-ox * Math.Sin(angle) + oz * Math.Cos(angle));
            float hx = (float)(upX * Math.Cos(angle) + upZ * Math.Sin(angle));
            float hz = (float)(-upX * Math.Sin(angle) + upZ * Math.Cos(angle));
            if (back)
            {
                float t = Math.Min(1f, (progress - (1f - Descent)) / Descent);
                float tx = siteX - px, tz = siteZ - pz;
                x = px + tx * t;
                z = pz + tz * t;
                if (tx * tx + tz * tz > 1f)
                {
                    hx = tx;
                    hz = tz;
                }
            }
            else
            {
                x = px;
                z = pz;
            }

            height = type.CruiseAltitude * HeightShare(progress);
            yaw = (float)Math.Atan2(hx, hz);
        }

        /// <summary>Where a balloon comes down (its position at the end of the flight), for a flight that has not landed yet at <paramref name="movementSeconds"/>, assuming the pace stays as it is.</summary>
        public static void Landing(AirTourType type, in AirTourFlight f, float siteX, float siteZ, long calendarMs, double movementSeconds, out float x, out float z)
        {
            float progress = Progress(type, f, calendarMs);
            double elapsed = Math.Max(0.0, movementSeconds - f.LaunchSeconds);
            double total = progress > 0f ? elapsed / progress : 0.0;
            At(type, f, siteX, siteZ, f.LandMs(type) - 1, f.LaunchSeconds + total, out x, out _, out z, out _);
        }
    }
}
