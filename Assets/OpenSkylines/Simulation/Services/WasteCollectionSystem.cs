using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// Waste generated and collected (issue #283, docs/design/SERVICES.md
    /// "Garbage"). At the start of each calendar day every finished building
    /// makes waste for its residents and its firm's workers
    /// (<see cref="WasteLedger.Day"/>); buildings with enough, or with waste
    /// for a few days, call a refuse truck of the <see cref="WasteRules.Category"/>
    /// category (<see cref="ServiceDispatcher.Call"/>). Trucks go on rounds
    /// (<see cref="ServiceVehicles.Stops"/>), take what is there
    /// (<see cref="WasteCollectionHandler"/>) and bring it to their depot,
    /// whence it goes to the waste sinks: by default out of the map at a cost
    /// (<see cref="ExportWasteSink"/>), booked on the budget. Runs after the
    /// dispatcher, so the buildings it knows are this tick's in a loaded game
    /// as in the running one. Saved by <see cref="WasteSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(ServiceDispatchSystem))]
    public sealed partial class WasteCollectionSystem : SystemBase
    {
        ServiceDispatcher m_Handled;

        /// <summary>The world's waste: piles at buildings, totals, sinks (#284 adds its facilities to <see cref="WasteLedger.Sinks"/>).</summary>
        public WasteLedger Ledger { get; } = new WasteLedger();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            // Handlers are code, not state: there before a loaded game's first tick.
            HandleCalls(World.GetOrCreateSystemManaged<ServiceDispatchSystem>().Dispatcher);
        }

        void HandleCalls(ServiceDispatcher dispatcher)
        {
            if (dispatcher == null || dispatcher == m_Handled) return;
            dispatcher.Handle(WasteRules.CallKind, new WasteCollectionHandler(Ledger, Pay));
            m_Handled = dispatcher;
        }

        static void Pay(string line, long cents) => EconomySession.Current?.Budget.Pay(line, cents);

        protected override void OnUpdate()
        {
            ServiceDispatcher dispatcher = ServiceDispatchSystem.Of(World);
            HandleCalls(dispatcher);
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay) return;
            CompleteDependency();
            RunDay(EntityManager, Ledger, dispatcher, clock.Tick);
        }

        /// <summary>One day of waste: generation, then calls. Public so tests can run it.</summary>
        public static void RunDay(EntityManager em, WasteLedger ledger, ServiceDispatcher dispatcher, ulong tick)
        {
            List<long> cancel = ledger.Day(Sources(em));
            if (dispatcher == null) return;
            foreach (long job in cancel) dispatcher.Cancel(job, tick);
            if (!dispatcher.HasFleet(WasteRules.Category)) return;
            foreach (WasteSite site in ledger.Due())
            {
                long job = dispatcher.Call(new ServiceCall
                {
                    Category = WasteRules.Category,
                    Kind = WasteRules.CallKind,
                    X = site.X,
                    Z = site.Z,
                    Target = (long)site.Plot,
                    Amount = (int)System.Math.Min(int.MaxValue, (site.Grams + 999) / 1000),
                    ExpiresAfterTicks = WasteRules.CallExpiresTicks,
                }, tick);
                ledger.SetJob(site.Plot, job);
            }
        }

        /// <summary>
        /// Every finished building with people: its residents (households whose
        /// home it is) and the workers of the firm in it. Stand-in flats and
        /// homeless households make no waste at a building.
        /// </summary>
        public static List<WasteSource> Sources(EntityManager em)
        {
            var residents = new Dictionary<Entity, int>();
            using (NativeArray<Entity> households = HouseholdOps.SortedHouseholds(em, Allocator.Temp))
            {
                foreach (Entity e in households)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.IsHomeless || h.HomeBuilding == Entity.Null) continue;
                    residents.TryGetValue(h.HomeBuilding, out int n);
                    residents[h.HomeBuilding] = n + em.GetBuffer<Person>(e).Length;
                }
            }

            var workers = new Dictionary<int, int>();
            EconomyWorld economy = EconomySession.Current;
            if (economy != null)
            {
                foreach (Firm f in economy.ActiveFirms) workers[f.Id] = f.Workers;
            }

            var sources = new List<WasteSource>();
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using (EntityQuery q = em.CreateEntityQuery(finished))
            using (NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp))
            using (NativeArray<Building> buildings = q.ToComponentDataArray<Building>(Allocator.Temp))
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    residents.TryGetValue(entities[i], out int people);
                    int staff = 0;
                    if (em.HasComponent<FirmSiteSlot>(entities[i]))
                    {
                        int firm = em.GetComponentData<FirmSiteSlot>(entities[i]).FirmId;
                        if (firm >= 0) workers.TryGetValue(firm, out staff);
                    }

                    if (people <= 0 && staff <= 0) continue;
                    var centre = buildings[i].Footprint.Centre;
                    sources.Add(new WasteSource { Plot = buildings[i].PlotKey, X = centre.x, Z = centre.y, Residents = people, Workers = staff });
                }
            }

            // The ledger keys by plot; a fixed order keeps the sums the same in any run.
            sources.Sort((a, b) => a.Plot.CompareTo(b.Plot));
            return sources;
        }

        /// <summary>The waste of a world, or null when it has no such system.</summary>
        public static WasteLedger Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<WasteCollectionSystem>()?.Ledger;
    }

    /// <summary>
    /// Waste in saved games: the piles at buildings with their open calls,
    /// and the totals (<see cref="WasteLedger.Write"/>). Read after the
    /// service vehicles (545), whose calls the piles refer to. A save without
    /// it had no waste anywhere.
    /// </summary>
    [SaveSection]
    public sealed class WasteSaveSection : SaveSection
    {
        public override string Id => "services.waste";
        public override int Version => WasteLedger.SaveVersion;

        public override int Order => 547;

        public override void Write(SaveWriter w)
        {
            WasteLedger ledger = WasteCollectionSystem.Of(w.EntityManager.World);
            w.Out.Write(ledger != null);
            ledger?.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            WasteLedger ledger = WasteCollectionSystem.Of(r.EntityManager.World);
            if (!r.In.ReadBoolean())
            {
                ledger?.Clear();
                return;
            }

            (ledger ?? new WasteLedger()).Read(r.In, r.Version);
        }

        public override void ReadMissing(SaveReader r) => WasteCollectionSystem.Of(r.EntityManager.World)?.Clear();
    }
}
