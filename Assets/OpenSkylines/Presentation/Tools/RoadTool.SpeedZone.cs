using System.Collections.Generic;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Roads;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Painting a speed limit (issue #734; docs/ROADS.md, "Speed zones"): the
    /// left button signs every street the brush takes at
    /// <see cref="SpeedZoneLimit"/> (<see cref="SetSpeedZoneCommand"/>); the
    /// streets it would change are drawn under the ring. [ and ] size the brush.
    /// </summary>
    public sealed partial class RoadTool
    {
        static float? s_SpeedZoneLimit;

        /// <summary>The limit painted, m/s: 30 km/h or 20 mph until changed.</summary>
        public static float SpeedZoneLimit
        {
            get => s_SpeedZoneLimit ?? SpeedZones.DefaultLimit(DisplayUnits.System);
            set => s_SpeedZoneLimit = math.clamp(value, SpeedZones.MinLimit, SpeedZones.MaxLimit);
        }

        /// <summary>The brush puts roads back at their usual limit instead.</summary>
        public static bool SpeedZoneUsual { get; set; }

        static float SpeedZoneRadius { get; set; } = SpeedZones.DefaultRadius;

        readonly List<(Entity segment, float limit)> m_SpeedZoneRoads = new List<(Entity, float)>();
        float2 m_SpeedZonePainted = new float2(float.NaN);
        (int2 at, float radius, float limit, uint roads) m_SpeedZoneKey;
        int m_SpeedZoneKept;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetSpeedZone()
        {
            s_SpeedZoneLimit = null;
            SpeedZoneUsual = false;
            SpeedZoneRadius = SpeedZones.DefaultRadius;
        }

        static float PaintedLimit => SpeedZoneUsual ? 0f : SpeedZoneLimit;

        void UpdateSpeedZone(EntityManager em, float3 ground, Mouse mouse, Keyboard keyboard)
        {
            if (!ToolCoordinator.TextInputActive)
            {
                if (keyboard.leftBracketKey.wasPressedThisFrame) SpeedZoneRadius = math.max(SpeedZones.MinRadius, SpeedZoneRadius / 1.25f);
                if (keyboard.rightBracketKey.wasPressedThisFrame) SpeedZoneRadius = math.min(SpeedZones.MaxRadius, SpeedZoneRadius * 1.25f);
            }

            m_Hover = ground;
            if (MapSession.HasMap) m_Hover.y = MapSession.GroundHeight(ground.x, ground.z);

            if (mouse.leftButton.isPressed &&
                (mouse.leftButton.wasPressedThisFrame || float.IsNaN(m_SpeedZonePainted.x) || math.distance(m_SpeedZonePainted, ground.xz) > SpeedZoneRadius * 0.3f))
            {
                CommandQueue.Enqueue(new SetSpeedZoneCommand(ground.xz, SpeedZoneRadius, PaintedLimit));
                m_SpeedZonePainted = ground.xz;
            }

            if (!mouse.leftButton.isPressed) m_SpeedZonePainted = new float2(float.NaN);

            // The preview again only when the pointer, the brush, the limit or the roads change.
            var key = (new int2(math.round(ground.xz / 2f)), SpeedZoneRadius, PaintedLimit, RoadNetworkEditor.GetVersion(em));
            if (!key.Equals(m_SpeedZoneKey))
            {
                m_SpeedZoneKey = key;
                SetSpeedZoneCommand.Find(em, ground.xz, SpeedZoneRadius, PaintedLimit, m_SpeedZoneRoads, out m_SpeedZoneKept);
            }
        }

        string SpeedZoneHint()
        {
            string what = SpeedZoneUsual
                ? Translations.T("Hold the left button to put streets back at their usual speed limit. [ and ] change the brush.")
                : Translations.T("Hold the left button to sign streets at {0}. [ and ] change the brush.", DisplayUnits.Speed(SpeedZoneLimit * 3.6f));
            what += "\n" + Translations.T("{0} streets under the brush change.", m_SpeedZoneRoads.Count);
            if (m_SpeedZoneKept > 0) what += " " + Translations.T("The state's roads, motorways, footways and tracks keep their own speed limits.");
            return what;
        }

        void DrawSpeedZone()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return;
            EntityManager em = world.EntityManager;
            m_Builder.Clear();
            foreach ((Entity segment, float _) in m_SpeedZoneRoads)
            {
                if (!em.Exists(segment) || !em.HasComponent<RoadSegment>(segment)) continue;
                RoadSegment s = em.GetComponentData<RoadSegment>(segment);
                m_Builder.AddFlatStrip(s.Curve, s.Length, PreviewY, SegmentCrossSection.HalfWidth(em, segment));
            }

            m_Builder.AddRing(m_Hover, SpeedZoneRadius, math.max(1f, SpeedZoneRadius * 0.04f), PreviewY + 0.02f);
            m_Builder.ToMesh(m_PreviewMesh);
            var parameters = new RenderParams(m_ValidMaterial) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Graphics.RenderMesh(parameters, m_PreviewMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }
    }
}
