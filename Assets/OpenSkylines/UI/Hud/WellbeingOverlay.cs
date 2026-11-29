using System.Text;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.People;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The wellbeing map mode (issue #126): the derived <c>wellbeing</c>
    /// number layer (<see cref="Wellbeing"/>, 0 to 100, 50 neutral) tinting
    /// where people live or could from red through pale to green, with a
    /// legend whose note breaks the index down, part by part (environment,
    /// access, services, safety, green space, heat, the neighbours'
    /// satisfaction), where the camera looks. The layer is built by
    /// <see cref="WellbeingSession"/> while the mode is up; the simulation
    /// never reads it.
    /// </summary>
    public static class WellbeingOverlay
    {
        static bool s_On;
        static MapLegend s_Legend;
        static NumberRamp s_Ramp;

        static NumberLayer Layer => MapSession.HasMap ? Wellbeing.Existing(MapSession.Current.NumberLayers) : null;

        /// <summary>Whether the map mode is up: switched on, and no other overlay has taken the ground since.</summary>
        static bool Shown =>
            s_On && TerrainRenderer.Overlay == null &&
            (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == Wellbeing.LayerName);

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "wellbeing", Name = "Wellbeing", Icon = IconKind.Health,
                IsShown = () => Shown,
                Show = Show,
            });

            s_Ramp ??= Wellbeing.Ramp();
            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Health, "Wellbeing", () => Show(false), lens: "wellbeing");
                s_Legend.SetEntries(NumberLegend.Entries(s_Ramp, Label, rows: 5, hiddenName: Translations.T("Nobody lives here, and no building land")));
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "wellbeing.legend", Root = s_Legend.Root });
        }

        static void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                s_On = true;
                TerrainRenderer.Overlay = null;
                TerrainRenderer.HideNumbers();
                WellbeingSession.Invalidate(); // build it fresh on opening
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

        static Wellbeing Map()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return world != null && world.IsCreated ? WellbeingSession.Current(world.EntityManager) : null;
        }

        /// <summary>Brings the layer up to date (every few seconds) and tints the ground with it.</summary>
        static Wellbeing Draw()
        {
            Wellbeing map = Map();
            NumberLayer layer = Layer;
            if (layer != null && TerrainRenderer.NumberOverlay != layer) TerrainRenderer.ShowNumbers(layer, s_Ramp);
            return map;
        }

        /// <summary>Keeps the tint on the current layer and the note on where the camera looks.</summary>
        static void Refresh()
        {
            if (s_On && !Shown) s_On = false; // another map mode took the ground
            bool shown = Shown && MapSession.HasMap;
            s_Legend.Root.SetShown(shown);
            if (!shown) return;

            Wellbeing map = Draw();
            s_Legend.SetNote(Note(map));
            s_Legend.Refresh();
        }

        static string Label(float index) =>
            Translations.T("{0} of 100: {1}", Mathf.RoundToInt(index), Translations.T(Wellbeing.IndexLabel(index)));

        static string Note(Wellbeing map)
        {
            NumberLayer layer = Layer;
            if (map == null || layer == null || layer.IsEmpty)
            {
                return Translations.T("Nobody lives here yet. Wellbeing blends a quiet, clean, safe, green and cool place, services and shops within reach, and how happy the neighbours are.");
            }

            float2 at = ViewCentre();
            var text = new StringBuilder();
            if (!map.IsPlace(at.x, at.y))
            {
                text.Append(Translations.T("Where the camera looks: nobody lives here, and it is not building land."));
            }
            else
            {
                WellbeingBreakdown b = map.At(at.x, at.y);
                text.Append(Translations.T("Where the camera looks: {0} of 100, {1}.", Mathf.RoundToInt(b.Index), Translations.T(Wellbeing.IndexLabel(b.Index))));
                for (int p = 0; p < Wellbeing.PartCount; p++)
                {
                    var part = (WellbeingPart)p;
                    text.Append('\n');
                    text.Append(PartLine(part, b));
                }
            }

            float mean = map.MeanAtHomes();
            if (mean > 0f)
            {
                text.Append('\n');
                text.Append(Translations.T("Across the city's homes: {0} of 100.", Mathf.RoundToInt(mean)));
            }

            return text.ToString();
        }

        /// <summary>One part's line in the breakdown: its name, its grade in words and what it was made from.</summary>
        public static string PartLine(WellbeingPart part, WellbeingBreakdown b)
        {
            string name = Translations.T(Wellbeing.PartLabel(part));
            if (!b.Has(part)) return Translations.T("{0}: no data yet", name);
            string grade = Translations.T(Wellbeing.GradeLabel(b.Grade(part)));
            string detail = Detail(part, b);
            return detail == null ? Translations.T("{0}: {1}", name, grade) : Translations.T("{0}: {1} ({2})", name, grade, detail);
        }

        static string Detail(WellbeingPart part, WellbeingBreakdown b)
        {
            switch (part)
            {
                case WellbeingPart.Environment:
                    if (!float.IsNaN(b.NoiseDb) && !float.IsNaN(b.AirMicrograms))
                    {
                        return Translations.T("{0} dB(A), {1} µg/m³ of fine particles", Mathf.RoundToInt(b.NoiseDb), DisplayUnits.Number(b.AirMicrograms, "0.#"));
                    }

                    if (!float.IsNaN(b.NoiseDb)) return Translations.T("{0} dB(A)", Mathf.RoundToInt(b.NoiseDb));
                    if (!float.IsNaN(b.AirMicrograms)) return Translations.T("{0} µg/m³ of fine particles", DisplayUnits.Number(b.AirMicrograms, "0.#"));
                    return null;
                case WellbeingPart.Access:
                    return Translations.T("{0} % of everyday needs within a 15-minute walk", Mathf.RoundToInt(b.Walkability * 100f));
                case WellbeingPart.Services:
                    return Translations.T("{0} points of 100", Mathf.RoundToInt(b.ServicePoints));
                case WellbeingPart.Safety:
                    return Translations.T("crime index {0}", Mathf.RoundToInt(b.CrimeIndex));
                case WellbeingPart.Green:
                    if (float.IsNaN(b.GreenShare)) return b.NatureNear ? Translations.T("a nature reserve near") : null;
                    return b.NatureNear
                        ? Translations.T("{0} % green around, a nature reserve near", Mathf.RoundToInt(b.GreenShare * 100f))
                        : Translations.T("{0} % green around", Mathf.RoundToInt(b.GreenShare * 100f));
                case WellbeingPart.Heat:
                    return DisplayUnits.TemperatureRise(b.HeatDegrees);
                case WellbeingPart.Households:
                    return Translations.T("satisfaction {0} of 100", Mathf.RoundToInt(b.Satisfaction));
                default:
                    return null;
            }
        }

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
        }
#endif
    }
}
