using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The height limits map mode (issue #119): how tall a building may be
    /// above the ground under the airport cones and protected views
    /// (<see cref="HeightLimitSet.RoomLayer"/>), deep red where nothing may
    /// rise, pale blue where the limit is high, clear where there is none
    /// within <see cref="HeightLimits.RoomShown"/> metres. The legend's note
    /// says what limits the place where the camera looks. It only reads.
    /// </summary>
    public static class HeightLimitOverlay
    {
        static bool s_On;
        static MapLegend s_Legend;
        static NumberRamp s_Ramp;

        static bool Shown =>
            s_On && TerrainRenderer.Overlay == null &&
            (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == HeightLimits.RoomLayerName);

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public static void Register()
        {
            HudRegistry.Register(new HudOverlay
            {
                Id = "height-limits", Name = "Height limits", Icon = IconKind.Eye,
                IsShown = () => Shown,
                Show = Show,
            });

            s_Ramp ??= HeightLimits.Ramp();
            if (s_Legend == null)
            {
                s_Legend = new MapLegend(IconKind.Eye, "Height limits", () => Show(false), lens: "height-limits");
                s_Legend.SetEntries(Entries());
                s_Legend.Root.schedule.Execute(Refresh).Every(250);
                s_Legend.Root.SetShown(false);
            }

            HudRegistry.Register(new HudPanel { Id = "height-limits.legend", Root = s_Legend.Root });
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

        /// <summary>Tints the ground with the room left, worked out again when the limits or the ground change.</summary>
        static void Draw()
        {
            TerrainMap map = MapSession.Current;
            NumberLayer room = map.HeightLimits.RoomLayer((x, z) => map.HeightAt(new float2(x, z)), map.DeltaRevision);
            if (room != null && TerrainRenderer.NumberOverlay != room) TerrainRenderer.ShowNumbers(room, s_Ramp);
        }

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

        static IEnumerable<MapLegend.Entry> Entries() =>
            NumberLegend.Entries(s_Ramp, Label, rows: 5, hiddenName: Translations.T("No height limit"));

        static string Label(float value) => Translations.T("{0} above the ground", DisplayUnits.Height(HeightLimits.RoomOf(value)));

        static string Note()
        {
            TerrainMap map = MapSession.Current;
            HeightLimitSet limits = map.HeightLimits;
            if (limits.IsEmpty) return Translations.T("No height limits yet. Airports set them round their runways, and protected views along their sight lines.");
            float2 at = ViewCentre();
            float limit = limits.LimitAt(at.x, at.y);
            if (float.IsPositiveInfinity(limit)) return Translations.T("No height limit where the camera looks.");
            string room = DisplayUnits.Height(HeightLimits.Headroom(limit, map.HeightAt(at)));
            return limits.SourceAt(at.x, at.y) == HeightLimitSource.ProtectedView
                ? Translations.T("Where the camera looks a protected view leaves {0} above the ground.", room)
                : Translations.T("Where the camera looks the airport's surfaces leave {0} above the ground.", room);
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
