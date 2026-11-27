using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>A kind of public street lift the player places (<see cref="StreetLifts"/>).</summary>
    public sealed class StreetLiftType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>The model, as &lt;package id&gt;/&lt;asset id&gt;; a placeholder tower is drawn until one exists.</summary>
        public string AssetId;

        /// <summary>Cabins in the shaft. Two run counterbalanced: one goes up as the other comes down.</summary>
        public int Cabins;

        /// <summary>People a cabin carries.</summary>
        public int CabinCapacity;

        /// <summary>Running speed in the shaft, metres per second.</summary>
        public float SpeedMs;

        /// <summary>Doors, getting out and getting in at each landing, seconds.</summary>
        public float DwellSeconds;

        /// <summary>The highest climb the shaft can make, metres.</summary>
        public float MaxRise;

        /// <summary>The longest footbridge from the top of the shaft to the upper street, metres.</summary>
        public float MaxBridge;

        /// <summary>Tower footprint across and along, metres.</summary>
        public float Width;
        public float Depth;

        /// <summary>Building price: the base (machinery, cabins, landings), per metre of rise (the shaft and its structure), per metre of footbridge, cents.</summary>
        public long BaseCents;
        public long PerRiseMetreCents;
        public long PerBridgeMetreCents;

        /// <summary>Running costs a year (attendants, power, inspections and maintenance), as a share of the building price, basis points.</summary>
        public int UpkeepBpPerYear;
    }

    /// <summary>
    /// A placed lift as the walking network sees it: its two landings and the
    /// seconds the crossing takes from one to the other (waiting, riding and
    /// the footbridge), keyed by the lift's persistent id. The lane network
    /// joins each landing to the nearest street corner at its level.
    /// </summary>
    public readonly struct StreetLiftSpan
    {
        public readonly ulong Key;

        /// <summary>Foot of the shaft, on the lower street.</summary>
        public readonly Vector3 Bottom;

        /// <summary>Where the footbridge from the top of the shaft lands, on the upper street.</summary>
        public readonly Vector3 Top;

        /// <summary>From one landing to the other, either way, seconds.</summary>
        public readonly float Seconds;

        public StreetLiftSpan(ulong key, Vector3 bottom, Vector3 top, float seconds)
        {
            Key = key;
            Bottom = bottom;
            Top = top;
            Seconds = seconds;
        }
    }

    /// <summary>
    /// Public street lifts (docs/TRANSIT.md, "Street lifts"): a tower with a
    /// lift shaft on a lower street and a footbridge from its top to an upper
    /// street, as Lisbon's Elevador de Santa Justa links the Baixa to the
    /// Largo do Carmo. They are part of the walking network: people walk to
    /// the foot, wait for a cabin, ride up (or down) and walk over the bridge,
    /// free of charge. Pure arithmetic; the simulation places them
    /// (Simulation/Transport/StreetLiftEditor.cs) and the lane network links
    /// them to the streets (Core/Roads/Lanes/StreetLiftLinks.cs).
    /// </summary>
    public static class StreetLifts
    {
        /// <summary>The least climb worth a lift, metres; below it people take the stairs.</summary>
        public const float MinRise = 4f;

        /// <summary>A landing is linked to the nearest street corner with a sidewalk within this distance, metres (on the map).</summary>
        public const float AnchorReach = 60f;

        /// <summary>... and within this height of the landing, metres, so the foot finds the lower street and the bridge the upper one.</summary>
        public const float AnchorRise = 5f;

        /// <summary>Walking pace on the footbridge and to and from the landings, m/s (the accessibility walking speed).</summary>
        public const float WalkSpeed = 1.3f;

        /// <summary>Getting up to speed and slowing down again, seconds lost on each run over running at full speed.</summary>
        public const float AccelerationSeconds = 3f;

        /// <summary>Machine room and roof over the top landing, metres.</summary>
        public const float Headroom = 6f;

        public static readonly IReadOnlyList<StreetLiftType> Types = new List<StreetLiftType>
        {
            new StreetLiftType
            {
                // After the Elevador de Santa Justa: an iron tower of about 45 m, two cabins counterbalanced, a walkway to the Carmo.
                Id = "lift.tower", Name = Translations.Mark("Street lift tower, two cabins"), AssetId = "core.europe-transit/street-lift-tower",
                Cabins = 2, CabinCapacity = 24, SpeedMs = 1.0f, DwellSeconds = 25f, MaxRise = 50f, MaxBridge = 40f,
                Width = 7f, Depth = 7f,
                BaseCents = 120_000_000, PerRiseMetreCents = 4_000_000, PerBridgeMetreCents = 1_500_000, UpkeepBpPerYear = 600,
            },
            new StreetLiftType
            {
                // A modern public lift in a glass shaft, as the newer lifts up Lisbon's hills.
                Id = "lift.panoramic", Name = Translations.Mark("Panoramic street lift, one cabin"), AssetId = "core.europe-transit/street-lift-panoramic",
                Cabins = 1, CabinCapacity = 16, SpeedMs = 1.6f, DwellSeconds = 15f, MaxRise = 35f, MaxBridge = 20f,
                Width = 4f, Depth = 4f,
                BaseCents = 45_000_000, PerRiseMetreCents = 1_800_000, PerBridgeMetreCents = 1_000_000, UpkeepBpPerYear = 500,
            },
        };

        public static StreetLiftType Type(string id)
        {
            foreach (StreetLiftType t in Types)
            {
                if (t.Id == id)
                {
                    return t;
                }
            }

            return null;
        }

        /// <summary>
        /// Whether two lists of lifts, as the walking network sees them, are the
        /// same lifts in the same order (key, both landings and crossing time,
        /// exactly): the traffic of a world rebuilds its network only when they
        /// are not, whatever other worlds in the process did to their lifts.
        /// </summary>
        public static bool SameSpans(IReadOnlyList<StreetLiftSpan> a, IReadOnlyList<StreetLiftSpan> b)
        {
            int na = a?.Count ?? 0, nb = b?.Count ?? 0;
            if (na != nb)
            {
                return false;
            }

            for (int i = 0; i < na; i++)
            {
                StreetLiftSpan x = a[i], y = b[i];
                if (x.Key != y.Key || x.Bottom != y.Bottom || x.Top != y.Top || x.Seconds != y.Seconds)
                {
                    return false;
                }
            }

            return true;
        }

        // ------------------------------------------------------------ timing

        /// <summary>One run up or down the shaft, doors shut, seconds.</summary>
        public static float RunSeconds(StreetLiftType type, float rise) => Math.Max(0f, rise) / type.SpeedMs + AccelerationSeconds;

        /// <summary>A cabin's round: up, stand at the top, down, stand at the foot, seconds.</summary>
        public static float CycleSeconds(StreetLiftType type, float rise) => 2f * (RunSeconds(type, rise) + type.DwellSeconds);

        /// <summary>Seconds between departures from a landing: the cycle shared between the cabins.</summary>
        public static float HeadwaySeconds(StreetLiftType type, float rise) => CycleSeconds(type, rise) / Math.Max(1, type.Cabins);

        /// <summary>The average wait for a cabin, arriving at random: half the headway.</summary>
        public static float MeanWaitSeconds(StreetLiftType type, float rise) => HeadwaySeconds(type, rise) * 0.5f;

        /// <summary>People carried each way in an hour, every cabin full.</summary>
        public static int CapacityPerHour(StreetLiftType type, float rise) =>
            (int)Math.Floor(Math.Max(1, type.Cabins) * type.CabinCapacity * 3600f / CycleSeconds(type, rise));

        /// <summary>
        /// From one landing to the other on average, seconds: the wait for a cabin,
        /// getting in, the run, getting out, and the footbridge on foot.
        /// </summary>
        public static float CrossingSeconds(StreetLiftType type, float rise, float bridgeMetres) =>
            MeanWaitSeconds(type, rise) + type.DwellSeconds + RunSeconds(type, rise) + Math.Max(0f, bridgeMetres) / WalkSpeed;

        /// <summary>Climbing the same height on foot by stairs, seconds (about 0.2 m a second up, with landings), to show what the lift saves.</summary>
        public static float StairsSeconds(float rise) => Math.Max(0f, rise) / 0.2f;

        // ------------------------------------------------------------ money

        /// <summary>Building price, cents.</summary>
        public static long BuildCostCents(StreetLiftType type, float rise, float bridgeMetres) =>
            type.BaseCents + (long)Math.Round(Math.Max(0f, rise) * type.PerRiseMetreCents) + (long)Math.Round(Math.Max(0f, bridgeMetres) * type.PerBridgeMetreCents);

        /// <summary>Running costs a year for a lift that cost this much to build, cents.</summary>
        public static long UpkeepCentsPerYear(StreetLiftType type, long buildCents) => buildCents * type.UpkeepBpPerYear / 10_000;

        // ------------------------------------------------------------ geometry

        /// <summary>The lower and upper of two points, as the foot and the top landing.</summary>
        public static (Vector3 bottom, Vector3 top) Order(Vector3 a, Vector3 b) => a.Y <= b.Y ? (a, b) : (b, a);

        /// <summary>Metres between two points on the map, ignoring height.</summary>
        public static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

        /// <summary>
        /// Why a lift of this type cannot link these two landings (English, to
        /// translate when shown), or null if it can. The lower one is the foot.
        /// </summary>
        public static string Check(StreetLiftType type, Vector3 a, Vector3 b)
        {
            if (type == null)
            {
                return Translations.Mark("Unknown lift type.");
            }

            (Vector3 bottom, Vector3 top) = Order(a, b);
            float rise = top.Y - bottom.Y;
            if (rise < MinRise)
            {
                return Translations.Mark("The two ends are nearly level: a lift needs a climb.");
            }

            if (rise > type.MaxRise)
            {
                return Translations.Mark("The climb is too high for this lift.");
            }

            if (Flat(bottom, top) > type.MaxBridge)
            {
                return Translations.Mark("The upper street is too far from the shaft for a footbridge.");
            }

            return null;
        }

        /// <summary>
        /// The street corner a landing is linked to: among <paramref name="corners"/>
        /// (junctions with a sidewalk), the nearest on the map within
        /// <see cref="AnchorReach"/> and within <see cref="AnchorRise"/> of the
        /// landing's height, height differences counting ten times; ties go to the
        /// lower index. -1 when none, or only <paramref name="except"/>, is in reach.
        /// </summary>
        public static int Anchor(Vector3 landing, IReadOnlyList<Vector3> corners, int except = -1)
        {
            int best = -1;
            float bestScore = float.PositiveInfinity;
            for (int i = 0; i < corners.Count; i++)
            {
                if (i == except)
                {
                    continue;
                }

                Vector3 c = corners[i];
                float flat = Flat(landing, c);
                float dy = Math.Abs(c.Y - landing.Y);
                if (flat > AnchorReach || dy > AnchorRise)
                {
                    continue;
                }

                float score = flat + 10f * dy;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }

            return best;
        }

        /// <summary>
        /// The way a person goes through a lift linking corner <paramref name="from"/>
        /// (lower street) to corner <paramref name="to"/> (upper street): to the foot,
        /// up the shaft, over the footbridge, to the corner. Points that repeat the one
        /// before are left out.
        /// </summary>
        public static List<Vector3> Path(Vector3 from, Vector3 bottom, Vector3 top, Vector3 to)
        {
            var points = new List<Vector3>(5);
            void add(Vector3 p)
            {
                if (points.Count == 0 || Vector3.DistanceSquared(points[points.Count - 1], p) > 1e-4f)
                {
                    points.Add(p);
                }
            }

            add(from);
            add(bottom);
            add(new Vector3(bottom.X, top.Y, bottom.Z));
            add(top);
            add(to);
            if (points.Count < 2)
            {
                points.Add(to + new Vector3(0f, 0.01f, 0f));
            }

            return points;
        }

        /// <summary>
        /// The pace along a lift's path that makes it take as long as the crossing
        /// plus walking from the corner to the foot and from the top landing to the
        /// other corner, m/s; never above <paramref name="cap"/>.
        /// </summary>
        public static float PathSpeed(float pathMetres, float crossingSeconds, float walkMetres, float cap)
        {
            float seconds = crossingSeconds + Math.Max(0f, walkMetres) / WalkSpeed;
            if (seconds <= 0f)
            {
                return cap;
            }

            return Math.Max(0.01f, Math.Min(cap, pathMetres / seconds));
        }
    }
}
