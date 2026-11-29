using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Scripting;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Names over the map where a new town meets the outside world (issue
    /// #637): the national grid and bulk water connections and the road ends
    /// that leave the map. Shown while the city has no building yet, so they
    /// point the way without staying over a grown city. Reads only.
    /// </summary>
    public static class ConnectionLabels
    {
        /// <summary>Most road ends named: an imported real place can have hundreds.</summary>
        const int MaxRoadLabels = 4;

        const float RefreshSeconds = 1f;

        static VisualElement s_Layer;
        static float s_RefreshAt;
        static readonly List<(VisualElement label, float3 at)> s_Labels = new List<(VisualElement, float3)>();
        static readonly List<ExternalLinkView> s_Links = new List<ExternalLinkView>();

        public static void Register()
        {
            if (s_Layer == null)
            {
                s_Layer = Ui.Box("os-district-labels");
                s_Layer.pickingMode = PickingMode.Ignore;
                s_Layer.style.position = Position.Absolute;
                s_Layer.style.left = s_Layer.style.top = s_Layer.style.right = s_Layer.style.bottom = 0;
                // Under the toolbar and the panels.
                s_Layer.RegisterCallback<AttachToPanelEvent>(_ => s_Layer.schedule.Execute(() => s_Layer.SendToBack()));
                s_Layer.schedule.Execute(Place).Every(0);
            }

            s_RefreshAt = 0f;
            HudRegistry.Register(new HudPanel { Id = "connections.labels", Root = s_Layer });
        }

        static void Refresh()
        {
            s_Layer.Clear();
            s_Labels.Clear();
            World world = World.DefaultGameObjectInjectionWorld;
            if (!MapSession.HasMap || world == null || !world.IsCreated || RuleStats.ReadForScript("buildings") > 0) return;

            using (EntityQuery query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<UtilityFacility>()))
            using (NativeArray<UtilityFacility> facilities = query.ToComponentDataArray<UtilityFacility>(Allocator.Temp))
            {
                foreach (UtilityFacility f in facilities)
                {
                    FacilityType type = UtilityCatalog.Facility(f.Type.ToString());
                    if (type == null || type.Role != FacilityRole.OutsideConnection) continue;
                    if (type.Kind == UtilityKind.Power) Add(Translations.T("Grid connection"), f.Position.xz);
                    else if (type.Kind == UtilityKind.Water) Add(Translations.T("Water connection"), f.Position.xz);
                }
            }

            s_Links.Clear();
            EconomySession.Services.Connections?.GetLinks(s_Links);
            int roads = 0;
            foreach (ExternalLinkView link in s_Links)
            {
                if (link.Mode != TransportMode.Road || roads >= MaxRoadLabels) continue;
                roads++;
                Add(Translations.T("Road to the outside"), new float2(link.Position.X, link.Position.Z));
            }
        }

        static void Add(string text, float2 at)
        {
            Label label = Ui.Raw(text, "os-district-label");
            label.pickingMode = PickingMode.Ignore;
            label.style.position = Position.Absolute;
            s_Layer.Add(label);
            s_Labels.Add((label, new float3(at.x, MapSession.GroundHeight(at.x, at.y) + 12f, at.y)));
        }

        static void Place()
        {
            if (Time.unscaledTime >= s_RefreshAt)
            {
                s_RefreshAt = Time.unscaledTime + RefreshSeconds;
                Refresh();
            }

            Camera camera = Camera.main;
            if (camera == null || s_Layer.panel == null) return;

            foreach ((VisualElement label, float3 at) in s_Labels)
            {
                Vector3 world = at;
                Vector3 viewport = camera.WorldToViewportPoint(world);
                bool visible = viewport.z > 0f && viewport.x > -0.05f && viewport.x < 1.05f && viewport.y > -0.05f && viewport.y < 1.05f;
                label.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (!visible) continue;
                Vector2 local = s_Layer.WorldToLocal(RuntimePanelUtils.CameraTransformWorldToPanel(s_Layer.panel, world, camera));
                float width = label.resolvedStyle.width;
                float height = label.resolvedStyle.height;
                label.style.left = local.x - (float.IsNaN(width) ? 0f : width * 0.5f);
                label.style.top = local.y - (float.IsNaN(height) ? 0f : height * 0.5f);
            }
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Layer = null;
            s_Labels.Clear();
            s_Links.Clear();
        }
    }
}
