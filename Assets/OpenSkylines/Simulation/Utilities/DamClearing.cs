using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// What a reservoir drowns (issue #399), in the game: the list for the
    /// dam preview (<see cref="Losses(EntityManager, DamPlan)"/>), and the
    /// clearing of a dam built in a game (<see cref="Step"/>, after the dams
    /// each utility solve). Once the wall stands, the buildings below the
    /// full level come down (their households are evicted with notice, the
    /// usual way, and each is paid a resettlement grant); the reservoir does
    /// not fill until nobody lives below the full level and every household
    /// moved out has found a home or left. Then, as the water rises, roads,
    /// railways and utility facilities it reaches are removed (journeys
    /// reroute round them), as is anything built below the water since. The
    /// land, buildings and moving roads are paid when building starts
    /// (<see cref="DamLossRules"/>). Dams set in the scenario editor or
    /// imported with a map stand as they are. Saved by
    /// <see cref="DamClearingSaveSection"/>. Main thread.
    /// </summary>
    public static class DamClearing
    {
        /// <summary>The budget line of the resettlement grants.</summary>
        public const string GrantLine = "dams:resettlement";

        /// <summary>Road and rail samples deeper than this under the ground are in a tunnel: the water passes over them.</summary>
        const float TunnelDepthM = 3f;

        static DamClearingBook s_Book;
        static TerrainMap s_Map;

        /// <summary>The clearing of the dams on the open map; null without a map.</summary>
        public static DamClearingBook Current
        {
            get
            {
                TerrainMap map = MapSession.Current;
                if (map == null) return null;
                if (s_Book == null || s_Map != map)
                {
                    s_Book = new DamClearingBook();
                    s_Map = map;
                }

                return s_Book;
            }
        }

        // ------------------------------------------------------------------ the list

        /// <summary>What the reservoir of a plan would drown at full level.</summary>
        public static DamLosses Losses(EntityManager em, DamPlan plan)
        {
            if (plan?.Preview == null || plan.PreviewBody == 0) return new DamLosses();
            return Losses(em, (x, z, y) => plan.Drowns(x, z, y), plan.Preview.CellsOf(plan.PreviewBody), plan.FullLevel);
        }

        /// <summary>What a built dam's reservoir drowns at full level.</summary>
        public static DamLosses Losses(EntityManager em, Dam dam)
        {
            PlayWater water = MapSession.Current?.PlayWater;
            WaterBody body = dam != null && dam.BodyId != 0 ? water?.Get(dam.BodyId) : null;
            if (body == null) return new DamLosses();
            return Losses(em, (x, z, y) => Under(water, body, body.FullLevel, x, z, y), water.CellsOf(body.Id), body.FullLevel);
        }

        static DamLosses Losses(EntityManager em, Func<float, float, float, bool> drowns, IEnumerable<(int i, int j, float fill)> cells, float fullLevel)
        {
            var l = new DamLosses();
            TerrainMap map = MapSession.Current;

            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>()))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                foreach (Building b in buildings)
                {
                    if (!drowns(b.Footprint.Centre.x, b.Footprint.Centre.y, b.GroundLevel)) continue;
                    l.Buildings++;
                    l.FloorM2 += b.FloorArea;
                    if (b.Homes > 0)
                    {
                        l.HomeBuildings++;
                        l.Homes += b.Homes;
                    }

                    if (b.Jobs > 0)
                    {
                        l.Businesses++;
                        l.Jobs += b.Jobs;
                    }
                }
            }

            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp))
            {
                for (int k = 0; k < households.Length; k++)
                {
                    Household h = households[k];
                    if (h.HomeId < 0 || !drowns(h.HomePosition.x, h.HomePosition.z, h.HomePosition.y)) continue;
                    l.Households++;
                    l.People += em.GetBuffer<Person>(entities[k], true).Length;
                }
            }

            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<RoadSegment> segments = query.ToComponentDataArray<RoadSegment>(Allocator.Temp))
            {
                for (int k = 0; k < segments.Length; k++)
                {
                    float share = DrownedShare(map, segments[k], drowns);
                    if (share <= 0f) continue;
                    if (TransportEditor.IsRailway(em, entities[k]))
                    {
                        l.Railways++;
                        l.RailM += share * segments[k].Length;
                    }
                    else
                    {
                        l.Roads++;
                        l.RoadM += share * segments[k].Length;
                    }
                }
            }

            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>()))
            using (NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
            {
                foreach (UtilityFacility f in facilities)
                {
                    if (drowns(f.Position.x, f.Position.z, f.Position.y)) l.Facilities++;
                }
            }

            if (map != null)
            {
                float cell = map.Definition.CellSize;
                float2 origin = map.Definition.Min;
                double m2 = cell * (double)cell;
                CategoryLayer plan = map.LandUsePlan;
                foreach ((int i, int j, float fill) in cells)
                {
                    if (!(fill < fullLevel)) continue;
                    var xz = new float2(origin.x + i * cell, origin.y + j * cell);
                    l.LandM2 += m2;
                    var use = (LandUse)plan.At(xz);
                    if (use == LandUse.Agricultural) l.FarmlandM2 += m2;
                    else if (use == LandUse.Natural || use == LandUse.Protected) l.NaturalM2 += m2;
                    ProtectedKind kinds = ProtectedAreas.At(map, xz);
                    if (kinds == ProtectedKind.None) continue;
                    l.ProtectedM2 += m2;
                    if ((kinds & ProtectedKind.Nature) != 0) l.ProtectedNatureM2 += m2;
                    if ((kinds & ProtectedKind.Heritage) != 0) l.HeritageM2 += m2;
                    if ((kinds & ProtectedKind.FloodPlain) != 0) l.FloodPlainM2 += m2;
                }
            }

            return l;
        }

        /// <summary>The share of a road's samples (about every 20 m) under the water; samples in a tunnel stay dry.</summary>
        static float DrownedShare(TerrainMap map, in RoadSegment s, Func<float, float, float, bool> drowns)
        {
            int samples = math.max(2, (int)math.ceil(s.Length / 20f));
            int wet = 0;
            for (int t = 0; t <= samples; t++)
            {
                float3 p = s.Curve.Position(t / (float)samples);
                if (map != null && p.y < map.HeightAt(p.xz) - TunnelDepthM) continue;
                if (drowns(p.x, p.z, p.y)) wet++;
            }

            return wet / (float)(samples + 1);
        }

        /// <summary>Whether a point lies under a body's water at <paramref name="level"/>.</summary>
        static bool Under(PlayWater water, WaterBody body, float level, float x, float z, float y)
        {
            if (!(y < level)) return false;
            float fill = water.FillLevelAt(water.CellX(x), water.CellZ(z), out int owner);
            return owner == body.Id && fill < level;
        }

        // ------------------------------------------------------------------ clearing

        /// <summary>
        /// Starts keeping the clearing of a dam just started in a game: its
        /// reservoir waits for its land to be cleared.
        /// </summary>
        public static void Track(Dam dam)
        {
            if (dam == null) return;
            Current?.Track(dam.Id);
            dam.HoldFilling = true;
        }

        /// <summary>
        /// After the dams' step (from the utility solve): clears the land of
        /// each dam whose wall stands, lets its reservoir fill once everyone
        /// has gone, and removes what the rising water reaches.
        /// </summary>
        public static void Step(EntityManager em, long nowMs)
        {
            DamWorks works = DamSession.Current;
            DamClearingBook book = Current;
            if (works == null || book == null) return;
            book.Keep(id => works.Get(id) != null);
            if (book.Count == 0) return;

            PlayWater water = MapSession.Current.PlayWater;
            foreach (Dam d in works.Dams)
            {
                DamClearingEntry e = book.Get(d.Id);
                if (e == null) continue;
                WaterBody body = d.BodyId != 0 ? water.Get(d.BodyId) : null;
                if (body != null && d.Stage != DamStage.Emptying)
                {
                    if (book.Begin(d.Id)) Warn(em, d, nowMs);
                    if (e.Stage == DamClearingStage.Clearing) Clear(em, d, body, water, e, nowMs);
                    if (e.Stage == DamClearingStage.Cleared) Flood(em, d, body, water, e);
                }

                if (e.Village != null && d.Stage != DamStage.Emptying) BuildVillage(em, d, e, nowMs);   // the resettled's new village (#583)
                d.HoldFilling = !e.MayFill;
            }
        }

        // ------------------------------------------------------------------ the resettled's village (#583)

        /// <summary>
        /// Chooses the site of a dam's resettlement village (issue #583): above the reservoir's full level, near the
        /// dam, for as many homes as households live below the water now plus those resettled still without a home.
        /// Null when it is set; else why not (English, marked).
        /// </summary>
        public static string ChooseVillage(EntityManager em, Dam d, float2 site)
        {
            DamClearingEntry e = d != null ? Current?.Get(d.Id) : null;
            TerrainMap map = MapSession.Current;
            if (e == null || map == null) return Translations.Mark("Only a dam started in this game clears its land and resettles its people.");
            if (e.Village != null && e.Village.HomesStarted > 0) return Translations.Mark("Its village is already being built.");
            PlayWater water = map.PlayWater;
            water.FillLevelAt(water.CellX(site.x), water.CellZ(site.y), out int owner);
            float ground = map.HeightAt(site);
            string refusal = DamVillageRules.Refusal(ground, d.FullLevel, math.distance(site, new float2(d.BedX, d.BedZ)), owner != 0);
            if (refusal != null) return refusal;

            int households = d.BodyId != 0 ? Losses(em, d).Households : 0;
            float cell = map.Definition.CellSize;
            float2 min = map.Definition.Min + new float2(d.MinI, d.MinJ) * cell, max = map.Definition.Min + new float2(d.MaxI, d.MaxJ) * cell;
            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>()))
            using (NativeArray<Household> all = query.ToComponentDataArray<Household>(Allocator.Temp))
            {
                foreach (Household h in all)
                {
                    if (h.IsHomeless && e.Paid(h.Id)) households++;   // put out already, still without a home
                    else if (d.BodyId == 0 && h.HomeId >= 0 && h.HomePosition.y < d.FullLevel && math.all(h.HomePosition.xz >= min) && math.all(h.HomePosition.xz <= max))
                    {
                        households++;   // the wall still rising: living below its full level within the reservoir's reach
                    }
                }
            }

            int homes = math.max(1, households);
            e.Village = new DamVillage { X = site.x, Z = site.y, RadiusM = DamVillageRules.RadiusFor(homes), HomesWanted = homes };
            return null;
        }

        /// <summary>
        /// One step of a dam's village: its street laid and its land planned and zoned for houses (once), the homes
        /// started on its free plots (a few a step, each paid with the dam: the municipality's budget for its own
        /// dams, the state's for its), and the households the reservoir put out moved into its vacant homes.
        /// </summary>
        static void BuildVillage(EntityManager em, Dam d, DamClearingEntry e, long nowMs)
        {
            DamVillage v = e.Village;
            TerrainMap map = MapSession.Current;
            if (map == null) return;
            var centre = new float2(v.X, v.Z);
            bool state = DamSession.StateOwned(d);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (!v.Laid)
            {
                v.Laid = true;
                LandUsePlanning.Change(map, centre, v.RadiusM, LandUse.Residential, PlanAuthority.Politics, false);   // the dam's approval carries its village
                ZoneRules houses = ZoneCatalog.Find("houses") ?? FirstResidential();
                if (houses != null) ZoningMap.Paint(map, centre, v.RadiusM, houses);

                // Its street, across the slope from the dam's side: the plots face it.
                float2 toDam = math.normalizesafe(new float2(d.BedX, d.BedZ) - centre, new float2(0f, 1f));
                float2 along = new float2(-toDam.y, toDam.x) * (v.RadiusM * 0.9f);
                var street = Bezier3.Line(new float3(centre.x - along.x, 0f, centre.y - along.y), new float3(centre.x + along.x, 0f, centre.y + along.y));
                if (RoadNetworkEditor.BuildRoad(em, street, TerraformContext.ScenarioEditor, out _) > 0)
                {
                    long cents = (long)math.round(street.Length() * DamLossRules.RoadCentsPerM / 2.0);   // a village street: half a moved road's metre
                    v.SpentCents += cents;
                    if (!state) budget?.Pay(GrantLine, cents);
                }

                NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Info, Translations.T("A new village for the reservoir's people"),
                    Translations.T("Its street is laid and its land zoned: {0} homes are built there for the households the water puts out.", v.HomesWanted),
                    new float3(v.X, map.HeightAt(centre), v.Z), "dams");
            }

            if (!v.Built && TryClock(em, out SimClock clock))
            {
                PlotLayout layout = PlotService.Get(em, map);
                IReadOnlyList<Plot> plots = layout?.Plots;
                var taken = new List<Rect2>();
                for (int i = PlotService.OccupiedCount; plots != null && i < plots.Count && taken.Count < DamVillageRules.StartsPerStep && !v.Built; i++)
                {
                    Plot p = plots[i];
                    if (!v.Contains(p.Area.Centre.x, p.Area.Centre.y) || ZoneCatalog.FromValue(p.Zone)?.Group != "residential") continue;
                    bool overlaps = false;
                    foreach (Rect2 t in taken) overlaps |= math.distance(t.Centre, p.Area.Centre) < math.cmax(t.HalfSize) + math.cmax(p.Area.HalfSize);
                    if (overlaps) continue;
                    Entity placed = BuildingPlacement.Place(em, p, clock, map);
                    if (placed == Entity.Null) continue;
                    taken.Add(p.Area);
                    int homes = math.max(0, em.GetComponentData<Building>(placed).Homes);
                    v.HomesStarted += homes;
                    long cents = homes * DamVillageRules.HomeCents;
                    v.SpentCents += cents;
                    if (!state && cents > 0) budget?.Pay(GrantLine, cents);
                }
            }

            Rehouse(em, e, v);
        }

        static ZoneRules FirstResidential()
        {
            foreach (ZoneRules z in ZoneCatalog.Zones)
            {
                if (z.Group == "residential") return z;
            }

            return null;
        }

        static bool TryClock(EntityManager em, out SimClock clock)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.TryGetSingleton(out clock);
        }

        /// <summary>The households the dam resettled and still without a home move into the village's vacant homes, in household id order.</summary>
        static void Rehouse(EntityManager em, DamClearingEntry e, DamVillage v)
        {
            if (!(CityMarkets.Housing is People.ZonedHousingMarket market)) return;
            market.Refresh();
            var homes = new List<int>();
            market.HomeNumbers(homes);
            var village = new List<int>();
            foreach (int id in homes)
            {
                HomeOffer offer = market.Get(id);
                if (v.Contains(offer.Position.x, offer.Position.z) && market.TryGetBuilding(id, out int count, out int occupied) && occupied < count) village.Add(id);
            }

            if (village.Count == 0 || !TryClock(em, out SimClock clock)) return;
            int today = (int)clock.DayNumber;
            using NativeArray<Entity> households = People.HouseholdOps.SortedHouseholds(em, Allocator.Temp);
            int next = 0;
            foreach (Entity he in households)
            {
                if (next >= village.Count) break;
                Household h = em.GetComponentData<Household>(he);
                if (!h.IsHomeless || !e.Paid(h.Id)) continue;
                HomeOffer home = default;
                while (next < village.Count && !market.TryMoveInto(village[next], out home)) next++;
                if (next >= village.Count) break;
                DynamicBuffer<Person> members = em.GetBuffer<Person>(he);
                People.HouseholdOps.MoveInto(ref h, members, home, today, market);
                em.SetComponentData(he, h);
                v.Rehoused++;
            }
        }

        static void Warn(EntityManager em, Dam d, long nowMs)
        {
            DamLosses l = Losses(em, d);
            string title = Translations.T("The wall of the dam stands: the land below its reservoir is being cleared.");
            string body = Translations.T("{0} buildings come down and {1} households ({2} people) are resettled before the water rises. {3} roads, {4} railways and {5} utility facilities will be lost when the water reaches them: move them above the water or onto a bridge.",
                l.Buildings, l.Households, l.People, l.Roads, l.Railways, l.Facilities);
            NotificationFeed.Post(nowMs, NotificationArea.Utilities, l.None ? Importance.Info : Importance.Warning, title, body,
                new float3(d.BedX, d.BedLevel, d.BedZ), "dams");
        }

        /// <summary>One step of clearing: buildings below the full level demolished, households paid, and whether anyone is left.</summary>
        static void Clear(EntityManager em, Dam d, WaterBody body, PlayWater water, DamClearingEntry e, long nowMs)
        {
            float full = body.FullLevel;
            int buildingsLeft = 0, householdsLeft = 0, homelessLeft = 0;

            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                for (int k = 0; k < buildings.Length; k++)
                {
                    Building b = buildings[k];
                    if (!Under(water, body, full, b.Footprint.Centre.x, b.Footprint.Centre.y, b.GroundLevel)) continue;
                    buildingsLeft++;
                    if (!em.Exists(entities[k]) || em.HasComponent<UnderDemolition>(entities[k])) continue;
                    if (BuildingPlacement.Demolish(em, b.Footprint.Centre))
                    {
                        e.BuildingsLost++;
                        Current.AddRemain(d.Id, RemainOf(b));   // its foundations stay, seen on the bank when the water is low (#583)
                    }
                }
            }

            bool state = DamSession.StateOwned(d);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            using (var query = em.CreateEntityQuery(ComponentType.ReadWrite<Household>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp))
            {
                for (int k = 0; k < households.Length; k++)
                {
                    Household h = households[k];
                    bool below = h.HomeId >= 0 && Under(water, body, full, h.HomePosition.x, h.HomePosition.z, h.HomePosition.y);
                    if (below)
                    {
                        householdsLeft++;
                        if (e.Pay(h.Id, DamLossRules.HouseholdGrantCents))
                        {
                            // The resettlement grant goes to the household; the municipality pays for its own dams, the state for its.
                            h.CashCents += DamLossRules.HouseholdGrantCents;
                            em.SetComponentData(entities[k], h);
                            if (!state) budget?.Pay(GrantLine, DamLossRules.HouseholdGrantCents);
                        }
                    }
                    else if (h.IsHomeless && e.Paid(h.Id))
                    {
                        homelessLeft++;   // moved out, still looking for a home
                    }
                }
            }

            if (Current.Settle(d.Id, buildingsLeft, householdsLeft, homelessLeft, nowMs))
            {
                if (e.TimedOut)
                {
                    NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Warning,
                        Translations.T("The reservoir starts to fill although {0} resettled households have still found no home.", homelessLeft),
                        Translations.T("They were paid and given notice; the filling waited {0} months for them.", DamLossRules.MaxRehousingWaitMonths),
                        new float3(d.BedX, d.BedLevel, d.BedZ), "dams");
                    return;
                }

                NotificationFeed.Post(nowMs, NotificationArea.Utilities, Importance.Info,
                    Translations.T("Everyone below the reservoir has been resettled: it starts to fill."),
                    Translations.T("{0} households were resettled; {1} buildings came down.", e.Resettled, e.BuildingsLost),
                    new float3(d.BedX, d.BedLevel, d.BedZ), "dams");
            }
        }

        /// <summary>What the water now reaches goes: roads and railways (journeys reroute), utility facilities, buildings put up below it since.</summary>
        static void Flood(EntityManager em, Dam d, WaterBody body, PlayWater water, DamClearingEntry e)
        {
            float level = body.Level;
            if (!(level > body.Table.Bottom)) return;
            TerrainMap map = MapSession.Current;
            bool Wet(float x, float z, float y) => Under(water, body, level, x, z, y);

            var segments = new List<(Entity entity, RoadSegment segment, bool rail)>();
            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<RoadSegment> roads = query.ToComponentDataArray<RoadSegment>(Allocator.Temp))
            {
                for (int k = 0; k < roads.Length; k++)
                {
                    if (DrownedShare(map, roads[k], Wet) > 0f) segments.Add((entities[k], roads[k], TransportEditor.IsRailway(em, entities[k])));
                }
            }

            foreach ((Entity s, RoadSegment segment, bool rail) in segments)
            {
                if (!RoadNetworkEditor.Bulldoze(em, s)) continue;
                e.RoadsLost++;
                AddRoadRemains(map, d.Id, segment, rail);   // the old road shows on the bank when the water is low (#583)
            }

            // The farm fields under the water: their crops are lost while it stands on them (#583, the land's loss to the farms).
            Core.Farming.FarmFields fields = FarmingSession.Current;
            if (fields != null && fields.Count > 0 && map != null)
            {
                var wet = new HashSet<ulong>();
                foreach (Core.Farming.FarmField f in fields.Fields)
                {
                    if (Wet(f.X, f.Z, map.HeightAt(new float2(f.X, f.Z))))
                    {
                        wet.Add(f.Id);
                        e.DrownField(f.Id);
                    }
                }

                if (wet.Count > 0) fields.Spoil(f => wet.Contains(f.Id) ? 1000 : 0);
            }

            var facilities = new List<float3>();
            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>()))
            using (NativeArray<UtilityFacility> placed = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
            {
                foreach (UtilityFacility f in placed)
                {
                    if (Wet(f.Position.x, f.Position.z, f.Position.y)) facilities.Add(f.Position);
                }
            }

            foreach (float3 p in facilities)
            {
                if (UtilityEditor.Remove(em, p, 1f) != null) e.FacilitiesLost++;
            }

            var buildings = new List<Building>();
            using (var query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>()))
            using (NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp))
            using (NativeArray<Building> placed = query.ToComponentDataArray<Building>(Allocator.Temp))
            {
                for (int k = 0; k < placed.Length; k++)
                {
                    Building b = placed[k];
                    if (em.HasComponent<UnderDemolition>(entities[k])) continue;
                    if (Wet(b.Footprint.Centre.x, b.Footprint.Centre.y, b.GroundLevel)) buildings.Add(b);
                }
            }

            foreach (Building b in buildings)
            {
                if (!BuildingPlacement.Demolish(em, b.Footprint.Centre)) continue;
                e.BuildingsLost++;
                Current.AddRemain(d.Id, RemainOf(b));
            }
        }

        /// <summary>A demolished building's remain (#583): its footprint at its ground level.</summary>
        static DrownedRemain RemainOf(in Building b) => new DrownedRemain
        {
            Kind = DrownedKind.Building, X = b.Footprint.Centre.x, Z = b.Footprint.Centre.y, Y = b.GroundLevel,
            X2 = b.Footprint.Centre.x, Z2 = b.Footprint.Centre.y, Y2 = b.GroundLevel,
            ForwardX = b.Footprint.Forward.x, ForwardZ = b.Footprint.Forward.y, HalfWidth = b.Footprint.HalfSize.x, HalfDepth = b.Footprint.HalfSize.y,
        };

        /// <summary>A road's or railway's remains (#583): pieces of about 20 m along its curve, on the ground (a viaduct's deck is not kept, nor a tunnel).</summary>
        static void AddRoadRemains(TerrainMap map, int damId, in RoadSegment s, bool rail)
        {
            int pieces = math.max(1, (int)math.ceil(s.Length / 20f));
            float half = rail ? 2.5f : 4f;
            float3 a = s.Curve.Position(0f);
            for (int t = 1; t <= pieces; t++)
            {
                float3 b = s.Curve.Position(t / (float)pieces);
                float ga = map != null ? map.HeightAt(a.xz) : a.y, gb = map != null ? map.HeightAt(b.xz) : b.y;
                bool onGround = math.abs(a.y - ga) < TunnelDepthM && math.abs(b.y - gb) < TunnelDepthM;
                if (onGround && !Current.AddRemain(damId, new DrownedRemain
                    {
                        Kind = rail ? DrownedKind.Railway : DrownedKind.Road, X = a.x, Z = a.z, Y = ga, X2 = b.x, Z2 = b.z, Y2 = gb, HalfWidth = half,
                    }))
                {
                    return;
                }

                a = b;
            }
        }

        /// <summary>Where a dam's clearing stands, in words; empty for a dam that need not clear its land.</summary>
        public static string Describe(Dam d)
        {
            DamClearingEntry e = d != null ? Current?.Get(d.Id) : null;
            if (e == null) return string.Empty;
            string village = e.Village == null ? string.Empty
                : "\n" + Translations.T("Its new village: {0} of {1} homes started, {2} households moved in, {3} spent.",
                    e.Village.HomesStarted, e.Village.HomesWanted, e.Village.Rehoused, Core.Setup.DisplayUnits.Money(e.Village.SpentCents / 100.0));
            return StageText(e) + village;
        }

        static string StageText(DamClearingEntry e)
        {
            return e.Stage switch
            {
                DamClearingStage.Waiting => Translations.T("Its land is cleared once the wall stands; the reservoir fills after that."),
                DamClearingStage.Clearing => Translations.T("Clearing the land below the reservoir: {0} households resettled, {1} buildings down. It fills once everyone has been rehoused.",
                    e.Resettled, e.BuildingsLost),
                _ => Translations.T("Drowned: {0} buildings, {1} roads and railways, {2} utility facilities, {3} farm fields; {4} households resettled.",
                    e.BuildingsLost, e.RoadsLost, e.FacilitiesLost, e.FieldsLost, e.Resettled),
            };
        }

        // ------------------------------------------------------------------ saving

        public static void Write(System.IO.BinaryWriter w) => (Current ?? new DamClearingBook()).Write(w);

        public static void Read(System.IO.BinaryReader r)
        {
            Reset();
            DamClearingBook book = Current ?? new DamClearingBook();
            book.Read(r);
            DamWorks works = DamSession.Current;
            if (works == null) return;
            foreach (Dam d in works.Dams) d.HoldFilling = !book.MayFill(d.Id);
        }

        /// <summary>Forget the clearing (a new game, tests).</summary>
        public static void Reset()
        {
            s_Book = null;
            s_Map = null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// The clearing of the reservoirs' land (issue #399, <see cref="DamClearing"/>):
    /// which dams wait for their land to be cleared, who has been paid a
    /// resettlement grant, what has gone under. After the dams (158). A save
    /// without it (from before #399) has none: its dams fill freely.
    /// </summary>
    [SaveSection]
    public sealed class DamClearingSaveSection : SaveSection
    {
        public override string Id => "utilities.dam-clearing";
        /// <summary>2: the rehousing wait's month and whether it ran out (#399's cap); version 1 saves read as not waiting yet (the format byte inside). 3: the drowned remains and farm fields (#583); older saves have none.</summary>
        public override int Version => 3;
        public override int Order => 159;

        public override void Write(SaveWriter w) => DamClearing.Write(w.Out);

        public override void Read(SaveReader r) => DamClearing.Read(r.In);

        public override void ReadMissing(SaveReader r) => DamClearing.Reset();
    }
}
