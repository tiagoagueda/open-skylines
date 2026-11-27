using System;
using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Core.Routing
{
    /// <summary>
    /// How long a stretch of street takes on a bicycle (issue #177; see
    /// docs/design/ROUTING.md, "Cycling for mode choice"): the cruising speed,
    /// capped by the lane's limit, slowed on the way up a hill and a little
    /// quicker on the way down. Pure arithmetic, the same on every machine.
    /// </summary>
    public static class BikeTimes
    {
        /// <summary>Cruising speed on the flat, m/s (about 15 km/h; as <see cref="ModeChoiceParams.BikeSpeed"/>).</summary>
        public const float CruiseSpeed = 4.2f;

        /// <summary>Extra riding time per unit of uphill grade: 1 + 12 × grade (3 %: 1.36 times as long, 6 %: 1.72).</summary>
        public const float UphillPerGrade = 12f;

        /// <summary>Slowest a climb gets, as a factor on the flat time (about pushing the bike: 4.2 / 4 ≈ 1 m/s).</summary>
        public const float MaxHillFactor = 4f;

        /// <summary>Time saved per unit of downhill grade: 1 − 4 × grade...</summary>
        public const float DownhillPerGrade = 4f;

        /// <summary>...but riders brake: never less than this factor (6 m/s down a steep street).</summary>
        public const float MinHillFactor = 0.7f;

        /// <summary>
        /// The factor a slope puts on the flat riding time of <paramref name="metres"/>
        /// that climb <paramref name="rise"/> metres (negative: going down).
        /// 1 on the flat or for a stretch of no length.
        /// </summary>
        public static float HillFactor(float metres, float rise)
        {
            if (!(metres > 0.01f) || float.IsNaN(rise))
            {
                return 1f;
            }

            float grade = rise / metres;
            return grade >= 0f
                ? Math.Min(MaxHillFactor, 1f + UphillPerGrade * grade)
                : Math.Max(MinHillFactor, 1f + DownhillPerGrade * grade);
        }

        /// <summary>
        /// Seconds to ride <paramref name="metres"/> climbing <paramref name="rise"/>
        /// on a lane limited to <paramref name="speedLimit"/> m/s (0 or less: no limit).
        /// </summary>
        public static float RideSeconds(float metres, float rise, float speedLimit)
        {
            if (!(metres > 0f))
            {
                return 0f;
            }

            float speed = speedLimit > 0.1f ? Math.Min(CruiseSpeed, speedLimit) : CruiseSpeed;
            return metres / speed * HillFactor(metres, rise);
        }
    }

    /// <summary>
    /// How a cyclist feels each edge of a cycling <c>TravelGraph</c> beyond its
    /// time: the factor <see cref="BikeRules.MixedTrafficFactor"/> puts on a
    /// stretch ridden among cars (1 on a cycle lane or track; absent edges count
    /// as 1). Keyed by the travel graph's own node indices, as the graph builder
    /// (<c>Simulation.Accessibility.AccessGraphBuilder</c>) fills it; read by
    /// <see cref="BikeRouteCosts"/>. Filled once with the graph, then read only.
    /// </summary>
    public sealed class BikeComfort
    {
        readonly Dictionary<long, float> m_Factor = new Dictionary<long, float>();

        /// <summary>Edges with a factor above 1.</summary>
        public int Count => m_Factor.Count;

        /// <summary>Sets the factor on the edge from <paramref name="from"/> to <paramref name="to"/> (1 or less, or NaN, clears it).</summary>
        public void Set(int from, int to, float factor)
        {
            long key = Key(from, to);
            if (factor > 1f)
            {
                m_Factor[key] = factor;
            }
            else
            {
                m_Factor.Remove(key);
            }
        }

        /// <summary>The factor on the edge (1 when none was set).</summary>
        public float FactorOf(int from, int to) => m_Factor.TryGetValue(Key(from, to), out float f) ? f : 1f;

        static long Key(int from, int to) => ((long)from << 32) | (uint)to;
    }

    /// <summary>
    /// Route costs for a trip by bicycle (issue #177): the base costs, plus a
    /// comfort term on each cycling edge for the stretches among cars, so a
    /// search with <see cref="RouteModes.Bike"/> takes cycle lanes and quiet
    /// streets over busy roads when the detour is modest, as the cyclists in
    /// traffic do (<see cref="BikeRules.MixedTrafficFactor"/>). The hills are in
    /// the edges' seconds already (<see cref="BikeTimes"/>). The comfort term is
    /// the edge's seconds times (factor − 1), so the route's
    /// <see cref="RouteResult.GeneralisedSeconds"/> is the felt time and its
    /// <see cref="RouteResult.Seconds"/> the real one.
    /// </summary>
    public sealed class BikeRouteCosts : RouteCosts
    {
        /// <summary>The cycling layer's comfort factors (null: none).</summary>
        public BikeComfort Comfort;

        RouteGraph m_Graph;
        int m_BikeBase = -1;

        /// <summary>The costs of a country's travellers (<see cref="RouteCosts.From"/>) with the cycling layer's <paramref name="comfort"/>.</summary>
        public static BikeRouteCosts From(ModeChoiceParams p, BikeComfort comfort)
        {
            RouteCosts b = RouteCosts.From(p);
            return new BikeRouteCosts
            {
                ValueOfTimeCentsPerHour = b.ValueOfTimeCentsPerHour,
                CarCentsPerKm = b.CarCentsPerKm,
                UnparkSeconds = b.UnparkSeconds,
                ParkSeconds = b.ParkSeconds,
                Comfort = comfort,
            };
        }

        public override float ComfortSeconds(in RouteEdge e, RouteGraph graph)
        {
            if (e.Kind != RouteEdgeKind.Bike || Comfort == null || graph == null)
            {
                return 0f;
            }

            int first = BikeBase(graph);
            if (first < 0)
            {
                return 0f;
            }

            float factor = Comfort.FactorOf(e.From - first, e.To - first);
            return factor > 1f ? e.Seconds * (factor - 1f) * Weight(RouteEdgeKind.Bike) : 0f;
        }

        /// <summary>The route graph's first cycling node: the travel graph's node 0 (the builder copies each layer in one block).</summary>
        int BikeBase(RouteGraph graph)
        {
            if (graph != m_Graph)
            {
                m_Graph = graph;
                m_BikeBase = -1;
                for (int i = 0; i < graph.NodeCount; i++)
                {
                    if (graph.Layer(i) == RouteLayer.Bike)
                    {
                        m_BikeBase = i;
                        break;
                    }
                }
            }

            return m_BikeBase;
        }
    }

    /// <summary>
    /// Who has a bicycle to ride (issue #177): households own bikes or not (a
    /// fixed draw from the household's id against <see cref="ModeChoiceParams.OwnBikeShare"/>,
    /// so a household always does or never does, whatever the day), and in a
    /// household that does, everyone of cycling age has one. Children too young
    /// and people too old to ride (<see cref="ModeChoiceParams.BikeMinAge"/>,
    /// <see cref="ModeChoiceParams.BikeMaxAge"/>) do not cycle at all, not even
    /// on a shared bike.
    /// </summary>
    public static class BikeOwnership
    {
        /// <summary>Whether the household owns bicycles, for a share 0 to 1 of households that do.</summary>
        public static bool HouseholdOwnsBikes(uint householdId, float share)
        {
            if (share >= 1f) return true;
            if (share <= 0f || float.IsNaN(share)) return false;
            // SplitMix64 of the id, salted apart from the per-person draws (BikeShareFleet.OwnsBike).
            ulong z = householdId + 0x7F4A7C15B1CE5EEDUL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53)) < share;
        }

        /// <summary>Whether a person of <paramref name="age"/> rides a bicycle at all.</summary>
        public static bool CyclingAge(int age, ModeChoiceParams p) =>
            age >= (p?.BikeMinAge ?? 8) && age <= (p?.BikeMaxAge ?? 80);

        /// <summary>Whether this person has a bicycle of their own to take: of cycling age, in a household that owns bikes.</summary>
        public static bool HasOwnBike(uint householdId, int age, ModeChoiceParams p) =>
            CyclingAge(age, p) && HouseholdOwnsBikes(householdId, p?.OwnBikeShare ?? 0.5f);
    }
}
