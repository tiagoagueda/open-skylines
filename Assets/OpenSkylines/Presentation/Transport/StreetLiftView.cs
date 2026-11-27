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
    /// Draws the public street lifts: the type's model at the foot when the
    /// pack has one, otherwise a placeholder of boxes, an open iron tower over
    /// the foot as tall as the climb plus its machine room, the footbridge from
    /// its top to the upper street, and the cabins going up and down the shaft
    /// (counterbalanced, timed by the type's cycle; for show only). Reads the
    /// simulation only.
    /// </summary>
    public sealed class StreetLiftView : MonoBehaviour
    {
        static readonly Color TowerColor = new(0.28f, 0.27f, 0.26f);
        static readonly Color BridgeColor = new(0.36f, 0.34f, 0.32f);
        static readonly Color CabinColor = new(0.55f, 0.38f, 0.22f);

        /// <summary>Footbridge deck: width and depth, metres.</summary>
        const float DeckWidth = 3f, DeckDepth = 1.2f;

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
            if (!AssetModels.Draw(type.AssetId, l.Bottom, yaw))
            {
                // The tower: open ironwork over the shaft, up to the bridge and the machine room above it.
                float height = l.Rise + StreetLifts.Headroom;
                Box(TowerColor, (Vector3)l.Bottom + new Vector3(0f, height * 0.5f, 0f), turn, new Vector3(type.Width, height, type.Depth));
            }

            // The footbridge from the top of the tower to the upper street.
            float bridge = l.Bridge - type.Depth * 0.5f;
            if (bridge > 0.5f)
            {
                Vector3 start = (Vector3)l.Bottom + turn * new Vector3(0f, 0f, type.Depth * 0.5f);
                start.y = l.Top.y;
                Vector3 middle = start + turn * new Vector3(0f, -DeckDepth * 0.5f, bridge * 0.5f);
                Box(BridgeColor, middle, turn, new Vector3(DeckWidth, DeckDepth, bridge));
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
                Vector3 at = (Vector3)l.Bottom + turn * new Vector3(side, 1.25f + share * l.Rise, 0f);
                Box(CabinColor, at, turn, new Vector3(type.Width * 0.35f, 2.5f, type.Depth * 0.5f));
            }
        }

        void Box(Color color, Vector3 centre, Quaternion rotation, Vector3 size) =>
            Graphics.RenderMesh(new RenderParams(CityMaterials.Lit(color)), m_Cube, 0, Matrix4x4.TRS(centre, rotation, size));
    }
}
