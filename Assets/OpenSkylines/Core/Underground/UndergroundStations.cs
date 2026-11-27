using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>A stair head of an underground station at street level: where it stands and which way its front (the way in) faces.</summary>
    public readonly struct StationEntranceSpot
    {
        public readonly float X;
        public readonly float Z;

        /// <summary>Rotation about the vertical, radians; the front faces (sin, cos) of it.</summary>
        public readonly float Yaw;

        /// <summary>Which end of the box it serves (-1 or +1, along the track) and which side (-1, 0 or +1, across it).</summary>
        public readonly int End;
        public readonly int Side;

        public StationEntranceSpot(float x, float z, float yaw, int end, int side)
        {
            X = x;
            Z = z;
            Yaw = yaw;
            End = end;
            Side = side;
        }

        public override string ToString() => $"({X:0.0}, {Z:0.0}) end {End} side {Side}";
    }

    /// <summary>
    /// Underground stations (issue #203; docs/TRANSIT.md, "Underground
    /// stations"): a box dug round a railway or metro tunnel, with the
    /// platforms either side of the track and, when the track lies deep
    /// enough, a concourse (the ticket hall) above them; stair heads at
    /// street level near each end lead down to it. The box is cut and cover,
    /// its roof under at least <see cref="RoofCover"/> of ground. Pure
    /// arithmetic: sizes, levels, envelopes, where the entrances go, how long
    /// the walk from the street to the platform takes and what it costs. The
    /// simulation places them (Simulation/Underground/UndergroundStationEditor.cs).
    /// </summary>
    public static class UndergroundStations
    {
        /// <summary>Paving, services and soil over the roof slab, metres.</summary>
        public const float RoofCover = 2f;

        /// <summary>Under the rails: the track bed, and the base slab, metres.</summary>
        public const float TrackBed = 1f, BaseSlab = 1.5f;

        /// <summary>From the rails to the ceiling of the platform level (trains, overhead line or third rail, ducts), metres.</summary>
        public const float PlatformHall = 6f;

        /// <summary>A concourse level (ticket hall, gates) over the platforms, floor to floor, metres.</summary>
        public const float Concourse = 5f;

        /// <summary>The roof slab, metres.</summary>
        public const float RoofSlab = 1f;

        /// <summary>Platform top above the rails, metres.</summary>
        public const float PlatformHeight = 1f;

        /// <summary>A platform's width, beside each outer track, and the gap between it and the track's edge, metres.</summary>
        public const float PlatformWidth = 6f, PlatformGap = 0.5f;

        /// <summary>The box's walls (diaphragm walls), metres.</summary>
        public const float Wall = 1f;

        /// <summary>Beyond each end of the platforms: stairs, escalators, plant and ventilation rooms, metres.</summary>
        public const float EndRoom = 15f;

        /// <summary>Deepest rails a station may serve, metres below ground (deeper ones are mined caverns, not boxes).</summary>
        public const float MaxRailDepth = 60f;

        /// <summary>A stair head's shaft goes this far down at least (its model's stairs), metres.</summary>
        public const float EntranceDepth = 6f;

        /// <summary>A stair head's footprint (the metro-entrance model): across and along its stairs, metres.</summary>
        public const float EntranceWidth = 4.17f, EntranceLength = 9f;

        /// <summary>A stair head stands this far in from the end of the box, metres (its centre).</summary>
        public const float EntranceInset = 12f;

        /// <summary>Where a stair head may stand across the box: beside it, this far from its side wall to the stair's centre line, metres; first close, then further out.</summary>
        public static readonly float[] EntranceSetOuts = { 3f, 9f };

        /// <summary>A stair head must be this close to a street (the road network), metres from its footprint.</summary>
        public const float StreetReach = 25f;

        /// <summary>Walking pace inside the station, m/s, and the climb on stairs and escalators, metres of height a second.</summary>
        public const float WalkSpeed = 1.3f, ClimbSpeed = 0.3f;

        /// <summary>Through the ticket gates, seconds.</summary>
        public const float GateSeconds = 15f;

        /// <summary>The box built, per m³: digging, walls, slabs and the shell's fit-out, cents, in ordinary dry ground.</summary>
        public const long BoxPerM3Cents = 60_000;

        /// <summary>One stair head with its stairs, escalators and lift, cents.</summary>
        public const long EntranceCents = 150_000_000;

        /// <summary><see cref="UndergroundOwner.Detail"/> of a station's box and of its stair shafts (kind <see cref="UndergroundKind.Station"/>; 1 is a mall's shopping level).</summary>
        public const int BoxDetail = 2, EntranceDetail = 3;

        /// <summary>Shallowest rails a station may serve, metres below ground: the platform level, its roof and the cover.</summary>
        public static float MinRailDepth => PlatformHall + RoofSlab + RoofCover;

        /// <summary>Whether rails this deep (metres below ground) leave room for a concourse over the platforms.</summary>
        public static bool HasConcourse(float railDepth) => railDepth >= PlatformHall + Concourse + RoofSlab + RoofCover;

        /// <summary>Why rails this deep (metres below ground) cannot have a station (English, marked for translation), or null.</summary>
        public static string DepthProblem(float railDepth)
        {
            if (railDepth < MinRailDepth)
            {
                return Translations.Mark("The track is too shallow here for a station box.");
            }

            return railDepth > MaxRailDepth ? Translations.Mark("The track is too deep here for a station box.") : null;
        }

        /// <summary>The box along the track: the platforms and a room at each end, metres.</summary>
        public static float BoxLength(float platformMetres) => Math.Max(0f, platformMetres) + 2f * EndRoom;

        /// <summary>The box across the track: the tracks (<paramref name="trackHalfWidth"/> each side of the middle), a platform each side and the walls, metres.</summary>
        public static float BoxWidth(float trackHalfWidth) => 2f * (Math.Max(0f, trackHalfWidth) + PlatformGap + PlatformWidth + Wall);

        /// <summary>Elevation of the roof's top (rails at <paramref name="rail"/>, the ground at <paramref name="ground"/>).</summary>
        public static float BoxTop(float rail, float ground) => rail + PlatformHall + (HasConcourse(ground - rail) ? Concourse : 0f) + RoofSlab;

        /// <summary>Elevation of the base slab's underside.</summary>
        public static float BoxBottom(float rail) => rail - TrackBed - BaseSlab;

        /// <summary>
        /// The box's envelope, centred on (x, z) at the track, its length
        /// along <paramref name="along"/> (x and z of a unit vector along the
        /// track). <paramref name="index"/> is the station entity's index (-1 for one being placed).
        /// </summary>
        public static UndergroundVolume Volume(int index, float x, float z, Vector2 along, float length, float width, float rail, float ground) =>
            UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Station, index, BoxDetail), x, z, along, length, width,
                BoxTop(rail, ground), BoxBottom(rail));

        /// <summary><see cref="UndergroundOwner.Detail"/> of a platform drawn in the underground view (never in the index: the box holds it).</summary>
        public const int PlatformDetail = 4;

        /// <summary>How far a railway through a box may stray from its rails' level, and its tracks from their room across, metres (#16).</summary>
        public const float ThroughLevelTolerance = 1f, ThroughAcrossTolerance = 1f;

        /// <summary>Elevation of the rails through a station box, from the box's envelope (<see cref="Volume"/>).</summary>
        public static float RailLevelOf(in UndergroundVolume box) => box.Bottom + TrackBed + BaseSlab;

        /// <summary>Half the room across the box between its platforms, where the tracks run, metres (the inverse of <see cref="BoxWidth"/>).</summary>
        public static float TrackRoomHalf(in UndergroundVolume box) => Math.Max(0f, box.HalfWidth - Wall - PlatformWidth - PlatformGap);

        /// <summary>
        /// Whether a railway along <paramref name="route"/> (its centre line,
        /// absolute elevations, as straight pieces), <paramref name="trackHalfWidth"/>
        /// to each side, runs through a station box as the box's own tracks do
        /// (issue #16): wherever it is inside the box on the map, it lies at the
        /// rails' level and between the platforms, so it runs through the
        /// station (or ends in it) instead of into its walls. True when the
        /// route never enters the box. Linear along each piece, so each piece's
        /// part inside the box is judged by its two ends.
        /// </summary>
        public static bool RunsThrough(in UndergroundVolume box, IReadOnlyList<Vector3> route, float trackHalfWidth)
        {
            if (route == null || route.Count == 0)
            {
                return true;
            }

            var centre = new Vector2((box.A.X + box.B.X) * 0.5f, (box.A.Z + box.B.Z) * 0.5f);
            var axis = new Vector2(box.B.X - box.A.X, box.B.Z - box.A.Z);
            float halfLength = axis.Length() * 0.5f;
            Vector2 along = halfLength > 1e-4f ? axis / (halfLength * 2f) : Vector2.UnitX;
            var across = new Vector2(-along.Y, along.X);
            float rail = RailLevelOf(box);
            // Tracks wider than the room between the platforms do not fit at all (a little rounding aside).
            float spare = TrackRoomHalf(box) - Math.Max(0f, trackHalfWidth);
            bool wide = spare < -0.25f;
            float room = Math.Max(0f, spare) + ThroughAcrossTolerance;

            bool Fits(Vector3 p)
            {
                var d = new Vector2(p.X, p.Z) - centre;
                return !wide && Math.Abs(Vector2.Dot(d, across)) <= room && Math.Abs(p.Y - rail) <= ThroughLevelTolerance;
            }

            if (route.Count == 1)
            {
                var d = new Vector2(route[0].X, route[0].Z) - centre;
                bool inside = Math.Abs(Vector2.Dot(d, along)) <= halfLength && Math.Abs(Vector2.Dot(d, across)) <= box.HalfWidth;
                return !inside || Fits(route[0]);
            }

            for (int i = 1; i < route.Count; i++)
            {
                Vector3 a = route[i - 1], b = route[i];
                // Clip the piece to the box's footprint (in the box's own axes).
                var da = new Vector2(a.X, a.Z) - centre;
                var db = new Vector2(b.X, b.Z) - centre;
                float ua = Vector2.Dot(da, along), va = Vector2.Dot(da, across);
                float ub = Vector2.Dot(db, along), vb = Vector2.Dot(db, across);
                float t0 = 0f, t1 = 1f;
                if (!Clip(ua, ub, halfLength, ref t0, ref t1) || !Clip(va, vb, box.HalfWidth, ref t0, ref t1))
                {
                    continue;
                }

                if (!Fits(Vector3.Lerp(a, b, t0)) || !Fits(Vector3.Lerp(a, b, t1)))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Narrows [t0, t1] to where a value going linearly from <paramref name="from"/> to <paramref name="to"/> lies within ±<paramref name="half"/>; false when nowhere.</summary>
        static bool Clip(float from, float to, float half, ref float t0, ref float t1)
        {
            float delta = to - from;
            if (Math.Abs(delta) < 1e-6f)
            {
                return Math.Abs(from) <= half && t0 <= t1;
            }

            float ta = (-half - from) / delta, tb = (half - from) / delta;
            if (ta > tb) (ta, tb) = (tb, ta);
            t0 = Math.Max(t0, ta);
            t1 = Math.Min(t1, tb);
            return t0 <= t1;
        }

        /// <summary>
        /// The two platforms of a station, for the underground view: either
        /// side of the tracks (<paramref name="boxWidth"/> from <see cref="BoxWidth"/>),
        /// <paramref name="platformMetres"/> long, from the track bed up to
        /// <see cref="PlatformHeight"/> over the rails.
        /// </summary>
        public static UndergroundVolume[] Platforms(int index, float x, float z, Vector2 along, float platformMetres, float boxWidth, float rail)
        {
            Vector2 a = along.LengthSquared() > 1e-6f ? Vector2.Normalize(along) : Vector2.UnitX;
            var across = new Vector2(-a.Y, a.X);
            float room = Math.Max(0f, boxWidth * 0.5f - Wall - PlatformWidth - PlatformGap);
            float off = room + PlatformGap + PlatformWidth * 0.5f;
            var owner = new UndergroundOwner(UndergroundKind.Station, index, PlatformDetail);
            var result = new UndergroundVolume[2];
            for (int k = 0; k < 2; k++)
            {
                Vector2 c = new Vector2(x, z) + across * (k == 0 ? -off : off);
                result[k] = UndergroundVolume.Box(owner, c.X, c.Y, a, Math.Max(0f, platformMetres), PlatformWidth, rail + PlatformHeight, rail - TrackBed);
            }

            return result;
        }

        /// <summary>
        /// A stair head's shaft: from the ground at (x, z) down to the box's
        /// roof, or <see cref="EntranceDepth"/> if that is deeper, its stairs
        /// along the stair head's facing (<paramref name="yaw"/>).
        /// </summary>
        public static UndergroundVolume EntranceVolume(int index, float x, float z, float yaw, float ground, float boxTop) =>
            UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Station, index, EntranceDetail), x, z,
                new Vector2((float)Math.Sin(yaw), (float)Math.Cos(yaw)), EntranceLength, EntranceWidth, ground, Math.Min(ground - EntranceDepth, boxTop));

        /// <summary>
        /// Where the stair heads may go, best first for each end: near each end
        /// of the box (<see cref="EntranceInset"/> in), beside it on
        /// <paramref name="preferredSide"/> (+1: towards <paramref name="across"/>)
        /// then on the other side, close and then further out. Each faces out
        /// along the track, so people walk in from the street end and down
        /// towards the platforms. Returns the candidates of the -1 end and of
        /// the +1 end, each in order.
        /// </summary>
        public static (List<StationEntranceSpot> minus, List<StationEntranceSpot> plus) EntranceCandidates(
            float x, float z, Vector2 along, float length, float width, int preferredSide)
        {
            Vector2 a = along.LengthSquared() > 1e-6f ? Vector2.Normalize(along) : Vector2.UnitX;
            // Across: the left of along, so along = across rotated a quarter turn clockwise (the model's +X is right of its front).
            var across = new Vector2(-a.Y, a.X);
            int first = preferredSide < 0 ? -1 : 1;
            var minus = new List<StationEntranceSpot>();
            var plus = new List<StationEntranceSpot>();
            float reachAlong = Math.Max(0f, length * 0.5f - EntranceInset);
            foreach (int end in new[] { -1, 1 })
            {
                List<StationEntranceSpot> into = end < 0 ? minus : plus;
                Vector2 facing = a * end;
                float yaw = (float)Math.Atan2(facing.X, facing.Y);
                foreach (float setOut in EntranceSetOuts)
                {
                    foreach (int side in new[] { first, -first })
                    {
                        float off = width * 0.5f + setOut;
                        Vector2 p = new Vector2(x, z) + a * (end * reachAlong) + across * (side * off);
                        into.Add(new StationEntranceSpot(p.X, p.Y, yaw, end, side));
                    }
                }
            }

            return (minus, plus);
        }

        /// <summary>
        /// The walk from a stair head down to the platform: along the box from
        /// the stair head to the nearer end of the platforms and a quarter of
        /// their length on (where people spread out to wait), metres on the
        /// level, and the height from the street to the platform.
        /// <paramref name="alongOffset"/> is how far along the track the stair
        /// head is from the box's middle (either way).
        /// </summary>
        public static (float level, float climb) Route(float alongOffset, float acrossOffset, float platformMetres, float railDepth)
        {
            float half = Math.Max(0f, platformMetres) * 0.5f;
            float toPlatform = Math.Max(0f, Math.Abs(alongOffset) - half);
            float level = toPlatform + Math.Max(0f, platformMetres) * 0.25f + Math.Abs(acrossOffset);
            float climb = Math.Max(0f, railDepth - PlatformHeight);
            return (level, climb);
        }

        /// <summary>Seconds from the street to the platform (or back) on a route: the walk, the climb and the gates.</summary>
        public static float InsideSeconds(float levelMetres, float climbMetres) =>
            Math.Max(0f, levelMetres) / WalkSpeed + Math.Max(0f, climbMetres) / ClimbSpeed + GateSeconds;

        /// <summary>The box's volume, m³.</summary>
        public static long BoxVolumeM3(float length, float width, float top, float bottom) =>
            (long)Math.Round(Math.Max(0f, length) * Math.Max(0f, width) * Math.Max(0f, top - bottom));

        /// <summary>
        /// What a station costs to build, cents: its fit-out
        /// (<paramref name="fitOutCents"/>, from the ruleset: platforms, systems,
        /// signalling), the box by volume scaled by the ground
        /// (<paramref name="groundFactorBp"/>, from Geology.Excavation.GroundFactorBp;
        /// 10 000 for ordinary dry ground) and each stair head.
        /// </summary>
        public static long BuildCostCents(long fitOutCents, long boxVolumeM3, int entrances, int groundFactorBp) =>
            Math.Max(0L, fitOutCents) + boxVolumeM3 * BoxPerM3Cents * Math.Max(0, groundFactorBp) / 10_000 + Math.Max(0, entrances) * EntranceCents;
    }
}
