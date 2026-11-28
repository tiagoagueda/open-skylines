using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Expropriates the finished private building under a point (issue #324;
    /// <see cref="Expropriation"/>): in a game it goes to politics as an
    /// <c>expropriation</c> (the ruleset says who decides; courts can hear a
    /// challenge), and its approved copy carries it out once enacted. The
    /// municipality pays the compensation (<see cref="Expropriation.CompensationCents"/>,
    /// budget line <see cref="Expropriation.Line"/>) and becomes the owner
    /// (<see cref="Expropriation.MunicipalPropertyId"/>): households owning
    /// their flats are bought out (they get what they paid less their
    /// mortgage) and rent from then on, tenants and firms stay and pay their
    /// rents to the budget. With <see cref="Demolish"/> the building is then
    /// pulled down (a protected one through its own approval,
    /// <see cref="DemolishBuildingCommand"/>). Refused, with <see cref="Reason"/>,
    /// where there is no finished building, it is already public (the
    /// municipality's or the state's), or the city cannot afford it. God mode
    /// skips the vote; the scenario editor changes the owner for free.
    /// Addressed by position so replays do not depend on entity ids; the
    /// approved copy names the building's persistent id, so a building put up
    /// there meanwhile is not taken instead.
    /// </summary>
    public sealed class ExpropriateBuildingCommand : ISimCommand, IProposalPayload, IMultiGovernedCommand, IIssuedCommand
    {
        /// <summary>Who issued it (set by ApplyCommandsSystem): its proposal, when it goes to politics, is their party's (issue #546).</summary>
        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        public readonly float2 Point;
        public readonly bool Demolish;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Politics approved it (the copy carried out once enacted): no vote again.</summary>
        [Net.RulesOnly] public readonly bool Approved;

        /// <summary>The building's persistent id the approval was for; 0 for whatever stands at <see cref="Point"/>.</summary>
        public readonly ulong BuildingId;

        /// <summary>Why it was refused or what became of it (English, marked), or null once done.</summary>
        public string Reason { get; private set; }

        /// <summary>Politics took it as a proposal: nothing happens until it is approved.</summary>
        public bool Proposed { get; private set; }

        /// <summary>The building is the municipality's now.</summary>
        public bool Expropriated { get; private set; }

        /// <summary>The compensation paid, cents.</summary>
        public long CostCents { get; private set; }

        /// <summary>With <see cref="Demolish"/>, the demolition ordered after the expropriation (it may itself go to politics), or null.</summary>
        public DemolishBuildingCommand Demolition { get; private set; }

        public ExpropriateBuildingCommand(float2 point, bool demolish = false) : this(point, demolish, GameSession.IsScenarioEditor)
        {
        }

        public ExpropriateBuildingCommand(float2 point, bool demolish, bool editor, bool approved = false, ulong buildingId = 0)
        {
            Point = point;
            Demolish = demolish;
            Editor = editor;
            Approved = approved;
            BuildingId = buildingId;
        }

        /// <summary>Planning's permission (<see cref="CommandPermissions"/>); pulling the building down besides needs the demolition's too.</summary>
        public System.Collections.Generic.IEnumerable<string> PermissionsIn(EntityManager em)
        {
            yield return Permissions.PlanningLandUsePlan;
            if (Demolish) yield return Permissions.BuildingsDemolish;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Carry(entityManager, tick);
            ExpropriationOps.Tell(entityManager, Reason);
        }

        void Carry(EntityManager entityManager, ulong tick)
        {
            Entity building = SocialHousingOps.BuildingAt(entityManager, Point);
            if (building == Entity.Null || !entityManager.HasComponent<PersistentId>(building))
            {
                Reason = Approved ? Translations.Mark("The building is no longer there.") : Translations.Mark("There is no building there.");
                return;
            }

            ulong id = entityManager.GetComponentData<PersistentId>(building).Value;
            if (Approved && BuildingId != 0 && id != BuildingId)
            {
                Reason = Translations.Mark("The building is no longer there.");
                return;
            }

            if (entityManager.HasComponent<UnderConstruction>(building))
            {
                Reason = Translations.Mark("The building is not finished yet.");
                return;
            }

            if (entityManager.HasComponent<UnderDemolition>(building))
            {
                Reason = Translations.Mark("The building is being demolished.");
                return;
            }

            if ((Reason = Expropriation.Refusal(ExpropriationOps.OwnerOf(entityManager, building))) != null)
            {
                return;
            }

            Building b = entityManager.GetComponentData<Building>(building);
            long compensation = Editor ? 0 : Expropriation.CompensationCents(b.FloorArea, b.Plot.Area);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null && compensation > 0 && !budget.CanAfford(compensation))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            if (!Editor && !Approved && !GameSetup.Current.Has(Cheats.GodModeGovernment))
            {
                if (ExpropriationOps.Pending<ExpropriateBuildingCommand>(id, c => c.BuildingId))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Already proposed: the building is expropriated once it is approved.");
                    return;
                }

                var at = new MapPoint((int)math.round(b.Footprint.Centre.x), (int)math.round(b.Footprint.Centre.y));
                ProposalRequest request = Expropriation.Request(CommandSponsor.Of(this), b.Homes, ExpropriationOps.HouseholdsIn(entityManager, building),
                    b.Jobs, compensation, at, Demolish, AsApproved(id));
                if (!PoliticsSession.Gate(request, out _))
                {
                    Proposed = true;
                    Reason = Translations.Mark("Proposed: the building is expropriated once it is approved.");
                    return;
                }
            }

            ExpropriationOps.Take(entityManager, building, compensation);
            if (budget != null && !Editor) budget.Pay(Expropriation.Line, compensation);
            Expropriated = true;
            CostCents = compensation;

            if (Demolish)
            {
                Demolition = new DemolishBuildingCommand(Point, Editor);
                Demolition.Apply(entityManager, tick);
            }
        }

        /// <summary>The copy politics carries out once it approves the expropriation of the building <paramref name="buildingId"/>.</summary>
        public ExpropriateBuildingCommand AsApproved(ulong buildingId) => new ExpropriateBuildingCommand(Point, Demolish, Editor, approved: true, buildingId: buildingId);

        // Kept in saved games while its proposal is open.
        public string PayloadId => "buildings.expropriate";

        public void WritePayload(BinaryWriter o)
        {
            o.Write(Point.x);
            o.Write(Point.y);
            o.Write(Demolish);
            o.Write(Editor);
            o.Write(BuildingId);
        }

        [ProposalPayloadReader("buildings.expropriate")]
        static ExpropriateBuildingCommand ReadPayload(BinaryReader i)
        {
            var point = new float2(i.ReadSingle(), i.ReadSingle());
            bool demolish = i.ReadBoolean();
            bool editor = i.ReadBoolean();
            return new ExpropriateBuildingCommand(point, demolish, editor, approved: true, buildingId: i.ReadUInt64());
        }
    }

    /// <summary>Expropriation and heritage demolition on the world (issue #324): who owns a building, who lives there, taking it, and whether it is protected.</summary>
    public static class ExpropriationOps
    {
        /// <summary>
        /// Who owns a finished building: its owner record, or, before it has
        /// one, the municipality (or the state) when its homes are social
        /// housing and otherwise <see cref="OwnerKind.None"/> (a private owner
        /// is about to be chosen).
        /// </summary>
        public static OwnerKind OwnerOf(EntityManager em, Entity building)
        {
            if (em.HasComponent<BuildingOwner>(building))
            {
                OwnerKind kind = em.GetComponentData<BuildingOwner>(building).Kind;
                if (kind != OwnerKind.None) return kind;
            }

            int homeId = em.HasComponent<PersistentId>(building) ? HomeIds.ForBuilding(em.GetComponentData<PersistentId>(building).Value) : -1;
            if (homeId >= 0 && SocialHousingOps.Contains(em, homeId))
            {
                return SocialHousingRules.Current.Owner == SocialHousingOwner.State ? OwnerKind.State : OwnerKind.Municipality;
            }

            return OwnerKind.None;
        }

        /// <summary>Households living in a building.</summary>
        public static int HouseholdsIn(EntityManager em, Entity building)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>());
            using NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp);
            int n = 0;
            foreach (Household h in households)
            {
                if (h.HomeBuilding == building) n++;
            }

            return n;
        }

        /// <summary>
        /// The municipality takes the building for <paramref name="priceCents"/>:
        /// it becomes its property from today (a fresh account), households
        /// that own their homes there are bought out (each gets what it paid
        /// less its mortgage, the mortgage settled) and rent from then on.
        /// </summary>
        public static void Take(EntityManager em, Entity building, long priceCents)
        {
            using (EntityQuery clocks = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                int today = clocks.TryGetSingleton(out SimClock clock) ? (int)clock.DayNumber : 0;
                var owner = new BuildingOwner
                {
                    Kind = OwnerKind.Municipality,
                    OwnerId = Expropriation.MunicipalPropertyId,
                    SinceDay = today,
                    PriceCents = priceCents,
                };
                if (em.HasComponent<BuildingOwner>(building)) em.SetComponentData(building, owner);
                else em.AddComponentData(building, owner);
            }

            using (EntityQuery query = em.CreateEntityQuery(ComponentType.ReadWrite<Household>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.HomeBuilding != building || h.Tenure == HomeTenure.Tenant) continue;
                    if (h.Tenure == HomeTenure.Owner) h.CashCents += HomeSales.Equity(h.HomePriceCents, h.MortgageCents);
                    HomeSalesOps.EndDeed(ref h, HomeTenure.Tenant);
                    em.SetComponentData(e, h);
                }
            }

            if (CityMarkets.Housing is ZonedHousingMarket market && market.EntityManager.Equals(em))
            {
                market.Refresh();
            }
        }

        /// <summary>
        /// Whether a building is protected heritage (issue #277,
        /// <see cref="HeritageProtection.IsProtected(EntityManager, Entity)"/>):
        /// listed on its own, or standing in a protected heritage area.
        /// </summary>
        public static bool IsProtectedHeritage(EntityManager em, Entity building) => HeritageProtection.IsProtected(em, building);

        /// <summary>
        /// Whether a demolition may go ahead now (issue #324): anything but a
        /// finished protected building, in the scenario editor, with god mode,
        /// or once politics approved it. Otherwise it goes to politics
        /// (<see cref="HeritageDemolition.Request"/>, carrying the command's
        /// approved copy) and <paramref name="proposed"/> is set, or it is
        /// refused (the city cannot pay, or the approved building is gone);
        /// <paramref name="reason"/> says which. <paramref name="costCents"/>
        /// is what pulling it down costs besides the demolition, paid by the
        /// caller once it has started (<see cref="PayHeritageDemolition"/>).
        /// </summary>
        public static bool HeritageGate(EntityManager em, DemolishBuildingCommand command, out long costCents, out bool proposed, out string reason)
        {
            costCents = 0;
            proposed = false;
            reason = null;
            if (command.Editor) return true;

            Entity building = HeritageProtection.BuildingAt(em, command.Point);
            ulong id = building != Entity.Null && em.HasComponent<PersistentId>(building) ? em.GetComponentData<PersistentId>(building).Value : 0;
            if (command.Approved && command.BuildingId != 0 && id != command.BuildingId)
            {
                reason = Translations.Mark("The building is no longer there.");
                return false;
            }

            if (id == 0 || em.HasComponent<UnderConstruction>(building) || em.HasComponent<UnderDemolition>(building) || !IsProtectedHeritage(em, building))
            {
                return true;
            }

            Building b = em.GetComponentData<Building>(building);
            long cost = HeritageDemolition.CostCents(b.FloorArea);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null && !budget.CanAfford(cost))
            {
                reason = Translations.Mark("The city cannot afford it.");
                return false;
            }

            if (!command.Approved && !GameSetup.Current.Has(Cheats.GodModeGovernment))
            {
                if (Pending<DemolishBuildingCommand>(id, d => d.BuildingId))
                {
                    proposed = true;
                    reason = Translations.Mark("Already proposed: the protected building comes down once it is approved.");
                    return false;
                }

                var at = new MapPoint((int)math.round(b.Footprint.Centre.x), (int)math.round(b.Footprint.Centre.y));
                ProposalRequest request = HeritageDemolition.Request(CommandSponsor.Of(command), b.BuiltYear, HouseholdsIn(em, building), cost, at, command.AsApproved(id));
                if (!PoliticsSession.Gate(request, out _))
                {
                    proposed = true;
                    reason = Translations.Mark("Proposed: the protected building comes down once it is approved.");
                    return false;
                }
            }

            costCents = cost;
            return true;
        }

        /// <summary>Pays for pulling down a protected building (budget line <see cref="HeritageDemolition.Line"/>); returns the cost.</summary>
        public static long PayHeritageDemolition(long costCents)
        {
            EconomySession.Current?.Budget?.Pay(HeritageDemolition.Line, costCents);
            return costCents;
        }

        /// <summary>Tells the player what became of an expropriation or a protected building's demolition (<paramref name="reason"/>, English, marked), on the planning timeline.</summary>
        public static void Tell(EntityManager em, string reason)
        {
            if (string.IsNullOrEmpty(reason)) return;
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            long now = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
            NotificationFeed.Post(now, NotificationArea.Planning, Importance.Info, Translations.T(reason), source: "planning");
        }

        /// <summary>Whether an open proposal already carries a command of this type for the building <paramref name="buildingId"/>.</summary>
        public static bool Pending<T>(ulong buildingId, System.Func<T, ulong> idOf) where T : class
        {
            PoliticsWorld w = PoliticsSession.Current;
            if (w == null || buildingId == 0) return false;
            foreach (Proposal p in w.Proposals)
            {
                if (p.IsOpen && p.Payload is T command && idOf(command) == buildingId) return true;
            }

            return false;
        }
    }
}
