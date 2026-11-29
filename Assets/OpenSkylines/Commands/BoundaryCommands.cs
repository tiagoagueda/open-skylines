using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// The municipality gives a neighbour land of its own (issue #576): its
    /// cells within a radius that border the neighbour become the
    /// neighbour's, and the households living on them leave the full
    /// simulation for the neighbour's record (with the jobs of its
    /// buildings). Only the rules issue it: what a neighbour asked for, once
    /// the city's politics approved it (decision kind <c>annexation</c>,
    /// <see cref="BoundaryVotes.Cession"/>). Kept in saved games while its
    /// proposal is open (payload <c>territory.cede</c>).
    /// </summary>
    public sealed class CedeTerritoryCommand : ISimCommand, IProposalPayload, IValidatedCommand, IIssuedCommand
    {
        /// <summary>Who issued it; anything but the rules is refused (a player gives land away only through politics).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.Rules;

        public const float MaxRadius = 2_000f;

        public string Validate() => CommandLimits.Range("Radius", Radius, 1f, MaxRadius);

        public readonly byte Neighbour;
        public readonly float2 Centre;
        public readonly float Radius;

        /// <summary>Cells that became the neighbour's, -1 when refused.</summary>
        public int CellsCeded { get; private set; }

        public CedeTerritoryCommand(byte neighbour, float2 centre, float radius)
        {
            Neighbour = neighbour;
            Centre = centre;
            Radius = math.clamp(radius, 1f, MaxRadius);
        }

        public void Apply(EntityManager em, ulong tick)
        {
            CellsCeded = -1;
            if (Issuer != GovernanceActors.Rules || !TerritoryChange.TryBegin(em, Neighbour, out TerritoryChange change, out _))
            {
                return;
            }

            List<int2> cells = BoundaryOffers.CityCellsBordering(change, Neighbour, Centre, Radius);
            if (cells.Count == 0)
            {
                return;
            }

            // Who lives and works there joins the neighbour's record.
            var on = new HashSet<int2>(cells);
            CategoryLayer layer = change.Layer;
            int residents = 0, jobs = 0;
            var leaving = new List<Entity>();
            using (NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp))
            {
                foreach (Entity e in households)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.IsHomeless || !on.Contains(BoundaryOffers.CellOf(layer, h.HomePosition.xz))) continue;
                    residents += em.GetBuffer<Person>(e, true).Length;
                    leaving.Add(e);
                }
            }

            foreach (Entity e in leaving) HouseholdOps.Remove(em, e);
            using (EntityQuery buildings = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Zoning.Building>()))
            using (NativeArray<Core.Zoning.Building> all = buildings.ToComponentDataArray<Core.Zoning.Building>(Allocator.Temp))
            {
                foreach (Core.Zoning.Building b in all)
                {
                    if (on.Contains(BoundaryOffers.CellOf(layer, b.Plot.Centre))) jobs += Math.Max(0, b.Jobs);
                }
            }

            layer.SetCells(cells, Neighbour);
            change.Neighbours.Gain(Neighbour, residents, jobs);
            CityMarkets.Neighbours = change.Neighbours;
            if (leaving.Count > 0) PopulationStatsSystem.RecountNow = true;
            CellsCeded = cells.Count;
            NotificationFeed.Post(change.NowMs, NotificationArea.Planning, Importance.Notable,
                Translations.T("The municipality ceded {0} to {1}", Core.Setup.DisplayUnits.Area(BoundaryChanges.Hectares(cells.Count, layer.CellSize) * 10_000), change.NameText),
                Translations.T("{0} residents live in {1} now.", residents, change.NameText), new float3(Centre.x, 0f, Centre.y), "territory");
        }

        public string PayloadId => "territory.cede";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Neighbour);
            o.Write(Centre.x);
            o.Write(Centre.y);
            o.Write(Radius);
        }

        [ProposalPayloadReader("territory.cede")]
        static CedeTerritoryCommand ReadPayload(BinaryReader i)
        {
            byte n = i.ReadByte();
            var centre = new float2(i.ReadSingle(), i.ReadSingle());
            return new CedeTerritoryCommand(n, centre, i.ReadSingle());
        }
    }

    /// <summary>
    /// Neighbours coming to the city about their boundary (issue #576): once a
    /// month, <see cref="BoundaryVotes.Plan"/> may have a summed neighbour
    /// offer land bordering the city (a proposal to annex it, its own
    /// assembly having agreed) or ask for land of the city's bordering it (a
    /// proposal to cede it). The land is a circle around a border cell picked
    /// by the plan's hash; the city's politics decides either. The government
    /// system calls it, on every machine at the same tick.
    /// </summary>
    public static class BoundaryOffers
    {
        /// <summary>The radius of the land a neighbour offers or asks for, metres.</summary>
        public const float Radius = 200f;

        public static void Propose(EntityManager em, uint seed, long month)
        {
            TerrainMap map = MapSession.Current;
            NeighbourSet set = map == null ? null : NeighbourSession.Of(map);
            if (set == null || PoliticsSession.Current == null)
            {
                return;
            }

            var candidates = new List<(byte, int, int)>();
            foreach (NeighbourMunicipality n in set.Summed) candidates.Add((n.Number, n.Population, n.GrowthOverLastYearPermille));
            candidates.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            if (!(BoundaryVotes.Plan(seed, month, candidates) is BoundaryProposal plan) || !TerritoryChange.TryBegin(em, plan.Neighbour, out TerritoryChange change, out _))
            {
                return;
            }

            CategoryLayer layer = change.Layer;
            byte from = plan.Offer == BoundaryOffer.Cede ? plan.Neighbour : TerritorySet.Governed;
            byte beside = plan.Offer == BoundaryOffer.Cede ? TerritorySet.Governed : plan.Neighbour;
            List<int2> border = BorderCells(change, from, beside);
            if (border.Count == 0)
            {
                return;
            }

            int2 pick = border[(int)(plan.Pick % (ulong)border.Count)];
            float2 centre = layer.CellPosition(0, pick.x, pick.y);
            var at = new Core.Economy.MapPoint((int)math.round(centre.x), (int)math.round(centre.y));
            if (plan.Offer == BoundaryOffer.Cede)
            {
                long before = BoundaryChanges.Count(change.Cell, plan.Neighbour, change.Columns, change.Rows);
                long cells = CountWithin(change, plan.Neighbour, centre, Radius);
                int residents = NeighbourSet.ShareOf(change.Record.Population, cells, before);
                var annex = new AnnexTerritoryCommand(plan.Neighbour, centre, Radius, approved: true);
                if (PoliticsSession.Gate(PlayerRequests.Annexation(-1, change.Name, plan.Neighbour, BoundaryChanges.Hectares(cells, layer.CellSize), residents, at, (int)Radius, annex), out _))
                {
                    CommandQueue.EnqueueFromRules(annex);
                }

                Post(change, Translations.T("{0} offers land to the municipality", change.NameText));
            }
            else
            {
                long cells = CityCellsBordering(change, plan.Neighbour, centre, Radius).Count;
                var cede = new CedeTerritoryCommand(plan.Neighbour, centre, Radius);
                if (PoliticsSession.Gate(BoundaryVotes.Cession(change.Name, plan.Neighbour, BoundaryChanges.Hectares(cells, layer.CellSize), 0, at, (int)Radius, cede), out _))
                {
                    CommandQueue.EnqueueFromRules(cede);
                }

                Post(change, Translations.T("{0} asks for land of the municipality", change.NameText));
            }
        }

        static void Post(TerritoryChange change, string title) =>
            NotificationFeed.Post(change.NowMs, NotificationArea.Planning, Importance.Notable, title,
                Translations.T("It goes to the municipality's politics: see the proposals."), null, "territory");

        /// <summary>The cell of the territory layer's finest level a map position lies in.</summary>
        public static int2 CellOf(CategoryLayer layer, float2 xz) => (int2)math.floor((xz - layer.Map.Min) / layer.CellSize);

        /// <summary>The governed municipality's cells within the circle that border <paramref name="neighbour"/>'s land, sorted.</summary>
        internal static List<int2> CityCellsBordering(TerritoryChange change, byte neighbour, float2 centre, float radius)
        {
            var result = new List<int2>();
            CategoryLayer layer = change.Layer;
            int2 lo = math.max((int2)math.floor((centre - radius - layer.Map.Min) / layer.CellSize), 0);
            int2 hi = math.min((int2)math.ceil((centre + radius - layer.Map.Min) / layer.CellSize), new int2(change.Columns - 1, change.Rows - 1));
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    if (change.Cell(i, j) != TerritorySet.Governed || math.distance(layer.CellPosition(0, i, j), centre) > radius) continue;
                    result.Add(new int2(i, j));
                }
            }

            // Only land touching the neighbour, so it stays in one piece.
            return result.Exists(c => Next(change, c, neighbour)) ? result : new List<int2>();
        }

        static long CountWithin(TerritoryChange change, byte value, float2 centre, float radius)
        {
            CategoryLayer layer = change.Layer;
            int2 lo = math.max((int2)math.floor((centre - radius - layer.Map.Min) / layer.CellSize), 0);
            int2 hi = math.min((int2)math.ceil((centre + radius - layer.Map.Min) / layer.CellSize), new int2(change.Columns - 1, change.Rows - 1));
            long n = 0;
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    if (change.Cell(i, j) == value && math.distance(layer.CellPosition(0, i, j), centre) <= radius) n++;
                }
            }

            return n;
        }

        // Cells of `value` next to a cell of `beside`, in row order.
        static List<int2> BorderCells(TerritoryChange change, byte value, byte beside)
        {
            var result = new List<int2>();
            for (int j = 0; j < change.Rows; j++)
            {
                for (int i = 0; i < change.Columns; i++)
                {
                    if (change.Cell(i, j) == value && Next(change, new int2(i, j), beside)) result.Add(new int2(i, j));
                }
            }

            return result;
        }

        static bool Next(TerritoryChange change, int2 c, byte value) =>
            (c.x > 0 && change.Cell(c.x - 1, c.y) == value) || (c.x + 1 < change.Columns && change.Cell(c.x + 1, c.y) == value) ||
            (c.y > 0 && change.Cell(c.x, c.y - 1) == value) || (c.y + 1 < change.Rows && change.Cell(c.x, c.y + 1) == value);
    }
}
