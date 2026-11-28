using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// An asset's tourism role (#418), its <c>[attraction]</c> section:
    /// whether people come to visit it, and on what terms. Any asset type
    /// can have one, beside its other roles ([structure] for the networks a
    /// bridge carries, [broadcast] for a transmitter). Without the section a
    /// landmark keeps the size-based guess (<see cref="AttractionSpec.ForLandmark"/>)
    /// and other assets are no attraction, so existing packages do not change.
    /// <code>
    /// [attraction]
    /// kind = "landmark"      # landmark, museum, park, beach, venue, other
    /// points = 120           # how much it draws, 1 to 1000; or "auto": from its size, as a landmark's
    /// capacity = 3000        # visitors a day
    /// open = 9.5             # hours of the day; decimals for minutes
    /// close = 23
    /// days = "daily"         # "weekdays", "mon-sat", "fri,sat", ...
    /// ticket = 12.5          # euros; 0 or left out: free
    /// stay = 90              # minutes
    /// outdoor = true         # bad weather keeps some visitors away
    ///
    /// [attraction]           # or: not open to visitors
    /// none = true
    /// </code>
    /// </summary>
    public sealed class AssetAttraction
    {
        /// <summary>Not an attraction at all (a tower closed to the public): <c>none = true</c>.</summary>
        public bool None;

        /// <summary><c>points = "auto"</c>: the points of the size-based guess, with the other terms as declared.</summary>
        public bool AutoPoints;

        /// <summary>The declared terms (Points 0 when <see cref="AutoPoints"/>); null when <see cref="None"/>.</summary>
        public AttractionSpec Spec;

        /// <summary>
        /// What draws visitors to an asset: its declared attraction, none when
        /// it opts out, else for a landmark the size-based guess, else null.
        /// </summary>
        public static AttractionSpec Of(AssetDefinition asset)
        {
            if (asset == null) return null;
            AssetAttraction declared = asset.Attraction;
            if (declared == null)
            {
                return asset.Type == BuildingType.Landmark ? Guess(asset) : null;
            }

            if (declared.None || declared.Spec == null) return null;
            AttractionSpec s = declared.Spec;
            return new AttractionSpec
            {
                Kind = s.Kind,
                Points = declared.AutoPoints ? Guess(asset).Points : s.Points,
                CapacityPerDay = s.CapacityPerDay,
                Hours = s.Hours,
                TicketCents = s.TicketCents,
                StayMinutes = s.StayMinutes,
                Outdoor = s.Outdoor,
                Owner = s.Owner,
                ClosesInStorms = s.ClosesInStorms,
            };
        }

        static AttractionSpec Guess(AssetDefinition a) =>
            AttractionSpec.ForLandmark(a.HeightMetres, a.WidthMetres, a.DepthMetres, !string.IsNullOrEmpty(a.RealName));

        static readonly string[] s_DayKeys = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };

        /// <summary>Reads the <c>[attraction]</c> table; throws <see cref="ModException"/> with the reason.</summary>
        public static AssetAttraction Read(string id, Dictionary<string, object> t)
        {
            string at = $"{id}: [attraction]";
            if (t.TryGetValue("none", out object none))
            {
                if (!(none is bool b)) throw new ModException($"{at} none must be true or false");
                if (b)
                {
                    if (t.Count > 1) throw new ModException($"{at} with none = true takes nothing else");
                    return new AssetAttraction { None = true };
                }
            }

            string kindText = t.TryGetValue("kind", out object k) ? k as string ?? throw new ModException($"{at} kind must be a string") : "landmark";
            if (!AttractionSpec.TryParseKind(kindText, out AttractionKind kind))
            {
                throw new ModException($"{at} kind \"{kindText}\" must be landmark, museum, park, beach, venue or other");
            }

            var result = new AssetAttraction();
            var spec = new AttractionSpec
            {
                Kind = kind,
                Outdoor = kind == AttractionKind.Park || kind == AttractionKind.Beach || kind == AttractionKind.Landmark,
            };
            if (!t.TryGetValue("points", out object points)) throw new ModException($"{at} needs points (1 to {AttractionSpec.MaxPoints}, or \"auto\")");
            if (points is string p)
            {
                if (p != "auto") throw new ModException($"{at} points is a number or \"auto\", not \"{p}\"");
                result.AutoPoints = true;
                spec.Points = 0;
            }
            else
            {
                spec.Points = (int)Whole(at, t, "points", 0, 1, AttractionSpec.MaxPoints);
            }

            spec.CapacityPerDay = (int)Whole(at, t, "capacity", 1000, 1, 1_000_000);
            spec.StayMinutes = (int)Whole(at, t, "stay", 90, 15, 12 * 60);
            double ticket = Number(at, t, "ticket", 0, 0, 100_000);
            spec.TicketCents = (long)Math.Round(ticket * 100, MidpointRounding.ToEven);
            if (t.TryGetValue("outdoor", out object outdoor))
            {
                spec.Outdoor = outdoor is bool o ? o : throw new ModException($"{at} outdoor must be true or false");
            }

            if (t.TryGetValue("storm_closes", out object storm))
            {
                spec.ClosesInStorms = storm is bool sc ? sc : throw new ModException($"{at} storm_closes must be true or false");
            }

            spec.Owner = ReadOwner(at, t, AttractionOwner.Municipal);

            if (t.ContainsKey("open") || t.ContainsKey("close") || t.ContainsKey("days"))
            {
                int open = (int)Math.Round(Number(at, t, "open", 9, 0, 23.99) * 60, MidpointRounding.ToEven);
                int close = (int)Math.Round(Number(at, t, "close", 18, 0, 24) * 60, MidpointRounding.ToEven);
                string dayText = t.TryGetValue("days", out object d) ? d as string ?? throw new ModException($"{at} days must be a string") : "daily";
                if (!OpeningHours.TryParseDays(dayText, out byte days))
                {
                    throw new ModException($"{at} days must be like \"daily\", \"weekdays\", \"mon-sat\" or \"fri,sat\", not \"{dayText}\"");
                }

                if (open >= OpeningHours.MinutesPerDay) open = OpeningHours.MinutesPerDay - 1;
                if ((close == 0 ? OpeningHours.MinutesPerDay : close) == open) throw new ModException($"{at} cannot close when it opens");
                spec.Hours = new OpeningHours(open, close, days);
            }

            result.Spec = spec;
            return result;
        }

        public void Write(TomlWriter w)
        {
            w.Table("attraction");
            if (None || Spec == null)
            {
                w.Set("none", true);
                return;
            }

            AttractionSpec s = Spec;
            w.Set("kind", KindKey(s.Kind));
            if (AutoPoints) w.Set("points", "auto");
            else w.Set("points", s.Points);
            w.Set("capacity", s.CapacityPerDay);
            w.Set("open", s.Hours.OpenMinute / 60.0);
            w.Set("close", s.Hours.CloseMinute / 60.0);
            w.Set("days", DaysText(s.Hours.Days));
            if (s.TicketCents > 0) w.Set("ticket", s.TicketCents / 100.0);
            w.Set("stay", s.StayMinutes);
            w.Set("outdoor", s.Outdoor);
            if (s.ClosesInStorms) w.Set("storm_closes", true);
            if (s.Owner != AttractionOwner.Municipal) w.Set("owner", OwnerKey(s.Owner));
        }

        static readonly string[] s_Owners = { "municipal", "state", "private" };

        internal static string OwnerKey(AttractionOwner owner) => s_Owners[(int)owner];

        internal static AttractionOwner ReadOwner(string at, Dictionary<string, object> t, AttractionOwner fallback)
        {
            if (!t.TryGetValue("owner", out object v)) return fallback;
            int i = v is string text ? Array.IndexOf(s_Owners, text) : -1;
            if (i < 0) throw new ModException($"{at} owner must be \"municipal\", \"state\" or \"private\"");
            return (AttractionOwner)i;
        }

        static string KindKey(AttractionKind kind) => kind.ToString().ToLowerInvariant();

        static string DaysText(byte days)
        {
            if (days == OpeningHours.EveryDay) return "daily";
            return string.Join(",", Enumerable.Range(0, 7).Where(i => (days & (1 << i)) != 0).Select(i => s_DayKeys[i]));
        }

        internal static double Number(string at, Dictionary<string, object> t, string key, double fallback, double min, double max)
        {
            if (!t.TryGetValue(key, out object v)) return fallback;
            double d;
            switch (v)
            {
                case long l: d = l; break;
                case int i: d = i; break;
                case double x: d = x; break;
                default: throw new ModException($"{at} {key} must be a number");
            }

            if (double.IsNaN(d) || d < min || d > max)
            {
                throw new ModException($"{at} {key} must be {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}");
            }

            return d;
        }

        static long Whole(string at, Dictionary<string, object> t, string key, long fallback, long min, long max)
        {
            double d = Number(at, t, key, fallback, min, max);
            if (d != Math.Floor(d)) throw new ModException($"{at} {key} must be a whole number");
            return (long)d;
        }

        /// <summary>
        /// Of a day's tickets (<see cref="People.TourismPlan.TicketsByAttraction"/>),
        /// those the city's budget takes: the municipal attractions' (#418). The
        /// state's and private owners' tickets are theirs.
        /// </summary>
        public static long CityTicketCents(IReadOnlyDictionary<long, long> ticketsByAttraction, IEnumerable<People.Attraction> attractions)
        {
            if (ticketsByAttraction == null || attractions == null) return 0;
            long total = 0;
            var counted = new HashSet<long>();
            foreach (People.Attraction a in attractions)
            {
                if (a.Spec == null || a.Spec.Owner != AttractionOwner.Municipal || !counted.Add(a.Key)) continue;
                if (ticketsByAttraction.TryGetValue(a.Key, out long cents)) total += cents;
            }

            return total;
        }

        /// <summary>
        /// Whether a point on the map lies on an asset's footprint: a
        /// rectangle <paramref name="width"/> by <paramref name="depth"/> about
        /// its position, turned <paramref name="yawDegrees"/> clockwise from north.
        /// </summary>
        public static bool OnFootprint(double x, double z, double width, double depth, double yawDegrees, double px, double pz)
        {
            double yaw = yawDegrees * Math.PI / 180.0;
            double dx = px - x, dz = pz - z;
            // Into the model's axes: +Z its front.
            double along = dx * Math.Sin(yaw) + dz * Math.Cos(yaw);
            double across = dx * Math.Cos(yaw) - dz * Math.Sin(yaw);
            return Math.Abs(across) <= width / 2 && Math.Abs(along) <= depth / 2;
        }
    }

    /// <summary>What a business inside an asset is (#418, <see cref="AssetCommerce"/>).</summary>
    public enum CommerceKind : byte
    {
        Restaurant,
        Cafe,
        Bar,
        Shop,
    }

    /// <summary>One business unit inside an asset: what it is for and its floor area.</summary>
    public readonly struct CommerceUnitSpec
    {
        public readonly CommerceKind Kind;
        public readonly int FloorAreaM2;

        public CommerceUnitSpec(CommerceKind kind, int floorAreaM2)
        {
            Kind = kind;
            FloorAreaM2 = floorAreaM2;
        }
    }

    /// <summary>
    /// An asset's commercial role (#418), its <c>[commerce]</c> section:
    /// premises inside it (a restaurant on a tower's deck, a café and a shop
    /// in a bridge's tower) that the economy lets to firms like any shop
    /// unit, whose customers are the tourists and residents nearby. Any
    /// asset type can have one.
    /// <code>
    /// [commerce]
    /// kinds = ["restaurant", "shop"]   # restaurant, cafe, bar, shop: one unit each
    /// floor_area_m2 = [400, 150]       # each unit's floor
    /// owner = "private"                # who lets them: municipal (the rents are the city's), state or private
    /// </code>
    /// </summary>
    public sealed class AssetCommerce
    {
        /// <summary>Most units one asset may have.</summary>
        public const int MaxUnits = 32;

        public readonly List<CommerceUnitSpec> Units = new List<CommerceUnitSpec>();

        public AttractionOwner Owner = AttractionOwner.Private;

        static readonly string[] s_Kinds = { "restaurant", "cafe", "bar", "shop" };

        public static string KindKey(CommerceKind kind) => s_Kinds[(int)kind];

        public static AssetCommerce Read(string id, Dictionary<string, object> t)
        {
            string at = $"{id}: [commerce]";
            if (!t.TryGetValue("kinds", out object k) || !(k is List<object> kinds) || kinds.Count == 0)
            {
                throw new ModException($"{at} needs kinds, a list of restaurant, cafe, bar or shop");
            }

            if (!t.TryGetValue("floor_area_m2", out object a) || !(a is List<object> areas) || areas.Count != kinds.Count)
            {
                throw new ModException($"{at} needs floor_area_m2, one floor area for each of its kinds");
            }

            if (kinds.Count > MaxUnits) throw new ModException($"{at} has more than {MaxUnits} units");
            var commerce = new AssetCommerce { Owner = AssetAttraction.ReadOwner(at, t, AttractionOwner.Private) };
            for (int i = 0; i < kinds.Count; i++)
            {
                int kind = kinds[i] is string s ? Array.IndexOf(s_Kinds, s) : -1;
                if (kind < 0) throw new ModException($"{at} kind \"{kinds[i]}\" must be restaurant, cafe, bar or shop");
                double area = areas[i] is long l ? l : areas[i] is double d ? d : -1;
                if (double.IsNaN(area) || area < 10 || area > 100_000 || area != Math.Floor(area))
                {
                    throw new ModException($"{at} floor_area_m2 must be whole square metres, 10 to 100000");
                }

                commerce.Units.Add(new CommerceUnitSpec((CommerceKind)kind, (int)area));
            }

            return commerce;
        }

        public void Write(TomlWriter w)
        {
            w.Table("commerce");
            w.Set("kinds", Units.Select(u => KindKey(u.Kind)));
            w.Set("floor_area_m2", Units.Select(u => (long)u.FloorAreaM2));
            if (Owner != AttractionOwner.Private) w.Set("owner", AssetAttraction.OwnerKey(Owner));
        }
    }
}
