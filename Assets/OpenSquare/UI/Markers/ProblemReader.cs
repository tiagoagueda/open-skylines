using System.Collections.Generic;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using OpenSquare.Simulation.People;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Underground;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.UI
{
    /// <summary>
    /// Reads what <see cref="ProblemFacts"/> needs to know about a finished
    /// building from the world, for the problem icons and the hover card. Only
    /// reads. Keeps a <see cref="RoadReachGrid"/> of the streets, rebuilt when
    /// the road network changes.
    /// </summary>
    public sealed class ProblemReader
    {
        /// <summary>Length of the straight pieces a road's curve is cut into, metres.</summary>
        const float PieceMetres = 16f;

        readonly RoadReachGrid m_Grid = new RoadReachGrid();
        readonly Dictionary<string, bool> m_Streets = new Dictionary<string, bool>();
        World m_World;
        TerrainMap m_Map;
        uint m_Version;
        bool m_Built;

        /// <summary>Rebuilds the grid of streets when the road network or the map changed.</summary>
        public void FollowRoads(World world)
        {
            EntityManager em = world.EntityManager;
            uint version = RoadNetworkEditor.GetVersion(em);
            TerrainMap map = MapSession.HasMap ? MapSession.Current : null;
            if (m_Built && world == m_World && map == m_Map && version == m_Version) return;
            m_World = world;
            m_Map = map;
            m_Version = version;
            m_Built = true;
            m_Grid.Clear();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            using NativeArray<Entity> segments = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in segments)
            {
                if (!IsStreet(em, e)) continue;
                RoadSegment s = em.GetComponentData<RoadSegment>(e);
                float half = SegmentCrossSection.HalfWidth(em, e);
                int pieces = math.max(1, (int)math.ceil(s.Length / PieceMetres));
                float3 from = s.Curve.Position(0f);
                for (int k = 1; k <= pieces; k++)
                {
                    float3 to = s.Curve.Position(k / (float)pieces);
                    m_Grid.Add(from.x, from.z, to.x, to.z, half);
                    from = to;
                }
            }
        }

        /// <summary>A road a building can be reached by: not a track of its own, and not wholly in a tunnel.</summary>
        bool IsStreet(EntityManager em, Entity segment)
        {
            if (em.HasComponent<RoadTunnel>(segment) && em.GetComponentData<RoadTunnel>(segment).Stretch) return false;
            if (!em.HasComponent<RoadCrossSectionInfo>(segment)) return true;

            // Asked once per preset: reading a whole cross-section for every segment would be too dear.
            string preset = em.GetComponentData<RoadCrossSectionInfo>(segment).PresetId.ToString();
            if (!m_Streets.TryGetValue(preset, out bool street))
            {
                CrossSection section = SegmentCrossSection.Read(em, segment);
                m_Streets[preset] = street = section == null || section.Network == TrackNetwork.Road;
            }

            return street;
        }

        /// <summary>Puts a building's utilities and hookup record into <paramref name="input"/> (the icons and the city problems list both).</summary>
        public static void ReadUtilities(EntityManager em, Entity e, ref ProblemInput input)
        {
            if (UtilityStatus.SolvedAtMs == 0 || !em.HasComponent<UtilityService>(e)) return;
            UtilityService s = em.GetComponentData<UtilityService>(e);
            UtilityHookup hookup = em.HasComponent<UtilityHookup>(e) ? em.GetComponentData<UtilityHookup>(e) : default;
            input.UtilitiesKnown = true;
            input.Power = s.Power;
            input.Water = s.Water;
            input.Sewage = s.Sewage;
            input.Missing = hookup.Missing;
            input.Ever = hookup.State.Ever;
        }

        /// <summary>Puts whether a street reaches a building into <paramref name="input"/>, once <see cref="FollowRoads"/> has run (the icons and the city problems list both).</summary>
        public void ReadRoad(in Building b, ref ProblemInput input)
        {
            if (!m_Built) return;
            // The plot's front edge touches the street (BuildingConsumers); an imported building may be reached from its middle.
            Rect2 lot = b.Plot.Area > 0f ? b.Plot : b.Footprint;
            float2 front = lot.Point(new float2(0f, lot.HalfSize.y));
            input.RoadChecked = true;
            input.ReachesRoad = m_Grid.Reaches(front.x, front.y) || m_Grid.Reaches(b.Footprint.Centre.x, b.Footprint.Centre.y);
        }

        /// <summary>What is known about a finished building.</summary>
        public ProblemInput Read(EntityManager em, Entity e, in Building b)
        {
            var input = new ProblemInput { Abandoned = BuildingCondition.IsAbandoned(em, e) };
            if (input.Abandoned) return input;

            ReadRoad(b, ref input);
            ReadUtilities(em, e, ref input);

            EconomyWorld economy = EconomySession.Current;
            if (economy != null && em.HasComponent<FirmSiteSlot>(e))
            {
                int firmId = em.GetComponentData<FirmSiteSlot>(e).FirmId;
                Firm firm = firmId >= 0 ? economy.FirmById(firmId) : null;
                if (firm?.Industry != null && firm.State == FirmState.Active)
                {
                    input.HasFirm = true;
                    input.FirmKind = firm.Industry.Kind;
                    input.FirmAgeDays = (int)math.max(0L, (economy.NowMs - firm.FoundedMs) / GameCalendar.MsPerDay);
                    input.Workers = firm.Workers;
                    input.TargetWorkers = firm.TargetWorkers;
                    input.LastRevenueCents = firm.LastMonth.Revenue;
                    input.LastSalesCents = firm.LastMonth.Sales;
                    input.WeakSalesCents = firm.WeakSalesCents;
                }
            }

            input.CrimeIndex = CrimeSession.At(b.Footprint.Centre.x, b.Footprint.Centre.y);
            return input;
        }
    }
}
