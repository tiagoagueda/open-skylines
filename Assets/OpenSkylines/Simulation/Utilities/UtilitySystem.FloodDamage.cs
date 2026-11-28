using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Flood damage charged (issue #241), after the water on the streets has
    /// moved on at each solve (<see cref="FloodDamage"/>, <see cref="FloodDamageSession"/>):
    /// <list type="bullet">
    /// <item>Water gets into a building from the street in front of it (above
    /// its doorstep) or through a roof whose drain cannot take the rain. The
    /// households living in a flooded home share its repairs; the firm in
    /// flooded premises pays them, and works less until they are done
    /// (<see cref="FirmOutages"/>); the city pays for its public buildings.
    /// Cars in a flooded basement car park are charged with the building.</item>
    /// <item>Streets under 10 cm of water or more are damaged; the city pays.</item>
    /// <item>Each flood is charged by the deepest water it reached; the repair
    /// runs on after the water goes down. The player hears when a flood begins
    /// to do damage and what it cost once the water is gone.</item>
    /// </list>
    /// Surface water only: groundwater rising into basements and tunnels (#234)
    /// is its own model, which can charge with the same <see cref="FloodDamage"/> curves.
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>Budget lines the city's flood repairs are booked on.</summary>
        public const string FloodBuildingsLine = "flood:buildings", FloodRoadsLine = "flood:roads";

        void StepFloodDamage(EntityManager em, long now, NativeArray<Entity> consumerEntities, NativeArray<UtilityConsumer> consumers,
            DrainageOutcome d, Dictionary<Entity, long> streetDepths)
        {
            Dictionary<Entity, FloodDamageRecord> buildings = FloodDamageSession.Buildings;
            Dictionary<Entity, FloodDamageRecord> roads = FloodDamageSession.Roads;
            var step = new FloodLosses();
            bool wet = false, changed = false;
            float3? where = null;
            Dictionary<Entity, List<int>> householdsByHome = null;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            NumberLayer floodDepth = FloodDepthSession.Update();   // flood water on the ground (#123)

            // A coastal flood's warning (issue #345): people warned in time saved part of what was in their buildings.
            int savedPermille = OpenSkylines.Simulation.Disasters.CoastalFloodSession.SavedPermille();

            // ---- buildings
            var seen = new HashSet<Entity>();
            for (int i = 0; i < consumers.Length; i++)
            {
                Entity e = consumerEntities[i];
                UtilityConsumer c = consumers[i];
                seen.Add(e);

                long streetMm = 0, streetGroundMm = 0;
                int s = d.FrontStreet != null ? d.FrontStreet[i] : -1;
                if (s >= 0)
                {
                    StreetRain street = d.Streets[s];
                    streetMm = streetDepths.TryGetValue(street.Segment, out long um) ? um / 1000 : 0;
                    streetGroundMm = (street.StartGroundMm + street.EndGroundMm) / 2;
                }

                // The ground floor: the building's own level, or the ground under a stand-in block.
                long inside = 0;
                bool fromStreet = false;
                if (streetMm > 0 || d.BuildingFlooded[i])
                {
                    long floorMm = math.max(Millimetres(c.Position), (long)math.round(c.Position.y * 1000f));
                    inside = FloodDamage.InsideDepthMm(streetGroundMm, streetMm, floorMm, d.BuildingFlooded[i]);
                    fromStreet = FloodDamage.InsideDepthMm(streetGroundMm, streetMm, floorMm, false) > 0;
                }

                // Flood water standing over the doorstep gets in: the flood depth raster (#123: river floods #344,
                // high waters, coastal floods) and a dam break's flood wave (#401).
                float wave = DamSafetySession.WaveSurfaceAt(c.Position.x, c.Position.z);
                float raster = FloodDepthSession.SurfaceAt(floodDepth, c.Position.x, c.Position.z);
                if (float.IsNaN(wave) || raster > wave) wave = raster;
                if (!float.IsNaN(wave))
                {
                    long floorMm = math.max(Millimetres(c.Position), (long)math.round(c.Position.y * 1000f));
                    long waveIn = (long)math.round(wave * 1000f) - floorMm - FloodDamage.DoorstepMm;
                    if (waveIn > inside)
                    {
                        inside = waveIn;
                        fromStreet = true;
                    }
                }

                bool had = buildings.TryGetValue(e, out FloodDamageRecord record);
                if (!had && inside <= 0)
                {
                    continue;
                }

                bool isBuilding = em.HasComponent<Building>(e);
                Building b = isBuilding ? em.GetComponentData<Building>(e) : default;
                long area = isBuilding ? (long)math.max(1f, b.Footprint.Area) : RoofAreaM2(c);
                bool first = record.ChargedDepthMm == 0;
                DamageUse use = UseOf(c.Category);
                FloodCharge charge = FloodDamage.Step(ref record, use, area, inside, now, isBuilding ? b.ParkingUnderground : 0, fromStreet, savedPermille);
                if (FloodDamage.Keep(record, now))
                {
                    buildings[e] = record;
                }
                else
                {
                    buildings.Remove(e);
                    changed = true;
                }

                wet |= record.Wet;
                if (charge.TotalCents <= 0)
                {
                    continue;
                }

                changed = true;
                where ??= c.Position;
                if (first) step.Buildings++;
                step.Vehicles += charge.Vehicles;
                long cents = charge.TotalCents;
                if (use == DamageUse.Public)
                {
                    budget?.Pay(FloodBuildingsLine, cents);
                    step.CityCents += cents;
                }
                else if (use == DamageUse.Homes && isBuilding)
                {
                    householdsByHome ??= HouseholdsByHome(em);
                    ChargeHouseholds(householdsByHome.TryGetValue(e, out List<int> ids) ? ids : null, cents, ref step);
                }
                else if (isBuilding && em.HasComponent<FirmSiteSlot>(e)
                         && EconomySession.Current != null && EconomySession.Current.ChargeFloodRepairs(em.GetComponentData<FirmSiteSlot>(e).Id, cents))
                {
                    step.FirmCents += cents;
                }
                else
                {
                    step.UnpaidCents += cents;
                }
            }

            // Buildings demolished (or no longer on the networks) take their damage with them.
            List<Entity> gone = null;
            foreach (Entity e in buildings.Keys)
            {
                if (!seen.Contains(e)) (gone ??= new List<Entity>()).Add(e);
            }

            if (gone != null)
            {
                foreach (Entity e in gone) buildings.Remove(e);
                changed = true;
            }

            // ---- streets
            var streets = new HashSet<Entity>();
            foreach (StreetRain street in d.Streets)
            {
                streets.Add(street.Segment);
                long depthMm = streetDepths.TryGetValue(street.Segment, out long um) ? um / 1000 : 0;
                float streetWave = DamSafetySession.WaveSurfaceAt(street.Middle.x, street.Middle.z);   // a dam break's wave (#401)
                if (!float.IsNaN(streetWave)) depthMm = math.max(depthMm, (long)math.round((streetWave - street.Middle.y) * 1000f));
                depthMm = math.max(depthMm, FloodDepthSession.DepthOverMm(floodDepth, street.Middle));   // the flood depth raster (#123)
                bool had = roads.TryGetValue(street.Segment, out FloodDamageRecord record);
                if (!had && depthMm < FloodDamage.RoadDamageFromMm)
                {
                    continue;
                }

                bool first = record.ChargedDepthMm == 0;
                FloodCharge charge = FloodDamage.Step(ref record, DamageUse.Road, street.AreaM2, depthMm, now);
                if (FloodDamage.Keep(record, now))
                {
                    roads[street.Segment] = record;
                }
                else
                {
                    roads.Remove(street.Segment);
                    changed = true;
                }

                wet |= record.Wet;
                if (charge.TotalCents > 0)
                {
                    changed = true;
                    where ??= street.Middle;
                    if (first) step.Streets++;
                    budget?.Pay(FloodRoadsLine, charge.TotalCents);
                    step.CityCents += charge.TotalCents;
                }
            }

            gone = null;
            foreach (Entity e in roads.Keys)
            {
                if (!streets.Contains(e)) (gone ??= new List<Entity>()).Add(e);
            }

            if (gone != null)
            {
                foreach (Entity e in gone) roads.Remove(e);
                changed = true;
            }

            if (changed)
            {
                FloodDamageSession.Revision++;
            }

            NotifyFloodDamage(now, step, wet, where);
        }

        /// <summary>
        /// The flood depth raster and the streets (issue #123): the rain the
        /// drains left on each street goes into the raster along its line, and
        /// the raster's flood water over each street's carriageway and each
        /// junction goes to <see cref="StreetWater.SetFlood"/>, so traffic
        /// slows and closes lanes under a river flood, a high water or a dam
        /// break's wave as under the rain. Water under a bridge's deck stays off it.
        /// </summary>
        static void SetStreetFlood(EntityManager em, DrainageOutcome d, Dictionary<Entity, long> streetDepths)
        {
            var rain = new List<(float3 a, float3 b, float depthM)>();
            foreach (StreetRain street in d.Streets)
            {
                if (!streetDepths.TryGetValue(street.Segment, out long um) || um < StreetFlooding.DampMm * 1000L) continue;
                if (!em.HasComponent<OpenSkylines.Core.Roads.RoadNode>(street.Start) || !em.HasComponent<OpenSkylines.Core.Roads.RoadNode>(street.End)) continue;
                rain.Add((em.GetComponentData<OpenSkylines.Core.Roads.RoadNode>(street.Start).Position,
                    em.GetComponentData<OpenSkylines.Core.Roads.RoadNode>(street.End).Position, um / 1e6f));
            }

            FloodDepthSession.Rain.Set(rain);
            NumberLayer layer = FloodDepthSession.Update();
            if (layer == null || layer.IsEmpty)
            {
                StreetWater.SetFlood(null, null);
                return;
            }

            var segments = new Dictionary<Entity, int>();
            var junctions = new Dictionary<Entity, int>();
            void Junction(Entity node)
            {
                if (junctions.ContainsKey(node) || !em.HasComponent<OpenSkylines.Core.Roads.RoadNode>(node)) return;
                long mm = FloodDepthSession.DepthOverMm(layer, em.GetComponentData<OpenSkylines.Core.Roads.RoadNode>(node).Position);
                junctions[node] = (int)math.min(int.MaxValue, mm);
            }

            foreach (StreetRain street in d.Streets)
            {
                long mm = FloodDepthSession.DepthOverMm(layer, street.Middle);
                if (mm > 0) segments[street.Segment] = (int)math.min(int.MaxValue, mm);
                Junction(street.Start);
                Junction(street.End);
            }

            StreetWater.SetFlood(segments, junctions);
        }

        static DamageUse UseOf(ConsumerCategory category) => category switch
        {
            ConsumerCategory.Residential => DamageUse.Homes,
            ConsumerCategory.Public => DamageUse.Public,
            ConsumerCategory.Industrial => DamageUse.Industry,
            _ => DamageUse.Commercial,
        };

        /// <summary>The households living in each building, by id, in id order.</summary>
        static Dictionary<Entity, List<int>> HouseholdsByHome(EntityManager em)
        {
            var byHome = new Dictionary<Entity, List<int>>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>());
            using NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp);
            foreach (Household h in households)
            {
                if (h.HomeBuilding == Entity.Null) continue;
                if (!byHome.TryGetValue(h.HomeBuilding, out List<int> ids)) byHome[h.HomeBuilding] = ids = new List<int>();
                ids.Add((int)h.Id);
            }

            foreach (List<int> ids in byHome.Values) ids.Sort();
            return byHome;
        }

        /// <summary>
        /// The households of a flooded home share its repairs equally (the
        /// first of them pays the odd cents); a share a household cannot
        /// afford, and the repairs of an empty home, are lost to owners the
        /// game does not keep.
        /// </summary>
        static void ChargeHouseholds(List<int> households, long cents, ref FloodLosses step)
        {
            IHouseholdDirectory directory = EconomySession.Services?.Households;
            if (households == null || households.Count == 0 || directory == null)
            {
                step.UnpaidCents += cents;
                return;
            }

            long share = cents / households.Count;
            for (int k = 0; k < households.Count; k++)
            {
                long due = k == 0 ? cents - share * (households.Count - 1) : share;
                if (due <= 0) continue;
                if (directory.TryDebit(households[k], due, MoneyReason.FloodRepair)) step.HouseholdCents += due;
                else step.UnpaidCents += due;
            }
        }

        /// <summary>
        /// Tells the player when a flood begins to do damage, and what it cost
        /// once the water has gone from every building and street. The flood's
        /// tally is kept until the next begins.
        /// </summary>
        static void NotifyFloodDamage(long now, in FloodLosses step, bool wet, float3? where)
        {
            ref FloodLosses flood = ref FloodDamageSession.Event;
            if (step.TotalCents > 0)
            {
                if (!FloodDamageSession.Active)
                {
                    flood = default;
                    FloodDamageSession.Active = true;
                    NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Flood damage"),
                        Translations.T("Water is getting into buildings and damaging streets. Owners, firms and the city pay the repairs; firms in flooded premises work less until they are done."),
                        where);
                }

                flood.Add(step);
                FloodDamageSession.Total.Add(step);
            }

            if (FloodDamageSession.Active && !wet)
            {
                FloodDamageSession.Active = false;
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("The flood has gone down"),
                    Translations.T("It damaged {0} buildings, {1} streets and {2} cars: {3} of repairs, {4} of them paid by the city.",
                        flood.Buildings, flood.Streets, flood.Vehicles, MunicipalBudget.Money(flood.TotalCents), MunicipalBudget.Money(flood.CityCents)));
            }
        }
    }
}
