using OpenSquare.Core;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.People;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSquare.UI
{
    /// <summary>
    /// Inspects a building (issue #88): its zone and use, storeys, floor area
    /// by use, homes and jobs, its building or demolition stage, the firm in
    /// its premises and who works there, its utilities (an outage told from a
    /// building never connected), broadband, the land-use plan where it
    /// stands and what its surroundings do to the people in it.
    /// Its residents, each a link to the household panel
    /// (<see cref="HouseholdInspector.Residents"/>); while households live in
    /// stand-in homes (<see cref="StubHousingMarket"/>) the panel says so.
    /// </summary>
    public sealed class BuildingInspector : IInspector
    {
        public static readonly BuildingInspector Instance = new BuildingInspector();

        /// <summary>A site just started is still something to click: at least this tall, metres.</summary>
        const float MinPickHeight = 4f;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            Vector3 o = ray.origin, d = ray.direction;
            Vector3 groundPoint = ray.GetPoint(groundDistance);
            bool found = false;
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                Rect2 f = b.Footprint;
                float top = b.GroundLevel + math.max(b.Height, MinPickHeight);
                // A real outline (issue #263): the prism on it, so a courtyard or the yard of an L picks what is behind.
                FootprintOutline outline = BuildingOutlines.Of(em, entities[i]);
                bool finished = !em.HasComponent<UnderConstruction>(entities[i]) && !em.HasComponent<UnderDemolition>(entities[i]);
                if (!finished) outline = null; // sites are drawn on the footprint rectangle
                float t = outline != null
                    ? InspectMaths.RayPrism(o.x, o.y, o.z, d.x, d.y, d.z, outline, b.GroundLevel, top)
                    : InspectMaths.RayBox(o.x, o.y, o.z, d.x, d.y, d.z, f.Centre.x, f.Centre.y, f.Forward.x, f.Forward.y,
                        f.HalfSize.x, f.HalfSize.y, b.GroundLevel, top);

                // Missed the walls (a low site seen from above): the footprint under the cursor still counts.
                if (t == InspectMaths.Miss && outline == null && f.Contains(new float2(groundPoint.x, groundPoint.z)))
                {
                    t = groundDistance;
                }

                if (!InspectMaths.InFrontOfGround(t, groundDistance) || t >= distance)
                {
                    continue;
                }

                distance = t;
                target = new InspectTarget(entities[i]);
                found = true;
            }

            return found;
        }

        public bool Exists(EntityManager em, in InspectTarget target) =>
            em.Exists(target.Entity) && em.HasComponent<Building>(target.Entity);

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            Entity e = target.Entity;
            Building b = em.GetComponentData<Building>(e);
            ZoneRules zone = ZoneCatalog.FromValue(b.Zone);
            long now = CalendarNow(em);
            var centre = new float3(b.Footprint.Centre.x, b.GroundLevel, b.Footprint.Centre.y);

            string storeys = Translations.N(b.Floors, "{0} storey", "{0} storeys");
            if (b.BasementLevels > 0)
            {
                storeys = Translations.T("{0}, {1} below ground", storeys, Translations.N(b.BasementLevels, "{0} level", "{0} levels"));
            }

            // Its address (issue #627) when it fronts a named street, with what it is under it.
            string kind = zone != null ? Translations.T(zone.Name) : Translations.T("Building");
            float2 front = b.Footprint.Point(new float2(0f, b.Footprint.HalfSize.y));
            string address = Addresses.Of(em, new float3(front.x, b.GroundLevel, front.y), centre);
            string facts = Translations.T("{0} · {1}", Translations.T(BuildingFacts.Use((int)b.MainUse)), storeys);
            view.Title(UseIcon(b.MainUse), address ?? kind, address != null ? Translations.T("{0} · {1}", kind, facts) : facts);

            // The selected card's actions and tabs (issue #458): its stage and floors on top, the rest a tab each.
            view.GoTo(centre);
            view.Lens("landvalue");
            Stage(em, e, b, now, view);
            Floors(b, view);
            view.Tab("Homes and jobs");
            HomesAndJobs(em, e, b, view);
            view.Tab("Services");
            Services(em, e, view);
            BelowTheWaterTable(b, view);
            view.Tab("Surroundings");
            Surroundings(b, centre, view);
            LandValueWhy(em, b, view);
        }

        /// <summary>What the plot is worth and what moves it most (issue #750).</summary>
        static void LandValueWhy(EntityManager em, in Building b, InspectView view)
        {
            LandValueExplanation why = Simulation.Zoning.LandValueSession.Explain(em, b.Footprint.Centre, math.max(4f, math.cmax(b.Footprint.HalfSize)));
            NumberLayer layer = MapSession.HasMap ? MapSession.Current.NumberLayers.Get(LandValue.LayerName) : null;
            if (why == null || layer == null || why.Places == 0) return;
            view.Row(IconKind.LandValue, Translations.T("Land value: {0} of an ordinary plot", DisplayUnits.Permille(Simulation.Zoning.LandValueSession.PlotPermille(layer, b.Footprint))),
                Translations.T("Rents and what developers pay follow it. The map is worked out each month; what moves it is as things stand now."));
            foreach (LandValueFactor factor in why.Main())
            {
                view.Row(factor.Permille > 0 ? IconKind.Income : IconKind.Expense, LandValueOverlay.FactorText(factor), null,
                    factor.Permille > 0 ? FactTone.Normal : FactTone.Bad);
            }
        }

        /// <summary>
        /// Its basement below the water table (issue #234): being dewatered,
        /// kept dry by pumps, seeping or flooded; and how far the ground under it
        /// has sunk where the table was lowered over soft ground.
        /// </summary>
        static void BelowTheWaterTable(in Building b, InspectView view)
        {
            GroundwaterWorks works = GroundwaterWorksSession.Works;
            ulong key = GroundwaterWorksSession.KeyOf(b);
            switch (works.StateOf(key))
            {
                case WorksWaterState.Dewatering:
                    view.Row(IconKind.Pump, Translations.T("Dewatering: the dig is pumped dry"),
                        Translations.T("It goes below the water table; the pumping lowers the table around it while it is built."), FactTone.Warning);
                    break;
                case WorksWaterState.Drained:
                    view.Row(IconKind.Groundwater, Translations.T("Below the water table, kept dry by pumps"),
                        Translations.T("If the pumps lose power, the basement floods."));
                    break;
                case WorksWaterState.Seeping:
                    view.Row(IconKind.Groundwater, Translations.T("Groundwater seeping into the basement: {0}", Millimetres(works.WaterMm(key))),
                        Translations.T("The water table is above the basement and nothing pumps it out."), FactTone.Warning);
                    break;
                case WorksWaterState.Flooded:
                    view.Row(IconKind.Groundwater, Translations.T("Basement flooded: {0} of water", Millimetres(works.WaterMm(key))),
                        Translations.T("Its pumps have stopped or the water table rose above it."), FactTone.Bad);
                    break;
            }

            GroundwaterField field = GroundwaterSession.Field;
            int cell = field.CellOf(b.Footprint.Centre.x, b.Footprint.Centre.y);
            long sunk = works.SettlementUm(cell);
            SettlementClass cls = GroundwaterWorks.ClassOf(sunk);
            if (cls == SettlementClass.None)
            {
                return;
            }

            string text = Translations.T("The ground has sunk {0}", Millimetres(sunk / 1000));
            string detail = cls switch
            {
                SettlementClass.Settling => Translations.T("The water table was lowered over soft ground. No damage yet."),
                SettlementClass.Slight => Translations.T("Hairline cracks in the walls and the paving."),
                SettlementClass.Moderate => Translations.T("Cracked walls, sticking doors, broken kerbs and pipes."),
                _ => Translations.T("Structural damage: the building and the street need rebuilding."),
            };
            view.Row(IconKind.Warning, text, detail,
                cls >= SettlementClass.Moderate ? FactTone.Bad : cls == SettlementClass.Slight ? FactTone.Warning : FactTone.Normal);
        }

        static string Millimetres(long mm) => DisplayUnits.Millimetres(mm);

        static void Stage(EntityManager em, Entity e, in Building b, long now, InspectView view)
        {
            if (em.HasComponent<UnderDemolition>(e))
            {
                UnderDemolition site = em.GetComponentData<UnderDemolition>(e);
                float progress = site.Progress(now);
                SiteLook look = SiteStages.Demolition(b.SiteShape, progress, site.StandingHeight);
                view.Row(IconKind.Demolish, Translations.T("Being demolished: {0}, {1}", Translations.T(BuildingFacts.Demolition(look.Demolition)), DisplayUnits.Permille((int)(progress * 1000f))),
                    Translations.T("Gone on {0}. Nobody lives or works in it meanwhile.", GameDates.Day(site.EndMs)), FactTone.Warning);
            }
            else if (em.HasComponent<UnderConstruction>(e))
            {
                UnderConstruction site = em.GetComponentData<UnderConstruction>(e);
                if (BuildingPermitRules.AwaitingPermit(site.StartMs, now))
                {
                    // The developer waits for the building permit before work starts (issue #323).
                    view.Row(IconKind.Construction, Translations.T("Waiting for its building permit"),
                        Translations.T("Permit due on {0}; finished on {1}", GameDates.Day(site.StartMs), GameDates.Day(site.EndMs)), FactTone.Normal);
                }
                else
                {
                    float progress = site.Progress(now);
                    SiteLook look = SiteStages.Construction(b.SiteShape, progress);
                    view.Row(IconKind.Construction, Translations.T("Being built: {0}, {1}", Translations.T(BuildingFacts.Phase(look.Phase)), DisplayUnits.Permille((int)(progress * 1000f))),
                        Translations.T("Finished on {0}", GameDates.Day(site.EndMs)), FactTone.Warning);
                }
            }
            else if (em.HasComponent<BuildingCondition>(e))
            {
                // Its state of repair (issue #269).
                BuildingCondition condition = em.GetComponentData<BuildingCondition>(e);
                string detail = condition.RenovatedYear > 0 ? Translations.T("Last renovated in {0}", condition.RenovatedYear) : null;
                switch (condition.Level)
                {
                    case ConditionLevel.Abandoned:
                        view.Row(IconKind.Vacant, Translations.T("Abandoned: nobody lives or works in it"), detail, FactTone.Bad);
                        break;
                    case ConditionLevel.Derelict:
                        view.Row(IconKind.Warning, Translations.T("Derelict: condition {0} of 100", condition.Percent), detail, FactTone.Bad);
                        break;
                    case ConditionLevel.Worn:
                        view.Row(IconKind.Building, Translations.T("Worn: condition {0} of 100", condition.Percent), detail, FactTone.Warning);
                        break;
                    default:
                        view.Row(IconKind.Building, Translations.T("Condition {0} of 100", condition.Percent), detail);
                        break;
                }
            }

            HeritageRow(em, e, view);
            OwnerRow(em, e, view);
        }

        /// <summary>Whether it is protected heritage (issue #277): listed, or in a protected heritage area.</summary>
        static void HeritageRow(EntityManager em, Entity e, InspectView view)
        {
            bool listed = Simulation.Zoning.HeritageProtection.IsListed(em, e);
            if (!listed && !Simulation.Zoning.HeritageProtection.InHeritageArea(em, e)) return;
            string detail = listed && em.GetComponentData<HeritageListed>(e).ListedYear > 0
                ? Translations.T("Listed in {0}", em.GetComponentData<HeritageListed>(e).ListedYear)
                : null;
            view.Row(IconKind.Notable,
                listed ? Translations.T("Listed building: not to be rebuilt, and pulled down only with approval") : Translations.T("In a protected heritage area: pulled down only with approval"),
                detail);
        }

        /// <summary>Who owns it and what it brings them and costs them a month (issue #274).</summary>
        static void OwnerRow(EntityManager em, Entity e, InspectView view)
        {
            if (!em.HasComponent<Simulation.Zoning.BuildingOwner>(e)) return;
            Simulation.Zoning.BuildingOwner owner = em.GetComponentData<Simulation.Zoning.BuildingOwner>(e);
            string who = owner.Kind == OwnerKind.Landlord && owner.OwnerId > 0
                ? Translations.T("Owner: landlord no. {0}", owner.OwnerId)
                : Translations.T("Owner: {0}", Translations.T(BuildingOwnership.Describe(owner.Kind)));
            string detail = Translations.T("Rents {0} a month, upkeep {1}", MunicipalBudget.Money(owner.RentCents + owner.PremisesRentCents),
                MunicipalBudget.Money(owner.CostsCents));
            view.Row(IconKind.Building, who, detail);
        }

        static void Floors(in Building b, InspectView view)
        {
            view.Section(IconKind.Building, Translations.T("Floor area: {0}", DisplayUnits.Area(b.FloorArea)));
            for (int u = 0; u < ZoneRules.UseCount; u++)
            {
                float area = b.Area((BuildingUse)u);
                if (area <= 0f) continue;
                view.Row(UseIcon((BuildingUse)u), Translations.T("{0}: {1}", Translations.T(BuildingFacts.Use(u)), DisplayUnits.Area(area)));
            }

            if (b.BasementArea > 0f)
            {
                view.Row(IconKind.Underground, Translations.T("Below ground: {0}", DisplayUnits.Area(b.BasementArea)), Translations.T("Storage, plant rooms and parking"));
            }

            if (b.ParkingRequired > 0 || b.ParkingSurface > 0 || b.ParkingUnderground > 0)
            {
                view.Row(IconKind.SurfaceParking, Translations.T("Parking: {0} in the yard, {1} underground", b.ParkingSurface, b.ParkingUnderground),
                    Translations.N(b.ParkingRequired, "The zone requires {0} space", "The zone requires {0} spaces"));
            }

            view.Row(IconKind.Ruler, Translations.T("{0} × {1}, {2} high", DisplayUnits.Length(b.Footprint.HalfSize.x * 2f), DisplayUnits.Length(b.Footprint.HalfSize.y * 2f), DisplayUnits.Height(b.Height)),
                Translations.T("Footprint and height to the top of the roof"));
        }

        static void HomesAndJobs(EntityManager em, Entity e, in Building b, InspectView view)
        {
            if (b.Homes > 0)
            {
                view.Section(IconKind.Home, Translations.N(b.Homes, "{0} home", "{0} homes"));
                if (em.HasComponent<Core.Saving.PersistentId>(e)
                    && Simulation.People.SocialHousingOps.Contains(em, HomeIds.ForBuilding(em.GetComponentData<Core.Saving.PersistentId>(e).Value)))
                {
                    // Issue #267: municipal homes, let by income.
                    view.Row(IconKind.Home, Translations.T("Social housing"),
                        Translations.T("Municipal homes, let to households under the income ceiling at a rent from their income"));
                }

                HouseholdInspector.Residents(em, e, b, view);
            }

            if (b.Jobs <= 0 && !em.HasComponent<FirmSiteSlot>(e))
            {
                return;
            }

            view.Section(IconKind.Jobs, Translations.N(b.Jobs, "{0} job", "{0} jobs"));
            if (!em.HasComponent<FirmSiteSlot>(e))
            {
                return;
            }

            FirmSiteSlot slot = em.GetComponentData<FirmSiteSlot>(e);
            if (slot.FirmId < 0)
            {
                view.Row(IconKind.Vacant, em.HasComponent<UnderConstruction>(e) ? Translations.T("Premises open to firms once finished") : Translations.T("Premises vacant: no firm here yet"));
                return;
            }

            Firm firm = FindFirm(slot.FirmId);
            if (firm == null)
            {
                view.Row(IconKind.Briefcase, Translations.T("A firm uses the premises"));
                return;
            }

            // A link to the firm's own panel (issue #91).
            int firmId = firm.Id;
            UnityEngine.UIElements.VisualElement firmRow = view.Row(IconKind.Briefcase, firm.Industry != null ? Translations.T(firm.Industry.Name) : Translations.T("Firm"),
                firm.State == FirmState.Closed ? Translations.T("Closed") : Translations.T("Founded on {0}. Click to look at the firm.", GameDates.Day(firm.FoundedMs)),
                firm.State == FirmState.Closed ? FactTone.Bad : FactTone.Normal);
            firmRow.Add(new Icon(IconKind.Next).Classes("os-lead-sm"));
            firmRow.RegisterCallback<UnityEngine.UIElements.ClickEvent>(_ => FirmInspector.Open(e, firmId));

            int residents = 0, commuters = 0;
            foreach (Employee employee in firm.Employees)
            {
                if (employee.HouseholdId >= 0) residents++;
                else commuters++;
            }

            view.Row(IconKind.Work, Translations.T("{0} of {1} workers", firm.Workers, firm.TargetWorkers),
                Translations.T("Who works here: {0} living in the city, {1} commuting in from outside", residents, commuters),
                firm.Workers < firm.TargetWorkers ? FactTone.Warning : FactTone.Normal);

            long profit = firm.LastMonth.Profit;
            view.Row(IconKind.Money, Translations.T("Last month: {0} profit", DisplayUnits.Money(profit / 100.0)),
                Translations.T("Sales {0}, wages {1}, rent {2}, taxes {3}", DisplayUnits.Money(firm.LastMonth.Revenue / 100.0),
                    DisplayUnits.Money(firm.LastMonth.Wages / 100.0), DisplayUnits.Money(firm.LastMonth.Rent / 100.0), DisplayUnits.Money(firm.LastMonth.Taxes / 100.0)),
                profit < 0 ? FactTone.Bad : FactTone.Normal);

            string hindered = BuildingFacts.FirmHindrance(firm.Hindered);
            if (hindered != null)
            {
                view.Row(IconKind.Warning, Translations.T(hindered), Translations.T("Doing {0} of its usual work", DisplayUnits.Permille(firm.WorkPermille)), FactTone.Warning);
            }
        }

        static void Services(EntityManager em, Entity e, InspectView view)
        {
            view.Section(IconKind.Utilities, Translations.T("Utilities"));
            if (!em.HasComponent<UtilityService>(e) || UtilityStatus.SolvedAtMs == 0)
            {
                view.Note(Translations.T("Not checked yet: the networks are worked out a moment after a building is placed."));
                return;
            }

            UtilityService s = em.GetComponentData<UtilityService>(e);
            HookupNetworks missing = em.HasComponent<UtilityHookup>(e) ? em.GetComponentData<UtilityHookup>(e).Missing : HookupNetworks.None;
            view.Row(IconKind.Electric, BuildingFacts.Power(s.Power, (missing & HookupNetworks.Power) != 0), Translations.T("Electricity"));
            view.Row(IconKind.Water, BuildingFacts.Water(s.Water, (missing & HookupNetworks.Water) != 0),
                s.WaterPressureKpa > 0 ? Translations.T("Water, at {0} kPa", s.WaterPressureKpa) : Translations.T("Water"));
            view.Row(IconKind.Sewage, BuildingFacts.Sewage(s.Sewage, (missing & HookupNetworks.Sewage) != 0), Translations.T("Sewage"));
            if (FloodDamageSession.TryGetBuilding(e, out FloodDamageRecord flood) && flood.ChargedDepthMm > 0)
            {
                // A flood got in (issue #241): how deep and what it did, or how long the repairs still take.
                Fact fact = BuildingFacts.FloodDamage(flood.Wet);
                long daysLeft = System.Math.Max(1, (flood.RepairUntilMs - UtilityStatus.SolvedAtMs + OpenSquare.Core.Calendar.GameCalendar.MsPerDay - 1) / OpenSquare.Core.Calendar.GameCalendar.MsPerDay);
                string text = flood.Wet
                    ? Translations.T(fact.English, UtilityHud.WaterDepth(flood.ChargedDepthMm), DisplayUnits.Money(flood.ChargedCents / 100.0))
                    : Translations.T(fact.English, DisplayUnits.Money(flood.ChargedCents / 100.0), daysLeft);
                view.Row(IconKind.Rain, text, Translations.T("Repairs paid by the households living here, the firm in the premises, or the city for its own buildings"), fact.Tone);
            }
            view.Row(IconKind.DistrictHeat, BuildingFacts.Heating((int)s.HeatedBy, s.HeatCut), Translations.T("Heating"));
            if (s.Gas != PowerService.NotConnected) view.Row(IconKind.Gas, BuildingFacts.Line(s.Gas), Translations.T("Gas"));
            if (s.Heat != PowerService.NotConnected) view.Row(IconKind.DistrictHeat, BuildingFacts.Line(s.Heat), Translations.T("District heating"));

            // Broadband and television.
            TelecomTechnologySpec data = Telecom.SpecOf(s.Data);
            if (data == null || s.DataKbps <= 0)
            {
                view.Row(IconKind.Fibre, Translations.T("No internet"), Translations.T("Broadband"), FactTone.Bad);
            }
            else
            {
                (double value, string format) = BuildingFacts.Speed(Telecom.Felt(s.Data, s.DataKbps));
                long expected = UtilityStatus.Telecom.ExpectedKbps;
                view.Row(IconKind.Fibre, Translations.T("{0}: {1}", Translations.T(data.Name), Translations.T(format, DisplayUnits.Number(value, "0.#"))),
                    s.BroadbandShort
                        ? Translations.T("Broadband slower than people expect this year ({0})", ExpectedText(expected))
                        : Translations.T("Broadband at the busy hour"),
                    s.BroadbandShort ? FactTone.Warning : FactTone.Good);
            }

            TelecomTechnologySpec tv = Telecom.SpecOf(s.Television);
            view.Row(IconKind.Television, tv != null ? Translations.T(tv.Name) : Translations.T("No television"), Translations.T("Television"));
            if (s.Copper != PowerService.NotConnected) view.Row(IconKind.Phone, BuildingFacts.Line(s.Copper), Translations.T("Telephone line"));
        }

        static string ExpectedText(long kbps)
        {
            (double value, string format) = BuildingFacts.Speed(kbps);
            return Translations.T(format, DisplayUnits.Number(value, "0.#"));
        }

        static void Surroundings(in Building b, float3 centre, InspectView view)
        {
            view.Section(IconKind.Environment, Translations.T("Surroundings"));
            if (MapSession.HasMap)
            {
                var use = (LandUse)MapSession.Current.LandUsePlan.At(new float2(centre.x, centre.z));
                view.Row(IconKind.LandUse, Translations.T("Land-use plan: {0}", LandUseLegend.Name(use)), Translations.T("What the plan allows where it stands"));
            }

            view.Row(IconKind.Opinion, Translations.T("Quality of life: {0} of 100", CityMarkets.Life.QualityOfLife(centre)),
                Translations.T("Services, pollution, noise, safety and parks around it, as the people living here feel them"));
            view.Row(IconKind.Health, Translations.T("Healthcare: {0} of 100", CityMarkets.Life.HealthcareAccess(centre)),
                Translations.T("How good and how close healthcare is"));

            HomeHazards hazards = CityMarkets.Hazards.At(centre);
            if (hazards.QualityPenalty > 0 || hazards.HealthPenalty > 0 || hazards.LandValuePermille < 1000)
            {
                view.Row(IconKind.Sewage, Translations.T("Sewage and floods nearby: worth {0}", DisplayUnits.Permille(hazards.LandValuePermille)),
                    Translations.T("Quality of life {0} points lower and health {1} points lower than in clean, dry streets", hazards.QualityPenalty, hazards.HealthPenalty),
                    FactTone.Bad);
            }
        }

        static Firm FindFirm(int firmId)
        {
            EconomyWorld economy = EconomySession.Current;
            if (economy == null)
            {
                return null;
            }

            foreach (Firm f in economy.Firms)
            {
                if (f.Id == firmId) return f;
            }

            return null;
        }

        static long CalendarNow(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
        }

        static IconKind UseIcon(BuildingUse use) => use switch
        {
            BuildingUse.Housing => IconKind.Flats,
            BuildingUse.Shops => IconKind.Shop,
            BuildingUse.Offices => IconKind.Briefcase,
            BuildingUse.Industry => IconKind.Factory,
            _ => IconKind.Farm,
        };
    }
}
