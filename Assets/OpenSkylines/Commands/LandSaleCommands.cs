using System;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sells a building the municipality owns outside its social housing
    /// stock (one it expropriated, issue #324) with its plot, to a private
    /// landlord, at its value (<see cref="LandSale.PriceCents"/>, issue
    /// #579). The sale is a decision of kind <c>sell_land</c>: within the
    /// ruleset's tier the mayor's alone (the default rules: up to 500 000),
    /// above it its assembly's; the approved copy sells it once enacted. The
    /// price goes to the budget's <c>sale:property</c> line; the tenants stay,
    /// paying their rents to their new landlord. Planning's permission.
    /// </summary>
    public sealed class SellPropertyCommand : ISimCommand, IProposalPayload, IIssuedCommand, IGovernedCommand
    {
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly float2 Point;

        /// <summary>Politics approved it (the copy a proposal carries).</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>The building's persistent id the approval was for; 0 for whatever stands at <see cref="Point"/>.</summary>
        public readonly ulong BuildingId;

        /// <summary>Why it was refused or what became of it (English, marked), or null once sold.</summary>
        public string Reason { get; private set; }

        public bool Proposed { get; private set; }
        public bool Sold { get; private set; }
        public long PriceCents { get; private set; }

        public SellPropertyCommand(float2 point, bool approved = false, ulong buildingId = 0)
        {
            Point = point;
            Approved = approved;
            BuildingId = buildingId;
        }

        public string Permission => Permissions.PlanningLandUsePlan;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Carry(entityManager);
            ExpropriationOps.Tell(entityManager, Reason);
        }

        void Carry(EntityManager em)
        {
            Entity building = SocialHousingOps.BuildingAt(em, Point);
            if (building == Entity.Null || !em.HasComponent<PersistentId>(building))
            {
                Reason = Approved ? Translations.Mark("The building is no longer there.") : Translations.Mark("There is no building there.");
                return;
            }

            ulong id = em.GetComponentData<PersistentId>(building).Value;
            if (Approved && BuildingId != 0 && id != BuildingId)
            {
                Reason = Translations.Mark("The building is no longer there.");
                return;
            }

            BuildingOwner owner = em.HasComponent<BuildingOwner>(building) ? em.GetComponentData<BuildingOwner>(building) : default;
            if (!Expropriation.IsMunicipalProperty(owner.Kind, owner.OwnerId))
            {
                Reason = Translations.Mark("Only a building the municipality owns, outside its social housing, can be sold.");
                return;
            }

            if (em.HasComponent<UnderDemolition>(building))
            {
                Reason = Translations.Mark("The building is being demolished.");
                return;
            }

            Building b = em.GetComponentData<Building>(building);
            long price = LandSale.PriceCents(b.FloorArea, b.Plot.Area);
            if (!Approved)
            {
                if (ExpropriationOps.Pending<SellPropertyCommand>(id, c => c.BuildingId))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Already proposed: the building is sold once it is approved.");
                    return;
                }

                var at = new MapPoint((int)math.round(b.Footprint.Centre.x), (int)math.round(b.Footprint.Centre.y));
                if (!PoliticsSession.Gate(LandSale.Request(CommandSponsor.Of(this), b.Homes, price, at, new SellPropertyCommand(Point, approved: true, buildingId: id)), out _))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Proposed: the building is sold once it is approved.");
                    return;
                }
            }

            int today;
            using (EntityQuery clocks = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                today = clocks.TryGetSingleton(out SimClock clock) ? (int)clock.DayNumber : 0;
            }

            int landlords = Math.Max(1, OwnershipRules.Current.Landlords);
            em.SetComponentData(building, new BuildingOwner
            {
                Kind = OwnerKind.Landlord,
                OwnerId = 1 + (int)(id % (ulong)landlords),
                SinceDay = today,
                PriceCents = price,
            });
            EconomySession.Current?.Budget.Receive(LandSale.Line, price);
            PriceCents = price;
            Sold = true;
        }

        // Kept in saved games while its proposal is open.
        public string PayloadId => "buildings.sell";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Point.x);
            o.Write(Point.y);
            o.Write(BuildingId);
        }

        [ProposalPayloadReader("buildings.sell")]
        static SellPropertyCommand ReadPayload(BinaryReader i)
        {
            var point = new float2(i.ReadSingle(), i.ReadSingle());
            return new SellPropertyCommand(point, approved: true, buildingId: i.ReadUInt64());
        }
    }
}
