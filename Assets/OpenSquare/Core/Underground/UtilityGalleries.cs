using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;

namespace OpenSquare.Core.Underground
{
    /// <summary>
    /// A kind of utility gallery: a walk-through concrete box under the street
    /// ("galeria técnica"), with cable trays on its walls and pipes on
    /// brackets, so lines can be laid, inspected and replaced without digging
    /// the street up again.
    /// </summary>
    public sealed class GalleryType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>Clear width and height inside, metres (a walkway down the middle, lines on both sides).</summary>
        public float InnerWidth;
        public float InnerHeight;

        /// <summary>Thickness of the walls, roof and floor slab, metres.</summary>
        public float Wall = 0.3f;

        /// <summary>Room for lines, in the units of <see cref="UtilityGalleries.Space"/> (a cable tray or a small pipe each).</summary>
        public int Space;

        /// <summary>Has a separate, ventilated cell where gas mains may run.</summary>
        public bool GasCell;

        /// <summary>Takes trunk mains and district heating pipes over 300 mm.</summary>
        public bool LargePipes;

        /// <summary>Building cost per metre in soil at the usual cover, euro cents (excavation, shoring, the box, ventilation, lighting, drainage, access shafts).</summary>
        public long CostCentsPerMetre;

        /// <summary>Its place in the menu, lowest first (types with the same place keep the order they were read in).</summary>
        public int Order = 1000;

