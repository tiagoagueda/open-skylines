using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The emergency response time map mode (issue #741): each district painted
    /// by how long, on average, the first vehicle took to reach its latest
    /// emergency calls (<see cref="ResponseLog"/>), for all services or one at
    /// a time (the legend's last row moves on). Districts with no answered call
    /// and land in none are left bare. Only reads the services.
    /// </summary>
    public static class ResponseTimeOverlay
    {
        const string LayerName = "response-times";

        /// <summary>Minutes at the red end of the ramp.</summary>
        const float WorstMinutes = 16f;

        static readonly NumberRamp s_Ramp = NumberRamp.Intensity(high: WorstMinutes, low: 0f);

        static NumberLayer s_Layer;
        static MapLegend s_Legend;
        static string s_Category;
        static string s_Built;
        static string s_LegendFor;
        static float s_BuiltAt = float.MinValue;
        static string s_Note = string.Empty;
        static ResponseReport s_Report;

        static bool Shown => s_Layer != null && TerrainRenderer.NumberOverlay == s_Layer && TerrainRenderer.Overlay == null;

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "response-times", Name = "Emergency response times", Icon = IconKind.Clock,
                IsShown = () => Shown,
                Show = Show,
            });

            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Clock, "Emergency response times", () => Show(false), lens: "response-times");
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "response-times.legend", Root = s_Legend.Root });
        }

        /// <summary>The district a call's place is in, 0 for none; shared with the statistics.</summary>
        public static int DistrictAt(TerrainMap map, float x, float z)
        {
            byte value = map.DistrictCells.At(new float2(x, z));
            return map.Districts.Contains(value) ? value : DistrictSet.None;
        }

        /// <summary>A service category's name, translated.</summary>
        public static string CategoryName(string id)
        {
            ServiceCategory category = ServiceRegistry.Current.FindCategory(id);
            return category == null ? id : Translations.T(category.Name);
        }

        static ServiceDispatcher Dispatcher() => ServiceDispatchSystem.Of(World.DefaultGameObjectInjectionWorld);

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                Rebuild(Signature());
                TerrainRenderer.ShowNumbers(s_Layer, s_Ramp);
            }
            else if (Shown)
            {
                TerrainRenderer.HideNumbers(s_Layer);
            }

            Refresh();
        }

        static string Signature()
        {
            TerrainMap map = MapSession.Current;
            return (Dispatcher()?.Responses.Revision ?? 0) + "/" + map.Districts.Revision + "/" + map.DistrictCells.Revision + "/" + s_Category
                   + "/" + ServiceRegistry.Current.Version;
        }

        static void Refresh()
        {
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            string now = Signature();
            if (now != s_Built && Time.realtimeSinceStartup - s_BuiltAt > 1f)
            {
                Rebuild(now);
                TerrainRenderer.ShowNumbers(s_Layer, s_Ramp);
            }

            if (s_LegendFor != s_Built)
            {
                s_LegendFor = s_Built;
                s_Legend.SetEntries(Entries().ToList());
            }

            s_Legend.SetNote(s_Note);
            s_Legend.Refresh();
        }

        static void Rebuild(string signature)
        {
            TerrainMap map = MapSession.Current;
            s_Layer = map.NumberLayers.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, cellMetres: 32f, baseline: 0f, min: 0f, max: 600f);
            ServiceDispatcher dispatcher = Dispatcher();
            s_Report = ResponseReport.Of(dispatcher?.Responses.Samples, (x, z) => DistrictAt(map, x, z));
            if (s_Category != null && !s_Report.Categories.Contains(s_Category)) s_Category = null;

            var minutes = new float[256];
            bool any = false;
            foreach (District d in map.Districts.All)
            {
                ResponseFigures f = s_Report.Of(d.Id, s_Category);
                if (f.Answered == 0) continue;
                minutes[d.Id] = (float)f.MeanMinutes;
                any = true;
            }

            if (any) s_Layer.Fill((x, z) => minutes[DistrictAt(map, x, z)]);
            else s_Layer.Clear();

            s_Built = signature;
            s_BuiltAt = Time.realtimeSinceStartup;
            s_Note = Note(map);
        }

        static string Note(TerrainMap map)
        {
            ResponseFigures all = s_Report.Of(ResponseReport.Everywhere, s_Category);
            if (all.Calls == 0) return Translations.T("No emergency calls yet.");
            string line = Translations.T("Whole city: {0} min on average; calls answered: {1}; no vehicle came: {2}.",
                DisplayUnits.Number(all.MeanMinutes, "0.#"), DisplayUnits.Count(all.Answered), DisplayUnits.Count(all.Unanswered));
            return map.Districts.Count == 0 ? line + "\n" + Translations.T("Draw districts to compare them on the map.") : line;
        }

        static IEnumerable<MapLegend.Entry> Entries()
        {
            foreach (MapLegend.Entry e in NumberLegend.Entries(s_Ramp, v => Translations.T("{0} min", Mathf.RoundToInt(v)), rows: 4,
                hiddenName: Translations.T("No answered call, or no district")))
            {
                yield return e;
            }

            List<string> categories = s_Report?.Categories.ToList();
            if (categories == null || categories.Count == 0) yield break;

            // What the map shows; a click moves on: all services, then each in turn.
            yield return new MapLegend.Entry
            {
                Colour = new Color(0, 0, 0, 0),
                Name = Translations.T("Showing: {0} (click for the next)", s_Category == null ? Translations.T("All services") : CategoryName(s_Category)),
                IsPicked = () => false,
                Pick = () =>
                {
                    int next = s_Category == null ? 0 : categories.IndexOf(s_Category) + 1;
                    s_Category = next < categories.Count ? categories[next] : null;
                },
            };
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Layer = null;
            s_Legend = null;
            s_Category = null;
            s_Built = null;
            s_LegendFor = null;
            s_BuiltAt = float.MinValue;
            s_Note = string.Empty;
            s_Report = null;
        }
#endif
    }
}
