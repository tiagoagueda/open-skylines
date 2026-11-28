using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Finds the lane nearest to a point on the map, for turning addresses
    /// (a home, a firm, a map edge) into trip ends. A bucket grid over the lane
    /// centre lines; ties go to the lower lane id.
    /// </summary>
    public sealed class LaneLocator
    {
        const float Cell = 100f;

        /// <summary>Lanes are sampled every half cell: no point of one is further than this from a sample.</summary>
        const float SampleReach = Cell * 0.25f;

        readonly TrafficNetwork m_Network;
        readonly Dictionary<(int, int), List<int>> m_Cells = new();

        /// <summary>The network it finds lanes on.</summary>
        public TrafficNetwork Network => m_Network;

        public LaneLocator(TrafficNetwork network)
        {
            m_Network = network;
            foreach (Lane lane in network.Lanes)
            {
                if (lane.PocketOf >= 0)
                {
                    continue; // turn pockets lie over the lane they widen out of: trips start and end on that one
                }

                if (Core.Roads.Lanes.StreetLiftLinks.IsLift(lane))
                {
                    continue; // a street lift's way is walked through, never started or ended on
                }

                var seen = new HashSet<(int, int)>();
                Polyline path = lane.Path;
                for (float d = 0f; ; d += Cell * 0.5f)
                {
                    float3 p = path.PointAt(math.min(d, path.Length));
                    (int, int) key = Key(p.xz);
                    if (seen.Add(key))
                    {
                        if (!m_Cells.TryGetValue(key, out List<int> list))
                        {
                            m_Cells[key] = list = new List<int>();
                        }

                        list.Add(lane.Id);
                    }

                    if (d >= path.Length)
                    {
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Every lane <paramref name="mode"/> may use within <paramref name="maxMetres"/>
        /// of a point, nearest first (ties by lane id), with the distance along it of
        /// its nearest point: the other carriageway when the nearest lane leads nowhere.
        /// </summary>
        public List<(int lane, float along, float away)> Nearby(float2 point, TravelMode mode, float maxMetres)
        {
            var found = new List<(int lane, float along, float away)>();
            var seen = new HashSet<int>();
            (int cx, int cz) = Key(point);
            int rings = (int)math.ceil(maxMetres / Cell) + 1;
            for (int x = cx - rings; x <= cx + rings; x++)
            {
                for (int z = cz - rings; z <= cz + rings; z++)
                {
                    if (!m_Cells.TryGetValue((x, z), out List<int> lanes))
                    {
                        continue;
                    }

                    foreach (int id in lanes)
                    {
                        if (!seen.Add(id) || !TrafficNetwork.Allows(m_Network.Lanes[id], mode))
                        {
                            continue;
                        }

                        float distance = Project(m_Network.Lanes[id].Path, point, out float t);
                        if (distance <= maxMetres)
                        {
                            found.Add((id, t, distance));
                        }
                    }
                }
            }

            found.Sort((a, b) => a.away != b.away ? a.away.CompareTo(b.away) : a.lane.CompareTo(b.lane));
            return found;
        }

        /// <summary>
        /// The nearest lane <paramref name="mode"/> may use, the distance along it of the
        /// nearest point, and how far that point is from <paramref name="point"/>.
        /// Searches rings of cells outwards up to <paramref name="maxMetres"/>.
        /// </summary>
        public bool TryNearest(float2 point, TravelMode mode, float maxMetres, out int lane, out float along, out float away)
        {
            lane = -1;
            along = 0f;
            away = float.PositiveInfinity;
            (int cx, int cz) = Key(point);
            int rings = (int)math.ceil(maxMetres / Cell) + 1;
            for (int ring = 0; ring <= rings; ring++)
            {
                for (int x = cx - ring; x <= cx + ring; x++)
                {
                    for (int z = cz - ring; z <= cz + ring; z++)
                    {
                        if (math.max(math.abs(x - cx), math.abs(z - cz)) != ring || !m_Cells.TryGetValue((x, z), out List<int> lanes))
                        {
                            continue;
                        }

                        foreach (int id in lanes)
                        {
                            Lane candidate = m_Network.Lanes[id];
                            if (!TrafficNetwork.Allows(candidate, mode))
                            {
                                continue;
                            }

                            float distance = Project(candidate.Path, point, out float t);
                            if (distance < away || distance == away && id < lane)
                            {
                                away = distance;
                                lane = id;
                                along = t;
                            }
                        }
                    }
                }

                // A lane is listed only in the cells of its samples (every half cell along it), so
                // one first listed in a further ring has every sample at least (ring) cells away
                // and its nearest point at most a quarter cell from a sample (#542).
                if (lane >= 0 && away <= ring * Cell - SampleReach)
                {
                    break;
                }
            }

            return lane >= 0 && away <= maxMetres;
        }

        /// <summary>Distance from a point to a polyline on the ground plane, and the distance along it of the closest point.</summary>
        public static float Project(Polyline path, float2 point, out float along)
        {
            float best = float.PositiveInfinity;
            along = 0f;
            float run = 0f;
            for (int i = 0; i + 1 < path.PointCount; i++)
            {
                float2 a = path[i].xz;
                float2 b = path[i + 1].xz;
                float2 ab = b - a;
                float lengthSq = math.lengthsq(ab);
                float t = lengthSq > 0f ? math.saturate(math.dot(point - a, ab) / lengthSq) : 0f;
                float d = math.distance(point, a + ab * t);
                float segment = math.distance(path[i], path[i + 1]);
                if (d < best)
                {
                    best = d;
                    along = run + segment * t;
                }

                run += segment;
            }

            return best;
        }

        static (int, int) Key(float2 p) => ((int)math.floor(p.x / Cell), (int)math.floor(p.y / Cell));
    }
}
