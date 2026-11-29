using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// A service that keeps state the economy depends on and has no save of
    /// its own (the stand-ins). The economy writes and reads it with its own
    /// state. Real systems save themselves in their own save section.
    /// </summary>
    public interface IEconomySaveable
    {
        void Write(BinaryWriter w);
        void Read(BinaryReader r);
    }

    /// <summary>
    /// Writing and reading the economy, for saved games. Every field is
    /// written explicitly, in a fixed order, so the same economy always gives
    /// the same bytes. Goods and industries are written by id, so a save
    /// still opens when a mod adds goods; ones that no longer exist are dropped.
    /// </summary>
    public sealed partial class EconomyWorld
    {
        /// <summary>
        /// 2: the monthly history (<see cref="History"/>) follows the stand-ins.
        /// 3: the budget shares per department follow the history.
        /// 4: each link's commuter capacity (<see cref="ExternalLinkView.CommutersPerDay"/>) follows the budget shares.
        /// 5: the premises firms wanted and did not find (<see cref="PremisesWantedM2"/>) follow the commuter capacities.
        /// 6: each region's neighbouring municipality, jobs, unemployment and anchor (issue #304) follow the premises wanted.
        /// 7: the public services' posts and staff (<see cref="PublicStaff"/>, issue #299) follow the regions.
        /// 8: the hotels' guests (<see cref="HotelStays"/>, <see cref="LastHotelNight"/>, issue #307) follow the public staff.
        /// 9: the residents working in the regions (<see cref="OutsideJobs"/>, issue #302) follow the hotels.
        /// 10: the incentive programmes (<see cref="MunicipalBudget.Programmes"/>: cheap land, training, renovation grants; issue #312) follow the outside jobs.
        /// 11: the hauliers' fleets and the shipments waiting for their vehicles (Hauliers.cs, issue #301) follow the programmes.
        /// 12: each good's trade in money (<see cref="GoodStats.ImportCents"/>, <see cref="GoodStats.ExportCents"/>; issue #748), the
        /// firms closed in the last year (<see cref="Closures"/>, issue #749) and the rates the last month closed at (the budget's
        /// forecast, issue #667) follow the hauliers.
        /// </summary>
        public const int SaveVersion = 12;

        public void Write(BinaryWriter w)
        {
            w.Write(SaveVersion);
            w.Write(Catalog.Goods.Count);
            foreach (GoodDef g in Catalog.Goods) w.Write(g.Id);

            w.Write(NowMs);
            w.Write(m_LastHour);
            w.Write(m_DayStarted);
            w.Write(m_NextShipmentId);
            w.Write(m_NextInCommuterId);
            // The connections' version is this process's (it mixes in object hashes), not the game's: a machine that
            // loaded the game has another for the same links (#373). Written as 0; the links themselves follow below.
            w.Write(0);
            w.Write(Founded);
            w.Write(Closed);
            foreach (SkillMarket m in Labour)
            {
                w.Write(m.WageCents);
                w.Write(m.Employed);
                w.Write(m.InCommuters);
                w.Write(m.Vacancies);
                w.Write(m.Seekers);
            }

            WriteStats(w, m_ThisMonth);
            WriteStats(w, m_LastMonth);

            w.Write(m_Regions.Count);
            foreach (ExternalRegion r in m_Regions)
            {
                w.Write(r.Name ?? string.Empty);
                w.Write((byte)r.Kind);
                w.Write(r.Population);
                WriteLongs(w, r.Price);
                WriteLongs(w, r.DemandMuPerDay);
                WriteLongs(w, r.SupplyMuPerDay);
                WriteLongs(w, r.BoughtToday);
                WriteLongs(w, r.SoldToday);
                for (int s = 0; s < GoodDef.SkillCount; s++)
                {
                    w.Write(r.CommutersAvailable[s]);
                    w.Write(r.WageCents[s]);
                }
            }

            w.Write(m_Links.Count);
            foreach (ExternalLink l in m_Links)
            {
                WriteLink(w, l.View);
                w.Write(l.UsedKgToday);
            }

            w.Write(m_Firms.Count);
            foreach (Firm f in m_Firms)
            {
                w.Write(f.Industry.Id);
                w.Write((byte)f.State);
                w.Write(f.SiteId);
                WritePoint(w, f.Position);
                w.Write(f.FloorAreaM2);
                w.Write(f.FoundedMs);
                w.Write(f.Cash);
                WriteLongs(w, f.Stock);
                WriteLongs(w, f.InTransit);
                WriteLongs(w, f.Price);
                WriteLongs(w, f.UnitCost);
                WriteLongs(w, f.SoldToday);
                WriteLongs(w, f.SoldYesterday);
                w.Write(f.TargetWorkers);
                w.Write(f.Employees.Count);
                foreach (Employee e in f.Employees)
                {
                    w.Write(e.PersonId);
                    w.Write(e.HouseholdId);
                    w.Write((byte)e.Skill);
                    w.Write(e.MonthlyWageCents);
                    w.Write(e.RegionId);
                }

                WriteAccounts(w, f.ThisMonth);
                WriteAccounts(w, f.LastMonth);
                w.Write(f.LossMonths);
                w.Write(f.IdleMonths);
                w.Write(f.TaxReliefBp);
                w.Write(f.TaxReliefUntilMs);
            }

            List<Shipment> moving = m_InTransit.Values.OrderBy(s => s.Id).ToList();
            w.Write(moving.Count);
            foreach (Shipment s in moving) WriteShipment(w, s);

            w.Write(m_Households.Count);
            foreach (HouseholdView h in m_Households)
            {
                w.Write(h.Id);
                WritePoint(w, h.Home);
                w.Write(h.Persons);
                w.Write(h.CashCents);
                w.Write(h.MonthlyIncomeCents);
                w.Write(h.HomeAssessedValueCents);
            }

            w.Write(m_Seekers.Count);
            foreach (JobSeeker j in m_Seekers)
            {
                w.Write(j.PersonId);
                w.Write(j.HouseholdId);
                w.Write((byte)j.Skill);
                WritePoint(w, j.Home);
            }

            Budget.Write(w);

            // The stand-ins' own state, in a fixed order, under their type name; nothing for a real system.
            for (int slot = 0; slot < ServiceSlots; slot++)
            {
                object service = GetService(slot);
                if (m_AwaitingReal[slot] && ReferenceEquals(service, m_LoadedStandIn[slot]))
                {
                    // Loaded from a game that ran this slot on its real system, which hooks up on the first
                    // tick: until then the stand-in is only holding the place, and the game is still the saved
                    // one, so it is written as the saved one was (#373: a machine that loaded a game saves and
                    // hashes as the one it joined, from its first moment).
                    w.Write(string.Empty);
                }
                else if (service is IEconomySaveable saveable && StandIn(service.GetType().Name) != null)
                {
                    w.Write(service.GetType().Name);
                    saveable.Write(w);
                }
                else
                {
                    w.Write(string.Empty);
                }
            }

            WriteHistory(w);
            Budget.WriteDepartments(w);

            w.Write(m_Links.Count);
            foreach (ExternalLink l in m_Links) w.Write(l.View.CommutersPerDay);
            WritePremisesWanted(w);

            w.Write(m_Regions.Count);
            foreach (ExternalRegion r in m_Regions)
            {
                w.Write(r.Territory);
                w.Write(r.Jobs);
                w.Write(r.UnemploymentPermille);
                w.Write(r.HasAnchor);
                WritePoint(w, r.Anchor);
            }

            PublicStaff.Write(w);
            WriteHotels(w);
            OutsideJobs.Write(w);
            Budget.Programmes.Write(w);
            WriteHauliers(w);
            WriteTradeValues(w);
            WriteClosures(w);
            Budget.WriteClosedRates(w);
        }

        const int ServiceSlots = 5;

        /// <summary>
        /// Per service slot: the save read into this economy ran it on a real system (it wrote no
        /// stand-in), and <see cref="m_LoadedStandIn"/> is the service that was in place when it was
        /// read. While that same service is still there (the real one hooks up on the first tick), the
        /// slot is written empty, as the saved game wrote it. Not saved itself.
        /// </summary>
        readonly bool[] m_AwaitingReal = new bool[ServiceSlots];
        readonly object[] m_LoadedStandIn = new object[ServiceSlots];

        object GetService(int slot) => slot switch
        {
            0 => Services.Households,
            1 => Services.Sites,
            2 => Services.Freight,
            3 => Services.Travel,
            _ => Services.Connections,
        };

        void SetService(int slot, object service)
        {
            switch (slot)
            {
                case 0: Services.Households = (IHouseholdDirectory)service; break;
                case 1: Services.Sites = (IFirmSites)service; break;
                case 2: Services.Freight = (IFreightCarrier)service; break;
                case 3: Services.Travel = (ITravelTimes)service; break;
                default: Services.Connections = (IExternalConnections)service; break;
            }
        }

        /// <summary>A fresh stand-in by type name, to read a saved one into.</summary>
        static IEconomySaveable StandIn(string typeName) => typeName switch
        {
            nameof(SyntheticHouseholds) => new SyntheticHouseholds(),
            nameof(VirtualSites) => new VirtualSites(),
            nameof(DirectFreight) => new DirectFreight(),
            nameof(FixedConnections) => new FixedConnections(),
            _ => null,
        };

        /// <summary>Replaces this economy's state with a saved one. The catalogue, rules and services must already be in place.</summary>
        public void Read(BinaryReader r)
        {
            int version = r.ReadInt32();
            if (version > SaveVersion) throw new InvalidDataException($"economy save version {version} is newer than this game");

            int savedGoods = global::OpenSkylines.Core.Saving.BoundedRead.Count(r, 1, 65536, "the goods");
            var goodMap = new int[savedGoods];
            for (int i = 0; i < savedGoods; i++) goodMap[i] = Catalog.Good(r.ReadString())?.Index ?? -1;

            NowMs = r.ReadInt64();
            m_LastHour = r.ReadInt64();
            m_DayStarted = r.ReadBoolean();
            m_NextShipmentId = r.ReadInt64();
            m_NextInCommuterId = r.ReadInt64();
            // Whatever version the save names was another process's: the first hour reads the links from the
            // connections again, keeping each saved link's use today by id (RefreshLinks), as the saved game had them.
            r.ReadInt32();
            m_ConnectionsVersion = int.MinValue;
            Founded = r.ReadInt32();
            Closed = r.ReadInt32();
            for (int s = 0; s < Labour.Length; s++)
            {
                Labour[s] = new SkillMarket
                {
                    WageCents = r.ReadInt64(),
                    Employed = r.ReadInt32(),
                    InCommuters = r.ReadInt32(),
                    Vacancies = r.ReadInt32(),
                    Seekers = r.ReadInt32(),
                };
            }

            m_ThisMonth = ReadStats(r, goodMap);
            m_LastMonth = ReadStats(r, goodMap);

            m_Regions.Clear();
            int regions = r.ReadInt32();
            for (int i = 0; i < regions; i++)
            {
                var region = new ExternalRegion
                {
                    Id = i,
                    Name = r.ReadString(),
                    Kind = (RegionKind)r.ReadByte(),
                    Population = r.ReadInt32(),
                };
                region.Price = ReadLongs(r, goodMap, Catalog.Goods.Select(g => g.WorldPriceCents).ToArray());
                region.DemandMuPerDay = ReadLongs(r, goodMap);
                region.SupplyMuPerDay = ReadLongs(r, goodMap);
                region.BoughtToday = ReadLongs(r, goodMap);
                region.SoldToday = ReadLongs(r, goodMap);
                for (int s = 0; s < GoodDef.SkillCount; s++)
                {
                    region.CommutersAvailable[s] = r.ReadInt32();
                    region.WageCents[s] = r.ReadInt64();
                }

                m_Regions.Add(region);
            }

            m_Links.Clear();
            int links = r.ReadInt32();
            for (int i = 0; i < links; i++) m_Links.Add(new ExternalLink { View = ReadLink(r), UsedKgToday = r.ReadInt64() });

            m_Firms.Clear();
            int firms = r.ReadInt32();
            var unknownIndustry = new HashSet<int>();
            for (int i = 0; i < firms; i++)
            {
                string industryId = r.ReadString();
                IndustryDef industry = Catalog.Industry(industryId);
                var f = new Firm
                {
                    Id = i,
                    // A firm whose industry a removed mod defined stays in the list, closed.
                    Industry = industry ?? Catalog.Industries[0],
                    State = (FirmState)r.ReadByte(),
                    SiteId = r.ReadInt32(),
                    Position = ReadPoint(r),
                    FloorAreaM2 = r.ReadInt32(),
                    FoundedMs = r.ReadInt64(),
                    Cash = r.ReadInt64(),
                };
                if (industry == null) unknownIndustry.Add(i);
                f.Stock = ReadLongs(r, goodMap);
                f.InTransit = ReadLongs(r, goodMap);
                f.Price = ReadLongs(r, goodMap, Catalog.Goods.Select(g => g.WorldPriceCents).ToArray());
                f.UnitCost = ReadLongs(r, goodMap, Catalog.Goods.Select(g => g.WorldPriceCents).ToArray());
                f.SoldToday = ReadLongs(r, goodMap);
                f.SoldYesterday = ReadLongs(r, goodMap);
                f.TargetWorkers = r.ReadInt32();
                int employees = r.ReadInt32();
                for (int e = 0; e < employees; e++)
                {
                    f.Employees.Add(new Employee
                    {
                        PersonId = r.ReadInt64(),
                        HouseholdId = r.ReadInt32(),
                        Skill = (SkillLevel)r.ReadByte(),
                        MonthlyWageCents = r.ReadInt64(),
                        RegionId = r.ReadInt32(),
                    });
                }

                f.ThisMonth = ReadAccounts(r);
                f.LastMonth = ReadAccounts(r);
                f.LossMonths = r.ReadInt32();
                f.IdleMonths = r.ReadInt32();
                f.TaxReliefBp = r.ReadInt32();
                f.TaxReliefUntilMs = r.ReadInt64();
                if (industry == null)
                {
                    f.State = FirmState.Closed;
                    f.Employees.Clear();
                }

                m_Firms.Add(f);
            }

            m_InTransit.Clear();
            int moving = r.ReadInt32();
            for (int i = 0; i < moving; i++)
            {
                Shipment s = ReadShipment(r);
                if (s.Good >= 0 && goodMap[s.Good] >= 0 && s.ToFirm >= 0 && !unknownIndustry.Contains(s.ToFirm))
                {
                    s.Good = goodMap[s.Good];
                    m_InTransit.Add(s.Id, s);
                }
            }

            m_Households.Clear();
            int households = r.ReadInt32();
            for (int i = 0; i < households; i++)
            {
                m_Households.Add(new HouseholdView
                {
                    Id = r.ReadInt32(),
                    Home = ReadPoint(r),
                    Persons = r.ReadInt32(),
                    CashCents = r.ReadInt64(),
                    MonthlyIncomeCents = r.ReadInt64(),
                    HomeAssessedValueCents = r.ReadInt64(),
                });
            }

            m_Seekers.Clear();
            int seekers = r.ReadInt32();
            for (int i = 0; i < seekers; i++)
            {
                m_Seekers.Add(new JobSeeker { PersonId = r.ReadInt64(), HouseholdId = r.ReadInt32(), Skill = (SkillLevel)r.ReadByte(), Home = ReadPoint(r) });
            }

            Budget.Read(r);

            for (int slot = 0; slot < ServiceSlots; slot++)
            {
                string standIn = r.ReadString();
                m_AwaitingReal[slot] = standIn.Length == 0;
                m_LoadedStandIn[slot] = standIn.Length == 0 ? GetService(slot) : null;
                if (standIn.Length == 0) continue;
                // A game saved with a stand-in (the demo, or before a system existed) gets it back.
                object current = GetService(slot);
                IEconomySaveable target = current != null && current.GetType().Name == standIn ? (IEconomySaveable)current : StandIn(standIn);
                if (target == null) throw new InvalidDataException($"unknown stand-in '{standIn}' in the economy save");
                target.Read(r);
                SetService(slot, target);
            }

            // Saves from before the history (version 1) start with none.
            if (version >= 2) ReadHistory(r);
            else m_MonthHistory.Clear();

            // Saves from before budget shares (version 2 and older): not shared out, nothing behind.
            if (version >= 3) Budget.ReadDepartments(r);
            else Budget.ResetDepartments();

            // Saves from before commuter capacities (version 3 and older): links let any number in.
            if (version >= 4)
            {
                int linkCount = r.ReadInt32();
                for (int i = 0; i < linkCount; i++)
                {
                    int commuters = r.ReadInt32();
                    if (i < m_Links.Count) m_Links[i].View.CommutersPerDay = commuters;
                }
            }

            // Saves from before premises demand (version 4 and older): nobody was looking.
            if (version >= 5) ReadPremisesWanted(r);
            else ClearPremisesWanted();

            // Saves from before neighbouring regions (version 5 and older): regions stand for no municipality,
            // and a neighbour's jobs are half its residents, as their limits were worked out.
            if (version >= 6)
            {
                int regionCount = r.ReadInt32();
                for (int i = 0; i < regionCount; i++)
                {
                    byte territory = r.ReadByte();
                    int jobs = r.ReadInt32();
                    int unemployment = r.ReadInt32();
                    bool hasAnchor = r.ReadBoolean();
                    MapPoint anchor = ReadPoint(r);
                    if (i >= m_Regions.Count) continue;
                    m_Regions[i].Territory = territory;
                    m_Regions[i].Jobs = jobs;
                    m_Regions[i].UnemploymentPermille = unemployment;
                    m_Regions[i].HasAnchor = hasAnchor;
                    m_Regions[i].Anchor = anchor;
                }
            }
            else
            {
                foreach (ExternalRegion region in m_Regions)
                {
                    if (region.Kind == RegionKind.Neighbour) region.Jobs = Math.Max(region.Population, 0) / 2;
                }
            }

            // Saves from before public staff (version 6 and older): no posts yet; the services post them again.
            if (version >= 7) PublicStaff.Read(r);
            else PublicStaff.Clear();

            // Saves from before hotels (version 7 and older): no guests booked; they start booking the next morning.
            if (version >= 8) ReadHotels(r);
            else ClearHotels();

            // Saves from before commuting out (version 8 and older): nobody works outside; those looking take jobs there the next morning.
            if (version >= 9) OutsideJobs.Read(r);
            else OutsideJobs.Clear();
            CountOutCommuters();

            // Saves from before the incentive programmes (version 9 and older): none run.
            if (version >= 10) Budget.Programmes.Read(r);
            else Budget.Programmes.Clear();

            // Saves from before hauliers (version 10 and older): no fleets; outside hauliers carried everything.
            if (version >= 11) ReadHauliers(r);
            else ClearHauliers();

            // Saves from before the trade figures, closures and forecast (version 11 and older): none noted yet.
            if (version >= 12)
            {
                ReadTradeValues(r, goodMap);
                ReadClosures(r);
                Budget.ReadClosedRates(r);
            }
            else
            {
                m_Closures.Clear();
                Budget.ClearClosedRates();
            }

            AssignLinkRegions();

            m_OfferingDirty = true;
            m_ConsumerGoods = null;
            m_Events.Clear();
        }

        // ---------- Helpers ----------

        internal static void WritePoint(BinaryWriter w, MapPoint p)
        {
            w.Write(p.X);
            w.Write(p.Z);
        }

        internal static MapPoint ReadPoint(BinaryReader r) => new MapPoint(r.ReadInt32(), r.ReadInt32());

        static void WriteLongs(BinaryWriter w, long[] values)
        {
            foreach (long v in values) w.Write(v);
        }

        /// <summary>Reads one value per saved good into the current catalogue's order; goods new since the save get <paramref name="fallback"/> (or 0).</summary>
        long[] ReadLongs(BinaryReader r, int[] goodMap, long[] fallback = null)
        {
            long[] values = fallback != null ? (long[])fallback.Clone() : new long[Catalog.Goods.Count];
            foreach (int to in goodMap)
            {
                long v = r.ReadInt64();
                if (to >= 0 && to < values.Length) values[to] = v;
            }

            return values;
        }

        void WriteStats(BinaryWriter w, GoodStats[] stats)
        {
            foreach (GoodStats s in stats)
            {
                w.Write(s.ProducedMu);
                w.Write(s.ConsumedMu);
                w.Write(s.ImportedMu);
                w.Write(s.ExportedMu);
                w.Write(s.SoldToHouseholdsMu);
                w.Write(s.UnmetMu);
                w.Write(s.ImportValueCents);
                w.Write(s.PriceSumCents);
                w.Write(s.PriceCount);
            }
        }

        GoodStats[] ReadStats(BinaryReader r, int[] goodMap)
        {
            var stats = new GoodStats[Catalog.Goods.Count];
            foreach (int to in goodMap)
            {
                var s = new GoodStats
                {
                    ProducedMu = r.ReadInt64(),
                    ConsumedMu = r.ReadInt64(),
                    ImportedMu = r.ReadInt64(),
                    ExportedMu = r.ReadInt64(),
                    SoldToHouseholdsMu = r.ReadInt64(),
                    UnmetMu = r.ReadInt64(),
                    ImportValueCents = r.ReadInt64(),
                    PriceSumCents = r.ReadInt64(),
                    PriceCount = r.ReadInt64(),
                };
                if (to >= 0) stats[to] = s;
            }

            return stats;
        }

        static void WriteAccounts(BinaryWriter w, FirmAccounts a)
        {
            w.Write(a.Sales);
            w.Write(a.Exports);
            w.Write(a.Inputs);
            w.Write(a.Freight);
            w.Write(a.Wages);
            w.Write(a.Rent);
            w.Write(a.Taxes);
        }

        static FirmAccounts ReadAccounts(BinaryReader r) => new FirmAccounts
        {
            Sales = r.ReadInt64(),
            Exports = r.ReadInt64(),
            Inputs = r.ReadInt64(),
            Freight = r.ReadInt64(),
            Wages = r.ReadInt64(),
            Rent = r.ReadInt64(),
            Taxes = r.ReadInt64(),
        };

        internal static void WriteLink(BinaryWriter w, ExternalLinkView v)
        {
            w.Write(v.Id);
            w.Write((byte)v.Mode);
            WritePoint(w, v.Position);
            w.Write(v.RegionId);
            w.Write(v.CapacityKgPerDay);
        }

        internal static ExternalLinkView ReadLink(BinaryReader r) => new ExternalLinkView
        {
            Id = r.ReadInt32(),
            Mode = (TransportMode)r.ReadByte(),
            Position = ReadPoint(r),
            RegionId = r.ReadInt32(),
            CapacityKgPerDay = r.ReadInt64(),
        };

        /// <summary>A shipment as saved; its good is the saved catalogue's index (callers remap it).</summary>
        internal static void WriteShipment(BinaryWriter w, in Shipment s)
        {
            w.Write(s.Id);
            w.Write(s.Good);
            w.Write(s.QuantityMu);
            w.Write(s.MassKg);
            WritePoint(w, s.From);
            WritePoint(w, s.To);
            w.Write(s.FromFirm);
            w.Write(s.ToFirm);
            w.Write(s.LinkId);
            w.Write((byte)s.Mode);
            w.Write(s.DispatchedMs);
        }

        internal static Shipment ReadShipment(BinaryReader r) => new Shipment
        {
            Id = r.ReadInt64(),
            Good = r.ReadInt32(),
            QuantityMu = r.ReadInt64(),
            MassKg = r.ReadInt64(),
            From = ReadPoint(r),
            To = ReadPoint(r),
            FromFirm = r.ReadInt32(),
            ToFirm = r.ReadInt32(),
            LinkId = r.ReadInt32(),
            Mode = (TransportMode)r.ReadByte(),
            DispatchedMs = r.ReadInt64(),
        };
    }

    public sealed partial class MunicipalBudget
    {
        internal void Write(BinaryWriter w)
        {
            w.Write(BalanceCents);
            w.Write(UnlimitedMoney);
            w.Write(m_TaxRates.Count);
            foreach (KeyValuePair<string, int> kv in m_TaxRates)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }

            w.Write(m_Fees.Count);
            foreach (KeyValuePair<string, long> kv in m_Fees)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }

            w.Write(m_Recurring.Count);
            foreach (RecurringCost c in m_Recurring.Values)
            {
                w.Write(c.Id);
                w.Write(c.Name ?? c.Id);
                w.Write(c.MonthlyCents);
            }

            w.Write(m_NextLoanId);
            w.Write(m_Loans.Count);
            foreach (Loan l in m_Loans)
            {
                w.Write(l.Id);
                w.Write(l.PrincipalCents);
                w.Write(l.OutstandingCents);
                w.Write(l.RateBp);
                w.Write(l.MonthsLeft);
                w.Write(l.MonthlyPaymentCents);
                w.Write(l.TakenMs);
            }

            w.Write(m_NextGrantId);
            w.Write(m_Grants.Count);
            foreach (Grant g in m_Grants)
            {
                w.Write(g.Id);
                w.Write(g.Rule.Id);
                w.Write(g.Rule.Name ?? g.Rule.Id);
                w.Write(g.Rule.AmountCents);
                w.Write(g.Rule.CoFundingBp);
                w.Write(g.Rule.DeadlineMonths);
                w.Write(g.Rule.Requires ?? string.Empty);
                w.Write(g.Rule.MinPopulation);
                w.Write((byte)g.Status);
                w.Write(g.AppliedMs);
                w.Write(g.DecisionMs);
                w.Write(g.DeadlineMs);
                w.Write(g.SpentCents);
            }

            w.Write(m_Incentives.Count);
            foreach (Incentive i in m_Incentives)
            {
                w.Write(i.IndustryId);
                w.Write(i.TaxReliefBp);
                w.Write(i.Years);
                w.Write(i.RentSubsidyBp);
            }

            w.Write(m_History.Count);
            foreach (BudgetMonth m in m_History) WriteMonth(w, m);
            WriteMonth(w, Current);
            w.Write(DebtLimitCents);
            w.Write(m_MinimumDebtLimit);
        }

        internal void Read(BinaryReader r)
        {
            BalanceCents = r.ReadInt64();
            UnlimitedMoney = r.ReadBoolean();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string id = r.ReadString();
                int rate = r.ReadInt32();
                // Rates of taxes the rules no longer have are dropped.
                if (m_TaxRates.ContainsKey(id)) m_TaxRates[id] = rate;
            }

            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string id = r.ReadString();
                long cents = r.ReadInt64();
                if (m_Fees.ContainsKey(id)) m_Fees[id] = cents;
            }

            m_Recurring.Clear();
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var c = new RecurringCost { Id = r.ReadString(), Name = r.ReadString(), MonthlyCents = r.ReadInt64() };
                m_Recurring[c.Id] = c;
            }

            m_NextLoanId = r.ReadInt32();
            m_Loans.Clear();
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                m_Loans.Add(new Loan
                {
                    Id = r.ReadInt32(),
                    PrincipalCents = r.ReadInt64(),
                    OutstandingCents = r.ReadInt64(),
                    RateBp = r.ReadInt32(),
                    MonthsLeft = r.ReadInt32(),
                    MonthlyPaymentCents = r.ReadInt64(),
                    TakenMs = r.ReadInt64(),
                });
            }

            m_NextGrantId = r.ReadInt32();
            m_Grants.Clear();
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var g = new Grant { Id = r.ReadInt32() };
                // The grant's terms as they were when it was granted, whatever the rules say now.
                g.Rule = new GrantRule
                {
                    Id = r.ReadString(),
                    Name = r.ReadString(),
                    AmountCents = r.ReadInt64(),
                    CoFundingBp = r.ReadInt32(),
                    DeadlineMonths = r.ReadInt32(),
                    Requires = r.ReadString(),
                    MinPopulation = r.ReadInt32(),
                };
                g.Status = (GrantStatus)r.ReadByte();
                g.AppliedMs = r.ReadInt64();
                g.DecisionMs = r.ReadInt64();
                g.DeadlineMs = r.ReadInt64();
                g.SpentCents = r.ReadInt64();
                m_Grants.Add(g);
            }

            m_Incentives.Clear();
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                m_Incentives.Add(new Incentive { IndustryId = r.ReadString(), TaxReliefBp = r.ReadInt32(), Years = r.ReadInt32(), RentSubsidyBp = r.ReadInt32() });
            }

            m_History.Clear();
            n = r.ReadInt32();
            for (int i = 0; i < n; i++) m_History.Add(ReadMonth(r));
            Current = ReadMonth(r);
            DebtLimitCents = r.ReadInt64();
            m_MinimumDebtLimit = r.ReadInt64();
        }

        static void WriteMonth(BinaryWriter w, BudgetMonth m)
        {
            w.Write(m.Year);
            w.Write(m.Month);
            WriteLines(w, m.Income);
            WriteLines(w, m.Expenses);
            w.Write(m.CurrentRevenue);
            w.Write(m.ClosingBalance);
            w.Write(m.Uncollected);
        }

        static BudgetMonth ReadMonth(BinaryReader r)
        {
            var m = new BudgetMonth { Year = r.ReadInt32(), Month = r.ReadInt32() };
            ReadLines(r, m.Income);
            ReadLines(r, m.Expenses);
            m.CurrentRevenue = r.ReadInt64();
            m.ClosingBalance = r.ReadInt64();
            m.Uncollected = r.ReadInt64();
            return m;
        }

        static void WriteLines(BinaryWriter w, SortedDictionary<string, long> lines)
        {
            w.Write(lines.Count);
            foreach (KeyValuePair<string, long> kv in lines)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }
        }

        static void ReadLines(BinaryReader r, SortedDictionary<string, long> lines)
        {
            lines.Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) lines[r.ReadString()] = r.ReadInt64();
        }
    }
}
