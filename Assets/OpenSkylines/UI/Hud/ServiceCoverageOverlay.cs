using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The service coverage map mode (issue #280): one service category at a
    /// time, how much of its buildings' effect reaches each place by travel
    /// time over the networks (<see cref="ServiceCoverageLayer"/>, a derived
    /// number layer), green where it is strong, nothing where no building
    /// reaches. The legend's last row moves on to the next category. Redrawn
    /// when the buildings, their staffing, the roads or the category change,
    /// at most once a second; it only reads the services.
    /// </summary>
    public static class ServiceCoverageOverlay
    {
        static readonly NumberRamp s_Ramp = NumberRamp.Goodness(high: 100f, low: 0f);

        static NumberLayer s_Layer;
        static MapLegend s_Legend;
        static int s_Category;
        static int s_LegendCategory = int.MinValue;
        static int s_LegendRegistry = int.MinValue;
        static ServiceCoverageMap s_BuiltMap;
        static int s_BuiltReach = int.MinValue;
        static int s_BuiltCategory = int.MinValue;
        static TerrainMap s_BuiltFor;
        static float s_BuiltAt = float.MinValue;
        static string s_Note = string.Empty;

        static bool Shown => s_Layer != null && TerrainRenderer.NumberOverlay == s_Layer && TerrainRenderer.Overlay == null;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "services", Name = "Service coverage", Icon = IconKind.Health,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Health, "Service coverage", () => Show(false), lens: "services");
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "services.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                Rebuild();
                TerrainRenderer.ShowNumbers(s_Layer, s_Ramp);
            }
            else if (Shown)
            {
                TerrainRenderer.HideNumbers(s_Layer);
            }

            Refresh();
        }

        static IReadOnlyList<ServiceCategory> Categories => ServiceRegistry.Current.Categories;

        static ServiceCategory Category => Categories.Count == 0 ? null : Categories[Mathf.Clamp(s_Category, 0, Categories.Count - 1)];

        static EntityManager? Entities()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return world != null && world.IsCreated ? world.EntityManager : (EntityManager?)null;
        }

        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            ServiceCoverageMap map = Coverage();
            int reach = (ServiceBuildings.Reach as TravelTimeReach)?.Revision ?? 0;
            bool changed = s_BuiltFor != MapSession.Current || s_BuiltCategory != s_Category || s_BuiltMap != map || s_BuiltReach != reach;
            if (changed && Time.realtimeSinceStartup - s_BuiltAt > 1f)
            {
                Rebuild();
                TerrainRenderer.ShowNumbers(s_Layer, s_Ramp);
            }

            if (s_LegendCategory != s_Category || s_LegendRegistry != ServiceRegistry.Current.Version)
            {
                s_LegendCategory = s_Category;
                s_LegendRegistry = ServiceRegistry.Current.Version;
                s_Legend.SetEntries(Entries());
            }

            s_Legend.SetNote(s_Note);
            s_Legend.Refresh();
        }

        static ServiceCoverageMap Coverage()
        {
            EntityManager? em = Entities();
            if (!em.HasValue) return null;

            // Only read: before the services have run there is nothing to show, and the HUD makes no entities.
            using EntityQuery q = em.Value.CreateEntityQuery(typeof(ServiceCoverageState));
            return q.IsEmpty ? null : ServiceBuildings.Coverage(em.Value);
        }

        /// <summary>Paints the picked category into the layer and words the note.</summary>
        static void Rebuild()
        {
            TerrainMap terrain = MapSession.Current;
            s_Layer = terrain.NumberLayers.GetOrCreateMetres(ServiceCoverageLayer.LayerName, NumberLayerKind.Derived, cellMetres: 32f, baseline: 0f, min: 0f, max: 100f);
            ServiceCoverageMap map = Coverage();
            ServiceCategory category = Category;
            int buildings = category == null ? 0 : ServiceCoverageLayer.Paint(s_Layer, map, category.Id);
            if (category == null) s_Layer.Clear();

            s_BuiltFor = terrain;
            s_BuiltMap = map;
            s_BuiltReach = (ServiceBuildings.Reach as TravelTimeReach)?.Revision ?? 0;
            s_BuiltCategory = s_Category;
            s_BuiltAt = Time.realtimeSinceStartup;
            s_Note = Note(map, category, buildings);
        }

        static string Note(ServiceCoverageMap map, ServiceCategory category, int buildings)
        {
            if (category == null) return Translations.T("No public services are declared by the loaded packages.");
            if (buildings == 0) return Translations.T("Nothing open for {0} yet.", Translations.T(category.Name));
            EntityManager? em = Entities();
            if (!em.HasValue) return string.Empty;
            List<ServiceSite> sites = ServiceMonthSystem.Sites(em.Value);
            if (sites.Count == 0) return Translations.T("No households yet.");
            int share = ServiceCoverageLayer.ServedShareBp(map, sites, category.Id);
            return Translations.T("{1}: {0} % of households are served.", (share + 50) / 100, Translations.T(category.Name));
        }

        static IEnumerable<MapLegend.Entry> Entries()
        {
            foreach (MapLegend.Entry e in NumberLegend.Entries(s_Ramp, v => Translations.T("{0} % of full effect", Mathf.RoundToInt(v)), rows: 3,
                hiddenName: Translations.T("Out of reach")))
            {
                yield return e;
            }

            ServiceCategory category = Category;
            if (category == null || Categories.Count < 2) yield break;

            // What the map shows; a click moves on to the next category.
            yield return new MapLegend.Entry
            {
                Colour = new Color(0, 0, 0, 0),
                Name = Translations.T("Showing: {0} (click for the next)", Translations.T(category.Name)),
                IsPicked = () => false,
                Pick = () => s_Category = (Mathf.Clamp(s_Category, 0, Categories.Count - 1) + 1) % Categories.Count,
            };
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Layer = null;
            s_Legend = null;
            s_Category = 0;
            s_LegendCategory = int.MinValue;
            s_LegendRegistry = int.MinValue;
            s_BuiltMap = null;
            s_BuiltReach = int.MinValue;
            s_BuiltCategory = int.MinValue;
            s_BuiltFor = null;
            s_BuiltAt = float.MinValue;
            s_Note = string.Empty;
        }
#endif
    }
}
