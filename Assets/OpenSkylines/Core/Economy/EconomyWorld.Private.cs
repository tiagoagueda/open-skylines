using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenSkylines.Core.Economy
{
    // Private schools, clinics and security firms (issue #298, docs/ECONOMY.md "Private services").
    public sealed partial class EconomyWorld
    {
        /// <summary>Who subscribes to which private service, and the days they were served. Saved by its own section.</summary>
        public PrivateServiceUse PrivateUse { get; } = new PrivateServiceUse();

        List<GoodDef> m_PrivateGoods;

        /// <summary>The catalogue's private services (goods with a <c>private</c> table), in catalogue order.</summary>
        public IReadOnlyList<GoodDef> PrivateGoods => m_PrivateGoods ??= Catalog.Goods.Where(g => g.IsPrivateService).ToList();

        /// <summary>A household's points for an effect from the private services it was served last month (the best one).</summary>
        public int PrivatePoints(int householdId, string effect)
        {
            int best = 0;
            foreach (GoodDef g in PrivateGoods)
            {
                if (g.Private.Effect != effect) continue;
                PrivateServiceUse.Entry e = PrivateUse.Get(householdId, g.Index);
                if (e != null) best = Math.Max(best, PrivateServices.PointsFor(g.Private, e.DaysLastMonth));
            }

            return best;
        }

        long IncomeRatioMilli(in HouseholdView h) =>
            EconomyMath.Clamp(h.MonthlyIncomeCents / Math.Max(1, h.Persons) * 1000 / Math.Max(1, Tuning.ReferenceIncomePerPersonCents), 250, 4000);

        /// <summary>Each morning, after the households are read: who buys which private service today, and for how many.</summary>
        void PlanPrivateServices()
        {
            PrivateUse.ClearPlan();
            if (PrivateGoods.Count == 0) return;
            foreach (HouseholdView h in m_Households)
            {
                if (h.Persons <= 0) continue;
                long ratio = IncomeRatioMilli(h);
                foreach (GoodDef g in PrivateGoods)
                {
                    int clients = PrivateServices.ClientsOf(g.Private, h);
                    if (clients > 0 && PrivateServices.TakesUp(g.Private, Seed, h.Id, g.Id, ratio)) PrivateUse.Plan(h.Id, g.Index, clients);
                }
            }
        }

        /// <summary>
        /// A household's private services for the day, in its shopping slice:
        /// the whole day's use from one firm with room for all of it (the
        /// cheapest within reach, counting the way), or nothing. Unserved,
        /// the fee it would have paid shows as room for a local firm. No sales
        /// tax: education, health care and their like are exempt.
        /// </summary>
        void ShopPrivate(in HouseholdView h)
        {
            if (PrivateGoods.Count == 0 || m_Offering == null) return;
            foreach (GoodDef g in PrivateGoods)
            {
                PrivateServiceUse.Entry plan = PrivateUse.Get(h.Id, g.Index);
                if (plan == null || plan.Clients <= 0) continue;
                long qty = plan.Clients * g.Private.MuPerClientDay;

                Firm provider = null;
                long bestScore = long.MaxValue;
                foreach (Firm s in m_Offering[g.Index])
                {
                    if (s.Industry.Kind != IndustryKind.Service || s.WorkPermille == 0 || s.Stock[g.Index] < qty) continue;
                    long d = s.Position.DistanceTo(h.Home);
                    if (d > Tuning.MaxShoppingDistanceM) continue;
                    long score = s.Price[g.Index] * (20_000 + d) / 20_000;
                    if (score < bestScore || score == bestScore && provider != null && s.Id < provider.Id)
                    {
                        bestScore = score;
                        provider = s;
                    }
                }

                if (provider == null)
                {
                    // No place free nearby: the want shows as room for a new school, clinic or firm.
                    m_ThisMonth[g.Index].UnmetMu += qty;
                    m_ThisMonth[g.Index].ImportValueCents += EconomyMath.Value(qty, g.WorldPriceCents);
                    continue;
                }

                long price = provider.Price[g.Index];
                long value = EconomyMath.Value(qty, price);
                if (value <= 0 || !Services.Households.TryDebit(h.Id, value, MoneyReason.Purchase))
                {
                    m_ThisMonth[g.Index].UnmetMu += qty;
                    continue;
                }

                provider.Stock[g.Index] -= qty;
                provider.SoldToday[g.Index] += qty;
                provider.Cash += value;
                provider.ThisMonth.Sales += value;
                m_ThisMonth[g.Index].SoldToHouseholdsMu += qty;
                m_ThisMonth[g.Index].ConsumedMu += qty;
                m_ThisMonth[g.Index].PriceSumCents += price;
                m_ThisMonth[g.Index].PriceCount++;
                PrivateUse.Served(h.Id, g.Index);
            }
        }
    }
}
