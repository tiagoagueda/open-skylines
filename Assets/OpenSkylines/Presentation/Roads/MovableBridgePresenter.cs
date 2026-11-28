using System.Collections.Generic;
using OpenSkylines.Core.Roads.Bridges;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Roads;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// Draws the movable bridges (#39) as the simulation runs them
    /// (<see cref="MovableBridgeSession"/>): at each end of the movable span a
    /// barrier on each side of the deck, down from the moment the bridge warns
    /// until it is shut again, with red lights flashing (the level crossing's
    /// post and arm, <see cref="CrossingBarrierModel"/>; boxes while it loads); on a road built with
    /// the bridge tool, the moving span itself (two bascule leaves tipping up
    /// from their hinges, a swing span turning on its pier, a lift span rising
    /// between its towers). Movable assets (Tower Bridge) move their own
    /// leaves: this publishes the bridges for <see cref="MovableBridgeParts"/>.
    /// Reads the simulation only.
    /// </summary>
    public sealed class MovableBridgePresenter : MonoBehaviour
    {
        const float PivotHeight = 1.05f, BoomSeconds = 6f, Leaf = 1.6f;

        static readonly Color PostColor = new(0.55f, 0.56f, 0.58f), BoomWhite = new(0.95f, 0.95f, 0.93f), BoomRed = new(0.85f, 0.12f, 0.1f),
            LightRed = new(1f, 0.12f, 0.08f), DeckColor = new(0.33f, 0.34f, 0.36f), SteelColor = new(0.45f, 0.5f, 0.55f);

        readonly Dictionary<int, float> m_Lowered = new();
        readonly List<Matrix4x4> m_Posts = new(), m_White = new(), m_Red = new(), m_Lights = new(), m_Deck = new(), m_Steel = new();
        readonly Matrix4x4[] m_Buffer = new Matrix4x4[1023];
        Mesh m_Cube;
        readonly CrossingBarrierModel m_Model = new();

        void Awake() => m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

        void LateUpdate()
        {
            MovableBridges bridges = MovableBridgeSession.Bridges;
            MovableBridgeParts.Publish(bridges);
            m_Posts.Clear();
            m_White.Clear();
            m_Red.Clear();
            m_Lights.Clear();
            m_Deck.Clear();
            m_Steel.Clear();
            bool flash = (Time.time % 1f) < 0.5f;
            float dt = Time.deltaTime;
            bool model = false, asked = false;
            foreach (MovableBridge b in bridges.All)
            {
                if (!asked)
                {
                    model = m_Model.Ready();
                    asked = true;
                }

                m_Lowered.TryGetValue(b.Id, out float lowered);
                lowered = math.clamp(lowered + (b.TrafficStopped ? dt : -dt) / BoomSeconds, 0f, 1f);
                m_Lowered[b.Id] = lowered;
                DrawBarriers(b, lowered, b.TrafficStopped || lowered > 0.01f, flash, model);
                if (b.Site.Key != null && b.Site.Key.StartsWith("road:", System.StringComparison.Ordinal)) DrawSpan(b);
            }

            Render(m_Posts, PostColor, true);
            Render(m_White, BoomWhite, true);
            Render(m_Red, BoomRed, true);
            Render(m_Deck, DeckColor, true);
            Render(m_Steel, SteelColor, true);
            Render(m_Lights, LightRed, false);
            m_Model.Render();
        }

        static (float3 along, float3 right, float3 centre) Frame(in MovableBridgeSite s)
        {
            (float ax, float az) = s.Along;
            var along = new float3(ax, 0f, az);
            return (along, new float3(az, 0f, -ax), new float3(s.X, s.Y, s.Z));
        }

        /// <summary>Two barriers at each end of the span, a little back from it, each boom reaching across half the deck.</summary>
        void DrawBarriers(MovableBridge b, float lowered, bool lightsOn, bool flash, bool model)
        {
            (float3 along, float3 right, float3 centre) = Frame(b.Site);
            float half = b.Site.Width * 0.5f, up = 1f;
            float boom = math.max(1f, half - 0.5f);
            foreach (float end in new[] { -1f, 1f })
            {
                float3 at = centre + along * end * (b.Site.Span * 0.5f + 6f);
                foreach (float side in new[] { -1f, 1f })
                {
                    float3 post = at + right * side * (half - 0.3f);
                    if (model)
                    {
                        // The lights face the traffic coming up to the span from this end.
                        m_Model.Add(post, -right * side, along * end, boom, lowered, lightsOn, flash);
                        continue;
                    }

                    m_Posts.Add(Matrix4x4.TRS(post + new float3(0f, PivotHeight * 0.5f + 0.1f, 0f), Quaternion.identity, new Vector3(0.2f, PivotHeight + 0.2f, 0.2f)));
                    float angle = math.radians(88f) * (1f - lowered);
                    float3 across = -right * side;
                    float3 reach = across * math.cos(angle) + new float3(0f, up, 0f) * math.sin(angle);
                    float3 pivot = post + new float3(0f, PivotHeight, 0f);
                    Quaternion turn = Quaternion.LookRotation(reach, math.abs(reach.y) > 0.99f ? (Vector3)across : Vector3.up);
                    const int stripes = 6;
                    for (int i = 0; i < stripes; i++)
                    {
                        float a = boom * i / stripes, c = boom * (i + 1) / stripes;
                        (i % 2 == 0 ? m_Red : m_White).Add(Matrix4x4.TRS(pivot + reach * ((a + c) * 0.5f), turn, new Vector3(0.09f, 0.09f, c - a)));
                    }

                    if (lightsOn)
                    {
                        m_Lights.Add(Matrix4x4.TRS(post + new float3(0f, 2.1f, 0f) + along * (flash ? 0.25f : -0.25f), Quaternion.identity, Vector3.one * 0.22f));
                    }
                }
            }
        }

        /// <summary>A road-built movable span as it moves: leaves, a swing span or a lift span, as slabs a little over the road's deck.</summary>
        void DrawSpan(MovableBridge b)
        {
            if (b.Openness <= 0f) return;
            MovableBridgeSite s = b.Site;
            (float3 along, float3 right, float3 centre) = Frame(s);
            Quaternion facing = Quaternion.LookRotation(along, Vector3.up);
            var size = new Vector3(s.Width, Leaf, s.Span);
            float3 slab = centre - new float3(0f, Leaf * 0.5f, 0f);
            switch (s.Kind)
            {
                case MovableKind.Bascule:
                {
                    // Two leaves, hinged at the span's ends, meeting in the middle.
                    var leaf = new Vector3(s.Width, Leaf, s.Span * 0.5f);
                    foreach (float end in new[] { -1f, 1f })
                    {
                        float3 hinge = centre + along * end * (s.Span * 0.5f) - new float3(0f, Leaf * 0.5f, 0f);
                        Quaternion tip = Quaternion.AngleAxis(end * b.MotionNow, right) * facing;
                        Vector3 half = tip * new Vector3(0f, 0f, -end * s.Span * 0.25f);
                        m_Deck.Add(Matrix4x4.TRS((Vector3)hinge + half, tip, leaf));
                    }

                    break;
                }
                case MovableKind.Swing:
                    m_Deck.Add(Matrix4x4.TRS(slab, Quaternion.AngleAxis(b.MotionNow, Vector3.up) * facing, size));
                    m_Steel.Add(Matrix4x4.TRS(slab - new float3(0f, Leaf, 0f), Quaternion.identity, new Vector3(s.Width * 0.6f, Leaf, s.Width * 0.6f)));
                    break;
                case MovableKind.VerticalLift:
                    m_Deck.Add(Matrix4x4.TRS(slab + new float3(0f, b.MotionNow, 0f), facing, size));
                    m_Steel.Add(Matrix4x4.TRS(slab + new float3(0f, b.MotionNow + Leaf * 1.5f, 0f), facing, new Vector3(s.Width + 1f, Leaf * 2f, s.Span)));
                    break;
            }
        }

        void Render(List<Matrix4x4> matrices, Color color, bool lit)
        {
            if (matrices.Count == 0 || m_Cube == null) return;
            var parameters = new RenderParams(lit ? CityMaterials.Lit(color) : CityMaterials.Unlit(color))
            {
                shadowCastingMode = lit ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = lit,
            };
            for (int start = 0; start < matrices.Count; start += m_Buffer.Length)
            {
                int count = Mathf.Min(m_Buffer.Length, matrices.Count - start);
                matrices.CopyTo(start, m_Buffer, 0, count);
                parameters.worldBounds = InstanceBounds.Of(m_Cube, m_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, m_Cube, 0, m_Buffer, count);
            }
        }
    }
}
