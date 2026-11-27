using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The city's multimodal hubs (issue #195, docs/TRANSIT.md "Hubs"): holds
    /// <see cref="TransitHubs"/> (made and changed by the hub commands), and
    /// when the transport facilities change drops the stations, stops and car
    /// parks that were demolished. <see cref="TransitDemandSystem"/> marks the
    /// hubs' stops in the public transport graph before each route search.
    /// Saved by <see cref="TransitHubSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class TransitHubSystem : SystemBase
    {
        uint m_FacilitiesVersion = uint.MaxValue;

        public TransitHubs Hubs { get; } = new TransitHubs();

        protected override void OnUpdate()
        {
            uint version = TransportEditor.Version(EntityManager);
            if (version == m_FacilitiesVersion || Hubs.Count == 0)
            {
                m_FacilitiesVersion = version;
                return;
            }

            m_FacilitiesVersion = version;
            PruneFacilities(EntityManager, Hubs);
        }

        /// <summary>The facilities are checked again at the next update (a loaded game).</summary>
        internal void Resync() => m_FacilitiesVersion = uint.MaxValue;

        public static TransitHubSystem Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<TransitHubSystem>();

        /// <summary>What a placed facility does for a hub; <see cref="HubPart.Other"/> for depots, which are no part of one.</summary>
        public static HubPart PartOf(EntityManager em, Entity e, TransportFacilityType type)
        {
            if (type == null) return HubPart.Other;
            switch (type.Kind)
            {
                case TransportFacilityKind.BusStop: return TransportEditor.BesideTramTrack(em, e) ? HubPart.Tram : HubPart.Bus;
                case TransportFacilityKind.RailStation: return HubPart.Rail;
                case TransportFacilityKind.CoachTerminal: return HubPart.Coach;
                case TransportFacilityKind.SurfaceParking:
                case TransportFacilityKind.ParkingGarage:
                case TransportFacilityKind.UndergroundParking: return HubPart.CarPark;
                default: return HubPart.Other;
            }
        }

        /// <summary>A placed facility as a hub member, or null for one that cannot be (a depot).</summary>
        public static HubMember? MemberOf(EntityManager em, Entity e)
        {
            if (e == Entity.Null || !em.Exists(e) || !em.HasComponent<TransportFacility>(e)) return null;
            TransportFacility f = em.GetComponentData<TransportFacility>(e);
            HubPart part = PartOf(em, e, TransportCatalog.Type(f.Type.ToString()));
            long key = (long)PersistentIds.Of(em, e);
            if (part == HubPart.Other || key == 0) return null;
            return new HubMember(HubMemberKind.Stop, key, part, f.Position.x, f.Position.z);
        }

        /// <summary>
        /// Everything that can be grouped into a hub: the stops, stations,
        /// coach terminals and car parks placed, the people movers' stations,
        /// the taxi ranks and the bike share stations, in a stable order.
        /// </summary>
        public static List<HubMember> Candidates(EntityManager em)
        {
            var all = new List<HubMember>();
            foreach ((Entity e, TransportFacility _) in TransportEditor.Facilities(em))
            {
                HubMember? m = MemberOf(em, e);
                if (m.HasValue) all.Add(m.Value);
            }

            World world = em.World;
            if (world != null && world.IsCreated)
            {
                var mover = new List<HubMember>();
                foreach (ComponentSystemBase system in world.Systems)
                {
                    if (system is IPeopleMover p && p.Graph != null)
                    {
                        foreach (TransitGraph.Stop s in p.Graph.Stops) mover.Add(new HubMember(HubMemberKind.Stop, s.Key, HubPart.Mover, s.X, s.Z));
                    }
                }

                mover.Sort(HubMember.Compare);
                all.AddRange(mover);

                TaxiFleet taxis = TaxiSystem.Of(world)?.Fleet;
                if (taxis != null)
                {
                    foreach (TaxiRank r in taxis.Ranks) all.Add(new HubMember(HubMemberKind.TaxiRank, r.Id, HubPart.Taxi, r.X, r.Z));
                }

                BikeShareFleet bikes = BikeShareSystem.Of(world)?.Fleet;
                if (bikes != null)
                {
                    foreach (BikeShareStation s in bikes.Stations) all.Add(new HubMember(HubMemberKind.BikeShare, s.Id, HubPart.BikeShare, s.X, s.Z));
                }
            }

            return all;
        }

        /// <summary>
        /// Drops the hubs' stops, stations and car parks whose facility is gone.
        /// People mover stations, taxi ranks and bike docks are kept (their
        /// owners rebuild them lazily, so they may be missing for a moment).
        /// </summary>
        static void PruneFacilities(EntityManager em, TransitHubs hubs)
        {
            var placed = new HashSet<long>();
            foreach ((Entity e, TransportFacility _) in TransportEditor.Facilities(em))
            {
                placed.Add((long)PersistentIds.Of(em, e));
            }

            hubs.Prune(m => m.Kind != HubMemberKind.Stop || m.Part == HubPart.Mover || m.Part == HubPart.Other || placed.Contains(m.Key));
        }
    }

    /// <summary>
    /// Multimodal hubs in saved games (issue #195, <see cref="TransitHubs.Write"/>):
    /// the next hub id, then every hub with its name and members. A save
    /// without it had no hubs.
    /// </summary>
    [SaveSection]
    public sealed class TransitHubSaveSection : SaveSection
    {
        public override string Id => "transport.hubs";
        public override int Version => TransitHubs.SaveVersion;
        public override int Order => 537;

        public override void Write(SaveWriter w)
        {
            TransitHubSystem system = TransitHubSystem.Of(w.EntityManager.World);
            (system?.Hubs ?? new TransitHubs()).Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            TransitHubSystem system = TransitHubSystem.Of(r.EntityManager.World);
            TransitHubs hubs = system?.Hubs ?? new TransitHubs();
            hubs.Read(r.In, r.Version);
            system?.Resync();
        }

        public override void ReadMissing(SaveReader r)
        {
            TransitHubSystem system = TransitHubSystem.Of(r.EntityManager.World);
            if (system == null) return;
            system.Hubs.Clear();
            system.Resync();
        }
    }
}
