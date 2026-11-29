using System;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// Optional, for an <see cref="IHouseholdDirectory"/> whose households
    /// buy some goods through their own model (issue #575: a car's fuel, the
    /// car itself and its repairs come from its bill, <c>Core/Transport/CarCosts</c>):
    /// the economy's daily shopping leaves those goods out, so nothing is paid twice.
    /// </summary>
    public interface IGoodsBoughtElsewhere
    {
        bool BuysElsewhere(GoodDef good);
    }

    public sealed partial class EconomyWorld
    {
        /// <summary>At most this many sellers share one purchase (the cheapest first).</summary>
        const int MaxSellersPerPurchase = 4;

        /// <summary>
        /// A household near <paramref name="home"/> spends <paramref name="cents"/>
        /// on <paramref name="goodId"/> that its own model already took from
        /// its savings (issue #575: fuel for its cars, the cars and their
        /// repairs): bought from the sellers in reach (retail and service
        /// firms with stock, the cheapest counting the way first, ties by
        /// firm id), the rest from outside, which shows as room for a local
        /// seller. Returns what local firms received. Nothing is debited here,
        /// and no sales tax is added: the bill is what it is. A good the
        /// catalog does not have: nothing, the money has left the city.
        /// </summary>
        public long SellToHousehold(MapPoint home, string goodId, long cents)
        {
            if (cents <= 0)
            {
                return 0;
            }

            GoodDef g = Catalog.Good(goodId);
            if (g == null)
            {
                return 0;
            }

            if (m_Offering == null || m_OfferingDirty)
            {
                RebuildOffering();
            }

            long left = cents, sold = 0;
            Firm last = null;
            for (int n = 0; n < MaxSellersPerPurchase && left > 0; n++)
            {
                Firm seller = null;
                long bestScore = long.MaxValue;
                foreach (Firm s in m_Offering[g.Index])
                {
                    if (s.Industry.Kind != IndustryKind.Retail && s.Industry.Kind != IndustryKind.Service || s.WorkPermille == 0 || s.Stock[g.Index] <= 0 || s.Price[g.Index] <= 0) continue;
                    if (last != null && (s.Id == last.Id || s.Stock[g.Index] <= 0)) continue;
                    long d = s.Position.DistanceTo(home);
                    if (d > Tuning.MaxShoppingDistanceM) continue;
                    long score = s.Price[g.Index] * (20_000 + d) / 20_000;
                    if (score < bestScore || score == bestScore && seller != null && s.Id < seller.Id)
                    {
                        bestScore = score;
                        seller = s;
                    }
                }

                if (seller == null)
                {
                    break;
                }

                long price = seller.Price[g.Index];
                long qty = Math.Min(EconomyMath.Affordable(left, price), seller.Stock[g.Index]);
                long value = EconomyMath.Value(qty, price);
                if (qty <= 0 || value <= 0)
                {
                    break;
                }

                seller.Stock[g.Index] -= qty;
                seller.SoldToday[g.Index] += qty;
                seller.Cash += value;
                seller.ThisMonth.Sales += value;
                if (m_ThisMonth != null)
                {
                    m_ThisMonth[g.Index].SoldToHouseholdsMu += qty;
                    m_ThisMonth[g.Index].ConsumedMu += qty;
                    m_ThisMonth[g.Index].PriceSumCents += price;
                    m_ThisMonth[g.Index].PriceCount++;
                }

                left -= value;
                sold += value;
                last = seller;
            }

            if (left > 0 && m_ThisMonth != null)
            {
                // Bought outside the city: the money leaves, and shows room for a local seller.
                m_ThisMonth[g.Index].ImportValueCents += left;
                m_ThisMonth[g.Index].ImportCents += left;
            }

            return sold;
        }
    }
}
