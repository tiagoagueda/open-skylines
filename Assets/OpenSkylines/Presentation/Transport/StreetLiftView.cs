using System.Collections.Generic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the public street lifts: the type's model (core.europe-transit's
    /// street-lift-tower, street-lift-panoramic) with its upper landing at the
    /// upper street, as the model is built for one climb (the type's
    /// <see cref="StreetLiftType.ModelRise"/>) and never scaled: a shorter
    /// climb stands it in the ground, a taller one gets iron legs under it.
    /// Then the footbridge from the landing to the upper street, drawn here as
    /// it is as long as the lift needs (a deck, parapets and posts), and the
    /// cabins going up and down the shaft (their model, counterbalanced, timed
    /// by the type's cycle; for show only). Boxes stand in while a model loads
    /// or when the pack has none. Reads the simulation only.
    /// </summary>
    public sealed class StreetLiftView : MonoBehaviour
    {
        static readonly Color TowerColor = new(0.28f, 0.27f, 0.26f);
        static readonly Color BridgeColor = new(0.36f, 0.34f, 0.32f);
        static readonly Color CabinColor = new(0.55f, 0.38f, 0.22f);

        /// <summary>Footbridge deck: width and depth, metres (as the models' stub of it, Tools/assets/transit_lifts.py).</summary>
        const float DeckWidth = 3f, DeckDepth = 1.2f;

        /// <summary>How far the models carry the footbridge beyond the tower's front (half its depth), metres: BRIDGE_STUB in Tools/assets/transit_lifts.py.</summary>
        const float BridgeStub = 1.7f;

        /// <summary>The bridge's parapets: height and post spacing; the height of a bay of the legs under a raised tower, metres.</summary>
        const float ParapetHeight = 1.1f, PostSpacing = 2.5f, LegBay = 4f;

        readonly List<StreetLift> m_Lifts = new();
        Mesh m_Cube;
        uint m_Version = uint.MaxValue;

        void Awake() => m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

        void LateUpdate()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return;
            }

            if (StreetLiftEditor.Version != m_Version)
            {
                m_Version = StreetLiftEditor.Version;
                m_Lifts.Clear();
                foreach ((Entity _, StreetLift l) in StreetLiftEditor.Lifts(world.EntityManager))
                {
                    m_Lifts.Add(l);
                }
            }

            foreach (StreetLift l in m_Lifts)
            {
                StreetLiftType type = StreetLifts.Type(l.Type.ToString());
                if (type != null)
                {
                    Draw(l, type);
                }
            }
        }

        void Draw(in StreetLift l, StreetLiftType type)
        {
            float2 toTop = l.Top.xz - l.Bottom.xz;
            float yaw = math.lengthsq(toTop) > 1e-4f ? math.degrees(math.atan2(toTop.x, toTop.y)) : 0f;
            Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
            Vector3 bottom = l.Bottom;

            // The model's foot: its upper landing at the upper street.
            float raise = type.ModelRise > 0f ? l.Rise - type.ModelRise : 0f;
            bool model = type.AssetId != null && AssetModels.Draw(type.AssetId, bottom + new Vector3(0f, raise, 0f), yaw);
            if (!model)
            {
                // The tower: open ironwork over the shaft, up to the bridge and the machine room above it.
                float height = l.Rise + StreetLifts.Headroom;
                Box(TowerColor, bottom + new Vector3(0f, height * 0.5f, 0f), turn, new Vector3(type.Width, height, type.Depth));
            }
            else if (raise > 0.05f)
            {
                Legs(bottom, turn, type, raise);
            }

            // The footbridge from the top of the tower (past the model's own stub of it) to the upper street.
            float from = type.Depth * 0.5f + (model ? BridgeStub : 0f);
            float bridge = l.Bridge - from;
            if (bridge > 0.5f)
            {
                Vector3 start = bottom + turn * new Vector3(0f, 0f, from);
                start.y = l.Top.y;
                Vector3 along = turn * Vector3.forward;
                Box(BridgeColor, start + turn * new Vector3(0f, -DeckDepth * 0.5f, bridge * 0.5f), turn, new Vector3(DeckWidth, DeckDepth, bridge));
                int posts = math.max(1, (int)math.round(bridge / PostSpacing));
                for (int s = -1; s <= 1; s += 2)
                {
                    Vector3 edge = start + turn * new Vector3(s * (DeckWidth * 0.5f - 0.05f), 0f, 0f);
                    Box(TowerColor, edge + turn * new Vector3(0f, ParapetHeight, bridge * 0.5f), turn, new Vector3(0.08f, 0.08f, bridge));
                    Box(TowerColor, edge + turn * new Vector3(0f, ParapetHeight * 0.5f, bridge * 0.5f), turn, new Vector3(0.05f, 0.05f, bridge));
                    for (int p = 0; p <= posts; p++)
                    {
                        Box(TowerColor, edge + along * (bridge * p / posts) + new Vector3(0f, ParapetHeight * 0.5f, 0f), turn, new Vector3(0.08f, ParapetHeight, 0.08f));
                    }
                }
            }

            // Cabins: one going up as the other comes down, standing at the landings between runs.
            float run = StreetLifts.RunSeconds(type, l.Rise);
            float cycle = StreetLifts.CycleSeconds(type, l.Rise);
            for (int c = 0; c < type.Cabins; c++)
            {
                float t = Mathf.Repeat(Time.time + cycle * c / type.Cabins, cycle);
                float half = cycle * 0.5f;
                float share = t < half ? math.saturate((t - type.DwellSeconds) / run) : 1f - math.saturate((t - half - type.DwellSeconds) / run);
                float side = type.Cabins > 1 ? (c - (type.Cabins - 1) * 0.5f) * type.Width * 0.45f : 0f;
                Vector3 floor = bottom + turn * new Vector3(side, share * l.Rise, 0f);
                if (type.CabinAsset == null || !AssetModels.Draw(type.CabinAsset, floor, yaw))
                {
                    Box(CabinColor, floor + new Vector3(0f, 1.25f, 0f), turn, new Vector3(type.Width * 0.35f, 2.5f, type.Depth * 0.5f));
                }
            }
        }

        /// <summary>Under a model raised for a climb taller than it is built for: corner columns, ring girders and bracing down to the foot.</summary>
        void Legs(Vector3 bottom, Quaternion turn, StreetLiftType type, float height)
        {
            float column = math.min(type.Width, type.Depth) * 0.07f;
            float hx = type.Width * 0.5f - column * 0.5f, hz = type.Depth * 0.5f - column * 0.5f;
            Vector3 At(float x, float y, float z) => bottom + turn * new Vector3(x, y, z);
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Box(TowerColor, At(sx * hx, height * 0.5f, sz * hz), turn, new Vector3(column, height, column));
                }
            }

            int bays = math.max(1, (int)math.round(height / LegBay));
            for (int i = 0; i < bays; i++)
            {
                float y0 = height * i / bays, y1 = height * (i + 1) / bays;
                Box(TowerColor, At(0f, y1, hz), turn, new Vector3(type.Width, 0.25f, 0.2f));
                Box(TowerColor, At(0f, y1, -hz), turn, new Vector3(type.Width, 0.25f, 0.2f));
                Box(TowerColor, At(hx, y1, 0f), turn, new Vector3(0.2f, 0.25f, type.Depth));
                Box(TowerColor, At(-hx, y1, 0f), turn, new Vector3(0.2f, 0.25f, type.Depth));
                for (int s = -1; s <= 1; s += 2)
                {
                    Beam(At(-hx, y0, s * hz), At(hx, y1, s * hz));
                    Beam(At(hx, y0, s * hz), At(-hx, y1, s * hz));
                    Beam(At(s * hx, y0, -hz), At(s * hx, y1, hz));
                    Beam(At(s * hx, y0, hz), At(s * hx, y1, -hz));
                }
            }
        }

        void Beam(Vector3 a, Vector3 b)
        {
            Vector3 along = b - a;
            float length = along.magnitude;
            if (length < 0.01f)
            {
                return;
            }

            Box(TowerColor, (a + b) * 0.5f, Quaternion.LookRotation(along / length, Vector3.up), new Vector3(0.1f, 0.1f, length));
        }

        void Box(Color color, Vector3 centre, Quaternion rotation, Vector3 size) =>
            Graphics.RenderMesh(new RenderParams(CityMaterials.Lit(color)), m_Cube, 0, Matrix4x4.TRS(centre, rotation, size));
    }
}
