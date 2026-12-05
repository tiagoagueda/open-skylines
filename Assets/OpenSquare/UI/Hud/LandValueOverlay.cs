using System.Collections.Generic;
using System.Linq;
using OpenSquare.Core.Economy;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Terrain.Layers;
using OpenSquare.Presentation.Terrain;
using OpenSquare.Simulation.Zoning;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSquare.UI
{
    /// <summary>
    /// The land value map mode (issue #109): the derived <c>land-value</c>
    /// number layer (<see cref="LandValue"/>, € per m² of land) tinting the
    /// ground from pale to deep green, with a legend whose note gives the
    /// value where the camera looks. It only reads the layer: the simulation
    /// keeps it up to date (<c>LandValueSession</c>), so opening the map mode
    /// never changes what the city computes.
    /// </summary>
    public static class LandValueOverlay
    {
        static bool s_On;
        static MapLegend s_Legend;
        static NumberRamp s_Ramp;

        static NumberLayer Layer => MapSession.HasMap ? MapSession.Current.NumberLayers.Get(LandValue.LayerName) : null;

        /// <summary>Whether the map mode is up: switched on, and no other overlay has taken the ground since.</summary>
        static bool Shown =>
            s_On && TerrainRenderer.Overlay == null &&
            (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == LandValue.LayerName);

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "landvalue", Name = "Land value", Icon = IconKind.LandValue,
                IsShown = () => Shown,
                Show = Show,
            });

            // Ordinary plots in the middle of the ramp, the best at twice that.
            s_Ramp ??= NumberRamp.Goodness(high: 2f * LandValue.ReferenceEurosPerM2, low: 0f);
            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.LandValue, "Land value", () => Show(false), lens: "landvalue");
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, Label, rows: 5, hiddenName: Translations.T("No road near: not building land")));
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "landvalue.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_On = true;
                TerrainRenderer.Overlay = null;
                TerrainRenderer.HideNumbers();
                Draw();
            }
            else
            {
                bool wasShown = Shown;
                s_On = false;
                if (wasShown) TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        /// <summary>Tints the ground with the layer, once the simulation has made it.</summary>
        static void Draw()
        {
            NumberLayer layer = Layer;
            if (layer != null && TerrainRenderer.NumberOverlay != layer) TerrainRenderer.ShowNumbers(layer, s_Ramp);
        }

        /// <summary>Keeps the tint on the current layer (a load or a new map replaces it) and the note on where the camera looks.</summary>
        static void Refresh()
        {
            if (s_On && !Shown) s_On = false; // another map mode took the ground
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            Draw();
            s_Legend.SetNote(Note());
            s_Legend.Refresh();
        }

        static string Label(float euros) => DisplayUnits.PricePerArea(euros);

        static string Note()
        {
            NumberLayer layer = Layer;
            if (layer == null || layer.IsEmpty) return Translations.T("No building land yet. Land along roads gets a value from what is near it: services, parks, water and views raise it, noise and dirty air lower it.");
            float2 at = ViewCentre();
            float here = layer.Sample(at.x, at.y);
            if (!(here > 0f)) return Translations.T("Where the camera looks: no road near, so no building land.");
            string note = Translations.T("Where the camera looks: {0}, {1} of an ordinary plot. Rents and what developers pay follow it.",
                DisplayUnits.PricePerArea(here), DisplayUnits.Permille((int)math.round(here / LandValue.ReferenceEurosPerM2 * 1000f)));
            LandValueExplanation why = Why(at);
            if (why == null || why.Places == 0) return note;
            return note + "\n" + Translations.T("Main factors within {0}, as things stand now:", DisplayUnits.Length(AreaHalfMetres))
                + "\n" + FactorLines(why);
        }

        /// <summary>Half the side of the area the legend explains (issue #750), metres.</summary>
        const float AreaHalfMetres = 100f;

        /// <summary>The explanation is worked out again when the view moves this far, the map is rebuilt, or this long has passed.</summary>
        const float MovedMetres = 16f, AgainSeconds = 5f;

        static LandValueExplanation s_Why;
        static float2 s_WhyAt;
        static uint s_WhyRevision;
        static float s_WhyTime;

        static LandValueExplanation Why(float2 at)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return null;
            if (s_Why == null || s_WhyRevision != LandValueSession.Revision || math.distance(at, s_WhyAt) > MovedMetres
                || Time.unscaledTime - s_WhyTime > AgainSeconds)
            {
                s_Why = LandValueSession.Explain(world.EntityManager, at, AreaHalfMetres);
                s_WhyAt = at;
                s_WhyRevision = LandValueSession.Revision;
                s_WhyTime = Time.unscaledTime;
            }

            return s_Why;
        }

        /// <summary>The factors that weigh most, one a line; a line saying nothing stands out when none does.</summary>
        static string FactorLines(LandValueExplanation why)
        {
            List<LandValueFactor> main = why.Main();
            if (main.Count == 0) return Translations.T("Nothing near raises or lowers it much.");
            return string.Join("\n", main.Select(FactorText));
        }

        /// <summary>"Water in view: +25 %", for the legend and the building's card.</summary>
        public static string FactorText(LandValueFactor factor) => Translations.T("{0}: {1}", FactorName(factor),
            (factor.Permille > 0 ? "+" : "−") + DisplayUnits.Permille(math.abs(factor.Permille)));

        static string FactorName(LandValueFactor factor) => factor.Kind switch
        {
            LandValueFactorKind.Access => factor.Permille >= 0 ? Translations.T("Daily needs within a walk") : Translations.T("Few daily needs within a walk"),
            LandValueFactorKind.Services => Translations.T("Services and leisure nearby"),
            LandValueFactorKind.Parks => Translations.T("Parks and nature nearby"),
            LandValueFactorKind.Water => Translations.T("Water nearby"),
            LandValueFactorKind.View => Translations.T("A view from higher ground"),
            LandValueFactorKind.Trees => Translations.T("Tree cover"),
            LandValueFactorKind.Noise => Translations.T("Noise"),
            LandValueFactorKind.Air => Translations.T("Air pollution"),
            LandValueFactorKind.Crime => Translations.T("Crime"),
            LandValueFactorKind.Sewage => Translations.T("Sewage and floods"),
            LandValueFactorKind.Waste => Translations.T("Uncollected waste"),
            LandValueFactorKind.WasteFacility => Translations.T("A waste facility nearby"),
            LandValueFactorKind.Tanker => Translations.T("A tanker terminal's safety distance"),
            _ => factor.Permille >= 0 ? Translations.T("The city is short of space") : Translations.T("Space stands empty in the city"),
        };

        /// <summary>Where the camera looks on the ground.</summary>
        static float2 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null) return float2.zero;
            if (MapSession.HasMap && MapSession.Current.Raycast(camera.transform.position, camera.transform.forward, camera.farClipPlane, out float3 hit)) return hit.xz;
            return new float2(camera.transform.position.x, camera.transform.position.z);
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_On = false;
            s_Legend = null;
            s_Ramp = null;
            s_Why = null;
        }
#endif
    }
}
