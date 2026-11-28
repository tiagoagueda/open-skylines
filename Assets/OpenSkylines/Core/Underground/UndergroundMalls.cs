using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Underground
{
    /// <summary>A kind of underground shopping mall the player places (<see cref="UndergroundMalls"/>).</summary>
    public sealed class MallType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>Footprint across (width) and along (depth, the main entrance at the front) the mall, metres.</summary>
        public float Width;
        public float Depth;

        /// <summary>Shop units on each shopping level, and the lettable floor of each, m² (the rest is concourse, stairs and plant).</summary>
        public int UnitsPerLevel;
        public int UnitAreaM2;

        /// <summary>Shopping levels as placed by default, and the range the player may choose.</summary>
        public int DefaultLevels = 1;
        public int MinLevels = 1;
        public int MaxLevels = 1;

        /// <summary>The levels the player may ask for, clamped to the type's range; 0 means the default.</summary>
        public int ClampLevels(int levels) => levels <= 0 ? DefaultLevels : Math.Max(MinLevels, Math.Min(MaxLevels, levels));

        /// <summary>Shop units with this many levels.</summary>
        public int Units(int levels) => UnitsPerLevel * ClampLevels(levels);
    }

    /// <summary>
    /// Underground shopping malls (docs/design/UNDERGROUND.md, "Underground
    /// malls"): a box of shopping levels under a street or square, its roof
    /// just under the paving, reached by stairs from a street and, when a rail
    /// station is near, by a passage from the station. Each shop unit is
    /// premises a commercial firm can rent. Pure arithmetic; the simulation
    /// places them (Simulation/Underground/UndergroundMallEditor.cs).
    /// </summary>
    public static class UndergroundMalls
    {
        /// <summary>Paving, waterproofing and soil above the roof slab, metres.</summary>
        public const float RoofCover = 1.0f;

        /// <summary>Floor to floor of a shopping level, metres (shopfronts, ducts and sprinklers above the ceiling).</summary>
        public const float LevelHeight = 5f;

        /// <summary>Base slab and blinding under the lowest level, metres.</summary>
        public const float Raft = 1f;

        /// <summary>Its stairs reach a street this far from its edge at most, metres.</summary>
        public const float StreetReach = 30f;

        /// <summary>A rail station whose building is this close to the mall is linked to it by a passage, metres.</summary>
        public const float StationReach = 150f;

        /// <summary>Building price per m² of gross floor, cents, in ordinary dry ground (the ground factor scales it).</summary>
        public const long BuildPerM2Cents = 300_000;

        /// <summary>Rent of a unit, cents per m² a month, before footfall (the same as shops in a street).</summary>
        public const long RentPerM2Cents = 1200;

        /// <summary>Assessed value of a unit, cents per m², before footfall.</summary>
        public const long ValuePerM2Cents = 150_000;

        /// <summary>Footfall of a mall reached from a street only, and of one linked to a station, basis points of a street shop's.</summary>
        public const int StreetFootfallBp = 8_000, StationFootfallBp = 13_000;

        /// <summary><see cref="UndergroundOwner.Detail"/> of a mall's volume (kind <see cref="UndergroundKind.Station"/>: a shopping level).</summary>
        public const int OwnerDetail = 1;

        public static readonly IReadOnlyList<MallType> Types = new List<MallType>
        {
            new MallType
            {
                Id = "mall.arcade", Name = Translations.Mark("Underground shopping arcade, 8 shops a level"),
                Width = 24f, Depth = 72f, UnitsPerLevel = 8, UnitAreaM2 = 150, DefaultLevels = 1, MinLevels = 1, MaxLevels = 2,
            },
            new MallType
            {
                Id = "mall.centre", Name = Translations.Mark("Underground shopping centre, 16 shops a level"),
                Width = 48f, Depth = 96f, UnitsPerLevel = 16, UnitAreaM2 = 220, DefaultLevels = 2, MinLevels = 1, MaxLevels = 3,
            },
        };

        public static MallType Type(string id)
        {
            foreach (MallType t in Types)
            {
                if (t.Id == id) return t;
            }

            return null;
        }

        /// <summary>How deep the mall goes below the surface, to the underside of its raft, metres.</summary>
        public static float DepthBelowGround(MallType type, int levels) => RoofCover + type.ClampLevels(levels) * LevelHeight + Raft;

        /// <summary>
        /// The mall's clearance envelope: from <see cref="RoofCover"/> below
        /// <paramref name="ground"/> down to its raft, centred on (x, z), its
        /// depth along <paramref name="forward"/> (x and z of a unit vector).
        /// <paramref name="index"/> is the owning entity's index (-1 for one being placed).
        /// </summary>
        public static UndergroundVolume Volume(int index, MallType type, float x, float z, Vector2 forward, float ground, int levels) =>
            UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Station, index, OwnerDetail), x, z, forward, type.Depth, type.Width,
                ground - RoofCover, ground - DepthBelowGround(type, levels));

        /// <summary>Gross floor of all its levels, m².</summary>
        public static long FloorAreaM2(MallType type, int levels) => (long)Math.Round(type.Width * type.Depth) * type.ClampLevels(levels);

        /// <summary>
        /// What it costs to build, cents: gross floor at <see cref="BuildPerM2Cents"/>,
        /// scaled by the ground (<paramref name="groundFactorBp"/>, from
        /// Geology.Excavation.GroundFactorBp; 10 000 for ordinary dry ground).
        /// </summary>
        public static long BuildCostCents(MallType type, int levels, int groundFactorBp) =>
            FloorAreaM2(type, levels) * BuildPerM2Cents * Math.Max(0, groundFactorBp) / 10_000;

        /// <summary>An entrance pavilion over a mall's stairs, width across and depth along the stairs, and height, metres (issue #572).</summary>
        public const float EntranceWidth = 5f, EntranceDepth = 8f, EntranceHeight = 3.5f;

        /// <summary>
        /// Where a mall's stair pavilions stand on the ground, centres (x, z),
        /// in a fixed order (issue #572): the main entrance at the front middle
        /// and one at the back, each just inside the footprint's short edge;
        /// a shopping centre (16 units a level or more) adds one on each side.
        /// <paramref name="forward"/> is the unit vector of the front.
        /// </summary>
        public static List<Vector2> Entrances(MallType type, float x, float z, Vector2 forward)
        {
            var result = new List<Vector2>();
            if (type == null)
            {
                return result;
            }

            var centre = new Vector2(x, z);
            var right = new Vector2(forward.Y, -forward.X);
            float along = Math.Max(0f, type.Depth * 0.5f - EntranceDepth * 0.5f);
            result.Add(centre + forward * along);
            result.Add(centre - forward * along);
            if (type.UnitsPerLevel >= 16)
            {
                float across = Math.Max(0f, type.Width * 0.5f - EntranceDepth * 0.5f);
                result.Add(centre + right * across);
                result.Add(centre - right * across);
            }

            return result;
        }

        /// <summary>Walking speed through a mall's passage to its station, metres a second (a crowd with shops to look at).</summary>
        public const float PassageWalkSpeed = 1.2f;

        /// <summary>Seconds a metre of height takes on the stairs and escalators.</summary>
        public const float StairSecondsPerMetre = 3f;

        /// <summary>
        /// Seconds from a mall's stair pavilion to its linked station (issue
        /// #572): down to the first shopping level, along <paramref name="lengthM"/>
        /// of passage, and up again at the station.
        /// </summary>
        public static float PassageSeconds(float lengthM) =>
            Math.Max(0f, lengthM) / PassageWalkSpeed + 2f * (RoofCover + LevelHeight) * StairSecondsPerMetre;

        /// <summary>Footfall of a mall, basis points of a street shop's: more where a station's passengers walk through.</summary>
        public static int FootfallBp(bool linkedToStation) => linkedToStation ? StationFootfallBp : StreetFootfallBp;

        /// <summary>A unit's monthly rent, cents.</summary>
        public static long UnitRentCents(MallType type, bool linkedToStation) =>
            type.UnitAreaM2 * RentPerM2Cents * FootfallBp(linkedToStation) / 10_000;

        /// <summary>A unit's assessed value, cents.</summary>
        public static long UnitValueCents(MallType type, bool linkedToStation) =>
            type.UnitAreaM2 * ValuePerM2Cents * FootfallBp(linkedToStation) / 10_000;

        /// <summary>
        /// How far a firm looking for premises counts a unit to be: a mall a
        /// station feeds draws shops from further away (three quarters of the distance).
        /// </summary>
        public static long WeighedDistance(long distance, bool linkedToStation) => linkedToStation ? distance * 3 / 4 : distance;
    }
}
