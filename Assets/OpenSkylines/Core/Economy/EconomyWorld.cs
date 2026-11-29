using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Economy
{
    /// <summary>The systems the economy talks to. Each starts as a stand-in until the real one is set.</summary>
    public sealed class EconomyServices
    {
        public IHouseholdDirectory Households = new NoHouseholds();
        public IFirmSites Sites = new VirtualSites();
        public IFreightCarrier Freight = new DirectFreight();
        public ITravelTimes Travel = new StraightLineTravel();
        public ISiteServices Utilities = new AllServices();
        /// <summary>Utility bills for households and firms; nobody is billed until the utilities meter them.</summary>
        public IUtilityBilling Bills = new NoUtilityBills();
        /// <summary>Null until the networks report their connections (the simulation fills it from roads at the map edge).</summary>
        public IExternalConnections Connections;
        /// <summary>Null: extraction sites never run out (issue #134; the simulation sets the map's deposits).</summary>
        public INaturalResources Resources;
        /// <summary>Null: property taxes are the town's rate everywhere (issue #319: districts' property tax policies set it).</summary>
        public ITaxZones TaxZones;
        /// <summary>Null: no oil pipelines (issue #255; the simulation sets the city's <see cref="OilPipelines"/>).</summary>
        public IPipelines Pipelines;
    }

    /// <summary>Something the player should hear about, turned into a notification by the simulation layer.</summary>
    public readonly struct EconomyEvent
    {
        /// <summary>0 info, 1 notable, 2 warning, 3 critical.</summary>
        public readonly int Importance;
        public readonly string Title;
        public readonly string Body;
        public readonly MapPoint? Where;

        /// <summary>Values for the {0}, {1}... in <see cref="Title"/> and <see cref="Body"/>, which are English format strings.</summary>
        public readonly object[] Args;

        /// <summary>What the notification warns of, for the auto-pause rules (issue #709).</summary>
        public readonly Notifications.AlertKind Alert;

        public EconomyEvent(Notifications.AlertKind alert, int importance, string title, string body, MapPoint? where, object[] args)
            : this(importance, title, body, where, args)
        {
            Alert = alert;
        }

        public EconomyEvent(int importance, string title, string body, MapPoint? where, params object[] args)
        {
            Alert = Notifications.AlertKind.None;
            Importance = importance;
            Title = title;
            Body = body;
            Where = where;
            Args = args ?? Array.Empty<object>();
        }
    }

    /// <summary>Numbers that shape behaviour. Defaults are realistic for a European town.</summary>
    public sealed class EconomyTuning
    {
        /// <summary>Monthly income per person the household demand figures are set for, in cents.</summary>
        public long ReferenceIncomePerPersonCents = 1_100_00;
        public int InputStockDays = 4;

        /// <summary>
        /// An extraction site slows over its last year of deposits in reach and
        /// stops when it could work at less than this share of its rate,
        /// thousandths (issue #134): what is left does not pay to dig.
        /// </summary>
        public int ExhaustedPermille = 50;
        public int RetailStockDays = 5;
        public int StorageDays = 20;
        public int ExportAboveStockDays = 6;
        public long MaxShoppingDistanceM = 6_000;
        public int MaxCommuteSeconds = 45 * 60;

        /// <summary>Residents working in a region (issue #302): the trip beyond the map edge, and the longest whole trip they take.</summary>
        public int OutCommuteBeyondEdgeSeconds = 15 * 60;
        public int MaxOutCommuteSeconds = 60 * 60;

        /// <summary>Freight: cost per tonne and kilometre by mode, in cents, and handling per tonne.</summary>
        public long[] FreightCentsPerTonneKm = { 12, 5, 2, 150, 2 };
        public long HandlingCentsPerTonne = 500;

        /// <summary>Road distance over straight distance, in thousandths.</summary>
        public int DetourMilli = 1300;

        /// <summary>Monthly starting wages by skill, in cents (Portugal-like, 2026).</summary>
        public long[] StartWages = { 1_000_00, 1_400_00, 2_200_00, 3_500_00 };

        /// <summary>Most a wage moves in a month, in bp.</summary>
        public int MaxWageStepBp = 300;

        /// <summary>Households pay this markup on goods bought outside the municipality (travel, delivery), in bp.</summary>
        public int OutsideShoppingMarkupBp = 3500;

        /// <summary>Most new firms in a month: a base plus one per this many residents.</summary>
        public int FoundingsBase = 2;
        public int ResidentsPerFounding = 1500;

        /// <summary>Private construction (issue #276): hours of building work per square metre of floor, in milli-hours.</summary>
        public long ConstructionMilliHoursPerM2 = 15_000;

        /// <summary>Hours of work building firms from outside the municipality take on a day, in milli-hours (8000 h: a thousand workers).</summary>
        public long OutsideBuildersMuPerDay = 8_000_000;

        /// <summary>What outside builders charge over the outside price (travel, lodging), in bp.</summary>
        public int OutsideBuildersMarkupBp = 2500;
    }

    /// <summary>
    /// The economy of one game. Inside the governed municipality every firm
    /// and household is an agent: firms hold stock, set prices, hire, buy
    /// inputs and ship goods; households earn wages and shop. Outside, regions
    /// are summed markets that trade through real links.
    ///
    /// <para>Plain C#, deterministic: driven once per calendar hour by the
    /// simulation (<c>EconomySystem</c>), changed by the player only through
    /// commands. Each hour a 1/24 slice of firms and households acts, so
    /// trips and shipments spread over the day.</para>
    /// </summary>
    public sealed partial class EconomyWorld
    {
        public const int Slices = 24;
        const uint StreamFounding = 0xEC0F0001u;
        const uint StreamShopping = 0xEC0F0002u;
        const uint StreamGrants = 0xEC0F0003u;

        readonly List<Firm> m_Firms = new List<Firm>();
        readonly List<ExternalRegion> m_Regions = new List<ExternalRegion>();
        readonly List<ExternalLink> m_Links = new List<ExternalLink>();
        readonly Dictionary<long, Shipment> m_InTransit = new Dictionary<long, Shipment>();
        readonly List<long> m_Delivered = new List<long>();
        readonly List<HouseholdView> m_Households = new List<HouseholdView>();
        readonly List<JobSeeker> m_Seekers = new List<JobSeeker>();
        readonly List<EconomyEvent> m_Events = new List<EconomyEvent>();
        readonly List<ExternalLinkView> m_LinkViews = new List<ExternalLinkView>();
        List<Firm>[] m_Offering;
        bool m_OfferingDirty = true;
        long m_NextShipmentId = 1;
        long m_NextInCommuterId = 1;
        long m_LastHour = long.MinValue;
        bool m_DayStarted;
        int m_ConnectionsVersion = int.MinValue;
        GoodStats[] m_ThisMonth;
        GoodStats[] m_LastMonth;

        public GoodsCatalog Catalog { get; }
        public EconomyServices Services { get; }
        public EconomyTuning Tuning { get; } = new EconomyTuning();
        /// <summary>The municipal budget: the governed municipality's, or while a neighbour's command applies the neighbour's own (<see cref="BudgetScope"/>, issue #442).</summary>
        public MunicipalBudget Budget => BudgetScope.Override ?? HomeBudget;

        /// <summary>The governed municipality's budget, whatever <see cref="BudgetScope"/> says.</summary>
        public MunicipalBudget HomeBudget { get; }
        public uint Seed { get; }
        public long NowMs { get; private set; }

        /// <summary>
        /// The unlimited-resources cheat: every site counts as reaching every
        /// natural resource, so quarries, clay pits, mines, oil fields,
        /// forestry and fisheries can open wherever their land use allows, and
        /// they take nothing out of the deposits (issue #134). Not saved here: the simulation sets it from the game's setup.
        /// </summary>
        public bool UnlimitedResources { get; set; }

        /// <summary>
        /// The hour's weather, as the economy feels it (issue #339), in
        /// thousandths: farm field work (<c>WeatherEffects.FieldWorkPermille</c>)
        /// and households' spending on what is not essential
        /// (<c>DiscretionarySpendingPermille</c>). Not saved here: the
        /// simulation sets them each hour from the saved weather. 1000, fair
        /// weather, when there is none.
        /// </summary>
        public int WeatherFieldWorkPermille { get; set; } = 1000;

        public int WeatherSpendingPermille { get; set; } = 1000;

        /// <summary>
        /// The work fishing boats can do at sea this hour, thousandths
        /// (<c>WeatherEffects.SeaWorkPermille</c>, issue #218): gales keep the
        /// fleets in. Not saved here, like the others.
        /// </summary>
        public int WeatherSeaWorkPermille { get; set; } = 1000;

        readonly Dictionary<int, int> m_FarmYields = new Dictionary<int, int>();

        /// <summary>
        /// What each farm's fields yield (issue #310), thousandths of a farm on
        /// prime farmland in a good year, by site id: agricultural producers
        /// there make that share of their usual output. Sites not listed (no
        /// fields) make all of it. Not saved here: the simulation sets them
        /// from the saved fields (<c>FarmFields.FarmYieldPermille</c>).
        /// </summary>
        public void SetFarmYields(IEnumerable<KeyValuePair<int, int>> yields)
        {
            m_FarmYields.Clear();
            if (yields == null) return;
            foreach (KeyValuePair<int, int> y in yields) m_FarmYields[y.Key] = Math.Max(0, y.Value);
        }

        /// <summary>The fields' yield at a farm site, thousandths, or -1 when it has none (<see cref="SetFarmYields"/>).</summary>
        public int FarmYieldPermille(int siteId) => m_FarmYields.TryGetValue(siteId, out int y) ? y : -1;

        /// <summary>The natural resource a site must reach for the industry, or null (none, or the cheat is on).</summary>
        public string ResourceNeeded(IndustryDef industry) => UnlimitedResources ? null : industry.Resource;

        public IReadOnlyList<Firm> Firms => m_Firms;
        public IEnumerable<Firm> ActiveFirms => m_Firms.Where(f => f.State == FirmState.Active);

        /// <summary>Budget line of the rents firms pay for premises the city lets inside its own assets (#418, <see cref="FirmSite.CityLandlord"/>).</summary>
        public const string CityRentLine = "assets:rents";
        public IReadOnlyList<ExternalRegion> Regions => m_Regions;
        public IReadOnlyList<ExternalLink> Links => m_Links;
        public int ShipmentsInTransit => m_InTransit.Count;

        /// <summary>A shipment to a firm still on its way, by id (what a delivery vehicle carries; read only).</summary>
        public bool TryGetShipment(long id, out Shipment shipment) => m_InTransit.TryGetValue(id, out shipment);

        public SkillMarket[] Labour { get; } = new SkillMarket[GoodDef.SkillCount];

        /// <summary>This month so far, and last month, per good.</summary>
        public IReadOnlyList<GoodStats> GoodsThisMonth => m_ThisMonth;
        public IReadOnlyList<GoodStats> GoodsLastMonth => m_LastMonth;

        /// <summary>Firms founded and closed, all game.</summary>
        public int Founded { get; private set; }
        public int Closed { get; private set; }

        /// <summary>Things the player should hear about since the last <see cref="DrainEvents"/>.</summary>
        public IReadOnlyList<EconomyEvent> PendingEvents => m_Events;

        public EconomyWorld(GoodsCatalog catalog, IFiscalRules rules, EconomyServices services, uint seed, long calendarMs)
        {
            Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            Services = services ?? new EconomyServices();
            Seed = seed;
            NowMs = calendarMs;
            m_LastHour = EconomyMath.HourNumber(calendarMs);
            HomeBudget = new MunicipalBudget(rules, calendarMs)
            {
                MinimumDebtLimitCents = Math.Max(0, rules.StartingCashCents),
            };
            HomeBudget.Notify = (importance, title, body, args) => m_Events.Add(new EconomyEvent(importance, title, body, null, args));
            HomeBudget.NotifyBankruptcyWarning = (importance, title, body, args) =>
                m_Events.Add(new EconomyEvent(Notifications.AlertKind.BankruptcyWarning, importance, title, body, null, args));
            int n = catalog.Goods.Count;
            m_ThisMonth = new GoodStats[n];
            m_LastMonth = new GoodStats[n];
            for (int s = 0; s < Labour.Length; s++)
            {
                Labour[s].WageCents = Math.Max(Tuning.StartWages[s], rules.MinimumWageMonthCents);
            }

            AddRegion(new ExternalRegion { Name = "Outside world", Kind = RegionKind.OutsideWorld });
        }

        // ---------------- Regions and links ----------------

        /// <summary>Adds a summed region. Its prices start at world prices; set them, the daily limits and commuters after.</summary>
        public ExternalRegion AddRegion(ExternalRegion region)
        {
            int n = Catalog.Goods.Count;
            region.Id = m_Regions.Count;
            region.Price = Catalog.Goods.Select(g => g.WorldPriceCents).ToArray();
            bool world = region.Kind == RegionKind.OutsideWorld;
            region.DemandMuPerDay = Enumerable.Repeat(world ? long.MaxValue : 0L, n).ToArray();
            region.SupplyMuPerDay = Enumerable.Repeat(world ? long.MaxValue : 0L, n).ToArray();
            region.BoughtToday = new long[n];
            region.SoldToday = new long[n];
            if (!world)
            {
                // A neighbouring district trades in proportion to its residents and jobs (half its residents when not given).
                int population = region.Population;
                int jobs = region.Jobs != 0 ? region.Jobs : Math.Max(population, 0) / 2;
                region.Population = 0;
                Array.Clear(region.CommutersAvailable, 0, region.CommutersAvailable.Length);
                ScaleRegion(region, population, jobs);
                for (int s = 0; s < GoodDef.SkillCount; s++) region.WageCents[s] = Labour[s].WageCents;
            }

            m_Regions.Add(region);
            if (region.Territory != 0) AssignLinkRegions();
            return region;
        }

        void RefreshLinks()
        {
            IExternalConnections c = Services.Connections;
            IPipelines pipes = Services.Pipelines;
            if (c == null && pipes == null) return;
            // Oil pipelines' ends at the map edge are links too (issue #255); without any the version is the networks' alone.
            int version = c?.Version ?? 0;
            if (pipes != null && pipes.Version != 0) version = unchecked(version * 397 + pipes.Version);
            if (version == m_ConnectionsVersion) return;
            m_ConnectionsVersion = version;
            m_LinkViews.Clear();
            c?.GetLinks(m_LinkViews);
            pipes?.GetLinks(m_LinkViews);
            // Keep what links that stay carried today.
            var usedToday = new Dictionary<int, long>();
            foreach (ExternalLink l in m_Links) usedToday[l.Id] = l.UsedKgToday;
            m_Links.Clear();
            foreach (ExternalLinkView v in m_LinkViews.OrderBy(v => v.Id))
            {
                if (v.RegionId < 0 || v.RegionId >= m_Regions.Count) continue;
                usedToday.TryGetValue(v.Id, out long used);
                m_Links.Add(new ExternalLink { View = v, UsedKgToday = used });
            }

            AssignLinkRegions();
        }

        /// <summary>
        /// The link an in-commuter from a region comes in by to work at a place: the
        /// nearest in a straight line of that region's links that carry commuters
        /// (ties to the lower id), or null. A pure function of the links, so the
        /// counts it gives are the same in a loaded game.
        /// </summary>
        ExternalLink CommuterLink(int regionId, MapPoint workplace)
        {
            ExternalLink best = null;
            long bestD = long.MaxValue;
            foreach (ExternalLink l in m_Links)
            {
                if (!l.CarriesCommuters || !l.Serves(regionId)) continue;
                long d = l.View.Position.DistanceTo(workplace);
                if (d < bestD)
                {
                    bestD = d;
                    best = l;
                }
            }

            return best;
        }

        /// <summary>Counts the in-commuters coming in by each link (<see cref="ExternalLink.Commuters"/>).</summary>
        void CountLinkCommuters()
        {
            foreach (ExternalLink l in m_Links) l.Commuters = 0;
            if (m_Links.Count == 0) return;
            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active) continue;
                foreach (Employee e in f.Employees)
                {
                    if (e.HouseholdId >= 0 || e.RegionId < 0) continue;
                    ExternalLink l = CommuterLink(e.RegionId, f.Position);
                    if (l != null) l.Commuters++;
                }
            }

            CountPublicLinkCommuters();
        }

        static bool ModeCarries(TransportMode mode, GoodDef good)
        {
            switch (mode)
            {
                case TransportMode.Pipeline: return good.Cargo == CargoClass.Liquid || good.Cargo == CargoClass.Gas;
                case TransportMode.Air: return good.WorldPriceCents * 1000 / Math.Max(1, good.MassKgPerUnit) >= 20_00 * 1000; // at least 20 per kg
                case TransportMode.Sea:
                case TransportMode.Rail: return good.Cargo != CargoClass.None;
                default: return good.Cargo != CargoClass.None;
            }
        }

        /// <summary>
        /// Whether a link carries a good to or from premises at <paramref name="at"/>: an oil
        /// pipeline's only its product, and only for premises on its network (issue #255); any
        /// other link by its mode.
        /// </summary>
        bool LinkCarries(ExternalLink l, GoodDef good, MapPoint at)
        {
            IPipelines pipes = Services.Pipelines;
            if (l.View.Mode == TransportMode.Pipeline && pipes != null && pipes.OwnsLink(l.Id, out int network, out string product))
            {
                return good.Pipeline == product && pipes.NetworkFor(at, good) == network;
            }

            return ModeCarries(l.View.Mode, good);
        }

        /// <summary>The oil pipeline network a link leaves the map from (issue #255), or -1.</summary>
        int PipelineOfLink(ExternalLink l) =>
            l.View.Mode == TransportMode.Pipeline && Services.Pipelines != null && Services.Pipelines.OwnsLink(l.Id, out int network, out _) ? network : -1;

        /// <summary>What a link can still carry of a good today, milli-units: a pipeline's link no more than its network has room for.</summary>
        long LinkRoomFor(ExternalLink l, GoodDef good)
        {
            long room = LinkRoomMu(l, good);
            int network = PipelineOfLink(l);
            return network < 0 ? room : Math.Min(room, PipelineRoomMu(network, good));
        }

        /// <summary>Books goods through a pipeline network (issue #255); nothing for any other way.</summary>
        void CarryByPipeline(int network, GoodDef good, long qty)
        {
            if (network < 0 || Services.Pipelines == null) return;
            Services.Pipelines.Carry(network, EconomyMath.MulDiv(qty, good.MassKgPerUnit, EconomyMath.MilliPerUnit), GameCalendar.DayNumber(NowMs));
        }

        /// <summary>
        /// The oil pipeline network two firms trade a good through (issue #255): both on the same
        /// network of the good's product, with room left today; -1 when the good goes by road.
        /// </summary>
        int PipelineBetween(Firm seller, Firm buyer, GoodDef good)
        {
            IPipelines pipes = Services.Pipelines;
            if (pipes == null || good.Pipeline == null) return -1;
            int network = pipes.NetworkFor(seller.Position, good);
            if (network < 0 || pipes.NetworkFor(buyer.Position, good) != network) return -1;
            return PipelineRoomMu(network, good) > 0 ? network : -1;
        }

        /// <summary>How much of a good a pipeline network can still move today, in milli-units.</summary>
        long PipelineRoomMu(int network, GoodDef good)
        {
            long roomKg = Services.Pipelines.RoomKg(network, GameCalendar.DayNumber(NowMs));
            return EconomyMath.MulDiv(roomKg, EconomyMath.MilliPerUnit, Math.Max(1, good.MassKgPerUnit));
        }

        // ---------------- Freight ----------------

        /// <summary>Freight cost per whole unit, in cents, over a straight distance.</summary>
        public long FreightPerUnit(GoodDef good, long straightM, TransportMode mode)
        {
            if (good.IsService) return 0;
            long km1000 = straightM * Tuning.DetourMilli / 1000; // metres of route
            long perTonne = Tuning.HandlingCentsPerTonne + Tuning.FreightCentsPerTonneKm[(int)mode] * km1000 / 1000;
            return EconomyMath.MulDiv(perTonne, good.MassKgPerUnit, 1000);
        }

        /// <summary>
        /// Sends goods on their way. A road shipment that <paramref name="payer"/> paid
        /// <paramref name="freightPaid"/> of freight for (at the outside rate) goes with a
        /// local haulier when one takes it, and waits for its vehicles (Hauliers.cs, issue #301).
        /// </summary>
        long Ship(int good, long qty, MapPoint from, MapPoint to, int fromFirm, int toFirm, int linkId, TransportMode mode, Firm payer = null, long freightPaid = 0)
        {
            GoodDef g = Catalog.Goods[good];
            var s = new Shipment
            {
                Id = m_NextShipmentId++,
                Good = good,
                QuantityMu = qty,
                MassKg = EconomyMath.MulDiv(qty, g.MassKgPerUnit, EconomyMath.MilliPerUnit),
                From = from,
                To = to,
                FromFirm = fromFirm,
                ToFirm = toFirm,
                LinkId = linkId,
                Mode = mode,
                DispatchedMs = NowMs,
            };
            if (toFirm >= 0) m_InTransit.Add(s.Id, s);
            if (mode == TransportMode.Road && payer != null && ArrangeHaulage(s, payer, freightPaid, out long pickupMs) && WaitForVehicles(s, pickupMs)) return s.Id;
            Services.Freight.Dispatch(s);
            return s.Id;
        }

        void CollectDeliveries()
        {
            m_Delivered.Clear();
            Services.Freight.CollectDelivered(NowMs, m_Delivered);
            foreach (long id in m_Delivered)
            {
                if (!m_InTransit.TryGetValue(id, out Shipment s)) continue;
                m_InTransit.Remove(id);
                Firm to = m_Firms[s.ToFirm];
                to.InTransit[s.Good] = Math.Max(0, to.InTransit[s.Good] - s.QuantityMu);
                if (to.State == FirmState.Active) to.Stock[s.Good] += s.QuantityMu;
            }
        }

        // ---------------- The hour ----------------

        /// <summary>
        /// Advances the economy to <paramref name="calendarMs"/>. Does its work
        /// once per calendar hour; calls in between return at once.
        /// </summary>
        public void Step(long calendarMs)
        {
            long hour = EconomyMath.HourNumber(calendarMs);
            if (hour == m_LastHour) return;
            long previousMs = NowMs;
            m_LastHour = hour;
            NowMs = calendarMs;

            RefreshLinks();
            CollectDeliveries();
            DispatchCollectedHauls(); // shipments whose hauliers' vehicles are at the door now leave (issue #301)

            if (GameCalendar.MonthNumber(calendarMs) != GameCalendar.MonthNumber(previousMs))
            {
                CloseMonth();
            }

            int slice = (int)(hour - EconomyMath.FloorDiv(hour, Slices) * Slices);
            if (!m_DayStarted || GameCalendar.DayNumber(calendarMs) != GameCalendar.DayNumber(previousMs))
            {
                m_DayStarted = true;
                StartDay();
            }

            if (m_OfferingDirty) RebuildOffering();

            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active || f.Id % Slices != slice) continue;
                Produce(f);
                Restock(f);
                Export(f);
            }

            ReadShoppingTrips(); // purchases at the shop the trip goes to (issue #303)
            Budget.TaxesOn(TaxBase.Sales, m_SalesTaxes); // once an hour, not per household (issue #557)
            m_SalesBp = 0;
            foreach (TaxRate t in m_SalesTaxes) m_SalesBp += t.RateBp;
            var rng = new EconomyRandom(Seed, StreamShopping, hour);
            foreach (HouseholdView h in m_Households)
            {
                if (h.Id % Slices != slice) continue;
                Shop(h, ref rng);
                ShopPrivate(h); // private schools, clinics and security firms (issue #298)
            }
        }

        public List<EconomyEvent> DrainEvents()
        {
            var list = new List<EconomyEvent>(m_Events);
            m_Events.Clear();
            return list;
        }

        void RebuildOffering()
        {
            m_OfferingDirty = false;
            m_Offering = new List<Firm>[Catalog.Goods.Count];
            for (int g = 0; g < m_Offering.Length; g++) m_Offering[g] = new List<Firm>();
            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active) continue;
                foreach (int g in f.Industry.Offers()) m_Offering[g].Add(f);
            }
        }

        // ---------------- The day ----------------

        void StartDay()
        {
            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active) continue;
                Array.Copy(f.SoldToday, f.SoldYesterday, f.SoldToday.Length);
                Array.Clear(f.SoldToday, 0, f.SoldToday.Length);
                AdjustPrices(f);
            }

            CheckOutages();

            foreach (ExternalRegion r in m_Regions)
            {
                Array.Clear(r.BoughtToday, 0, r.BoughtToday.Length);
                Array.Clear(r.SoldToday, 0, r.SoldToday.Length);
            }

            foreach (ExternalLink l in m_Links) l.UsedKgToday = 0;

            m_Households.Clear();
            Services.Households.GetHouseholds(m_Households);
            PlanPrivateServices();
            FreeLeftJobs();
            MatchJobs();
            RunHotelNight(); // after the staff are in: hotels let the rooms their workers can keep (issue #307)
        }

        readonly List<JobLeaver> m_Leavers = new List<JobLeaver>();

        /// <summary>People who died, retired or moved away leave their jobs open; the people model already knows.</summary>
        void FreeLeftJobs()
        {
            m_Leavers.Clear();
            Services.Households.TakeLeavers(m_Leavers);
            m_LeftFirmJobs.Clear();
            m_LeftFirms.Clear();
            foreach (JobLeaver l in m_Leavers)
            {
                if (FreeLeftPublicJob(l) || FreeLeftOutsideJob(l)) continue;
                if (l.FirmId < 0 || l.FirmId >= m_Firms.Count) continue;
                if (m_LeftFirmJobs.Add((l.FirmId, l.PersonId)) && !m_LeftFirms.Contains(l.FirmId)) m_LeftFirms.Add(l.FirmId);
            }

            // One pass over each firm's staff for all its leavers (issue #557); a person works at most once in a firm.
            m_IsLeaver ??= e => m_LeftFirmJobs.Contains((m_LeftFirm, e.PersonId));
            foreach (int firm in m_LeftFirms)
            {
                m_LeftFirm = firm;
                m_Firms[firm].Employees.RemoveAll(m_IsLeaver);
            }

            m_LeftFirmJobs.Clear();
            m_LeftFirms.Clear();
        }

        readonly HashSet<(int firm, long person)> m_LeftFirmJobs = new HashSet<(int, long)>();
        readonly List<int> m_LeftFirms = new List<int>();
        int m_LeftFirm;
        Predicate<Employee> m_IsLeaver;

        /// <summary>Daily output at full inputs, per worker count, for a firm's first output (or capacity for services).</summary>
        static long DailyOutput(Firm f, int good)
        {
            foreach (GoodRate r in f.Industry.Outputs)
            {
                if (r.Good == good) return r.MuPerWorkerDay * Math.Max(1, f.Workers);
            }

            return 0;
        }

        long RetailDailyTarget(Firm f, int good)
        {
            // What it sold yesterday, or what its staff could sell if it sold evenly.
            long fromCapacity = f.Industry.SalesCentsPerWorkerDay * Math.Max(1, f.Workers) / Math.Max(1, f.Industry.Sells.Count);
            long capacityMu = EconomyMath.Affordable(fromCapacity, Math.Max(1, f.Price[good]));
            return Math.Max(f.SoldYesterday[good], capacityMu / 2);
        }

        void AdjustPrices(Firm f)
        {
            foreach (int g in f.Industry.Offers())
            {
                GoodDef good = Catalog.Goods[g];
                long price = f.Price[g];
                switch (f.Industry.Kind)
                {
                    case IndustryKind.Retail:
                    {
                        long daily = Math.Max(1, RetailDailyTarget(f, g));
                        long days10 = f.Stock[g] * 10 / daily;
                        if (days10 > 100) price = price * 98 / 100;
                        else if (days10 < 20) price = price * 102 / 100;
                        long floor = f.UnitCost[g] * 102 / 100;
                        long ceiling = f.UnitCost[g] * 2;
                        price = EconomyMath.Clamp(price, floor, Math.Max(floor, ceiling));
                        break;
                    }
                    case IndustryKind.Service:
                    case IndustryKind.Office:
                    {
                        long capacity = Math.Max(1, DailyOutput(f, g));
                        long used = f.SoldYesterday[g] * 100 / capacity;
                        if (used > 90) price = price * 102 / 100;
                        else if (used < 50) price = price * 98 / 100;
                        price = EconomyMath.Clamp(price, good.WorldPriceCents / 3, good.WorldPriceCents * 3);
                        break;
                    }
                    default:
                    {
                        long daily = Math.Max(1, DailyOutput(f, g));
                        long days10 = f.Stock[g] * 10 / daily;
                        if (days10 > 100) price = price * 98 / 100;
                        else if (days10 < 20) price = price * 102 / 100;
                        // With a link out, buyers can import at the outside price, so asking more loses them.
                        long ceiling = m_Links.Count > 0 && !good.IsService ? m_Regions[0].Price[g] : good.WorldPriceCents * 4;
                        price = EconomyMath.Clamp(price, good.WorldPriceCents / 4, ceiling);
                        break;
                    }
                }

                f.Price[g] = Math.Max(1, price);
            }
        }

        /// <summary>Firms working less today for want of power, water or broadband at their premises, and those shut.</summary>
        public int FirmsHindered { get; private set; }
        public int FirmsShut { get; private set; }

        /// <summary>
        /// Each morning: how much each firm can work with the utilities at its
        /// premises. Tells the player when outages begin to shut firms (once,
        /// until every firm works again).
        /// </summary>
        void CheckOutages()
        {
            int hindered = 0, shut = 0;
            MapPoint? where = null;
            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active) continue;
                SiteServices s = Services.Utilities.TryGetServices(f.SiteId, out SiteServices found) ? found : SiteServices.All;
                int before = f.WorkPermille;
                f.WorkPermille = FirmOutages.WorkPermille(f.Industry, s);
                f.Hindered = FirmOutages.Reason(f.Industry, s);
                if (f.WorkPermille < FirmOutages.Full) hindered++;
                if (f.WorkPermille == 0)
                {
                    shut++;
                    where ??= f.Position;
                }

                // A shop that opens or shuts changes where people can buy.
                if ((before == 0) != (f.WorkPermille == 0)) m_OfferingDirty = true;
            }

            if (shut > 0 && FirmsShut == 0)
            {
                m_Events.Add(new EconomyEvent(2, Translations.Mark("Businesses shut by outages"),
                    Translations.Mark("{0} businesses cannot open for want of power or water, and {1} more work less. They lose sales and wages until it comes back."),
                    where, shut, hindered - shut));
            }

            FirmsHindered = hindered;
            FirmsShut = shut;
        }

        /// <summary>
        /// A flood damaged the premises at <paramref name="siteId"/> (issue
        /// #241): the firm there pays the repairs (and the cars in its car park)
        /// at once, counted with its inputs for the month. False when no firm
        /// works there, so the damage falls on an owner the game does not keep.
        /// </summary>
        public bool ChargeFloodRepairs(int siteId, long cents)
        {
            if (cents <= 0) return false;
            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active || f.SiteId != siteId) continue;
                f.Cash -= cents;
                f.ThisMonth.Inputs += cents;
                return true;
            }

            return false;
        }

        /// <summary>Whether firm <paramref name="firmId"/> is open for business at a calendar time (issue #272).</summary>
        public bool IsFirmOpen(int firmId, long calendarMs) =>
            firmId >= 0 && firmId < m_Firms.Count && m_Firms[firmId].IsOpenAt(calendarMs);

        /// <summary>
        /// Whether the firm working at <paramref name="siteId"/> (a building's
        /// premises) is open at a calendar time: false when no active firm
        /// works there, else <paramref name="open"/> says. For shutters, signs
        /// and lit shop windows.
        /// </summary>
        public bool TryIsSiteOpen(int siteId, long calendarMs, out bool open)
        {
            open = false;
            bool any = false;
            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active || f.SiteId != siteId) continue;
                any = true;
                if (f.IsOpenAt(calendarMs))
                {
                    open = true;
                    break;
                }
            }

            return any;
        }

        /// <summary>Tells the people model the person works at <paramref name="f"/>, and when their shift starts by its hours.</summary>
        void Employ(long personId, Firm f, long monthlyWageCents)
        {
            Services.Households.SetEmployment(personId, f.Id, f.Position, monthlyWageCents);
            if (Services.Households is IWorkShifts shifts) shifts.SetShiftStart(personId, f.ShiftStartMinute(personId));
        }

        // ---------------- Firms: production, buying, selling ----------------

        void Produce(Firm f)
        {
            int workers = f.Workers;
            if (workers == 0 || f.Industry.Kind == IndustryKind.Retail) return;

            // Stored goods limit production; service inputs (business services) are overheads.
            long factor = 1000;
            foreach (GoodRate r in f.Industry.Inputs)
            {
                if (Catalog.Goods[r.Good].IsService) continue;
                long need = r.MuPerWorkerDay * workers;
                if (need > 0) factor = Math.Min(factor, f.Stock[r.Good] * 1000 / need);
            }

            // An outage at its premises: it makes only the share it can work today.
            factor = factor * f.WorkPermille / FirmOutages.Full;

            // Farms work in the fields: rain, snow, frost and storms hold them up (issue #339).
            if (f.Industry.Kind == IndustryKind.Producer && f.Industry.LandUse == "agricultural")
            {
                factor = factor * WeatherFieldWorkPermille / 1000;

                // And their fields give what the soil, the climate and the year's weather let them (issue #310);
                // forestry works the woods, not the farm's fields (issue #311).
                if (f.Industry.Resource == null && m_FarmYields.TryGetValue(f.SiteId, out int yield)) factor = factor * yield / 1000;
            }

            // Fishing fleets stay in harbour in gales (issue #218).
            if (f.Industry.Resource == Fishing.FishingGrounds.Resource) factor = factor * WeatherSeaWorkPermille / 1000;

            bool roomForAny = false;
            foreach (GoodRate r in f.Industry.Outputs)
            {
                if (Catalog.Goods[r.Good].IsService || f.Stock[r.Good] < r.MuPerWorkerDay * workers * Tuning.StorageDays) roomForAny = true;
            }

            if (!roomForAny || factor <= 0) return;

            // A quarry, mine or field of wells makes only what it can take out of the deposits it reaches (issue #134).
            long[] extractedMu = null;
            if (f.Industry.Resource != null && !UnlimitedResources && Services.Resources != null)
            {
                factor = ExtractOutputs(f, workers, factor, out extractedMu);
                if (factor <= 0) return;
            }

            // Building firms use their materials as sites buy the work (SellSiteWork, issue #276).
            foreach (GoodRate r in f.Industry.Inputs)
            {
                if (Catalog.Goods[r.Good].IsService || f.Industry.InputsOnSale) continue;
                long used = r.MuPerWorkerDay * workers * factor / 1000;
                f.Stock[r.Good] -= used;
                m_ThisMonth[r.Good].ConsumedMu += used;
            }

            for (int k = 0; k < f.Industry.Outputs.Count; k++)
            {
                GoodRate r = f.Industry.Outputs[k];
                long made = extractedMu != null && extractedMu[k] >= 0 ? extractedMu[k] : r.MuPerWorkerDay * workers * factor / 1000;
                // A service is today's capacity: what is not sold today is lost.
                if (Catalog.Goods[r.Good].IsService) f.Stock[r.Good] = made;
                else f.Stock[r.Good] += made;
                m_ThisMonth[r.Good].ProducedMu += made;
            }
        }

        /// <summary>
        /// An extraction site's day (issue #134, docs/GEOLOGY.md "Extraction
        /// sites"): each output good comes out of the deposits in reach, at the
        /// full rate while they hold a year of it, slowing in proportion over
        /// that last year and stopping under <see cref="EconomyTuning.ExhaustedPermille"/>
        /// of it (what is left does not pay to dig). Fills what each output made
        /// (-1 for a service) and returns the factor its inputs are used at:
        /// the share of the day's tonnes it got.
        /// </summary>
        long ExtractOutputs(Firm f, int workers, long factor, out long[] madeMu)
        {
            List<GoodRate> outputs = f.Industry.Outputs;
            madeMu = new long[outputs.Count];
            double wantedTonnes = 0, gotTonnes = 0;
            for (int k = 0; k < outputs.Count; k++)
            {
                GoodRate r = outputs[k];
                GoodDef good = Catalog.Goods[r.Good];
                if (good.IsService)
                {
                    madeMu[k] = -1;
                    continue;
                }

                long wantedMu = r.MuPerWorkerDay * workers * factor / 1000;
                double tonnesPerMu = good.MassKgPerUnit / 1_000_000.0;
                double wanted = wantedMu * tonnesPerMu;
                if (wanted <= 0) continue;
                wantedTonnes += wanted;
                double year = r.MuPerWorkerDay * workers * 365.0 * tonnesPerMu;
                double left = Services.Resources.RemainingTonnes(f.Industry.Resource, good.Id, f.Position, f.FloorAreaM2);
                double rate = left >= year ? 1.0 : left / year;
                if (rate * 1000 < Tuning.ExhaustedPermille) continue;
                double got = double.IsPositiveInfinity(left)
                    ? wanted
                    : Services.Resources.Extract(f.Industry.Resource, good.Id, f.Position, f.FloorAreaM2, wanted * rate);
                long mu = Math.Min(wantedMu, (long)Math.Floor(got / tonnesPerMu));
                madeMu[k] = Math.Max(0, mu);
                gotTonnes += madeMu[k] * tonnesPerMu;
            }

            if (wantedTonnes <= 0) return factor;
            return (long)Math.Floor(factor * Math.Min(1.0, gotTonnes / wantedTonnes));
        }

        void Restock(Firm f)
        {
            if (f.Workers == 0) return;
            int workers = f.Workers;
            if (f.Industry.Kind == IndustryKind.Retail)
            {
                foreach (int g in f.Industry.Sells)
                {
                    long target = RetailDailyTarget(f, g) * Tuning.RetailStockDays;
                    long have = f.Stock[g] + f.InTransit[g];
                    if (have * 10 < target * 6) Buy(f, g, target - have);
                }

                return;
            }

            foreach (GoodRate r in f.Industry.Inputs)
            {
                long daily = r.MuPerWorkerDay * workers;
                if (Catalog.Goods[r.Good].IsService)
                {
                    // Bought fresh each day where it is offered; no shipment.
                    Buy(f, r.Good, daily);
                    continue;
                }

                long target = daily * Tuning.InputStockDays;
                long have = f.Stock[r.Good] + f.InTransit[r.Good];
                if (have * 10 < target * 6) Buy(f, r.Good, target - have);
            }
        }

        /// <summary>Buys up to <paramref name="need"/> of a good for a firm, cheapest delivered first.</summary>
        void Buy(Firm buyer, int good, long need)
        {
            GoodDef g = Catalog.Goods[good];
            bool anyOffer = false;
            for (int round = 0; round < 3 && need > 0; round++)
            {
                Firm bestFirm = null;
                ExternalLink bestLink = null;
                ExternalRegion bestRegion = null;
                long bestCost = long.MaxValue, bestFreight = 0;
                int bestPipeline = -1;

                foreach (Firm s in m_Offering[good])
                {
                    if (s == buyer || s.Industry.Kind == IndustryKind.Retail || s.Industry.Kind == IndustryKind.Service || s.Stock[good] <= 0) continue;
                    anyOffer = true;
                    long freight = FreightPerUnit(g, s.Position.DistanceTo(buyer.Position), TransportMode.Road);
                    // Both on one oil pipeline network with room today (issue #255): through it, cheaper, with no lorries.
                    int pipeline = PipelineBetween(s, buyer, g);
                    if (pipeline >= 0) freight = Math.Min(freight, FreightPerUnit(g, s.Position.DistanceTo(buyer.Position), TransportMode.Pipeline));
                    long cost = s.Price[good] + freight;
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestFreight = freight;
                        bestFirm = s;
                        bestPipeline = pipeline;
                    }
                }

                // Services come from outside without a link (remote work); goods need one.
                bool bestRemote = false;
                if (g.IsService)
                {
                    anyOffer = true;
                    if (m_Regions[0].Price[good] < bestCost)
                    {
                        bestCost = m_Regions[0].Price[good];
                        bestFreight = 0;
                        bestFirm = null;
                        bestRemote = true;
                    }
                }

                foreach (ExternalLink l in m_Links)
                {
                    if (g.IsService || !LinkCarries(l, g, buyer.Position)) continue;
                    long freight = -1;
                    for (int k = 0; k < l.RegionCount; k++)
                    {
                        ExternalRegion r = m_Regions[l.RegionAt(k)];
                        if (r.SoldToday[good] >= r.SupplyMuPerDay[good]) continue;
                        anyOffer = true;
                        // A link full for today is passed over: the goods come by the next cheapest, or wait for tomorrow.
                        if (LinkRoomFor(l, g) <= 0) continue;
                        if (freight < 0) freight = FreightPerUnit(g, l.View.Position.DistanceTo(buyer.Position), l.View.Mode);
                        long cost = r.Price[good] + freight;
                        // At the same price a neighbouring town, nearer than the world market, sells first (issue #304).
                        if (cost < bestCost || (cost == bestCost && bestLink != null && NearerAtSamePrice(r, bestRegion)))
                        {
                            bestCost = cost;
                            bestFreight = freight;
                            bestFirm = null;
                            bestLink = l;
                            bestRegion = r;
                            bestRemote = false;
                        }
                    }
                }

                if (bestFirm == null && bestLink == null && !bestRemote) break;

                long qty = need;
                long affordable = buyer.Cash > 0 ? EconomyMath.Affordable(buyer.Cash, bestCost) : 0;
                qty = Math.Min(qty, affordable);
                if (bestFirm != null)
                {
                    qty = Math.Min(qty, bestFirm.Stock[good]);
                    if (bestPipeline >= 0) qty = Math.Min(qty, PipelineRoomMu(bestPipeline, g));
                }
                else if (bestLink != null)
                {
                    ExternalRegion r = bestRegion;
                    qty = Math.Min(qty, r.SupplyMuPerDay[good] - r.SoldToday[good]);
                    if (!g.IsService) qty = Math.Min(qty, LinkRoomFor(bestLink, g));
                }

                if (qty <= 0) break;

                long price = bestCost - bestFreight;
                long value = EconomyMath.Value(qty, price);
                long freightCost = EconomyMath.Value(qty, bestFreight);
                buyer.Cash -= value + freightCost;
                buyer.ThisMonth.Inputs += value;
                buyer.ThisMonth.Freight += freightCost;
                if (buyer.Industry.Kind == IndustryKind.Retail)
                {
                    long held = buyer.Stock[good] + buyer.InTransit[good];
                    buyer.UnitCost[good] = held + qty <= 0 ? bestCost
                        : (EconomyMath.MulDiv(buyer.UnitCost[good], held, 1) + EconomyMath.MulDiv(bestCost, qty, 1)) / (held + qty);
                }

                m_ThisMonth[good].PriceSumCents += price;
                m_ThisMonth[good].PriceCount++;

                if (bestFirm != null)
                {
                    bestFirm.Stock[good] -= qty;
                    bestFirm.SoldToday[good] += qty;
                    bestFirm.Cash += value;
                    bestFirm.ThisMonth.Sales += value;
                    if (g.IsService) buyer.Stock[good] += qty;
                    else
                    {
                        buyer.InTransit[good] += qty;
                        if (bestPipeline >= 0)
                        {
                            CarryByPipeline(bestPipeline, g, qty);
                            Ship(good, qty, bestFirm.Position, buyer.Position, bestFirm.Id, buyer.Id, -1, TransportMode.Pipeline);
                        }
                        else Ship(good, qty, bestFirm.Position, buyer.Position, bestFirm.Id, buyer.Id, -1, TransportMode.Road, buyer, freightCost);
                    }
                }
                else if (bestRemote)
                {
                    m_ThisMonth[good].ImportedMu += qty;
                    m_ThisMonth[good].ImportValueCents += value;
                    m_ThisMonth[good].ImportCents += value;
                    buyer.Stock[good] += qty;
                }
                else
                {
                    ExternalRegion r = bestRegion;
                    r.SoldToday[good] += qty;
                    m_ThisMonth[good].ImportedMu += qty;
                    m_ThisMonth[good].ImportValueCents += value;
                    m_ThisMonth[good].ImportCents += value;
                    bestLink.UsedKgToday += EconomyMath.MulDiv(qty, g.MassKgPerUnit, EconomyMath.MilliPerUnit);
                    CarryByPipeline(PipelineOfLink(bestLink), g, qty);
                    buyer.InTransit[good] += qty;
                    Ship(good, qty, bestLink.View.Position, buyer.Position, -1, buyer.Id, bestLink.Id, bestLink.View.Mode, buyer, freightCost);
                }

                need -= qty;
                if (buyer.Cash <= 0) break;
            }

            if (need > 0 && !anyOffer)
            {
                m_ThisMonth[good].UnmetMu += need;
                m_ThisMonth[good].ImportValueCents += EconomyMath.Value(need, g.WorldPriceCents) / 4;
            }

            // A service bought for today is used today.
            if (g.IsService && buyer.Industry.Kind != IndustryKind.Retail)
            {
                m_ThisMonth[good].ConsumedMu += buyer.Stock[good];
                buyer.Stock[good] = 0;
            }
        }

        /// <summary>Sells what local buyers do not take to the regions, through the best link.</summary>
        void Export(Firm f)
        {
            if (f.Industry.Kind != IndustryKind.Producer || f.Workers == 0) return;
            foreach (GoodRate r in f.Industry.Outputs)
            {
                GoodDef g = Catalog.Goods[r.Good];
                if (g.IsService) continue;
                long daily = r.MuPerWorkerDay * f.Workers;
                if (f.Stock[r.Good] <= daily * Tuning.ExportAboveStockDays) continue;
                long surplus = f.Stock[r.Good] - daily * 3;

                // The best paying link first; what a full link cannot take goes by the next best,
                // and what none can take today stays in stock for another day.
                for (int round = 0; round < 3 && surplus > 0; round++)
                {
                    ExternalLink best = null;
                    ExternalRegion to = null;
                    long bestNet = 0;
                    foreach (ExternalLink l in m_Links)
                    {
                        if (!LinkCarries(l, g, f.Position) || LinkRoomFor(l, g) <= 0) continue;
                        long linkFreight = -1;
                        for (int k = 0; k < l.RegionCount; k++)
                        {
                            ExternalRegion region = m_Regions[l.RegionAt(k)];
                            if (region.BoughtToday[r.Good] >= region.DemandMuPerDay[r.Good]) continue;
                            if (linkFreight < 0) linkFreight = FreightPerUnit(g, l.View.Position.DistanceTo(f.Position), l.View.Mode);
                            long net = region.Price[r.Good] - linkFreight;
                            // At the same price a neighbouring town, nearer than the world market, buys first (issue #304).
                            if (net > bestNet || (net == bestNet && best != null && NearerAtSamePrice(region, to)))
                            {
                                bestNet = net;
                                best = l;
                                to = region;
                            }
                        }
                    }

                    if (best == null) break;
                    long qty = Math.Min(surplus, to.DemandMuPerDay[r.Good] - to.BoughtToday[r.Good]);
                    qty = Math.Min(qty, LinkRoomFor(best, g));
                    if (qty <= 0) break;
                    long revenue = EconomyMath.Value(qty, to.Price[r.Good]);
                    long freight = EconomyMath.Value(qty, to.Price[r.Good] - bestNet);
                    f.Stock[r.Good] -= qty;
                    f.SoldToday[r.Good] += qty;
                    f.Cash += revenue - freight;
                    f.ThisMonth.Exports += revenue;
                    f.ThisMonth.Freight += freight;
                    to.BoughtToday[r.Good] += qty;
                    best.UsedKgToday += EconomyMath.MulDiv(qty, g.MassKgPerUnit, EconomyMath.MilliPerUnit);
                    CarryByPipeline(PipelineOfLink(best), g, qty);
                    m_ThisMonth[r.Good].ExportedMu += qty;
                    m_ThisMonth[r.Good].ExportCents += revenue;
                    Ship(r.Good, qty, f.Position, best.View.Position, f.Id, -1, best.Id, best.View.Mode, f, freight);
                    surplus -= qty;
                }
            }
        }

        /// <summary>How much of a good a link can still carry today, in milli-units (long.MaxValue without a limit).</summary>
        static long LinkRoomMu(ExternalLink l, GoodDef g)
        {
            long roomKg = l.RoomKg;
            return roomKg == long.MaxValue ? long.MaxValue : EconomyMath.MulDiv(roomKg, EconomyMath.MilliPerUnit, Math.Max(1, g.MassKgPerUnit));
        }

        // ---------------- Households ----------------

        /// <summary>The sales taxes in force this hour and their summed rate, read by <see cref="Step"/> before the households shop.</summary>
        readonly List<TaxRate> m_SalesTaxes = new List<TaxRate>();
        long m_SalesBp;

        static readonly Comparison<GoodDef> s_ByNecessity =(a, b) => a.Necessity != b.Necessity ? a.Necessity.CompareTo(b.Necessity) : a.Index.CompareTo(b.Index);
        List<GoodDef> m_ConsumerGoods;

        void Shop(HouseholdView h, ref EconomyRandom rng)
        {
            if (h.Persons <= 0) return;
            if (m_ConsumerGoods == null)
            {
                m_ConsumerGoods = Catalog.Goods.Where(g => g.IsConsumer).ToList();
                m_ConsumerGoods.Sort(s_ByNecessity);
            }

            // Spend about the day's share of income, plus a little of any savings above a month's income.
            long budget = h.MonthlyIncomeCents * 95 / 100 / 30 + Math.Max(0, h.CashCents - h.MonthlyIncomeCents) / 60;
            budget = Math.Min(budget, Math.Max(0, h.CashCents));
            long incomePerPerson = h.MonthlyIncomeCents / h.Persons;
            long ratioMilli = EconomyMath.Clamp(incomePerPerson * 1000 / Math.Max(1, Tuning.ReferenceIncomePerPersonCents), 250, 4000);
            // Sales taxes (local ones and the state's VAT) are paid on top of shop and service prices; read once an hour by Step.
            List<TaxRate> sales = m_SalesTaxes;
            long salesBp = m_SalesBp;
            bool hasSalesTax = salesBp > 0;

            IGoodsBoughtElsewhere elsewhere = Services.Households as IGoodsBoughtElsewhere;
            foreach (GoodDef g in m_ConsumerGoods)
            {
                // Goods the households' own model buys (issue #575: cars, their fuel): not twice.
                if (elsewhere != null && elsewhere.BuysElsewhere(g)) continue;

                // Demand scales with income by the good's elasticity: 1 + e (ratio - 1).
                long scaleMilli = Math.Max(100, 1000 + (long)g.IncomeElasticityMilli * (ratioMilli - 1000) / 1000);
                long micro = g.HouseholdMicroPerPersonDay * h.Persons * scaleMilli / 1000;
                // Bad weather keeps people from the shops and terraces, but essentials are bought anyway (issue #339).
                if (g.Necessity >= 20) micro = micro * WeatherSpendingPermille / 1000;
                long qty = micro / 1000;
                if (rng.Range(1000) < micro % 1000) qty++;
                if (qty <= 0) continue;

                // At the shop today's shopping trip goes to, if it sells the good (issue #303); else the best within reach.
                Firm shop = TripShop(h.Id, g);
                long bestScore = long.MaxValue;
                foreach (Firm s in shop != null ? s_NoFirms : m_Offering[g.Index])
                {
                    if (s.Industry.Kind != IndustryKind.Retail && s.Industry.Kind != IndustryKind.Service || s.Stock[g.Index] <= 0) continue;
                    if (s.WorkPermille == 0) continue; // shut by an outage
                    long d = s.Position.DistanceTo(h.Home);
                    if (d > Tuning.MaxShoppingDistanceM) continue;
                    long score = s.Price[g.Index] * (20_000 + d) / 20_000; // 5 % per km of the way
                    if (score < bestScore)
                    {
                        bestScore = score;
                        shop = s;
                    }
                }

                long price = shop != null ? shop.Price[g.Index] : g.WorldPriceCents + EconomyMath.ApplyBp(g.WorldPriceCents, Tuning.OutsideShoppingMarkupBp);
                if (shop != null) qty = Math.Min(qty, shop.Stock[g.Index]);
                long value = EconomyMath.Value(qty, price);
                long tax = hasSalesTax && shop != null ? EconomyMath.ApplyBp(value, salesBp) : 0;
                long allowed = g.Necessity < 20 ? Math.Max(0, h.CashCents) : budget;
                if (value + tax > allowed)
                {
                    long cut = value + tax <= 0 ? 0 : EconomyMath.MulDiv(qty, allowed, value + tax);
                    m_ThisMonth[g.Index].UnmetMu += qty - cut;
                    qty = cut;
                    value = EconomyMath.Value(qty, price);
                    tax = hasSalesTax && shop != null ? EconomyMath.ApplyBp(value, salesBp) : 0;
                }

                if (qty <= 0 || !Services.Households.TryDebit(h.Id, value + tax, MoneyReason.Purchase)) continue;
                budget -= value + tax;
                h.CashCents -= value + tax;
                m_ThisMonth[g.Index].SoldToHouseholdsMu += qty;
                m_ThisMonth[g.Index].ConsumedMu += qty;
                if (shop != null)
                {
                    shop.Stock[g.Index] -= qty;
                    shop.SoldToday[g.Index] += qty;
                    shop.Cash += value;
                    shop.ThisMonth.Sales += value;
                    m_ThisMonth[g.Index].PriceSumCents += price;
                    m_ThisMonth[g.Index].PriceCount++;
                    if (tax > 0)
                    {
                        foreach (TaxRate t in sales) ReceiveShare(t, EconomyMath.ApplyBp(value, t.RateBp));
                    }
                }
                else
                {
                    // Bought in a neighbouring town or online: the money leaves, and shows room for a local shop.
                    m_ThisMonth[g.Index].ImportValueCents += value;
                    m_ThisMonth[g.Index].ImportCents += value;
                }
            }
        }

        // ---------------- Labour market ----------------

        sealed class SeekerGrid
        {
            const int CellM = 2000;
            readonly Dictionary<long, List<int>> m_Cells = new Dictionary<long, List<int>>();
            readonly List<JobSeeker> m_All;
            readonly bool[] m_Taken;

            public SeekerGrid(List<JobSeeker> all, SkillLevel skill)
            {
                m_All = all;
                m_Taken = new bool[all.Count];
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i].Skill != skill) continue;
                    long key = Key(all[i].Home);
                    if (!m_Cells.TryGetValue(key, out List<int> list)) m_Cells[key] = list = new List<int>();
                    list.Add(i);
                }
            }

            static long Key(MapPoint p) => ((long)EconomyMath.FloorDiv(p.X, CellM) << 32) ^ (uint)EconomyMath.FloorDiv(p.Z, CellM);

            public int Count { get; private set; }

            /// <summary>Free seekers in reach waiting to be tried, as metres &lt;&lt; 32 | index (so nearest, then lowest index, is least): a list, a min-heap once a few were refused.</summary>
            readonly List<long> m_Heap = new List<long>();

            /// <summary>
            /// The nearest free seeker within <paramref name="maxM"/> that
            /// <paramref name="ok"/> accepts (ties to the lower index), taken; or -1.
            /// Candidates are tried nearest first and the search stops at the
            /// first accepted (issue #441), so <paramref name="ok"/>, a route
            /// search in the game, runs once for a reachable neighbour rather
            /// than for every seeker nearer than the best found so far.
            /// </summary>
            public int TakeNearest(MapPoint at, long maxM, Func<JobSeeker, bool> ok)
            {
                maxM = Math.Min(maxM, int.MaxValue);
                int cx = (int)EconomyMath.FloorDiv(at.X, CellM), cz = (int)EconomyMath.FloorDiv(at.Z, CellM);
                int rings = (int)(maxM / CellM) + 1;
                // Candidates wait in a plain list, the nearest found by a scan: the first or second
                // usually comes. After a few who cannot, the rest become a heap.
                m_Heap.Clear();
                bool heaped = false;
                int refused = 0;
                for (int ring = 0; ring <= rings; ring++)
                {
                    for (int dx = -ring; dx <= ring; dx++)
                    {
                        for (int dz = -ring; dz <= ring; dz++)
                        {
                            if (Math.Abs(dx) != ring && Math.Abs(dz) != ring) continue;
                            long key = ((long)(cx + dx) << 32) ^ (uint)(cz + dz);
                            if (!m_Cells.TryGetValue(key, out List<int> list)) continue;
                            foreach (int i in list)
                            {
                                if (m_Taken[i]) continue;
                                long d = m_All[i].Home.DistanceTo(at);
                                if (d > maxM) continue;
                                if (heaped) Push(d << 32 | (uint)i);
                                else m_Heap.Add(d << 32 | (uint)i);
                            }
                        }
                    }

                    // Anyone in a further ring is at least ring * CellM away: those nearer are tried now, nearest first.
                    long sure = ring == rings ? long.MaxValue : (long)ring * CellM;
                    while (m_Heap.Count > 0)
                    {
                        long next;
                        if (heaped)
                        {
                            if ((m_Heap[0] >> 32) >= sure) break;
                            next = Pop();
                        }
                        else
                        {
                            int at0 = 0;
                            for (int k = 1; k < m_Heap.Count; k++)
                            {
                                if (m_Heap[k] < m_Heap[at0]) at0 = k;
                            }

                            next = m_Heap[at0];
                            if ((next >> 32) >= sure) break;
                            m_Heap[at0] = m_Heap[m_Heap.Count - 1];
                            m_Heap.RemoveAt(m_Heap.Count - 1);
                        }

                        int i = (int)(uint)next;
                        if (ok(m_All[i]))
                        {
                            m_Heap.Clear();
                            m_Taken[i] = true;
                            return i;
                        }

                        if (!heaped && ++refused >= 4)
                        {
                            Heapify();
                            heaped = true;
                        }
                    }
                }

                m_Heap.Clear();
                return -1;
            }

            /// <summary>Makes the candidates a min-heap in place (Floyd's, linear time).</summary>
            void Heapify()
            {
                for (int start = m_Heap.Count / 2 - 1; start >= 0; start--)
                {
                    long item = m_Heap[start];
                    int c = start, last = m_Heap.Count;
                    while (true)
                    {
                        int l = 2 * c + 1;
                        if (l >= last) break;
                        int r = l + 1;
                        int m = r < last && m_Heap[r] < m_Heap[l] ? r : l;
                        if (m_Heap[m] >= item) break;
                        m_Heap[c] = m_Heap[m];
                        c = m;
                    }

                    m_Heap[c] = item;
                }
            }

            void Push(long item)
            {
                m_Heap.Add(item);
                int c = m_Heap.Count - 1;
                while (c > 0)
                {
                    int p = (c - 1) / 2;
                    if (m_Heap[p] <= item) break;
                    m_Heap[c] = m_Heap[p];
                    c = p;
                }

                m_Heap[c] = item;
            }

            long Pop()
            {
                long top = m_Heap[0];
                int last = m_Heap.Count - 1;
                long item = m_Heap[last];
                m_Heap.RemoveAt(last);
                if (last == 0) return top;
                int c = 0;
                while (true)
                {
                    int l = 2 * c + 1;
                    if (l >= last) break;
                    int r = l + 1;
                    int m = r < last && m_Heap[r] < m_Heap[l] ? r : l;
                    if (m_Heap[m] >= item) break;
                    m_Heap[c] = m_Heap[m];
                    c = m;
                }

                m_Heap[c] = item;
                return top;
            }

            /// <summary>Adds the homes of free seekers within <paramref name="maxM"/> of <paramref name="at"/> not in <paramref name="seen"/>, square by square outwards (a fixed order).</summary>
            public void FreeHomesWithin(MapPoint at, long maxM, HashSet<MapPoint> seen, List<MapPoint> into)
            {
                int cx = (int)EconomyMath.FloorDiv(at.X, CellM), cz = (int)EconomyMath.FloorDiv(at.Z, CellM);
                int rings = (int)(Math.Min(maxM, int.MaxValue) / CellM) + 1;
                for (int ring = 0; ring <= rings; ring++)
                {
                    for (int dx = -ring; dx <= ring; dx++)
                    {
                        for (int dz = -ring; dz <= ring; dz++)
                        {
                            if (Math.Abs(dx) != ring && Math.Abs(dz) != ring) continue;
                            if (!m_Cells.TryGetValue(((long)(cx + dx) << 32) ^ (uint)(cz + dz), out List<int> list)) continue;
                            foreach (int i in list)
                            {
                                if (!m_Taken[i] && m_All[i].Home.DistanceTo(at) <= maxM && seen.Add(m_All[i].Home)) into.Add(m_All[i].Home);
                            }
                        }
                    }
                }
            }

            public bool IsTaken(int i) => m_Taken[i];

            public void Take(int i) => m_Taken[i] = true;

            public int Free()
            {
                int n = 0;
                foreach (List<int> list in m_Cells.Values)
                {
                    foreach (int i in list)
                    {
                        if (!m_Taken[i]) n++;
                    }
                }

                return n;
            }
        }

        /// <summary>
        /// Commute times asked while hiring, by home and workplace (issue #441):
        /// the networks do not change during the day's matching, which runs in one
        /// step, so each pair is asked of <see cref="ITravelTimes"/> once (people
        /// of a block of flats share a home, and a vacancy asks again about those
        /// it could not reach for the one before). Cleared before and after.
        /// </summary>
        readonly Dictionary<(MapPoint, MapPoint), int> m_CommutesToday = new Dictionary<(MapPoint, MapPoint), int>();

        MapPoint m_HiringAt;
        Func<JobSeeker, bool> m_CanCommute;

        /// <summary>Commute queries passed on to <see cref="ITravelTimes"/> so far (tests and profiling).</summary>
        public long CommuteQueries { get; private set; }

        int CommuteSecondsToday(MapPoint from, MapPoint to)
        {
            if (m_CommutesToday.TryGetValue((from, to), out int seconds)) return seconds;
            CommuteQueries++;
            seconds = Services.Travel.CommuteSeconds(from, to);
            m_CommutesToday[(from, to)] = seconds;
            return seconds;
        }

        /// <summary>
        /// Refusals at one workplace (seekers who cannot get there) before the
        /// rest of its candidates are asked in one search backwards from it
        /// (<see cref="ICommutesTo"/>, issue #550). A vacancy usually hires one
        /// of the first two it asks; a workplace that keeps being refused (across
        /// a river, at the end of a long road) asks about everyone at once.
        /// </summary>
        public const int BatchAfterRefusals = 8;

        /// <summary>Fewest homes worth one search backwards from a road link for its out-commuters.</summary>
        public const int BatchMinHomes = 4;

        /// <summary>Searches made for many homes at once (<see cref="ICommutesTo"/>) so far (tests and profiling).</summary>
        public long CommuteBatches { get; private set; }

        readonly Dictionary<MapPoint, int> m_RefusedAt = new Dictionary<MapPoint, int>();
        readonly List<MapPoint> m_BatchFroms = new List<MapPoint>();
        readonly HashSet<MapPoint> m_BatchSeen = new HashSet<MapPoint>();
        SeekerGrid[] m_HiringGrids;
        long m_HiringMaxM;

        /// <summary>Asks the commutes from <see cref="m_BatchFroms"/> (those not asked yet today) to <paramref name="to"/> in one search, into today's answers.</summary>
        void BatchTo(MapPoint to, int maxSeconds)
        {
            if (!(Services.Travel is ICommutesTo many)) return;
            int keep = 0;
            for (int k = 0; k < m_BatchFroms.Count; k++)
            {
                if (!m_CommutesToday.ContainsKey((m_BatchFroms[k], to))) m_BatchFroms[keep++] = m_BatchFroms[k];
            }

            m_BatchFroms.RemoveRange(keep, m_BatchFroms.Count - keep);
            if (m_BatchFroms.Count == 0) return;
            var seconds = new int[m_BatchFroms.Count];
            CommuteBatches++;
            many.CommuteSecondsTo(to, m_BatchFroms, maxSeconds, seconds);
            for (int k = 0; k < m_BatchFroms.Count; k++) m_CommutesToday[(m_BatchFroms[k], to)] = seconds[k];
        }

        /// <summary>A seeker cannot get to the workplace being hired for: after a few, everyone within reach is asked at once.</summary>
        void Refused(MapPoint at)
        {
            m_RefusedAt.TryGetValue(at, out int n);
            m_RefusedAt[at] = ++n;
            if (n != BatchAfterRefusals || !(Services.Travel is ICommutesTo) || m_HiringGrids == null) return;
            m_BatchFroms.Clear();
            m_BatchSeen.Clear();
            foreach (SeekerGrid g in m_HiringGrids) g.FreeHomesWithin(at, m_HiringMaxM, m_BatchSeen, m_BatchFroms);
            BatchTo(at, Tuning.MaxCommuteSeconds);
        }

        void MatchJobs()
        {
            m_CommutesToday.Clear();
            m_RefusedAt.Clear();
            try
            {
                MatchJobsToday();
            }
            finally
            {
                m_CommutesToday.Clear();
                m_RefusedAt.Clear();
                m_HiringGrids = null;
            }
        }

        void MatchJobsToday()
        {
            CheckOutsideJobs(); // before the seekers: anyone who lost a job outside looks again today
            m_Seekers.Clear();
            Services.Households.GetJobSeekers(m_Seekers);
            var grids = new SeekerGrid[GoodDef.SkillCount];
            for (int s = 0; s < grids.Length; s++) grids[s] = new SeekerGrid(m_Seekers, (SkillLevel)s);
            long maxM = (long)Tuning.MaxCommuteSeconds * 8; // about 30 km/h door to door
            m_HiringGrids = grids;
            m_HiringMaxM = maxM;
            var vacancies = new int[GoodDef.SkillCount];
            CountLinkCommuters();

            // Public services hire first (issue #299): steady posts at the going wage.
            HirePublicStaff(grids, maxM, vacancies);

            int count = m_Firms.Count;
            int start = count == 0 ? 0 : (int)(GameCalendar.DayNumber(NowMs) % count);
            for (int k = 0; k < count; k++)
            {
                Firm f = m_Firms[(start + k) % count];
                if (f.State != FirmState.Active) continue;
                for (int s = 0; s < GoodDef.SkillCount; s++)
                {
                    var skill = (SkillLevel)s;
                    int open = f.TargetAt(skill) - f.WorkersAt(skill);
                    for (; open > 0; open--)
                    {
                        if (!Hire(f, skill, grids, maxM)) break;
                    }

                    vacancies[s] += Math.Max(0, open);
                }
            }

            // Residents still looking take work in the regions (issue #302).
            HireOutCommuters(grids);

            for (int s = 0; s < GoodDef.SkillCount; s++)
            {
                Labour[s].Vacancies = vacancies[s];
                Labour[s].Seekers = grids[s].Free();
            }

            CountEmployed();
        }

        bool Hire(Firm f, SkillLevel skill, SeekerGrid[] grids, long maxM) => HireAt(f.Position, f.Employees, skill, grids, maxM, f, null);

        /// <summary>Hires one person of <paramref name="skill"/> into <paramref name="staff"/> at a workplace: a firm's, or a public service building's (<paramref name="employer"/>).</summary>
        bool HireAt(MapPoint at, List<Employee> staff, SkillLevel skill, SeekerGrid[] grids, long maxM, Firm f, PublicEmployer employer)
        {
            long wage = Labour[(int)skill].WageCents;
            m_HiringAt = at;
            m_CanCommute ??= j =>
            {
                int t = CommuteSecondsToday(j.Home, m_HiringAt);
                if (t >= 0 && t <= Tuning.MaxCommuteSeconds) return true;
                Refused(m_HiringAt);
                return false;
            };

            // A local person of that skill, else one a level above (paid for the job).
            for (int s = (int)skill; s <= Math.Min((int)skill + 1, GoodDef.SkillCount - 1); s++)
            {
                int i = grids[s].TakeNearest(at, maxM, m_CanCommute);
                if (i < 0) continue;
                JobSeeker j = m_Seekers[i];
                staff.Add(new Employee { PersonId = j.PersonId, HouseholdId = j.HouseholdId, Skill = skill, MonthlyWageCents = wage, RegionId = -1 });
                if (f != null) Employ(j.PersonId, f, wage);
                else EmployPublic(j.PersonId, employer, wage);
                return true;
            }

            // An in-commuter from a region connected by a link, if the wage is worth the trip. They come in
            // by their region's link nearest the job; when it is full (its road's morning peak, see
            // RoadLinkCapacity), nobody more from that region takes the job and it waits for someone else.
            foreach (ExternalLink l in m_Links)
            {
                if (!l.CarriesCommuters) continue;
                for (int k = 0; k < l.RegionCount; k++)
                {
                    ExternalRegion r = m_Regions[l.RegionAt(k)];
                    if (r.CommutersAvailable[(int)skill] <= 0 || r.WageCents[(int)skill] > wage) continue;
                    if (!l.HasCommuterRoom || CommuterLink(r.Id, at) != l) continue;
                    int t = CommuteSecondsToday(l.View.Position, at);
                    if (t < 0 || t > Tuning.MaxCommuteSeconds) continue;
                    r.CommutersAvailable[(int)skill]--;
                    l.Commuters++;
                    staff.Add(new Employee { PersonId = -(m_NextInCommuterId++), HouseholdId = -1, Skill = skill, MonthlyWageCents = wage, RegionId = r.Id });
                    return true;
                }
            }

            return false;
        }

        void LayOff(Firm f, int keep)
        {
            while (f.Employees.Count > keep)
            {
                // Last in, first out; skill levels over target go first.
                int pick = f.Employees.Count - 1;
                for (int i = f.Employees.Count - 1; i >= 0; i--)
                {
                    if (f.WorkersAt(f.Employees[i].Skill) > f.TargetAt(f.Employees[i].Skill))
                    {
                        pick = i;
                        break;
                    }
                }

                Employee e = f.Employees[pick];
                f.Employees.RemoveAt(pick);
                if (e.HouseholdId >= 0) Services.Households.SetEmployment(e.PersonId, -1, default, 0);
                else if (e.RegionId >= 0) m_Regions[e.RegionId].CommutersAvailable[(int)e.Skill]++;
            }
        }

        void CountEmployed()
        {
            for (int s = 0; s < GoodDef.SkillCount; s++)
            {
                Labour[s].Employed = 0;
                Labour[s].InCommuters = 0;
            }

            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active) continue;
                foreach (Employee e in f.Employees)
                {
                    if (e.HouseholdId >= 0) Labour[(int)e.Skill].Employed++;
                    else Labour[(int)e.Skill].InCommuters++;
                }
            }

            CountPublicEmployed();
            CountOutCommuters();
        }

        // ---------------- The month ----------------

        void CloseMonth()
        {
            var rng = new EconomyRandom(Seed, StreamFounding, m_LastHour);
            List<TaxRate> incomeTaxes = Budget.TaxesOn(TaxBase.Income);
            List<TaxRate> incomeShares = Budget.TaxesOn(TaxBase.IncomeTaxCollected);
            List<TaxRate> propertyTaxes = Budget.TaxesOn(TaxBase.Property);
            List<TaxRate> profitTaxes = Budget.TaxesOn(TaxBase.BusinessProfit);

            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active) continue;

                // Wages: residents are paid net of the local income tax; in-commuters take theirs home.
                foreach (Employee e in f.Employees)
                {
                    f.Cash -= e.MonthlyWageCents;
                    f.ThisMonth.Wages += e.MonthlyWageCents;
                    CreditWage(e, incomeTaxes, incomeShares);
                }

                bool relieved = f.TaxReliefBp > 0 && NowMs < f.TaxReliefUntilMs;
                if (Services.Sites.TryGetSite(f.SiteId, out FirmSite site))
                {
                    long rent = site.MonthlyRentCents;
                    Incentive inc = Budget.IncentiveFor(f.Industry.Id);
                    if (relieved && inc != null && inc.RentSubsidyBp > 0)
                    {
                        long subsidy = EconomyMath.ApplyBp(rent, inc.RentSubsidyBp);
                        Budget.Pay("incentive:rent", subsidy);
                        rent -= subsidy;
                    }

                    // Cheap or free municipal land (issue #312): the budget pays the discount.
                    long land = Budget.Programmes.LandDiscountCents(f.Id, rent, NowMs);
                    if (land > 0)
                    {
                        Budget.Pay(IncentiveProgrammes.LandLine, land);
                        rent -= land;
                    }

                    f.Cash -= rent;
                    f.ThisMonth.Rent += rent;
                    if (site.CityLandlord) Budget.Receive(CityRentLine, rent); // premises in a municipal asset (#418)
                    bool rural = site.LandUse == "agricultural" || site.LandUse == "natural";
                    foreach (TaxRate t in propertyTaxes)
                    {
                        if (t.Scope == PropertyScope.Homes || t.Scope == PropertyScope.Rural && !rural || t.Scope == PropertyScope.Urban && rural) continue;
                        ChargeBusinessTax(f, InPlace(t, site.Position), site.AssessedValueCents / 12, relieved);
                    }
                }

                // Utility bills for the premises count with the firm's inputs, before the tax on profit.
                if (Services.Bills.TryBillSite(f.SiteId, out Utilities.UtilityBill bill) && bill.TotalCents > 0)
                {
                    f.Cash -= bill.TotalCents;
                    f.ThisMonth.Inputs += bill.TotalCents;
                    ReceiveTariffs(bill);
                }

                long profit = f.ThisMonth.Profit;
                if (profit > 0)
                {
                    foreach (TaxRate t in profitTaxes) ChargeBusinessTax(f, t, profit, relieved);
                }

                f.LastMonth = f.ThisMonth;
                f.ThisMonth = default;
            }

            PayPublicStaff(incomeTaxes, incomeShares);
            PayOutCommuters(incomeTaxes, incomeShares);
            ChargeHouseholds();
            ClearPremisesWanted(); // counted again by the moves and foundings below
            ForgetOldClosures(); // before the reviews below note this month's
            foreach (Firm f in m_Firms)
            {
                if (f.State == FirmState.Active) Review(f);
            }

            UpdateWages();
            FoundFirms(ref rng);

            // Training courses and land leases that ran out (issue #312).
            Budget.Programmes.RunTraining(Services.Households, Budget);
            Budget.Programmes.ExpireLeases(NowMs, id => id >= 0 && id < m_Firms.Count && m_Firms[id].State == FirmState.Active);

            var grants =new EconomyRandom(Seed, StreamGrants, m_LastHour);
            Budget.CloseMonth(NowMs, Services.Households.Population, bp => grants.Chance(bp));

            PrivateUse.CloseMonth(); // last month's days served give the private services' effects (issue #298)
            Array.Copy(m_ThisMonth, m_LastMonth, m_ThisMonth.Length);
            Array.Clear(m_ThisMonth, 0, m_ThisMonth.Length);
            m_OfferingDirty = true;
            CountEmployed();
            RecordMonth();

            foreach (object service in new object[] { Services.Households, Services.Sites, Services.Freight, Services.Travel, Services.Connections })
            {
                (service as IEconomyMonthListener)?.OnEconomyMonthClosed(NowMs);
            }
        }

        /// <summary>A month's wage reaches a resident's household net of the local income tax; in-commuters take theirs home.</summary>
        void CreditWage(Employee e, List<TaxRate> incomeTaxes, List<TaxRate> incomeShares)
        {
            if (e.HouseholdId < 0) return;
            long tax = 0;
            foreach (TaxRate t in incomeTaxes)
            {
                long due = Budget.Rules.TaxDue(t.Id, e.MonthlyWageCents, t.RateBp);
                tax += due;
                ReceiveShare(t, due);
            }

            // A share of the state's income tax (Portugal's IRS participation) is paid by the state, not the worker.
            long stateIncomeTax = EconomyMath.ApplyBp(e.MonthlyWageCents, Budget.Rules.StateIncomeTaxBp);
            foreach (TaxRate t in incomeShares) Budget.Receive("tax:" + t.Id, Budget.Rules.TaxDue(t.Id, stateIncomeTax, t.RateBp));

            Services.Households.Credit(e.HouseholdId, e.MonthlyWageCents - tax, MoneyReason.Wage);
        }

        /// <summary>A property tax as charged at a place: its rate there under the districts' policies (<see cref="EconomyServices.TaxZones"/>).</summary>
        TaxRate InPlace(TaxRate tax, MapPoint where)
        {
            if (Services.TaxZones != null) tax.RateBp = Services.TaxZones.PropertyRateBp(tax, where);
            return tax;
        }

        void ChargeBusinessTax(Firm f, TaxRate tax, long baseCents, bool relieved)
        {
            long due = Budget.Rules.TaxDue(tax.Id, baseCents, tax.RateBp);
            // The municipality can only waive its own taxes.
            if (relieved && !tax.SetByState) due -= EconomyMath.ApplyBp(due, f.TaxReliefBp);
            if (due <= 0) return;
            f.Cash -= due;
            f.ThisMonth.Taxes += due;
            ReceiveShare(tax, due);
        }

        /// <summary>The municipal share of a tax paid reaches the budget; the rest goes to the state.</summary>
        void ReceiveShare(TaxRate tax, long due)
        {
            long share = EconomyMath.ApplyBp(due, tax.MunicipalShareBp);
            if (share > 0) Budget.Receive("tax:" + tax.Id, share);
        }

        void ChargeHouseholds()
        {
            m_Households.Clear();
            Services.Households.GetHouseholds(m_Households);
            List<TaxRate> homes = Budget.TaxesOn(TaxBase.Property);
            homes.RemoveAll(t => t.Scope == PropertyScope.Business || t.Scope == PropertyScope.Rural);
            foreach (HouseholdView h in m_Households)
            {
                if (h.HomeAssessedValueCents > 0)
                {
                    foreach (TaxRate t in homes)
                    {
                        long due = Budget.Rules.TaxDue(t.Id, h.HomeAssessedValueCents / 12, InPlace(t, h.Home).RateBp);
                        if (due <= 0) continue;
                        if (Services.Households.TryDebit(h.Id, due, MoneyReason.Tax)) ReceiveShare(t, due);
                        else Budget.NoteUncollected(EconomyMath.ApplyBp(due, t.MunicipalShareBp));
                    }
                }

                foreach (FeeRule fee in Budget.Rules.Fees)
                {
                    Collect(h.Id, "fee:" + fee.Id, Budget.FeeCents(fee.Id), MoneyReason.Fee);
                }

                // Utility bills, whole or not at all; what the city would have had of an unpaid one is uncollected.
                if (Services.Bills.TryBillHousehold(h.Id, out Utilities.UtilityBill bill) && bill.TotalCents > 0)
                {
                    if (Services.Households.TryDebit(h.Id, bill.TotalCents, MoneyReason.Utility)) ReceiveTariffs(bill);
                    else Budget.NoteUncollected(bill.CityCents);
                }
            }
        }

        /// <summary>The lines of a paid bill the municipality collects reach the budget as "tariff:electricity" and so on.</summary>
        void ReceiveTariffs(in Utilities.UtilityBill bill)
        {
            foreach (Utilities.UtilityBillLine line in Utilities.UtilityTariffs.Lines)
            {
                if (bill.CityCollects(line)) Budget.Receive("tariff:" + Utilities.UtilityTariffs.Id(line), bill[line]);
            }
        }

        void Collect(int household, string line, long cents, MoneyReason reason)
        {
            if (cents <= 0) return;
            if (Services.Households.TryDebit(household, cents, reason)) Budget.Receive(line, cents);
            else Budget.NoteUncollected(cents);
        }

        /// <summary>Grow, shrink, move or close, from last month's results.</summary>
        void Review(Firm f)
        {
            FirmAccounts a = f.LastMonth;
            long margin = a.Revenue <= 0 ? -10_000 : a.Profit * 10_000 / a.Revenue;
            f.LossMonths = a.Profit < 0 ? f.LossMonths + 1 : 0;
            f.IdleMonths = f.Workers == 0 || a.Revenue == 0 ? f.IdleMonths + 1 : 0;

            long monthlyWages = Math.Max(1, a.Wages);
            if (f.IdleMonths >= 4 || f.LossMonths >= 3 && f.Cash < 0 || f.Cash < -3 * monthlyWages)
            {
                CloseFirm(f, f.Cash < 0 ? Translations.Mark("{0} went bankrupt") : Translations.Mark("{0} closed for lack of business"));
                return;
            }

            bool staffed = f.Workers * 10 >= f.TargetWorkers * 9;
            bool strong = DemandIsStrong(f);
            bool weak = DemandIsWeak(f);
            int step = Math.Max(1, f.TargetWorkers / 10);
            if (staffed && margin > 500 && strong && f.Cash > monthlyWages)
            {
                f.TargetWorkers = Math.Min(f.Industry.MaxWorkers, f.TargetWorkers + step);
                if (f.TargetWorkers > f.Capacity && !Relocate(f)) f.TargetWorkers = f.Capacity;
            }
            else if (margin < 0 || weak)
            {
                f.TargetWorkers = Math.Max(f.Industry.MinWorkers, f.TargetWorkers - step);
                LayOff(f, f.TargetWorkers);
            }
        }

        bool DemandIsStrong(Firm f)
        {
            foreach (int g in f.Industry.Offers())
            {
                switch (f.Industry.Kind)
                {
                    case IndustryKind.Retail:
                        if (f.LastMonth.Sales >= f.Industry.SalesCentsPerWorkerDay * Math.Max(1, f.Workers) * 25 * 85 / 100) return true;
                        break;
                    case IndustryKind.Service:
                    case IndustryKind.Office:
                        if (f.SoldYesterday[g] * 100 >= DailyOutput(f, g) * 85) return true;
                        break;
                    default:
                        if (f.Stock[g] < DailyOutput(f, g) * 3) return true;
                        break;
                }
            }

            return false;
        }

        bool DemandIsWeak(Firm f)
        {
            foreach (int g in f.Industry.Offers())
            {
                switch (f.Industry.Kind)
                {
                    case IndustryKind.Retail:
                        return f.LastMonth.Sales < f.WeakSalesCents;
                    case IndustryKind.Service:
                    case IndustryKind.Office:
                        if (f.SoldYesterday[g] * 100 < DailyOutput(f, g) * 40) return true;
                        break;
                    default:
                        if (f.Stock[g] > DailyOutput(f, g) * 15) return true;
                        break;
                }
            }

            return false;
        }

        bool Relocate(Firm f)
        {
            int area = f.TargetWorkers * f.Industry.FloorAreaPerWorkerM2;
            if (!Services.Sites.TryFindSite(f.Industry.LandUse, f.Industry.PollutionClass, area, ResourceNeeded(f.Industry), f.Position, out FirmSite site) || site.Id == f.SiteId)
            {
                WantPremises(f.Industry, area);
                return false;
            }

            Services.Sites.Vacate(f.SiteId);
            Services.Sites.Occupy(site.Id, f.Id);
            Budget.Programmes.EndLease(f.Id); // it leaves the cheap land it was founded on (issue #312)
            long moving =(long)f.FloorAreaM2 * 50_00; // about 50 per square metre to move
            f.Cash -= moving;
            f.ThisMonth.Rent += moving;
            f.SiteId = site.Id;
            f.Position = site.Position;
            f.FloorAreaM2 = site.FloorAreaM2;
            m_OfferingDirty = true;
            foreach (Employee e in f.Employees)
            {
                if (e.HouseholdId >= 0) Employ(e.PersonId, f, e.MonthlyWageCents);
            }

            m_Events.Add(new EconomyEvent(0, Translations.Mark("{0} moves to bigger premises"), null, f.Position, f.Industry.Name));
            return true;
        }

        void CloseFirm(Firm f, string why)
        {
            NoteClosure(f);
            LayOff(f, 0);
            Services.Sites.Vacate(f.SiteId);
            f.State = FirmState.Closed;
            m_OfferingDirty = true;
            Closed++;
            m_Events.Add(new EconomyEvent(1, why, null, f.Position, f.Industry.Name));
        }

        void UpdateWages()
        {
            long minimum = Budget.Rules.MinimumWageMonthCents;
            for (int s = 0; s < GoodDef.SkillCount; s++)
            {
                SkillMarket m = Labour[s];
                long jobs = m.Employed + m.InCommuters + m.Vacancies;
                long people = m.Employed + m.Seekers;
                long pressureBp = (m.Vacancies - m.Seekers) * EconomyMath.BasisPoints / Math.Max(1, Math.Max(jobs, people));
                long stepBp = EconomyMath.Clamp(pressureBp / 10, -Tuning.MaxWageStepBp, Tuning.MaxWageStepBp);
                m.WageCents = Math.Max(minimum, m.WageCents + EconomyMath.ApplyBp(m.WageCents, stepBp));
                Labour[s] = m;
            }

            // Pay rises reach people already in work; cuts only reach new hires.
            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active) continue;
                for (int i = 0; i < f.Employees.Count; i++)
                {
                    Employee e = f.Employees[i];
                    long market = Labour[(int)e.Skill].WageCents;
                    if (market <= e.MonthlyWageCents) continue;
                    e.MonthlyWageCents = market;
                    f.Employees[i] = e;
                    if (e.HouseholdId >= 0) Employ(e.PersonId, f, market);
                }
            }

            RaisePublicWages();
            CloseOutsideJobsMonth();
        }

        // ---------------- New firms ----------------

        /// <summary>What a new firm of the industry would turn over in a month, at world prices, in cents.</summary>
        long ExpectedMonthlyRevenue(IndustryDef i)
        {
            if (i.Kind == IndustryKind.Retail) return i.SalesCentsPerWorkerDay * i.StartWorkers * 30;
            long perDay = 0;
            foreach (GoodRate r in i.Outputs) perDay += EconomyMath.Value(r.MuPerWorkerDay, Catalog.Goods[r.Good].WorldPriceCents);
            return perDay * i.StartWorkers * 30;
        }

        /// <summary>Whether making the industry's goods pays at world prices: output beats inputs and wages by a quarter.</summary>
        bool PaysAtWorldPrices(IndustryDef i)
        {
            if (i.Kind != IndustryKind.Producer) return false;
            long perDay = 0;
            foreach (GoodRate r in i.Outputs) perDay += EconomyMath.Value(r.MuPerWorkerDay, Catalog.Goods[r.Good].WorldPriceCents);
            foreach (GoodRate r in i.Inputs) perDay -= EconomyMath.Value(r.MuPerWorkerDay, Catalog.Goods[r.Good].WorldPriceCents);
            long wage = 0;
            for (int s = 0; s < GoodDef.SkillCount; s++) wage += Labour[s].WageCents * i.SkillMixMilli[s] / 1000;
            return perDay * 30 > wage * 125 / 100;
        }

        /// <summary>Whether job seekers (or residents working outside, who come back for work in the city, or in-commuters) could staff a new firm of the industry twice over.</summary>
        bool WorkersAvailableFor(IndustryDef i)
        {
            for (int s = 0; s < GoodDef.SkillCount; s++)
            {
                int need = (i.StartWorkers * i.SkillMixMilli[s] + 999) / 1000 * 2;
                if (need == 0) continue;
                int have = Labour[s].Seekers + Labour[s].OutCommuters;
                if (m_Links.Count > 0)
                {
                    foreach (ExternalRegion r in m_Regions) have += r.CommutersAvailable[s];
                }

                if (have < need) return false;
            }

            return true;
        }

        void FoundFirms(ref EconomyRandom rng)
        {
            int population = Services.Households.Population;
            int budget = Tuning.FoundingsBase + population / Math.Max(1, Tuning.ResidentsPerFounding);
            bool anyWorkers = m_Seekers.Count > 0 || OutsideJobs.Count > 0 || m_Regions.Any(r => r.CommutersAvailable.Any(c => c > 0)) && m_Links.Count > 0;

            foreach (IndustryDef i in Catalog.Industries)
            {
                if (budget <= 0) break;
                long signal = 0;
                foreach (int g in i.Offers())
                {
                    // Imports and purchases made outside are room for a local firm; so are shortages.
                    signal += m_ThisMonth[g].ImportValueCents;
                }

                if (!WorkersAvailableFor(i)) continue;
                long expected = Math.Max(1, ExpectedMonthlyRevenue(i));
                long chanceBp = Math.Min(8000, signal * EconomyMath.BasisPoints / (expected * 2));
                if (chanceBp < 1500 && anyWorkers && m_Links.Count > 0 && PaysAtWorldPrices(i)) chanceBp = Math.Max(chanceBp, 1000);
                if (signal * 2 < expected && chanceBp < 1000) continue;

                Incentive incentive = Budget.IncentiveFor(i.Id);
                if (incentive != null) chanceBp += EconomyMath.ApplyBp(chanceBp, incentive.TaxReliefBp + incentive.RentSubsidyBp);
                chanceBp += EconomyMath.ApplyBp(chanceBp, Budget.Programmes.FoundingBoostBp(i.LandUse)); // cheap land (issue #312)
                if (!rng.Chance(chanceBp)) continue;

                MapPoint near = PlaceFor(i, ref rng);
                int area = i.StartWorkers * i.FloorAreaPerWorkerM2;
                if (!Services.Sites.TryFindSite(i.LandUse, i.PollutionClass, area, ResourceNeeded(i), near, out FirmSite site))
                {
                    WantPremises(i, area);
                    continue;
                }

                Firm f = Found(i, site, incentive);
                budget--;
                m_Events.Add(new EconomyEvent(0, Translations.Mark("New firm: {0}"), null, f.Position, i.Name));
            }
        }

        MapPoint PlaceFor(IndustryDef i, ref EconomyRandom rng)
        {
            // Look near where people live (zoning decides the actual lot); with no
            // residents yet, near a link out, else the middle of the map.
            if (m_Households.Count > 0) return m_Households[rng.Range(m_Households.Count)].Home;
            if (m_Links.Count > 0) return m_Links[rng.Range(m_Links.Count)].View.Position;
            return new MapPoint(0, 0);
        }

        /// <summary>Opens a firm on a site. Founders bring capital for a few months of wages and stock.</summary>
        public Firm Found(IndustryDef industry, FirmSite site, Incentive incentive = null)
        {
            int n = Catalog.Goods.Count;
            var f = new Firm
            {
                Id = m_Firms.Count,
                Industry = industry,
                State = FirmState.Active,
                SiteId = site.Id,
                Position = site.Position,
                FloorAreaM2 = site.FloorAreaM2,
                FoundedMs = NowMs,
                Stock = new long[n],
                InTransit = new long[n],
                Price = new long[n],
                UnitCost = new long[n],
                SoldToday = new long[n],
                SoldYesterday = new long[n],
                TargetWorkers = industry.StartWorkers,
            };
            for (int g = 0; g < n; g++)
            {
                long world = Catalog.Goods[g].WorldPriceCents;
                f.UnitCost[g] = world;
                f.Price[g] = industry.Kind == IndustryKind.Retail ? world + EconomyMath.ApplyBp(world, industry.MarkupBp) : world;
            }

            long wages = 0;
            for (int s = 0; s < GoodDef.SkillCount; s++) wages += Labour[s].WageCents * industry.SkillMixMilli[s] / 1000;
            f.Cash = wages * industry.StartWorkers * 4 + ExpectedMonthlyRevenue(industry);
            if (incentive != null)
            {
                f.TaxReliefBp = incentive.TaxReliefBp;
                f.TaxReliefUntilMs = NowMs + incentive.Years * 365L * EconomyMath.MsPerDay;
            }

            Services.Sites.Occupy(site.Id, f.Id);
            Budget.Programmes.TakeUpLand(f.Id, site.LandUse, NowMs);
            m_Firms.Add(f);
            m_OfferingDirty = true;
            Founded++;
            return f;
        }
    }

    /// <summary>A service that wants to know when the economy closed a month (stand-ins use it to roll their figures).</summary>
    public interface IEconomyMonthListener
    {
        void OnEconomyMonthClosed(long calendarMs);
    }
}
