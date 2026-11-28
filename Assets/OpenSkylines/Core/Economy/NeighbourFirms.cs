using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// A neighbour's summed jobs become firms (issue #576): when a neighbour
    /// comes to be governed, firms open on the free sites of its land for the
    /// jobs its record counted, through the economy's own founding
    /// (<see cref="EconomyWorld.Found"/>, the sites' own search,
    /// <see cref="IFirmSites.TryFindSite"/>), each industry of the catalogue
    /// in turn, each firm sized to the jobs still to place (within its
    /// industry's workers and its site's floor). Deterministic: the catalogue's
    /// order and the sites' search. Pure.
    /// </summary>
    public static class NeighbourFirms
    {
        /// <summary>At most this many firms are opened at once.</summary>
        public const int MaxFirms = 400;

        /// <summary>
        /// Opens firms for <paramref name="jobs"/> jobs on the land
        /// <paramref name="onLand"/> says is the neighbour's, the search
        /// starting at <paramref name="near"/>. Returns the jobs placed.
        /// </summary>
        public static int Found(EconomyWorld economy, Func<MapPoint, bool> onLand, MapPoint near, int jobs, out int firms)
        {
            firms = 0;
            if (economy == null || onLand == null || jobs <= 0 || economy.Services?.Sites == null)
            {
                return 0;
            }

            var industries = new List<IndustryDef>();
            foreach (IndustryDef i in economy.Catalog.Industries)
            {
                // Firms that need a natural resource under them, or nobody to work, are the market's to found where the ground allows.
                if (economy.ResourceNeeded(i) == null && i.StartWorkers > 0 && i.FloorAreaPerWorkerM2 > 0) industries.Add(i);
            }

            int placed = 0;
            var stuck = new HashSet<int>();
            while (placed < jobs && firms < MaxFirms && stuck.Count < industries.Count)
            {
                foreach (IndustryDef i in industries)
                {
                    if (placed >= jobs || firms >= MaxFirms) break;
                    if (stuck.Contains(i.Index)) continue;
                    int area = i.StartWorkers * i.FloorAreaPerWorkerM2;
                    if (!economy.Services.Sites.TryFindSite(i.LandUse, i.PollutionClass, area, null, near, out FirmSite site) || !onLand(site.Position))
                    {
                        stuck.Add(i.Index);   // no free site of its kind on the neighbour's land
                        continue;
                    }

                    Firm f = economy.Found(i, site);
                    int room = Math.Max(i.StartWorkers, site.FloorAreaM2 / i.FloorAreaPerWorkerM2);
                    int workers = Math.Max(i.MinWorkers, Math.Min(Math.Min(i.MaxWorkers, room), jobs - placed));
                    f.TargetWorkers = Math.Max(f.TargetWorkers, workers);
                    placed += workers;
                    firms++;
                }
            }

            return Math.Min(placed, jobs);
        }

        /// <summary>
        /// The business taxes the firms on a neighbour's land paid last month,
        /// at the governed municipality's share (issue #576): what the governed
        /// municipality hands over to the neighbour's own budget. By neighbour.
        /// </summary>
        public static SortedDictionary<byte, long> TaxesPaidBy(EconomyWorld economy, Func<MapPoint, byte> territoryAt, Func<byte, bool> isPlayerRun)
        {
            var result = new SortedDictionary<byte, long>();
            if (economy == null || territoryAt == null || isPlayerRun == null)
            {
                return result;
            }

            int shareBp = EconomyMath.BasisPoints;
            List<TaxRate> profit = economy.HomeBudget.TaxesOn(TaxBase.BusinessProfit);
            if (profit.Count > 0) shareBp = profit[0].MunicipalShareBp;
            foreach (Firm f in economy.Firms)
            {
                if (f.State != FirmState.Active || f.LastMonth.Taxes <= 0) continue;
                byte at = territoryAt(f.Position);
                if (!isPlayerRun(at)) continue;
                long share = EconomyMath.ApplyBp(f.LastMonth.Taxes, shareBp);
                result[at] = (result.TryGetValue(at, out long sum) ? sum : 0) + share;
            }

            return result;
        }
    }
}
