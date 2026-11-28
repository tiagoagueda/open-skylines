using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// Reads service categories and types from content data into a
    /// <see cref="ServiceRegistry"/>. The data is a plain tree, as a Lua
    /// content file returns it (see <c>Scripting/ServiceContent.cs</c>): tables
    /// with string keys are dictionaries, lists are lists, numbers are double.
    /// A package lists its files in its manifest (<c>services = ["services/health.lua"]</c>).
    /// Money is in euros (or the game's currency), with cents. Format:
    /// <code>
    /// return {
    ///   categories = {
    ///     { id = "health", name = "Healthcare", icon = "heart-pulse" },
    ///   },
    ///   services = {
    ///     { id = "health.clinic", name = "Health centre", category = "health",
    ///       assets = { "core.europe-services/health-centre" },   -- placed, these assets are this service
    ///       demand = "residents",            -- residents, households, pupils (primary_pupils, secondary_pupils), infants, students; cases or inmates (courts, prisons: city-wide); graves or cremations (cemeteries, crematoria: city-wide); evacuees (emergency shelters: city-wide, issue #358)
    ///       capacity = 8000, staff = 25,     -- served at once; workers at full capacity
    ///       staff_skills = { basic = 0.1, skilled = 0.3, professional = 0.5, expert = 0.1 },   -- optional (issue #299): hired by skill; default 0.2 / 0.4 / 0.3 / 0.1
    ///       staff_share = 0.7,               -- optional: share of the upkeep that is wages (paid as the hired staff's wages instead)
    ///       upkeep = 60000, build_cost = 1500000,   -- a month; once
    ///       range = 1500,                    -- metres
    ///       travel = "drive", minutes = 6,   -- optional: walk or drive; catchment in minutes (else from range)
    ///       beds = 350,                      -- optional: hospital beds at full staff (issue #289)
    ///       shelter = 400,                   -- optional: people it takes in as an emergency shelter (issue #358); demand = "evacuees" is a shelter of its own
    ///       effects = { healthcare = 70, quality = 5 },   -- 0 to 100 points each
    ///       vehicles = { count = 2, kind = "ambulance", length = 6.5, speed = 80,   -- per building; vehicle role; m; km/h
    ///                    service_time = 300,         -- seconds on site by default; also asset = "pkg/model" (optional)
    ///                    stops = 1, capacity = 0, round_range = 600,   -- rounds: calls per run, load (call amounts), metres to the next stop
    ///                    flies = false, launch_time = 0 } },   -- helicopters (issue #221): flown straight to emergencies, speed up to 400; seconds to take off
    ///   -- a sports venue may also list events = { { kind = "match", days = { "sat" }, start = "16:00", seats = 30000, ... } }:
    ///   -- see ReadEvent (issue #295)
    ///   -- a waste facility (demand = "waste"; capacity in tonnes: in all for a landfill, a day for the others) also has
    ///   -- waste = { kind = "landfill", recovery = 80, fee = 35, price = 60, nuisance = 500 }   -- landfill, recycling, composting,
    ///   -- incinerator or transfer; per cent of its stream recovered; euros a tonne paid, and earned on what it recovers; metres of smell (issue #284)
    ///   -- an attraction for hotel guests (a museum, a park, a beach) also has attraction = { kind = "museum", points = 60, ... }:
    ///   -- see ReadAttraction (issue #308)
    ///   -- a cruise terminal also has cruise = { berths = 2, length = 340, depth = 10.5, fee = 8 }: see ReadCruise (issue #217)
    ///   -- a warning facility also has warning = { senses = { "flood" }, sense_range = 25000, sirens = 0 }: see ReadWarning (issue #357)
    ///   },
    /// }
    /// </code>
    /// </summary>
    public static class ServiceContentReader
    {
        public sealed class ContentException : Exception
        {
            public ContentException(string message) : base(message)
            {
            }
        }

        /// <summary>Adds the categories, then the services, of one content file to <paramref name="registry"/>.</summary>
        public static void Read(ServiceRegistry registry, IDictionary<string, object> root, string where, string package = "")
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            if (root == null) throw new ContentException($"{where}: a services file returns a table");
            try
            {
                foreach (IDictionary<string, object> c in List(root, "categories", where))
                {
                    registry.Register(new ServiceCategory(String(c, "id", where), String(c, "name", where, null), String(c, "icon", where, "")));
                }

                foreach (IDictionary<string, object> s in List(root, "services", where))
                {
                    registry.Register(ReadType(s, where, package));
                }
            }
            catch (ArgumentException e)
            {
                throw new ContentException($"{where}: {e.Message}");
            }
        }

        static ServiceType ReadType(IDictionary<string, object> s, string where, string package)
        {
            string id = String(s, "id", where);
            string at = $"{where}: service '{id}'";
            var type = new ServiceType
            {
                Id = id,
                Name = String(s, "name", at, id),
                CategoryId = String(s, "category", at),
                Demand = Demand(String(s, "demand", at, "residents"), at),
                Capacity = (int)Number(s, "capacity", at, 0, 0, 10_000_000),
                Staff = (int)Number(s, "staff", at, 0, 0, 100_000),
                UpkeepCentsPerMonth = Cents(s, "upkeep", at),
                BuildCostCents = Cents(s, "build_cost", at),
                RangeMetres = (int)Number(s, "range", at, 1000, 1, 100_000),
                Travel = Travel(String(s, "travel", at, "auto"), at),
                Beds = (int)Number(s, "beds", at, 0, 0, 100_000),
                Shelter = (int)Number(s, "shelter", at, 0, 0, 1_000_000),
                Package = package ?? string.Empty,
            };

            type.StaffShareBp = (int)Math.Round(NumberExact(s, "staff_share", at, ServiceStaffing.DefaultStaffShareBp / 10_000.0, 0, 1) * 10_000, MidpointRounding.ToEven);
            if (s.TryGetValue("staff_skills", out object staffSkills) && staffSkills != null)
            {
                type.StaffSkillsMilli = StaffSkills(staffSkills, at);
            }

            if (s.TryGetValue("minutes", out object minutes) && minutes != null)
            {
                if (!(minutes is double m) || double.IsNaN(m) || m < 1 || m > 240) throw new ContentException($"{at}: 'minutes' must be a number from 1 to 240");
                type.TravelSeconds = (int)Math.Round(m * 60, MidpointRounding.ToEven);
            }

            if (s.TryGetValue("assets", out object assets) && assets != null)
            {
                if (!(assets is IList<object> list) || list.Any(a => !(a is string str) || str.Length == 0))
                    throw new ContentException($"{at}: 'assets' must be a list of asset ids");
                type.AssetIds.AddRange(list.Cast<string>());
            }

            if (s.TryGetValue("effects", out object effects) && effects != null)
            {
                if (!(effects is IDictionary<string, object> table)) throw new ContentException($"{at}: 'effects' must be a table of name = points");
                foreach (string key in table.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    type.Effects.Add(new ServiceEffect(key, (int)Number(table, key, at, 0, 0, 100)));
                }
            }

            if (s.TryGetValue("vehicles", out object vehicles) && vehicles != null)
            {
                if (!(vehicles is IDictionary<string, object> v)) throw new ContentException($"{at}: 'vehicles' must be a table");
                bool flies = false;
                if (v.TryGetValue("flies", out object fliesValue) && fliesValue != null)
                {
                    // Helicopters (issue #221): flown straight to emergencies from a heliport.
                    if (!(fliesValue is bool f)) throw new ContentException($"{at}: 'flies' must be true or false");
                    flies = f;
                }

                type.Vehicles = new ServiceVehicles
                {
                    Count = (int)Number(v, "count", at, 1, 0, 1000),
                    Kind = String(v, "kind", at, "van"),
                    Asset = String(v, "asset", at, ""),
                    LengthMetres = (float)NumberExact(v, "length", at, 6, 1, 40),
                    Flies = flies,
                    LaunchSeconds = (int)Number(v, "launch_time", at, 0, 0, 3600),
                    SpeedKmh = (float)NumberExact(v, "speed", at, 50, 5, flies ? ServiceVehicles.MaxAirSpeedKmh : ServiceVehicles.MaxGroundSpeedKmh),
                    ServiceSeconds = (int)Number(v, "service_time", at, 60, 0, 86_400),
                    Stops = (int)Number(v, "stops", at, 1, 1, 1000),
                    Capacity = (int)Number(v, "capacity", at, 0, 0, int.MaxValue),
                    RoundMetres = (float)NumberExact(v, "round_range", at, 600, 0, 100_000),
                };
            }

            foreach (IDictionary<string, object> e in List(s, "events", at))
            {
                type.Events.Add(ReadEvent(e, at));
            }

            if (s.TryGetValue("waste", out object waste) && waste != null)
            {
                // A waste facility (issue #284): what it does with the waste and what it costs or earns a tonne.
                if (!(waste is IDictionary<string, object> w)) throw new ContentException($"{at}: 'waste' must be a table");
                string kind = String(w, "kind", at);
                if (!WasteFacilitySpec.TryParse(kind, out WasteFacilityKind k))
                    throw new ContentException($"{at}: waste kind '{kind}' must be landfill, recycling, composting, incinerator or transfer");
                type.Waste = new WasteFacilitySpec
                {
                    Kind = k,
                    RecoveryPercent = (int)Number(w, "recovery", at, 100, 0, 100),
                    FeeCentsPerTonne = Cents(w, "fee", at),
                    PriceCentsPerTonne = Cents(w, "price", at),
                    NuisanceMetres = (int)Number(w, "nuisance", at, 0, 0, 5000),
                };
            }

            if (s.TryGetValue("attraction", out object attraction) && attraction != null)
            {
                type.Attraction = ReadAttraction(attraction, at);
            }

            if (s.TryGetValue("cruise", out object cruise) && cruise != null)
            {
                type.Cruise = ReadCruise(cruise, at);
            }

            if (s.TryGetValue("warning", out object warning) && warning != null)
            {
                type.Warning = ReadWarning(warning, at);
            }

            return type;
        }

        /// <summary>
        /// A type's <c>warning</c> (issue #357, <see cref="WarningSpec"/>): its buildings warn of disasters.
        /// <code>
        /// warning = { senses = { "flood", "dam-break" }, sense_range = 25000,   -- hazard kinds its sensors detect; metres from it
        ///             sirens = 1500,                                            -- metres its sirens are heard (0: none)
        ///             centre = false }                                          -- a civil protection centre: alerts reach more people
        /// </code>
        /// </summary>
        static WarningSpec ReadWarning(object value, string where)
        {
            if (!(value is IDictionary<string, object> w)) throw new ContentException($"{where}: 'warning' must be a table");
            string at = $"{where}: warning";
            var spec = new WarningSpec
            {
                SenseMetres = (int)Number(w, "sense_range", at, 0, 0, WarningSpec.MaxSenseMetres),
                SirenMetres = (int)Number(w, "sirens", at, 0, 0, WarningSpec.MaxSirenMetres),
            };
            if (w.TryGetValue("senses", out object senses) && senses != null)
            {
                if (!(senses is IList<object> list) || list.Any(k => !(k is string str) || str.Length == 0))
                    throw new ContentException($"{at}: 'senses' must be a list of hazard kinds");
                foreach (string k in list.Cast<string>())
                {
                    if (!spec.Senses.Contains(k)) spec.Senses.Add(k);
                }
            }

            if (w.TryGetValue("centre", out object centre) && centre != null)
            {
                if (!(centre is bool b)) throw new ContentException($"{at}: 'centre' must be true or false");
                spec.Centre = b;
            }

            string bad = spec.Check(where);
            if (bad != null) throw new ContentException(bad);
            return spec;
        }

        /// <summary>
        /// A type's <c>cruise</c> (issue #217, <see cref="CruiseBerthSpec"/>): its buildings are cruise terminals.
        /// <code>
        /// cruise = { berths = 2, length = 340, depth = 10.5, fee = 8 }   -- ships at once; longest ship, m; water at the quay, m; euros a passenger
        /// </code>
        /// </summary>
        static CruiseBerthSpec ReadCruise(object value, string where)
        {
            if (!(value is IDictionary<string, object> c)) throw new ContentException($"{where}: 'cruise' must be a table");
            string at = $"{where}: cruise";
            var spec = new CruiseBerthSpec
            {
                Berths = (int)Number(c, "berths", at, 1, 1, CruiseBerthSpec.MaxBerths),
                LengthMetres = (int)Number(c, "length", at, 300, 50, 600),
                DepthDecimetres = (int)Math.Round(NumberExact(c, "depth", at, 10, 2, 30) * 10, MidpointRounding.ToEven),
                FeeCentsPerPassenger = c.ContainsKey("fee") ? Cents(c, "fee", at) : 800,
            };
            return spec;
        }

        /// <summary>
        /// A type's <c>attraction</c> (issue #308, <see cref="AttractionSpec"/>): what draws hotel guests to it.
        /// <code>
        /// attraction = { kind = "museum", points = 60, capacity = 1500,   -- landmark, museum, park, beach, venue, other; draw; visitors a day
        ///   hours = { open = 10, close = 18, days = "tue-sun" },          -- optional; default 09:00 to 18:00 daily
        ///   ticket = 8, stay = 120, outdoor = false }                     -- euros; minutes; open air
        /// </code>
        /// </summary>
        static AttractionSpec ReadAttraction(object value, string where)
        {
            if (!(value is IDictionary<string, object> a)) throw new ContentException($"{where}: 'attraction' must be a table");
            string at = $"{where}: attraction";
            string kindText = String(a, "kind", at, "other");
            if (!AttractionSpec.TryParseKind(kindText, out AttractionKind kind))
                throw new ContentException($"{at}: kind '{kindText}' must be landmark, museum, park, beach, venue or other");
            var spec = new AttractionSpec
            {
                Kind = kind,
                Points = (int)Number(a, "points", at, 0, 1, AttractionSpec.MaxPoints),
                CapacityPerDay = (int)Number(a, "capacity", at, 1000, 1, 1_000_000),
                TicketCents = Cents(a, "ticket", at),
                StayMinutes = (int)Number(a, "stay", at, 90, 15, 12 * 60),
                Outdoor = kind == AttractionKind.Park || kind == AttractionKind.Beach || kind == AttractionKind.Landmark,
            };
            if (!a.ContainsKey("points")) throw new ContentException($"{at}: 'points' is needed");
            if (a.TryGetValue("outdoor", out object outdoor) && outdoor != null)
            {
                if (!(outdoor is bool b)) throw new ContentException($"{at}: 'outdoor' must be true or false");
                spec.Outdoor = b;
            }

            if (a.TryGetValue("hours", out object hoursValue) && hoursValue != null)
            {
                if (!(hoursValue is IDictionary<string, object> h)) throw new ContentException($"{at}: 'hours' must be a table");
                // Hours of the day, decimals for minutes (8.5 is 08:30); a close at or before the open is after midnight.
                int open = (int)Math.Round(NumberExact(h, "open", at, 9, 0, 23.99) * 60, MidpointRounding.ToEven);
                int close = (int)Math.Round(NumberExact(h, "close", at, 18, 0, 24) * 60, MidpointRounding.ToEven);
                string dayText = String(h, "days", at, "daily");
                if (!OpeningHours.TryParseDays(dayText, out byte days))
                    throw new ContentException($"{at}: 'days' must be like \"daily\", \"weekdays\", \"mon-sat\" or \"fri,sat\", not \"{dayText}\"");
                if (open >= OpeningHours.MinutesPerDay) open = OpeningHours.MinutesPerDay - 1;
                if ((close == 0 ? OpeningHours.MinutesPerDay : close) == open) throw new ContentException($"{at}: it cannot close when it opens");
                spec.Hours = new OpeningHours(open, close, days);
            }

            return spec;
        }

        static readonly string[] s_StaffSkills = { "basic", "skilled", "professional", "expert" };

        /// <summary>
        /// A type's <c>staff_skills = { basic = 0.2, skilled = 0.4, professional = 0.3, expert = 0.1 }</c>
        /// (issue #299): shares of its staff by skill level, adding up to 1;
        /// levels left out have none. Thousandths, the last rounding put on the largest share.
        /// </summary>
        static int[] StaffSkills(object value, string at)
        {
            if (!(value is IDictionary<string, object> table)) throw new ContentException($"{at}: 'staff_skills' must be a table of level = share");
            var mix = new int[s_StaffSkills.Length];
            foreach (string key in table.Keys)
            {
                int level = Array.IndexOf(s_StaffSkills, key);
                if (level < 0) throw new ContentException($"{at}: '{key}' is not a skill level (basic, skilled, professional, expert)");
                if (!(table[key] is double d) || double.IsNaN(d) || d < 0 || d > 1) throw new ContentException($"{at}: staff skill '{key}' must be a share from 0 to 1");
                mix[level] = (int)Math.Round(d * 1000, MidpointRounding.ToEven);
            }

            int sum = mix.Sum();
            if (sum < 990 || sum > 1010) throw new ContentException($"{at}: 'staff_skills' must add up to 1");
            int largest = 0;
            for (int i = 1; i < mix.Length; i++)
            {
                if (mix[i] > mix[largest]) largest = i;
            }

            mix[largest] += 1000 - sum;
            return mix;
        }

        static readonly string[] s_Weekdays = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };

        /// <summary>
        /// One entry of a venue's <c>events</c> (issue #295, <see cref="SportsEventSpec"/>):
        /// <code>
        /// { kind = "match", name = "Home match", days = { "sat", "sun" }, every = 2,   -- weekdays; one week in every
        ///   start = "16:00", duration = 110, seats = 30000,   -- kick-off; minutes; spectators at most
        ///   draw = 40, visitors = 35,          -- per thousand residents in the catchment who go; per cent of seats from outside
        ///   ticket = 18, cost = 25000,         -- a ticket; the city's cost of each event
        ///   season = { 8, 5 }, outdoor = true, catchment = 0 }   -- months (optional); open air; metres, 0 the whole city
        /// </code>
        /// </summary>
        static SportsEventSpec ReadEvent(IDictionary<string, object> e, string where)
        {
            string kind = String(e, "kind", where, "match");
            string at = $"{where}: event '{kind}'";
            var spec = new SportsEventSpec
            {
                Kind = kind,
                Name = String(e, "name", at, kind),
                EveryWeeks = (int)Number(e, "every", at, 1, 1, 52),
                StartMinute = Clock(String(e, "start", at, "15:00"), at),
                DurationMinutes = (int)Number(e, "duration", at, 120, 15, 12 * 60),
                Seats = (int)Number(e, "seats", at, 0, 1, 200_000),
                DrawPermille = (int)Number(e, "draw", at, 20, 0, 1000),
                VisitorsPercent = (int)Number(e, "visitors", at, 0, 0, 100),
                TicketCents = Cents(e, "ticket", at),
                CostCents = Cents(e, "cost", at),
                CatchmentMetres = (int)Number(e, "catchment", at, 0, 0, 200_000),
            };

            if (!e.TryGetValue("seats", out object seats) || seats == null) throw new ContentException($"{at}: 'seats' is needed");
            if (e.TryGetValue("outdoor", out object outdoor) && outdoor != null)
            {
                if (!(outdoor is bool b)) throw new ContentException($"{at}: 'outdoor' must be true or false");
                spec.Outdoor = b;
            }

            if (e.TryGetValue("days", out object days) && days != null)
            {
                if (!(days is IList<object> list) || list.Count == 0) throw new ContentException($"{at}: 'days' must be a list of weekdays (mon ... sun)");
                spec.DaysMask = 0;
                foreach (object d in list)
                {
                    int index = d is string name ? Array.IndexOf(s_Weekdays, name) : -1;
                    if (index < 0) throw new ContentException($"{at}: '{d}' is not a weekday (mon, tue, wed, thu, fri, sat, sun)");
                    spec.DaysMask |= 1 << index;
                }
            }

            if (e.TryGetValue("season", out object season) && season != null)
            {
                if (!(season is IList<object> months) || months.Count != 2 || !(months[0] is double from) || !(months[1] is double to)
                    || from < 1 || from > 12 || to < 1 || to > 12 || from != Math.Floor(from) || to != Math.Floor(to))
                    throw new ContentException($"{at}: 'season' must be {{ first month, last month }}, 1 to 12");
                spec.SeasonFrom = (int)from;
                spec.SeasonTo = (int)to;
            }

            string bad = spec.Check("?");
            if (bad != null) throw new ContentException($"{where}: {bad.Replace("service '?': ", string.Empty)}");
            return spec;
        }

        /// <summary>"HH:MM" to minutes after midnight.</summary>
        static int Clock(string text, string where)
        {
            string[] parts = text.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int h)
                && int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int m)
                && h >= 0 && h < 24 && m >= 0 && m < 60 && parts[1].Length == 2)
                return h * 60 + m;
            throw new ContentException($"{where}: 'start' must be a time, \"HH:MM\"");
        }

        /// <summary>A number from <paramref name="min"/> to <paramref name="max"/>, to the centimetre (or tenth of a km/h), not rounded to a whole.</summary>
        static double NumberExact(IDictionary<string, object> t, string key, string where, double fallback, double min, double max)
        {
            if (!t.TryGetValue(key, out object v) || v == null) return fallback;
            if (!(v is double d) || double.IsNaN(d) || double.IsInfinity(d)) throw new ContentException($"{where}: '{key}' must be a number");
            d = Math.Round(d, 2, MidpointRounding.ToEven);
            if (d < min || d > max) throw new ContentException($"{where}: '{key}' must be from {min} to {max}");
            return d;
        }

        static ServiceDemand Demand(string text, string where)
        {
            switch (text)
            {
                case "residents": return ServiceDemand.Residents;
                case "households": return ServiceDemand.Households;
                case "pupils": return ServiceDemand.Pupils;
                case "students": return ServiceDemand.Students;
                case "infants": return ServiceDemand.Infants;
                case "primary_pupils": return ServiceDemand.PrimaryPupils;
                case "secondary_pupils": return ServiceDemand.SecondaryPupils;
                case "cases": return ServiceDemand.Cases;
                case "inmates": return ServiceDemand.Inmates;
                case "mail": return ServiceDemand.Mail;
                case "graves": return ServiceDemand.Graves;
                case "cremations": return ServiceDemand.Cremations;
                case "waste": return ServiceDemand.Waste;
                case "evacuees": return ServiceDemand.Evacuees;
                default: throw new ContentException($"{where}: demand '{text}' must be residents, households, pupils, primary_pupils, secondary_pupils, infants, students, cases, inmates, mail, graves, cremations, waste or evacuees");
            }
        }

        static ServiceTravel Travel(string text, string where)
        {
            switch (text)
            {
                case "auto": return ServiceTravel.Auto;
                case "walk": return ServiceTravel.Walk;
                case "drive": return ServiceTravel.Drive;
                default: throw new ContentException($"{where}: travel '{text}' must be walk, drive or auto");
            }
        }

        static IEnumerable<IDictionary<string, object>> List(IDictionary<string, object> root, string key, string where)
        {
            if (!root.TryGetValue(key, out object v) || v == null) yield break;
            if (!(v is IList<object> list)) throw new ContentException($"{where}: '{key}' must be a list of tables");
            foreach (object item in list)
            {
                if (!(item is IDictionary<string, object> t)) throw new ContentException($"{where}: '{key}' must be a list of tables");
                yield return t;
            }
        }

        static string String(IDictionary<string, object> t, string key, string where)
        {
            if (!t.TryGetValue(key, out object v) || !(v is string s) || s.Length == 0)
                throw new ContentException($"{where}: '{key}' must be a non-empty string");
            return s;
        }

        static string String(IDictionary<string, object> t, string key, string where, string fallback) =>
            t.TryGetValue(key, out object v) && v != null ? String(t, key, where) : fallback;

        static double Number(IDictionary<string, object> t, string key, string where, double fallback, double min, double max)
        {
            if (!t.TryGetValue(key, out object v) || v == null) return fallback;
            if (!(v is double d) || double.IsNaN(d) || double.IsInfinity(d)) throw new ContentException($"{where}: '{key}' must be a number");
            d = Math.Round(d, MidpointRounding.ToEven);
            if (d < min || d > max) throw new ContentException($"{where}: '{key}' must be from {min} to {max}");
            return d;
        }

        static long Cents(IDictionary<string, object> t, string key, string where)
        {
            if (!t.TryGetValue(key, out object v) || v == null) return 0;
            if (!(v is double d) || double.IsNaN(d) || d < 0 || d > 1e12) throw new ContentException($"{where}: '{key}' must be an amount from 0");
            return (long)Math.Round(d * 100, MidpointRounding.ToEven);
        }
    }
}