        public float OuterWidth => InnerWidth + 2f * Wall;
        public float OuterHeight => InnerHeight + 2f * Wall;
    }

    /// <summary>
    /// Utility galleries: walk-through tunnels for pipes and cables, placed on
    /// their own (usually under a street) and dug as cut and cover. A drawn
    /// buried line whose two ends lie on a gallery's axis runs inside it: it
    /// costs a fraction of a trench, takes no ground of its own and is not in
    /// anyone's way, as long as the gallery has room and takes that kind of
    /// line. Sewers and storm drains need their fall and stay in the ground;
    /// gas only in a gallery with a cell of its own. Plain arithmetic, the same
    /// on every machine.
    /// </summary>
    public static class UtilityGalleries
    {
        /// <summary>Ground over the roof, metres.</summary>
        public const float Cover = 1.0f;

        /// <summary>Shortest gallery that may be built, metres.</summary>
        public const float MinLength = 10f;

        /// <summary>A line end this close to a gallery's axis (and between its ends) is in it, metres.</summary>
        public const float Reach = 3f;

        /// <summary>A line laid in a gallery costs this share of the same line in a trench, percent (no trench, no road reinstatement).</summary>
        public const int LineCostPercent = 35;

        /// <summary>Yearly upkeep, basis points of the building cost: lighting, forced ventilation, drainage pumps, inspections.</summary>
        public const int UpkeepBpPerYear = 150;

        /// <summary>Pieces a gallery is cut into so it follows the ground, metres.</summary>
        public const float Piece = 10f;

        /// <summary>The galleries in play, smallest first: the base game's, or what the packages define (<see cref="Use"/>).</summary>
        public static IReadOnlyList<GalleryType> Types => s_Types;

        /// <summary>The base game's galleries, a copy of <c>utilities/underground.lua</c> in <c>core.utilities</c> (a test checks they agree).</summary>
        public static readonly IReadOnlyList<GalleryType> BuiltInTypes = new[]
        {
            new GalleryType
            {
                Id = "gallery.compact", Name = Translations.Mark("Compact utility gallery"), Order = 20,
                InnerWidth = 1.8f, InnerHeight = 2.1f, Space = 8, CostCentsPerMetre = 350_000,
            },
            new GalleryType
            {
                Id = "gallery.standard", Name = Translations.Mark("Utility gallery"), Order = 10,
                InnerWidth = 2.4f, InnerHeight = 2.5f, Space = 14, LargePipes = true, CostCentsPerMetre = 550_000,
            },
            new GalleryType
            {
                Id = "gallery.twin", Name = Translations.Mark("Twin-cell utility gallery"), Order = 30,
                InnerWidth = 4.2f, InnerHeight = 2.6f, Space = 22, LargePipes = true, GasCell = true, CostCentsPerMetre = 850_000,
            },
        };

        static IReadOnlyList<GalleryType> s_Types = BuiltInTypes;

        /// <summary>Puts the galleries packages define in play; none at all leaves the built-in ones.</summary>
        public static void Use(IReadOnlyList<GalleryType> types) => s_Types = types == null || types.Count == 0 ? BuiltInTypes : types;

        /// <summary>Back to the built-in galleries.</summary>
        public static void UseBuiltIn() => s_Types = BuiltInTypes;

        /// <summary>The ids of the galleries in the order the menu lists them (by <see cref="GalleryType.Order"/>, then as read).</summary>
        public static List<string> MenuOrder()
        {
            var sorted = new List<GalleryType>(s_Types);
            // A stable sort: List.Sort is not, so compare the read order too.
            sorted.Sort((x, y) =>
            {
                int c = x.Order.CompareTo(y.Order);
                return c != 0 ? c : IndexIn(s_Types, x).CompareTo(IndexIn(s_Types, y));
            });
            var ids = new List<string>(sorted.Count);
            foreach (GalleryType t in sorted) ids.Add(t.Id);
            return ids;
        }

        static int IndexIn(IReadOnlyList<GalleryType> list, GalleryType t)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], t)) return i;
            }

            return -1;
        }

        public static GalleryType Type(string id)
        {
            foreach (GalleryType t in s_Types)
            {
                if (t.Id == id)
                {
                    return t;
                }
            }

            return null;
        }

        /// <summary>
        /// Room a line takes in a gallery: 1 for a cable (2 for high voltage),
        /// 2 to 4 for a water main by size, 3 or 4 for a pair of district
        /// heating pipes, 2 for a gas main. 0 for what never goes in one
        /// (sewers, storm drains, radio). <paramref name="rating"/> as in
        /// <c>UndergroundModule.Rating</c>.
        /// </summary>
        public static int Space(UtilityKind kind, ushort rating) => kind switch
        {
            UtilityKind.Power => rating >= 600 ? 2 : 1,
            UtilityKind.Fibre or UtilityKind.Copper or UtilityKind.Coax => 1,
            UtilityKind.Water => rating <= 200 ? 2 : rating <= 400 ? 3 : 4,
            UtilityKind.Heating => rating <= 200 ? 3 : 4,
            UtilityKind.Gas => 2,
            _ => 0,
        };

        /// <summary>
        /// Why this kind of line cannot run in this kind of gallery (English,
        /// marked for translation), or null when it can. Room is checked apart
        /// (<see cref="Fits"/>).
        /// </summary>
        public static string Refusal(GalleryType type, UtilityKind kind, ushort rating)
        {
            if (type == null)
            {
                return Translations.Mark("Unknown gallery type.");
            }

            if (kind == UtilityKind.Sewage || kind == UtilityKind.Storm)
            {
                return Translations.Mark("Sewers and storm drains need their fall: they stay in the ground.");
            }

            if (Space(kind, rating) <= 0)
            {
                return Translations.Mark("Does not run in a utility gallery.");
            }

            if (kind == UtilityKind.Gas && !type.GasCell)
            {
                return Translations.Mark("Gas runs only in a gallery with a cell of its own.");
            }

            if ((kind == UtilityKind.Water || kind == UtilityKind.Heating) && rating > 300 && !type.LargePipes)
            {
                return Translations.Mark("Too big for this gallery.");
            }

            return null;
        }

        /// <summary>Whether a line taking <paramref name="space"/> fits beside what already takes <paramref name="used"/>.</summary>
        public static bool Fits(GalleryType type, int used, int space) => type != null && space > 0 && used + space <= type.Space;

        /// <summary>Cost multiplier of the ground, percent: rock is slower to dig and needs blasting or breaking.</summary>
        public static int GroundPercent(DigClass ground) => ground switch
        {
            DigClass.SoftRock => 140,
            DigClass.HardRock => 200,
            _ => 100,
        };

        /// <summary>Building cost of <paramref name="length"/> metres of gallery in <paramref name="ground"/>, cents.</summary>
        public static long CostCents(GalleryType type, float length, DigClass ground)
        {
            if (type == null || length <= 0f)
            {
                return 0;
            }

            return (long)Math.Round(type.CostCentsPerMetre * (double)length) * GroundPercent(ground) / 100;
        }

        /// <summary>Yearly upkeep of a gallery that cost <paramref name="buildCents"/>, cents.</summary>
        public static long UpkeepCentsPerYear(long buildCents) => buildCents * UpkeepBpPerYear / 10_000;

        /// <summary>What a line costs laid in a gallery, given its price in a trench, cents.</summary>
        public static long LineCostCents(long trenchCents) => trenchCents * LineCostPercent / 100;

        /// <summary>
        /// Whether a line from <paramref name="p"/> to <paramref name="q"/>
        /// (ground plane) runs along the gallery from <paramref name="a"/> to
        /// <paramref name="b"/>: both its ends within <paramref name="reach"/> of
        /// the gallery's axis and between the gallery's ends.
        /// </summary>
        public static bool Holds(Vector2 a, Vector2 b, Vector2 p, Vector2 q, float reach = Reach) =>
            OnAxis(a, b, p, reach) && OnAxis(a, b, q, reach) && Vector2.DistanceSquared(p, q) > 1e-4f;

        /// <summary>Whether p lies within <paramref name="reach"/> of the segment from a to b, its foot between them.</summary>
        public static bool OnAxis(Vector2 a, Vector2 b, Vector2 p, float reach = Reach)
        {
            Vector2 ab = b - a;
            float len = ab.LengthSquared();
            if (len < 1e-6f)
            {
                return false;
            }

            float t = Vector2.Dot(p - a, ab) / len;
            float slack = reach / (float)Math.Sqrt(len);
            if (t < -slack || t > 1f + slack)
            {
                return false;
            }

            Vector2 foot = a + ab * Math.Max(0f, Math.Min(1f, t));
            return Vector2.DistanceSquared(p, foot) <= reach * reach;
        }

        /// <summary>
        /// The clearance envelope of a gallery from <paramref name="a"/> to
        /// <paramref name="b"/> (map metres, y ignored): boxes in pieces of about
        /// <see cref="Piece"/> metres, each with its roof <see cref="Cover"/>
        /// below the ground (<paramref name="surface"/> gives its height at x, z;
        /// null keeps the heights of a and b).
        /// </summary>
        public static List<UndergroundVolume> Volumes(UndergroundOwner owner, GalleryType type, Vector3 a, Vector3 b,
            Func<float, float, float> surface, List<UndergroundVolume> into = null)
        {
            into ??= new List<UndergroundVolume>();
            if (type == null)
            {
                return into;
            }

            float halfHeight = type.OuterHeight * 0.5f;
            float drop = Cover + halfHeight;
            float length = new Vector2(b.X - a.X, b.Z - a.Z).Length();
            int steps = Math.Max(1, (int)Math.Ceiling(length / Piece));
            Vector3 previous = Axis(a, b, 0f, drop, surface);
            for (int s = 1; s <= steps; s++)
            {
                Vector3 p = Axis(a, b, s / (float)steps, drop, surface);
                into.Add(new UndergroundVolume(owner, previous, p, type.OuterWidth * 0.5f, halfHeight));
                previous = p;
            }

            return into;
        }

        static Vector3 Axis(Vector3 a, Vector3 b, float t, float drop, Func<float, float, float> surface)
        {
            Vector3 p = Vector3.Lerp(a, b, t);
            float ground = surface != null ? surface(p.X, p.Z) : p.Y;
            return new Vector3(p.X, ground - drop, p.Z);
        }

        /// <summary>Depth below the ground of a gallery's floor, metres.</summary>
        public static float FloorDepth(GalleryType type) => type == null ? 0f : Cover + type.OuterHeight;
    }
}
