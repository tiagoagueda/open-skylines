using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Presentation.Terrain;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// A map mode that tints the ground with a derived number layer painted
    /// from a view of the city built on demand: the parking, walk, rent and
    /// displacement lenses. It takes the data <typeparamref name="T"/> from its
    /// session, repaints when the session builds it again, and words the
    /// legend's note where the camera looks.
    /// </summary>
    public sealed class LayerLens<T> where T : class
    {
        public string Id;
        public IconKind Icon;
        public string LayerName;
        public float CellMetres;

        /// <summary>The session's current view of the city, or null; a new object whenever it is built again.</summary>
        public Func<EntityManager, T> Data;

        /// <summary>Paints the layer from the view.</summary>
        public Action<T, NumberLayer> Paint;

        /// <summary>The layer's colours; may follow the view.</summary>
        public Func<T, NumberRamp> Ramp;

        /// <summary>The legend's rows.</summary>
        public Func<T, NumberRamp, IEnumerable<MapLegend.Entry>> Entries;

        /// <summary>The legend's note for the place the camera looks at.</summary>
        public Func<T, float2, string> Note;

        bool m_On;
        MapLegend m_Legend;
        NumberLayer m_Layer;
        NumberRamp m_Ramp;
        T m_Painted;
        string m_Language;

        /// <summary>Whether the map mode is up: switched on, and no other overlay has taken the ground since.</summary>
        bool Shown => m_On && TerrainRenderer.Overlay == null &&
                      (TerrainRenderer.NumberOverlay == null || TerrainRenderer.NumberOverlay.Name == LayerName);

        /// <summary>Lists the map mode with the overlays and hosts its legend over the city.</summary>
        public void ListAs([Localised] string name)
        {
            HudRegistry.Register(new HudOverlay { Id = Id, Name = name, Icon = Icon, IsShown = () => Shown, Show = Show });

            // Registered again (a new HUD): the old legend leaves the screen.
            m_Legend?.Root.RemoveFromHierarchy();
            m_Legend = new MapLegend(Icon, name, () => Show(false), lens: Id);
            m_Language = null;
            m_Painted = null;
            m_Legend.Root.schedule.Execute(Refresh).Every(500);
            m_Legend.Root.SetShown(false);
            HudRegistry.Register(new HudPanel { Id = Id + ".legend", Root = m_Legend.Root });
        }

        void Show(bool shown)
        {
            if (shown)
            {
                if (!MapSession.HasMap) return;
                m_On = true;
                m_Painted = null;
                TerrainRenderer.Overlay = null;
                TerrainRenderer.HideNumbers();
            }
            else
            {
                bool wasShown = Shown;
                m_On = false;
                if (wasShown) TerrainRenderer.HideNumbers();
            }

            Refresh();
        }

        void Refresh()
        {
            if (m_On && !Shown) m_On = false; // another map mode took the ground
            bool shown = m_On && MapSession.HasMap;
            m_Legend.Root.SetShown(shown);
            if (!shown) return;

            World world = World.DefaultGameObjectInjectionWorld;
            T data = world != null && world.IsCreated ? Data(world.EntityManager) : null;
            if (data == null) return;

            NumberLayer layer = MapSession.Current.NumberLayers.GetOrCreateMetres(
                LayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: 100_000f, negligible: 1e-3f);
            if (data != m_Painted || layer != m_Layer || m_Language != Translations.Language)
            {
                m_Painted = data;
                m_Layer = layer;
                m_Language = Translations.Language;
                m_Ramp = Ramp(data);
                Paint(data, layer);
                m_Legend.SetEntries(Entries(data, m_Ramp));
                TerrainRenderer.ShowNumbers(layer, m_Ramp);
            }
            else if (TerrainRenderer.NumberOverlay != layer)
            {
                TerrainRenderer.ShowNumbers(layer, m_Ramp);
            }

            m_Legend.SetNote(Note(data, ViewCentre()));
            m_Legend.Refresh();
        }

        /// <summary>Where the camera looks on the ground.</summary>
        static float2 ViewCentre()
        {
            Camera camera = Camera.main;
            if (camera == null) return float2.zero;
            if (MapSession.HasMap && MapSession.Current.Raycast(camera.transform.position, camera.transform.forward, camera.farClipPlane, out float3 hit)) return hit.xz;
            return new float2(camera.transform.position.x, camera.transform.position.z);
        }
    }
}
