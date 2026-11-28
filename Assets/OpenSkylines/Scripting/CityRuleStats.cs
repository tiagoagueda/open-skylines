using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Scripting
{
    /// <summary>
    /// Gives rulesets, scenarios and achievements the city's other counts
    /// (docs/RULESETS.md "Statistics"): <c>road_length_m</c>, the transit
    /// lines (<c>transit_lines</c> and by mode), <c>districts</c>, and the
    /// player's standing in politics (<c>player_is_mayor</c>,
    /// <c>mayor_terms</c>, <c>promises_kept</c>). Each reads saved game
    /// state only, in whole numbers, so every machine sees the same value
    /// at the same tick. Counted when read, not every tick.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    public partial class CityRuleStatsSystem : SystemBase
    {
        public static readonly string[] Names =
        {
            "road_length_m", "transit_lines", "bus_lines", "tram_lines", "metro_lines", "rail_lines", "ferry_lines",
            "districts", "player_is_mayor", "mayor_terms", "promises_kept",
        };

        EntityQuery m_Segments;
        EntityQuery m_Lines;
        EntityQuery m_Ferries;

        protected override void OnCreate()
        {
            m_Segments = GetEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            m_Lines = GetEntityQuery(ComponentType.ReadOnly<BusLine>());
            // Ferry lines run on their own (issue #215), not as bus lines.
            m_Ferries = GetEntityQuery(ComponentType.ReadOnly<FerryLine>());
            RuleStats.Register("road_length_m", RoadMetres);
            RuleStats.Register("transit_lines", () => m_Lines.CalculateEntityCount());
            RuleStats.Register("bus_lines", () => Lines(LineGroup.Bus));
            RuleStats.Register("tram_lines", () => Lines(LineGroup.Tram));
            RuleStats.Register("metro_lines", () => Lines(LineGroup.Metro));
            RuleStats.Register("rail_lines", () => Lines(LineGroup.Rail));
            RuleStats.Register("ferry_lines", () => Lines(LineGroup.Ferry) + m_Ferries.CalculateEntityCount());
            RuleStats.Register("districts", () => MapSession.HasMap ? MapSession.Current.Districts.Count : 0);
            RuleStats.Register("player_is_mayor", () => PoliticsSession.Current?.PlayerIsMayor == true ? 1 : 0);
            RuleStats.Register("mayor_terms", MayorTerms);
            RuleStats.Register("promises_kept", PromisesKept);
            Enabled = false;
        }

        protected override void OnDestroy()
        {
            foreach (string name in Names)
            {
                RuleStats.Unregister(name);
            }
        }

        protected override void OnUpdate()
        {
        }

        /// <summary>Whole metres, summed from centimetres so the order of the segments cannot change the total.</summary>
        long RoadMetres()
        {
            using NativeArray<RoadSegment> all = m_Segments.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            long cm = 0;
            foreach (RoadSegment s in all)
            {
                cm += (long)System.Math.Round(s.Length * 100.0);
            }

            return cm / 100;
        }

        long Lines(LineGroup group)
        {
            using NativeArray<BusLine> all = m_Lines.ToComponentDataArray<BusLine>(Allocator.Temp);
            long n = 0;
            foreach (BusLine l in all)
            {
                if (GroupOf(l.Mode) == group) n++;
            }

            return n;
        }

        /// <summary>The families the line statistics count: buses (with trolleybuses and coaches), trams (with light rail), metro, trains, ferries.</summary>
        public enum LineGroup : byte
        {
            Bus,
            Tram,
            Metro,
            Rail,
            Ferry,
            Other,
        }

        public static LineGroup GroupOf(TransitMode mode)
        {
            switch (mode)
            {
                case TransitMode.Bus:
                case TransitMode.Trolleybus:
                case TransitMode.Coach:
                    return LineGroup.Bus;
                case TransitMode.Tram:
                case TransitMode.LightRail:
                    return LineGroup.Tram;
                case TransitMode.Metro:
                    return LineGroup.Metro;
                case TransitMode.CommuterRail:
                case TransitMode.HeavyRail:
                case TransitMode.HighSpeedRail:
                    return LineGroup.Rail;
                case TransitMode.Ferry:
                    return LineGroup.Ferry;
                default:
                    return LineGroup.Other;
            }
        }

        /// <summary>Terms in a row the player's party has held the mayor's office; 0 when someone else is mayor or no politics runs.</summary>
        static long MayorTerms()
        {
            PoliticsWorld p = PoliticsSession.Current;
            return p != null && p.PlayerIsMayor ? p.MayorTerms : 0;
        }

        /// <summary>Promises the player's party made and kept, over the whole game.</summary>
        static long PromisesKept()
        {
            PoliticsWorld p = PoliticsSession.Current;
            if (p == null)
            {
                return 0;
            }

            long kept = 0;
            foreach (Promise promise in p.Promises)
            {
                if (promise.PartyId == p.PlayerPartyId && promise.Status == PromiseStatus.Kept) kept++;
            }

            return kept;
        }
    }
}
