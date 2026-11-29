using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Zoning
{
    /// <summary>
    /// Private building sites working through the economy (issue #276): once
    /// a calendar day every site under way buys a day of building work from
    /// local building firms or builders from outside
    /// (<see cref="EconomyWorld.WorkSites"/>), who hire from the labour market
    /// and buy materials. The share of the day's work nobody could do (no
    /// builders free, materials short) pauses the site for that share of a
    /// day: its start and end both move on, like the weather's delays
    /// (<see cref="ConstructionSystem.DelayForWeather"/>), so it finishes
    /// later. Only saved times change, sites go in persistent-id order, and
    /// the firms and goods are the saved economy's, so a loaded game replays
    /// the same. Without an economy, or with the instant-construction cheat,
    /// sites are not held up.
    /// </summary>
    public static class PrivateConstructionWork
    {
        static readonly List<SiteWorkOrder> s_Orders = new List<SiteWorkOrder>();
        static readonly List<Entity> s_Sites = new List<Entity>();

        /// <summary>The day's work for every site under way; call on the first tick of each calendar day.</summary>
        public static void Day(EntityManager em, in SimClock clock)
        {
            EconomyWorld world = EconomySession.Current;
            if (world == null || GameSetup.Current.Has(Cheats.InstantConstruction)) return;

            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<UnderConstruction>(),
                ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<UnderConstruction> sites = query.ToComponentDataArray<UnderConstruction>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);

            s_Orders.Clear();
            s_Sites.Clear();
            var order = new List<int>(entities.Length);
            for (int i = 0; i < entities.Length; i++)
            {
                UnderConstruction s = sites[i];
                if (s.StartMs > clock.CalendarMs || s.EndMs <= clock.CalendarMs) continue;
                order.Add(i);
            }

            // Persistent ids, not chunk order, so every machine and every reload buys in the same order.
            order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));
            foreach (int i in order)
            {
                Building b = buildings[i];
                UnderConstruction s = sites[i];
                s_Sites.Add(entities[i]);
                s_Orders.Add(new SiteWorkOrder
                {
                    SiteId = ids[i].Value,
                    Position = new MapPoint((int)math.round(b.Footprint.Centre.x), (int)math.round(b.Footprint.Centre.y)),
                    FloorAreaM2 = (int)math.round(b.FloorArea + b.BasementArea),
                    // A faster construction speed (#633) makes the site shorter, not its day's work heavier: the day's
                    // purchase goes by the building's realistic days, or local builders could never keep up.
                    BuildDays = (int)math.max(math.max(1L, b.BuildDays),
                        (s.EndMs - s.StartMs + Core.Calendar.GameCalendar.MsPerDay / 2) / Core.Calendar.GameCalendar.MsPerDay),
                });
            }

            var done = new int[s_Orders.Count];
            world.WorkSites(s_Orders, done);
            for (int n = 0; n < s_Sites.Count; n++)
            {
                long lost = (1000L - math.clamp(done[n], 0, 1000)) * Core.Calendar.GameCalendar.MsPerDay / 1000L;
                if (lost <= 0) continue;
                UnderConstruction s = em.GetComponentData<UnderConstruction>(s_Sites[n]);
                s.StartMs += lost;
                s.EndMs += lost;
                em.SetComponentData(s_Sites[n], s);
            }
        }
    }
}
