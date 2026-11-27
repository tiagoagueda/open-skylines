using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.Assets;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The city's shared bikes and e-scooters (issue #175, docs/TRANSIT.md "Bike
    /// and scooter sharing"), once per movement-clock tick after the transport:
    /// every placed <c>core.europe-transit/bike-share-dock</c> is a station of
    /// <see cref="DocksPerAsset"/> docks (with the operator's scooter zone around
    /// it), the fleet (<see cref="BikeShareFleet"/>) ends rides and rebalances,
    /// and a municipal operator's fares and costs go to the budget
    /// (<see cref="BusService.FareIncomeLine"/>, <see cref="BusService.OperatingCostLine"/>).
    /// Mode choice (<see cref="TransitDemandSystem"/>) asks the fleet for a quote
    /// and takes vehicles for the trips that choose one.
    /// Saved by <see cref="BikeShareSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class BikeShareSystem : SystemBase
    {
        /// <summary>The placed asset that is a dock station.</summary>
        public const string DockAssetId = "core.europe-transit/bike-share-dock";

        /// <summary>Docks of one placed dock asset (the model has a row of ten).</summary>
        public const int DocksPerAsset = 10;

        static readonly uint DockKey = AssetCatalog.KeyOf(DockAssetId);

        uint m_SyncedVersion;
        bool m_Synced;

        public BikeShareFleet Fleet { get; } = new BikeShareFleet();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            ulong tick = SystemAPI.GetSingleton<SimClock>().Tick;
            Fleet.Rules = TransitRules.Current.BikeShare;
            SyncStations();
            Fleet.Update(tick);
            Fleet.TakeMoney(out long income, out long cost);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null)
            {
                budget.Receive(BusService.FareIncomeLine, income);
                budget.Pay(BusService.OperatingCostLine, cost);
            }
        }

        /// <summary>The stations again whenever a placed asset came or went (and after a load).</summary>
        void SyncStations()
        {
            uint version = PlacedAssets.Version(EntityManager);
            if (m_Synced && version == m_SyncedVersion) return;
            m_Synced = true;
            m_SyncedVersion = version;
            var sites = new List<BikeShareSite>();
            foreach (PlacedAsset a in PlacedAssets.All(EntityManager))
            {
                if (a.AssetKey == DockKey)
                {
                    sites.Add(new BikeShareSite { Id = a.Id, X = a.Position.x, Z = a.Position.y, Docks = DocksPerAsset });
                }
            }

            Fleet.SetStations(sites);
        }

        /// <summary>The stations are read again at the next update (a loaded game).</summary>
        internal void Resync() => m_Synced = false;

        public static BikeShareSystem Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<BikeShareSystem>();
    }

    /// <summary>
    /// Shared bikes and scooters in saved games (<see cref="BikeShareFleet.Write"/>: the
    /// stations with their vehicles, the rides under way, the totals). A save
    /// without it had no scheme: stations placed in it are stocked afresh.
    /// </summary>
    [SaveSection]
    public sealed class BikeShareSaveSection : SaveSection
    {
        public override string Id => "transport.bike-share";
        public override int Version => BikeShareFleet.SaveVersion;
        public override int Order => 536;

        public override void Write(SaveWriter w)
        {
            BikeShareSystem system = BikeShareSystem.Of(w.EntityManager.World);
            w.Out.Write(system != null);
            system?.Fleet.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            BikeShareSystem system = BikeShareSystem.Of(r.EntityManager.World);
            if (!r.In.ReadBoolean())
            {
                Reset(system);
                return;
            }

            BikeShareFleet fleet = system?.Fleet ?? new BikeShareFleet();
            fleet.Read(r.In, r.Version);
            system?.Resync();
        }

        public override void ReadMissing(SaveReader r) => Reset(BikeShareSystem.Of(r.EntityManager.World));

        static void Reset(BikeShareSystem system)
        {
            if (system == null) return;
            system.Fleet.Clear();
            system.Resync();
        }
    }
}
