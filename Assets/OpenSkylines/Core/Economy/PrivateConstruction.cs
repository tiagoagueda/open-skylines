using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    /// <summary>A private building site asking for a day of work (issue #276).</summary>
    public struct SiteWorkOrder
    {
        /// <summary>The site's persistent id, for the caller; the economy does not keep it.</summary>
        public ulong SiteId;

        public MapPoint Position;

        /// <summary>Floor built, basements included, square metres.</summary>
        public int FloorAreaM2;

        /// <summary>The site's planned build time in calendar days (at least 1).</summary>
        public int BuildDays;
    }

    /// <summary>What private building sites got on one day (not saved: the next day works it out again).</summary>
    public struct ConstructionDay
    {
        public int Sites;

        /// <summary>Work wanted, done by local building firms, by builders from outside, and not done, in milli-hours.</summary>
        public long NeededMu;
        public long LocalMu;
        public long OutsideMu;
        public long ShortMu;

        /// <summary>What developers paid the builders, in cents.</summary>
        public long PaidCents;

        /// <summary>Share of the wanted work done, in thousandths (1000 with no sites).</summary>
        public int WorkPermille => NeededMu <= 0 ? 1000 : (int)((LocalMu + OutsideMu) * 1000 / NeededMu);
    }

    /// <summary>
    /// Private construction (issue #276): developers' building sites buy hours
    /// of building work (the good <see cref="ConstructionGoodId"/>) each day,
    /// from local building firms first (agents of an industry that makes the
    /// good, hiring from the labour market and buying materials like any
    /// firm, using them as the work is sold: <see cref="IndustryDef.InputsOnSale"/>),
    /// cheapest first, then from builders outside the municipality, who take
    /// on only so much a day (<see cref="EconomyTuning.OutsideBuildersMuPerDay"/>)
    /// at a markup. Work bought outside is an import and a signal for founding
    /// a local building firm; work nobody can do is a shortage, and the site
    /// waits for it (the caller delays it). Developers pay from outside the
    /// city's accounts. Deterministic: sites in the order given, builders by id.
    /// </summary>
    public sealed partial class EconomyWorld
    {
        /// <summary>The good building sites buy: hours of building work.</summary>
        public const string ConstructionGoodId = "construction";

        /// <summary>What private sites got on the last day they asked (not saved).</summary>
        public ConstructionDay LastConstructionDay { get; private set; }

        readonly List<Firm> m_Builders = new List<Firm>();

        /// <summary>A site's work for a day: its floor area times the hours a square metre takes, over its build days, milli-hours.</summary>
        public long SiteDailyWorkMu(int floorAreaM2, int buildDays) =>
            EconomyMath.MulDiv(Math.Max(0, floorAreaM2), Tuning.ConstructionMilliHoursPerM2, Math.Max(1, buildDays));

        /// <summary>
        /// Buys a day of work for each site, in the order given, and writes
        /// the share of it done into <paramref name="donePermille"/> (1000 when
        /// the economy has no construction good: building then costs nothing).
        /// Call once per calendar day.
        /// </summary>
        public void WorkSites(IReadOnlyList<SiteWorkOrder> sites, int[] donePermille)
        {
            var day = new ConstructionDay { Sites = sites.Count };
            GoodDef good = Catalog.Good(ConstructionGoodId);
            if (good == null)
            {
                for (int i = 0; i < sites.Count; i++) donePermille[i] = 1000;
                LastConstructionDay = day;
                return;
            }

            int g = good.Index;
            if (m_OfferingDirty) RebuildOffering();
            m_Builders.Clear();
            foreach (Firm f in m_Offering[g])
            {
                if (f.State == FirmState.Active && f.Industry.Kind != IndustryKind.Retail && f.Industry.Kind != IndustryKind.Service) m_Builders.Add(f);
            }

            long outsidePrice = m_Regions[0].Price[g] + EconomyMath.ApplyBp(m_Regions[0].Price[g], Tuning.OutsideBuildersMarkupBp);
            long outsideLeft = Tuning.OutsideBuildersMuPerDay;
            for (int i = 0; i < sites.Count; i++)
            {
                SiteWorkOrder site = sites[i];
                long need = SiteDailyWorkMu(site.FloorAreaM2, site.BuildDays);
                long left = need;
                day.NeededMu += need;

                // Local building firms, cheapest first (the nearer on a tie, then by id).
                while (left > 0)
                {
                    Firm best = null;
                    long bestCanMu = 0;
                    foreach (Firm f in m_Builders)
                    {
                        long can = WorkOnOffer(f, g);
                        if (can <= 0) continue;
                        if (best == null || f.Price[g] < best.Price[g] ||
                            f.Price[g] == best.Price[g] && f.Position.DistanceTo(site.Position) < best.Position.DistanceTo(site.Position))
                        {
                            best = f;
                            bestCanMu = can;
                        }
                    }

                    if (best == null) break;
                    long qty = Math.Min(left, bestCanMu);
                    long value = EconomyMath.Value(qty, best.Price[g]);
                    SellSiteWork(best, g, qty);
                    best.Cash += value;
                    best.ThisMonth.Sales += value;
                    m_ThisMonth[g].PriceSumCents += best.Price[g];
                    m_ThisMonth[g].PriceCount++;
                    day.LocalMu += qty;
                    day.PaidCents += value;
                    left -= qty;
                }

                // Builders from outside, while they have room today: an import, and room for a local firm.
                if (left > 0 && outsideLeft > 0)
                {
                    long qty = Math.Min(left, outsideLeft);
                    long value = EconomyMath.Value(qty, outsidePrice);
                    outsideLeft -= qty;
                    m_ThisMonth[g].ImportedMu += qty;
                    m_ThisMonth[g].ImportValueCents += value;
                    m_ThisMonth[g].ImportCents += value;
                    m_ThisMonth[g].ConsumedMu += qty;
                    day.OutsideMu += qty;
                    day.PaidCents += value;
                    left -= qty;
                }

                // Nobody to do the rest: the site waits, and the shortage shows as room for a building firm.
                if (left > 0)
                {
                    m_ThisMonth[g].UnmetMu += left;
                    m_ThisMonth[g].ImportValueCents += EconomyMath.Value(left, good.WorldPriceCents) / 4;
                    day.ShortMu += left;
                }

                donePermille[i] = need <= 0 ? 1000 : (int)((need - left) * 1000 / need);
            }

            LastConstructionDay = day;
        }

        /// <summary>Hours of work a building firm can still sell today: its day's capacity left, as far as its materials go.</summary>
        long WorkOnOffer(Firm f, int good)
        {
            long can = f.Stock[good];
            if (can <= 0 || !f.Industry.InputsOnSale) return can;
            long rate = OutputRate(f.Industry, good);
            if (rate <= 0) return 0;
            foreach (GoodRate r in f.Industry.Inputs)
            {
                if (Catalog.Goods[r.Good].IsService || r.MuPerWorkerDay <= 0) continue;
                can = Math.Min(can, EconomyMath.MulDiv(f.Stock[r.Good], rate, r.MuPerWorkerDay));
            }

            return can;
        }

        /// <summary>Takes sold work off a firm's day and uses the materials it takes.</summary>
        void SellSiteWork(Firm f, int good, long qty)
        {
            f.Stock[good] -= qty;
            f.SoldToday[good] += qty;
            m_ThisMonth[good].ConsumedMu += qty;
            if (!f.Industry.InputsOnSale) return;
            long rate = Math.Max(1, OutputRate(f.Industry, good));
            foreach (GoodRate r in f.Industry.Inputs)
            {
                if (Catalog.Goods[r.Good].IsService) continue;
                long used = Math.Min(f.Stock[r.Good], EconomyMath.MulDiv(qty, r.MuPerWorkerDay, rate));
                f.Stock[r.Good] -= used;
                m_ThisMonth[r.Good].ConsumedMu += used;
            }
        }

        static long OutputRate(IndustryDef industry, int good)
        {
            foreach (GoodRate r in industry.Outputs)
            {
                if (r.Good == good) return r.MuPerWorkerDay;
            }

            return 0;
        }
    }
}
