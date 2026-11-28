using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>The singleton that holds the municipality's social housing stock (issue #267).</summary>
    public struct SocialHousingStock : IComponentData
    {
    }

    /// <summary>One building in the social housing stock, by its home number (<see cref="HomeIds.ForBuilding"/>), so it names the same building across saves.</summary>
    [InternalBufferCapacity(0)]
    public struct SocialHome : IBufferElementData
    {
        public int HomeId;
    }

    /// <summary>
    /// The municipality's social housing stock (issue #267): which zoned
    /// buildings' homes are municipal, let by the rules of
    /// <see cref="SocialHousingRules"/>. Taking a building in or giving it back
    /// goes through these; the housing market (<see cref="ZonedHousingMarket"/>)
    /// reads the stock whenever <see cref="Revision"/> changes. Kept in home
    /// number order, so it is deterministic.
    /// </summary>
    public static class SocialHousingOps
    {
        static uint s_Revision = 1;

        /// <summary>Changes whenever any stock changes or is loaded (never repeats within a run), for the market's cache.</summary>
        public static uint Revision => s_Revision;

        internal static void Touch() => s_Revision++;

        /// <summary>The stock's singleton, created if the world has none.</summary>
        public static Entity Ensure(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SocialHousingStock));
            if (query.TryGetSingletonEntity<SocialHousingStock>(out Entity existing))
            {
                return existing;
            }

            Entity e = em.CreateEntity(typeof(SocialHousingStock));
            em.SetName(e, "SocialHousing"); // i18n-ignore: entity name for the debugger
            em.AddBuffer<SocialHome>(e);
            return e;
        }

        /// <summary>The home numbers of the buildings in the stock, lowest first; empty when the world has no stock.</summary>
        public static void HomeNumbers(EntityManager em, List<int> into)
        {
            into.Clear();
            using EntityQuery query = em.CreateEntityQuery(typeof(SocialHousingStock));
            if (!query.TryGetSingletonEntity<SocialHousingStock>(out Entity e))
            {
                return;
            }

            DynamicBuffer<SocialHome> homes = em.GetBuffer<SocialHome>(e, true);
            for (int i = 0; i < homes.Length; i++) into.Add(homes[i].HomeId);
        }

        /// <summary>Whether a building's homes (by home number) are social housing.</summary>
        public static bool Contains(EntityManager em, int homeId)
        {
            var list = new List<int>();
            HomeNumbers(em, list);
            return list.BinarySearch(homeId) >= 0;
        }

        /// <summary>Adds a building's homes to the stock; false if they already are.</summary>
        public static bool Add(EntityManager em, int homeId)
        {
            DynamicBuffer<SocialHome> homes = em.GetBuffer<SocialHome>(Ensure(em));
            int at = 0;
            while (at < homes.Length && homes[at].HomeId < homeId) at++;
            if (at < homes.Length && homes[at].HomeId == homeId) return false;
            homes.Insert(at, new SocialHome { HomeId = homeId });
            Touch();
            return true;
        }

        /// <summary>Takes a building's homes out of the stock (its tenants stay, as private tenants); false if they were not in it.</summary>
        public static bool Remove(EntityManager em, int homeId)
        {
            DynamicBuffer<SocialHome> homes = em.GetBuffer<SocialHome>(Ensure(em));
            for (int i = 0; i < homes.Length; i++)
            {
                if (homes[i].HomeId != homeId) continue;
                homes.RemoveAt(i);
                Touch();
                return true;
            }

            return false;
        }

        /// <summary>
        /// Whether a building can be taken into social housing: finished, not
        /// being demolished, with homes and a home number. Null when it can,
        /// otherwise why not (marked for translation).
        /// </summary>
        public static string CheckBuilding(EntityManager em, Entity building, out int homeId, out Building b)
        {
            homeId = -1;
            b = default;
            if (building == Entity.Null || !em.Exists(building) || !em.HasComponent<Building>(building) || !em.HasComponent<PersistentId>(building))
            {
                return Translations.Mark("There is no building there.");
            }

            b = em.GetComponentData<Building>(building);
            if (em.HasComponent<UnderConstruction>(building)) return Translations.Mark("The building is not finished yet.");
            if (em.HasComponent<UnderDemolition>(building)) return Translations.Mark("The building is being demolished.");
            if (b.Homes <= 0) return Translations.Mark("The building has no homes.");
            homeId = HomeIds.ForBuilding(em.GetComponentData<PersistentId>(building).Value);
            return homeId < 0 ? Translations.Mark("There is no building there.") : null;
        }

        /// <summary>The building under a point (the one whose outline holds it, where plots overlap), or <see cref="Entity.Null"/>.</summary>
        public static Entity BuildingAt(EntityManager em, float2 point)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            Entity onPlot = Entity.Null;
            for (int i = 0; i < buildings.Length; i++)
            {
                if (!buildings[i].Plot.Contains(point)) continue;
                FootprintOutline outline = BuildingOutlines.Of(em, entities[i]);
                if (outline != null && outline.Contains(point.x, point.y)) return entities[i];
                if (onPlot == Entity.Null) onPlot = entities[i];
            }

            return onPlot;
        }

        /// <summary>The finished building whose home number this is, or <see cref="Entity.Null"/>.</summary>
        public static Entity BuildingOf(EntityManager em, int homeId)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < entities.Length; i++)
            {
                if (HomeIds.ForBuilding(ids[i].Value) == homeId) return entities[i];
            }

            return Entity.Null;
        }
    }

    /// <summary>
    /// The social housing stock in saved games (issue #267): the home numbers
    /// of the buildings in it, lowest first. Tenancies are the households'
    /// homes (<c>people.households</c>); rents follow from their incomes. A save
    /// without it opens with no social housing.
    /// </summary>
    [SaveSection]
    public sealed class SocialHousingSaveSection : SaveSection
    {
        public override string Id => "people.social-housing";
        public override int Version => 1;

        /// <summary>After the buildings (410), before the households (450).</summary>
        public override int Order => 440;

        public override void Write(SaveWriter w)
        {
            var homes = new List<int>();
            SocialHousingOps.HomeNumbers(w.EntityManager, homes);
            w.Out.Write(homes.Count);
            foreach (int id in homes) w.Out.Write(id);
        }

        public override void Read(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            int count = r.ReadCount(sizeof(int), what: "the social homes");
            var ids = new List<int>(count);
            for (int i = 0; i < count; i++) ids.Add(r.In.ReadInt32());
            ids.Sort();
            DynamicBuffer<SocialHome> homes = em.GetBuffer<SocialHome>(SocialHousingOps.Ensure(em));
            homes.Clear();
            foreach (int id in ids)
            {
                if (homes.Length == 0 || homes[homes.Length - 1].HomeId != id) homes.Add(new SocialHome { HomeId = id });
            }

            SocialHousingOps.Touch();
        }

        public override void ReadMissing(SaveReader r)
        {
            EntityManager em = r.EntityManager;
            using EntityQuery query = em.CreateEntityQuery(typeof(SocialHousingStock));
            if (query.TryGetSingletonEntity<SocialHousingStock>(out Entity e))
            {
                em.GetBuffer<SocialHome>(e).Clear();
            }

            SocialHousingOps.Touch();
        }
    }
}
