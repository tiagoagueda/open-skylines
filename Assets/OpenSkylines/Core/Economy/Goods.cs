using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    /// <summary>Where a good sits in the production chains.</summary>
    public enum GoodSector : byte
    {
        /// <summary>Grown, caught, felled, quarried or pumped.</summary>
        Primary,

        /// <summary>Made from other goods.</summary>
        Manufactured,

        /// <summary>Work done for someone, used where it is made; never shipped or stored.</summary>
        Service,
    }

    /// <summary>How a good travels. Decides which vehicles and which links can carry it.</summary>
    public enum CargoClass : byte
    {
        /// <summary>Services: nothing moves.</summary>
        None,
        /// <summary>Loose solids: grain, gravel, ore, logs.</summary>
        Bulk,
        /// <summary>Tankers and pipelines: oil, fuel, milk.</summary>
        Liquid,
        /// <summary>Pipelines and pressure tanks.</summary>
        Gas,
        /// <summary>Pallets and containers.</summary>
        General,
        /// <summary>Cold chain: fresh food, fish, medicines.</summary>
        Refrigerated,
        /// <summary>Car transporters.</summary>
        Vehicles,
    }

    /// <summary>
    /// Skill levels of jobs and workers. Deliberately few (design: "a small set
    /// of skill levels, not hundreds of professions"). The people model maps
    /// education to these levels.
    /// </summary>
    public enum SkillLevel : byte
    {
        /// <summary>No qualification needed: cleaning, picking, shelf stacking.</summary>
        Basic = 0,
        /// <summary>Vocational training: trades, operators, drivers, clerks.</summary>
        Skilled = 1,
        /// <summary>A degree: engineers, nurses, accountants, teachers.</summary>
        Professional = 2,
        /// <summary>Advanced degree or long experience: doctors, specialists, managers.</summary>
        Expert = 3,
    }

    /// <summary>What a firm of an industry does with its workers.</summary>
    public enum IndustryKind : byte
    {
        /// <summary>Turns inputs (or nothing, for primary industry) into stored, shippable goods.</summary>
        Producer,
        /// <summary>Buys goods in and sells them to households from its shelves.</summary>
        Retail,
        /// <summary>Produces a service that households come in for (hairdresser, restaurant).</summary>
        Service,
        /// <summary>Produces a service other firms buy (offices).</summary>
        Office,
    }

    /// <summary>
    /// One good of the economy, from content (see <c>core.economy/economy/goods.lua</c>).
    /// Mods add goods the same way.
    /// </summary>
    public sealed class GoodDef
    {
        public const int SkillCount = 4;

        /// <summary>Position in <see cref="GoodsCatalog.Goods"/>; arrays of per-good values use it.</summary>
        public int Index { get; internal set; }

        public string Id { get; set; }
        public string Name { get; set; }

        /// <summary>Whole unit, for display: "t", "MWh", "h", "item".</summary>
        public string Unit { get; set; } = "t";

        public GoodSector Sector { get; set; }
        public CargoClass Cargo { get; set; } = CargoClass.General;

        /// <summary>Price on the world market, in cents per whole unit.</summary>
        public long WorldPriceCents { get; set; }

        /// <summary>Mass of one whole unit, in kilograms (freight cost and vehicle loads).</summary>
        public long MassKgPerUnit { get; set; } = 1000;

        /// <summary>What a person buys of it in a day at the reference income, in micro-units (millionths of a unit).</summary>
        public long HouseholdMicroPerPersonDay { get; set; }

        /// <summary>
        /// How demand follows income, in thousandths: 0 = the same at any income
        /// (essentials), 1000 = proportional, more for luxuries.
        /// </summary>
        public int IncomeElasticityMilli { get; set; } = 1000;

        /// <summary>Order households give up spending when money runs short: lower = more essential.</summary>
        public int Necessity { get; set; } = 50;

        /// <summary>Lucide icon name for the panels.</summary>
        public string Icon { get; set; } = "package";

        /// <summary>
        /// A private alternative to a public service (issue #298): a school,
        /// a health plan or a security firm households subscribe to by
        /// income (<see cref="PrivateServices"/>); null for an ordinary good.
        /// </summary>
        public PrivateServiceDef Private { get; set; }

        /// <summary>
        /// The oil pipelines that carry it (issue #255, <see cref="OilPipelines"/>): "crude"
        /// for crude oil, "products" for refined fuels; null when no pipeline does.
        /// </summary>
        public string Pipeline { get; set; }

        /// <summary>
        /// Its tunnel restriction code as dangerous goods by road (ADR 8.6.4, issue #235,
        /// <see cref="Underground.TunnelDangerousGoods"/>): the vehicles carrying it keep out of
        /// tunnels of that category and stricter. <see cref="Underground.AdrTunnelCode.None"/> for
        /// goods that are not dangerous. Read from the good's <c>adr</c> letter.
        /// </summary>
        public Underground.AdrTunnelCode Adr { get; set; }

        public bool IsService => Sector == GoodSector.Service;
        public bool IsConsumer => HouseholdMicroPerPersonDay > 0;
        public bool IsPrivateService => Private != null;

        public override string ToString() => Id;
    }

    /// <summary>An amount of a good per worker and day, part of an industry's recipe.</summary>
    public readonly struct GoodRate
    {
        public readonly int Good;

        /// <summary>Milli-units per worker per day.</summary>
        public readonly long MuPerWorkerDay;

        public GoodRate(int good, long muPerWorkerDay)
        {
            Good = good;
            MuPerWorkerDay = muPerWorkerDay;
        }
    }

    /// <summary>
    /// A kind of firm: what it needs, what it makes or sells, who it employs,
    /// where it may stand. Content data, so mods add industries and chains.
    /// </summary>
    public sealed class IndustryDef
    {
        public int Index { get; internal set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public IndustryKind Kind { get; set; }

        /// <summary>Land-use plan group it may stand in: "industrial", "commercial", "agricultural", "mixed", "natural".</summary>
        public string LandUse { get; set; } = "industrial";

        /// <summary>Natural resource the site must have ("aggregates", "oil_gas", "forest"...), or null.</summary>
        public string Resource { get; set; }

        /// <summary>0 (none) to 3 (heavy), checked against the land-use class.</summary>
        public int PollutionClass { get; set; }

        /// <summary>Building floor area per worker, in square metres (real sizes: an office ~12, a factory ~60).</summary>
        public int FloorAreaPerWorkerM2 { get; set; } = 30;

        /// <summary>Share of jobs at each skill level, in thousandths; sums to 1000.</summary>
        public int[] SkillMixMilli { get; set; } = { 1000, 0, 0, 0 };

        public List<GoodRate> Inputs { get; } = new List<GoodRate>();
        public List<GoodRate> Outputs { get; } = new List<GoodRate>();

        /// <summary>Retail only: goods on the shelves.</summary>
        public List<int> Sells { get; } = new List<int>();

        /// <summary>Retail only: sales a worker can handle in a day, in cents.</summary>
        public long SalesCentsPerWorkerDay { get; set; }

        /// <summary>Retail only: margin over the purchase price, in basis points.</summary>
        public int MarkupBp { get; set; } = 2500;

        public int MinWorkers { get; set; } = 1;
        public int MaxWorkers { get; set; } = 500;

        /// <summary>Workers a newly founded firm starts with.</summary>
        public int StartWorkers { get; set; } = 3;

        /// <summary>
        /// Its inputs are used as its service is sold, not as it is made
        /// (building firms use materials as sites buy their work, issue #276).
        /// The stock of inputs still limits what it can offer in a day.
        /// </summary>
        public bool InputsOnSale { get; set; }

        /// <summary>
        /// Hauliers only (issue #301): the vans, rigid lorries and articulated
        /// lorries it runs per worker, in thousandths, by
        /// <see cref="Transport.DeliveryVehicle"/>; null for any other industry.
        /// </summary>
        public int[] FleetPerWorkerMilli { get; set; }

        /// <summary>Whether its firms are hauliers: they run a fleet and carry other firms' shipments (issue #301).</summary>
        public bool IsHaulier => FleetPerWorkerMilli != null;

        OpeningHours m_Hours;

        /// <summary>
        /// When its firms open (each varies it a little, see <see cref="Firm.Hours"/>):
        /// from content, or the usual hours of its <see cref="Kind"/>.
        /// </summary>
        public OpeningHours Hours
        {
            get => m_Hours.IsSet ? m_Hours : OpeningHours.For(Kind);
            set => m_Hours = value;
        }

        /// <summary>Whether customers come in (shops, restaurants, bars): workers come before opening and stay to closing.</summary>
        public bool CustomerFacing => Kind == IndustryKind.Retail || Kind == IndustryKind.Service;

        public bool Produces(int good)
        {
            foreach (GoodRate r in Outputs)
            {
                if (r.Good == good) return true;
            }

            return false;
        }

        /// <summary>Goods this industry offers: its outputs, or its shelves for retail. A struct, so a foreach over it allocates nothing (issue #557).</summary>
        public OfferedGoods Offers() => Kind == IndustryKind.Retail ? new OfferedGoods(Sells, null) : new OfferedGoods(null, Outputs);

        public override string ToString() => Id;
    }

    /// <summary>
    /// The goods an industry offers (<see cref="IndustryDef.Offers"/>): a view of
    /// its shelves or its outputs as they are, enumerated without allocating.
    /// </summary>
    public readonly struct OfferedGoods : IEnumerable<int>
    {
        readonly List<int> m_Sells;
        readonly List<GoodRate> m_Outputs;

        public OfferedGoods(List<int> sells, List<GoodRate> outputs)
        {
            m_Sells = sells;
            m_Outputs = outputs;
        }

        public int Count => m_Sells?.Count ?? m_Outputs?.Count ?? 0;

        public int this[int i] => m_Sells != null ? m_Sells[i] : m_Outputs[i].Good;

        public Enumerator GetEnumerator() => new Enumerator(this);

        IEnumerator<int> IEnumerable<int>.GetEnumerator() => GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public struct Enumerator : IEnumerator<int>
        {
            readonly OfferedGoods m_Goods;
            int m_Index;

            public Enumerator(OfferedGoods goods)
            {
                m_Goods = goods;
                m_Index = -1;
            }

            public int Current => m_Goods[m_Index];

            object System.Collections.IEnumerator.Current => Current;

            public bool MoveNext() => ++m_Index < m_Goods.Count;

            public void Reset() => m_Index = -1;

            public void Dispose()
            {
            }
        }
    }

    /// <summary>
    /// Every good and industry of a game, loaded from the packages in load
    /// order. Later packages may add goods and industries; an id defined twice
    /// is an error.
    /// </summary>
    public sealed class GoodsCatalog
    {
        readonly List<GoodDef> m_Goods = new List<GoodDef>();
        readonly List<IndustryDef> m_Industries = new List<IndustryDef>();
        readonly Dictionary<string, GoodDef> m_GoodsById = new Dictionary<string, GoodDef>(StringComparer.Ordinal);
        readonly Dictionary<string, IndustryDef> m_IndustriesById = new Dictionary<string, IndustryDef>(StringComparer.Ordinal);

        public IReadOnlyList<GoodDef> Goods => m_Goods;
        public IReadOnlyList<IndustryDef> Industries => m_Industries;

        public GoodDef Good(string id) => id != null && m_GoodsById.TryGetValue(id, out GoodDef g) ? g : null;
        public IndustryDef Industry(string id) => id != null && m_IndustriesById.TryGetValue(id, out IndustryDef i) ? i : null;

        public GoodDef Add(GoodDef good)
        {
            if (string.IsNullOrEmpty(good.Id)) throw new ArgumentException("a good needs an id");
            if (m_GoodsById.ContainsKey(good.Id)) throw new ArgumentException($"good '{good.Id}' is defined twice");
            if (good.WorldPriceCents <= 0) throw new ArgumentException($"good '{good.Id}' needs a price above zero");
            good.Name ??= good.Id;
            good.Index = m_Goods.Count;
            m_Goods.Add(good);
            m_GoodsById.Add(good.Id, good);
            return good;
        }

        public IndustryDef Add(IndustryDef industry)
        {
            if (string.IsNullOrEmpty(industry.Id)) throw new ArgumentException("an industry needs an id");
            if (m_IndustriesById.ContainsKey(industry.Id)) throw new ArgumentException($"industry '{industry.Id}' is defined twice");
            if (industry.SkillMixMilli == null || industry.SkillMixMilli.Length != GoodDef.SkillCount)
                throw new ArgumentException($"industry '{industry.Id}': the skill mix needs {GoodDef.SkillCount} shares");
            int sum = 0;
            foreach (int s in industry.SkillMixMilli) sum += s;
            if (sum != 1000) throw new ArgumentException($"industry '{industry.Id}': skill shares add up to {sum / 1000.0}, not 1");
            if (industry.Kind == IndustryKind.Retail)
            {
                if (industry.Sells.Count == 0 || industry.SalesCentsPerWorkerDay <= 0)
                    throw new ArgumentException($"retail industry '{industry.Id}' needs goods to sell and sales per worker");
                foreach (int g in industry.Sells)
                {
                    if (m_Goods[g].IsService) throw new ArgumentException($"retail industry '{industry.Id}' cannot stock the service '{m_Goods[g].Id}'");
                }
            }
            else if (industry.Outputs.Count == 0)
            {
                throw new ArgumentException($"industry '{industry.Id}' makes nothing");
            }

            if (industry.MinWorkers < 1 || industry.MaxWorkers < industry.MinWorkers)
                throw new ArgumentException($"industry '{industry.Id}': workers must be from at least 1, and max at least min");
            industry.StartWorkers = Math.Max(industry.MinWorkers, Math.Min(industry.StartWorkers, industry.MaxWorkers));
            industry.Name ??= industry.Id;
            industry.Index = m_Industries.Count;
            m_Industries.Add(industry);
            m_IndustriesById.Add(industry.Id, industry);
            return industry;
        }

        /// <summary>Index of a good by id, or an exception naming who asked.</summary>
        public int GoodIndex(string id, string where)
        {
            GoodDef g = Good(id);
            if (g == null) throw new ArgumentException($"{where}: unknown good '{id}'");
            return g.Index;
        }

        /// <summary>Industries whose firms offer <paramref name="good"/>.</summary>
        public IEnumerable<IndustryDef> Offering(int good)
        {
            foreach (IndustryDef i in m_Industries)
            {
                foreach (int g in i.Offers())
                {
                    if (g == good)
                    {
                        yield return i;
                        break;
                    }
                }
            }
        }
    }
}
