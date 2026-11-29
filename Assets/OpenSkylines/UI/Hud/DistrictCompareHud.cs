using System;
using System.Collections.Generic;
using System.Text;
using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Services;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The district comparison (issue #671, <see cref="DistrictComparison"/>),
    /// opened from the district panel: a table of every district and the whole
    /// municipality with residents, happiness, crime, land value and service
    /// coverage. A column's heading sorts by it; the best and worst of each
    /// are coloured; a district's name picks it. Read-only.
    /// </summary>
    public static class DistrictCompareHud
    {
        const long RefreshMs = 5000;

        static readonly (DistrictMeasure measure, string english)[] s_Columns =
        {
            (DistrictMeasure.Residents, Translations.Mark("Residents")),
            (DistrictMeasure.Happiness, Translations.Mark("Happiness")),
            (DistrictMeasure.Crime, Translations.Mark("Crime")),
            (DistrictMeasure.LandValue, Translations.Mark("Land value")),
            (DistrictMeasure.Coverage, Translations.Mark("Service coverage")),
        };

        static PanelFrame s_Frame;
        static DistrictMeasure s_SortBy;
        static Action<byte> s_Pick;

        /// <summary>Hosts the window with the HUD, closed; <paramref name="pick"/> picks a district by number.</summary>
        public static void Register(Action<byte> pick)
        {
            s_Pick = pick;
            if (s_Frame == null)
            {
                s_Frame = new PanelFrame("district_compare", HudSlot.Manage, IconKind.District, "Compare districts");
                s_Frame.Root.AddToClassList("os-compare-frame");
                s_Frame.Root.schedule.Execute(() => { if (s_Frame.IsOpen) Fill(); }).Every(RefreshMs);
            }

            s_Frame.Close();
            HudRegistry.Register(new HudPanel { Id = "districts.compare", Root = s_Frame.Root });
        }

        public static void Toggle()
        {
            if (s_Frame == null) return;
            if (s_Frame.IsOpen)
            {
                s_Frame.Close();
                return;
            }

            Fill();
            s_Frame.Open();
        }

        /// <summary>Counts the city by district; the services in the registry's order. A pass over every household and building.</summary>
        static DistrictComparison Count(EntityManager em, TerrainMap map, IReadOnlyList<ServiceCategory> services)
        {
            var comparison = new DistrictComparison(services.Count);
            using (EntityQuery households = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>()))
            using (NativeArray<Entity> entities = households.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.IsHomeless) continue;
                    comparison.AddHousehold(DistrictLayer.At(map, h.HomePosition.xz), em.GetBuffer<Person>(e, true).Length, h.Satisfaction,
                        CrimeSession.At(h.HomePosition.x, h.HomePosition.z));
                }
            }

            NumberLayer landValue = map.NumberLayers.Get(LandValue.LayerName);
            if (landValue != null)
            {
                using EntityQuery buildings = em.CreateEntityQuery(new EntityQueryDesc
                {
                    All = new[] { ComponentType.ReadOnly<Building>() },
                    None = new[] { ComponentType.ReadOnly<UnderDemolition>() },
                });
                using NativeArray<Building> all = buildings.ToComponentDataArray<Building>(Allocator.Temp);
                foreach (Building b in all)
                {
                    float2 at = b.Footprint.Centre;
                    comparison.AddLandValue(DistrictLayer.At(map, at), landValue.Sample(at.x, at.y));
                }
            }

            // Only read: before the services have run there is no coverage, and the HUD makes no entities.
            using EntityQuery state = em.CreateEntityQuery(typeof(ServiceCoverageState));
            if (state.IsEmpty) return comparison;
            ServiceCoverageMap coverage = ServiceBuildings.Coverage(em);
            if (coverage == null) return comparison;
            foreach (ServiceSite site in ServiceMonthSystem.Sites(em))
            {
                byte district = DistrictLayer.At(map, new float2(site.X, site.Z));
                for (int i = 0; i < services.Count; i++)
                {
                    comparison.AddService(district, i, site.Households, coverage.ServedBy(site.X, site.Z, services[i].Id) != 0);
                }
            }

            return comparison;
        }

        static void Fill()
        {
            s_Frame.ClearBody();
            VisualElement body = s_Frame.Body;
            World world = World.DefaultGameObjectInjectionWorld;
            TerrainMap map = MapSession.Current;
            if (world == null || !world.IsCreated || map == null) return;
            if (map.Districts.Count == 0)
            {
                body.Add(Ui.Text("Draw districts to compare them.", "os-note", "os-wrap"));
                return;
            }

            IReadOnlyList<ServiceCategory> services = ServiceRegistry.Current.Categories;
            DistrictComparison comparison = Count(world.EntityManager, map, services);
            var rows = new List<DistrictRow>();
            foreach (District d in map.Districts.All) rows.Add(comparison.Row(d.Id, d.Name));
            DistrictComparison.Sort(rows, s_SortBy);

            var head = Ui.Box("os-row", "os-compare-row");
            head.Add(Ui.Text("District", "os-compare-name"));
            foreach ((DistrictMeasure measure, string english) in s_Columns)
            {
                DistrictMeasure by = measure;
                var button = Ui.Button(english, () =>
                {
                    s_SortBy = by;
                    Fill();
                }, "os-compare-head", "os-quiet");
                button.SetSelected(s_SortBy == by);
                head.Add(button);
            }

            body.Add(head);
            foreach (DistrictRow row in rows) body.Add(Line(row, rows, comparison, services, true));
            body.Add(Line(comparison.Total(Translations.T("The whole municipality")), rows, comparison, services, false));
            body.Add(Ui.Text("Click a heading to sort by it. Green is the best district, red the worst. Happiness and crime are out of 100, counted where people live; land value where the buildings stand; coverage is the share of households served, averaged over the services that reach any home.",
                "os-note", "os-wrap"));
        }

        static VisualElement Line(DistrictRow row, List<DistrictRow> districts, DistrictComparison comparison, IReadOnlyList<ServiceCategory> services, bool district)
        {
            var line = Ui.Box("os-row", "os-compare-row");
            if (district)
            {
                byte id = row.Id;
                var name = new Button(() => s_Pick?.Invoke(id)) { text = row.Name };
                name.AddToClassList("os-quiet");
                name.AddToClassList("os-compare-name");
                line.Add(name);
            }
            else
            {
                line.Add(Ui.Raw(row.Name, "os-compare-name", "os-wrap"));
            }

            foreach ((DistrictMeasure measure, string _) in s_Columns)
            {
                var cell = Ui.Raw(Value(row, measure), "os-compare-cell");
                if (district)
                {
                    (byte best, byte worst) = DistrictComparison.Extremes(districts, measure);
                    cell.EnableInClassList("os-compare-best", best == row.Id);
                    cell.EnableInClassList("os-compare-worst", worst == row.Id);
                }

                if (measure == DistrictMeasure.Coverage) cell.tooltip = PerService(row, comparison, services);
                line.Add(cell);
            }

            return line;
        }

        static string Value(DistrictRow row, DistrictMeasure measure)
        {
            double v = row[measure];
            if (double.IsNaN(v)) return "–";
            return measure switch
            {
                DistrictMeasure.Residents => DisplayUnits.Count(row.Residents),
                DistrictMeasure.LandValue => DisplayUnits.PricePerArea(v),
                DistrictMeasure.Coverage => DisplayUnits.Permille((int)Math.Round(v * 1000)),
                _ => Mathf.RoundToInt((float)v).ToString(Translations.Culture),
            };
        }

        /// <summary>Coverage's tooltip: a line per service counted.</summary>
        static string PerService(DistrictRow row, DistrictComparison comparison, IReadOnlyList<ServiceCategory> services)
        {
            var text = new StringBuilder();
            for (int i = 0; i < services.Count; i++)
            {
                if (!comparison.Counts(i) || double.IsNaN(row.ByService[i])) continue;
                if (text.Length > 0) text.Append('\n');
                text.Append(Translations.T("{0}: {1}", Translations.T(services[i].Name), DisplayUnits.Permille((int)Math.Round(row.ByService[i] * 1000))));
            }

            return text.ToString();
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Frame = null;
            s_SortBy = DistrictMeasure.Residents;
            s_Pick = null;
        }
#endif
    }
}
