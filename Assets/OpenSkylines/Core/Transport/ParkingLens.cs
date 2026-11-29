using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Transport
{
    /// <summary>A building's door, for the walk map mode: where drivers going there are headed, and the building (0 for none).</summary>
    public readonly struct ParkingDoor
    {
        public readonly float X, Z;
        public readonly ulong Building;

        public ParkingDoor(float x, float z, ulong building = 0)
        {
            X = x;
            Z = z;
            Building = building;
        }
    }

    /// <summary>Public parking in one area: the spaces anyone may use and how many are taken.</summary>
    public struct ParkingArea
    {
        public int Spaces;

        /// <summary>Spaces with a car in them, or held by one on its way.</summary>
        public int Taken;

        public int SharePercent => Spaces > 0 ? (int)((Taken * 100L + Spaces / 2) / Spaces) : 0;
    }

    /// <summary>The city's parking as a whole.</summary>
    public struct ParkingTotals
    {
        /// <summary>General spaces on kerbs and in car parks.</summary>
        public ParkingArea Public;

        /// <summary>Buildings' own yards and basements.</summary>
        public ParkingArea Private;

        /// <summary>Doors looked at, those with a free space within the walk, and the mean of those walks, metres.</summary>
        public int Doors, DoorsServed;
        public float MeanWalkMetres;

        /// <summary>The share of doors with no free space within the walk, percent.</summary>
        public int UnservedPercent => Doors > 0 ? (int)(((Doors - DoorsServed) * 100L + Doors / 2) / Doors) : 0;
    }

    /// <summary>
    /// The parking map modes (issue #732): how full the public parking is
    /// round each place, and how far a driver arriving at each building now
    /// would walk from the car to the door, as car trips pick a space
    /// (<c>HouseholdTraffic</c>): the building's own bays while one is free,
    /// else the nearest free public space within <see cref="m_MaxWalk"/> metres.
    /// Distances are straight lines, as the trips' walks are. A view of the
    /// supply as it is now; the simulation never reads it. Plain C#;
    /// <c>ParkingLensSession</c> gathers the supply and the doors in the game.
    /// </summary>
    public sealed class ParkingLens
    {
        public const string OccupancyLayerName = "parking-occupancy";
        public const string WalkLayerName = "parking-walk";

        /// <summary>How far round a place its public spaces are counted, metres.</summary>
        public const float AreaRadius = 150f;

        /// <summary>How far from a space the occupancy map is coloured, and from a door the walk map, metres.</summary>
        public const float SpacePaintRadius = 48f, DoorPaintRadius = 24f;

        /// <summary>Cell size of the layers, metres.</summary>
        public const float CellMetres = 16f;

        readonly ParkingSupply m_Supply;
        readonly float m_MaxWalk;
        readonly SpotGrid<ParkingPlace> m_Public = new SpotGrid<ParkingPlace>(AreaRadius);
        readonly SpotGrid<ParkingDoor> m_Doors = new SpotGrid<ParkingDoor>(AreaRadius);
        readonly List<ParkingDoor> m_DoorList = new List<ParkingDoor>();

        /// <param name="maxWalkMetres">The farthest a driver walks from the car to the door (<c>ParkingTraffic.MaxWalkMetres</c>).</param>
        public ParkingLens(ParkingSupply supply, IEnumerable<ParkingDoor> doors, float maxWalkMetres)
        {
            m_Supply = supply ?? throw new ArgumentNullException(nameof(supply));
            m_MaxWalk = maxWalkMetres;
            foreach (ParkingPlace p in supply.Places)
            {
                if (Open(p)) m_Public.Add((float)p.X, (float)p.Z, p);
            }

            if (doors != null)
            {
                foreach (ParkingDoor d in doors)
                {
                    m_Doors.Add(d.X, d.Z, d);
                    m_DoorList.Add(d);
                }
            }
        }

        /// <summary>The farthest walk looked at, metres.</summary>
        public float MaxWalkMetres => m_MaxWalk;

        /// <summary>The walk layer's value for a door with no free space within reach, above any walk.</summary>
        public float NoSpaceValue => m_MaxWalk + 100f;

        // General spaces anyone may use, open today.
        static bool Open(ParkingPlace p) => !p.Private && !p.Closed && p.Use == BayUse.General && p.Capacity > 0;

        static void Count(ref ParkingArea area, ParkingPlace p)
        {
            area.Spaces += p.Capacity;
            area.Taken += Math.Min(p.Capacity, p.Parked + p.Reserved);
        }

        /// <summary>The public spaces within <see cref="AreaRadius"/> metres of a place.</summary>
        public ParkingArea AreaAt(float x, float z)
        {
            var area = new ParkingArea();
            m_Public.Within(x, z, AreaRadius, p => Count(ref area, p));
            return area;
        }

        /// <summary>
        /// Metres from the car to a door for a driver arriving now: to the
        /// building's own bays while one is free and a road reaches it, else to
        /// the nearest free public space; null with none within reach.
        /// </summary>
        public float? WalkFrom(in ParkingDoor door)
        {
            ParkingPlace own = Own(door.Building, false) ?? Own(door.Building, true);
            ParkingPlace p = own ?? m_Supply.NearestFree(door.X, door.Z, m_MaxWalk);
            if (p == null) return null;
            double dx = p.X - door.X, dz = p.Z - door.Z;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        ParkingPlace Own(ulong building, bool basement)
        {
            ParkingPlace p = m_Supply.BuildingPlace(building, basement);
            return p != null && p.Reachable && p.Free > 0 ? p : null;
        }

        /// <summary>Spaces and walks over the whole city. Looks at every door, so ask once per build.</summary>
        public ParkingTotals Totals()
        {
            var totals = new ParkingTotals();
            foreach (ParkingPlace p in m_Supply.Places)
            {
                if (Open(p)) Count(ref totals.Public, p);
                else if (p.Private && !p.Closed) Count(ref totals.Private, p);
            }

            double sum = 0;
            foreach (ParkingDoor d in m_DoorList)
            {
                totals.Doors++;
                float? walk = WalkFrom(d);
                if (walk == null) continue;
                totals.DoorsServed++;
                sum += walk.Value;
            }

            totals.MeanWalkMetres = totals.DoorsServed > 0 ? (float)(sum / totals.DoorsServed) : 0f;
            return totals;
        }

        /// <summary>The door nearest a place within <paramref name="radius"/> metres, or null.</summary>
        public ParkingDoor? DoorNear(float x, float z, float radius)
        {
            ParkingDoor? best = null;
            float bestSquared = float.MaxValue;
            m_Doors.Within(x, z, radius, d =>
            {
                float s = (d.X - x) * (d.X - x) + (d.Z - z) * (d.Z - z);
                if (s < bestSquared)
                {
                    best = d;
                    bestSquared = s;
                }
            });
            return best;
        }

        /// <summary>Greens while spaces are easy to find, orange from 85 % taken, dark red when full.</summary>
        public static NumberRamp OccupancyRamp() => NumberRamp.Of(0.5f, (1f, 0x1A9850), (60f, 0xD9EF8B), (85f, 0xFDAE61), (100f, 0xA50026));

        /// <summary>Green at the door, orange at half the farthest walk, red at it, purple with no space at all.</summary>
        public NumberRamp WalkRamp() => NumberRamp.Of(0.5f, (1f, 0x1A9850), (m_MaxWalk * 0.25f, 0xD9EF8B), (m_MaxWalk * 0.5f, 0xFDAE61),
            (m_MaxWalk, 0xD73027), (NoSpaceValue, 0x54278F));

        /// <summary>Colours the streets with public parking by the share taken round each place, 1 to 100. Returns the cells coloured.</summary>
        public int PaintOccupancy(NumberLayer layer) =>
            m_Public.PaintNear(layer, SpacePaintRadius, (x, z) =>
            {
                ParkingArea area = AreaAt(x, z);
                // 0 is "no parking here", so an empty street is drawn as 1.
                return area.Spaces > 0 ? Math.Max(1, area.SharePercent) : 0f;
            });

        /// <summary>
        /// Colours each building's door by the walk to it from the car, metres
        /// (at least 1; <see cref="NoSpaceValue"/> with no free space within
        /// reach). Returns the cells coloured.
        /// </summary>
        public int PaintWalk(NumberLayer layer)
        {
            var walks = new Dictionary<(float, float, ulong), float>();
            return m_Doors.PaintNear(layer, DoorPaintRadius, (x, z) =>
            {
                ParkingDoor? door = DoorNear(x, z, DoorPaintRadius + CellMetres);
                if (door == null) return 0f;
                (float, float, ulong) key = (door.Value.X, door.Value.Z, door.Value.Building);
                if (!walks.TryGetValue(key, out float value))
                {
                    float? walk = WalkFrom(door.Value);
                    walks[key] = value = walk == null ? NoSpaceValue : Math.Max(1f, walk.Value);
                }

                return value;
            });
        }
    }
}
