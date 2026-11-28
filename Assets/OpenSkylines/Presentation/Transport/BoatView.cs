using OpenSkylines.Core.Shipping;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Assets;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Terrain;
using OpenSkylines.Simulation.Shipping;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Transport
{
    /// <summary>
    /// Draws the boats on the water (issue #214, <see cref="ShippingSession.Traffic"/>):
    /// each with its type's vehicle model where there is one, otherwise as a
    /// plain hull and superstructure of its size, coloured by what it is for,
    /// afloat on the water (the sea at the tide's height now). Reads the
    /// simulation only.
    /// </summary>
    public sealed class BoatView : MonoBehaviour
    {
        static readonly Color[] HullColours =
        {
            new(0.92f, 0.92f, 0.9f),   // pleasure
            new(0.85f, 0.22f, 0.18f),  // ferry
            new(0.2f, 0.32f, 0.55f),   // cargo
            new(0.96f, 0.96f, 0.96f),  // cruise
            new(0.18f, 0.45f, 0.35f),  // fishing
            new(0.95f, 0.55f, 0.1f),   // service
        };

        static readonly Color DeckColour = new(0.8f, 0.78f, 0.72f);

        Mesh m_Cube;

        void Awake()
        {
            m_Cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        void LateUpdate()
        {
            if (!MapSession.HasMap || !ShippingSession.HasNetwork)
            {
                return;
            }

            TerrainMap map = MapSession.Current;
            float sea = TideClock.SeaLevelNow(map.Definition);
            foreach (Boat boat in ShippingSession.Traffic.Boats)
            {
                BoatType type = boat.Type;
                if (type == null)
                {
                    continue;
                }

                System.Numerics.Vector2 p = boat.Position;
                System.Numerics.Vector2 h = boat.Heading;
                var xz = new float2(p.X, p.Y);
                float surface = map.WaterSurfaceAt(xz);
                float y = float.IsNaN(surface) || map.Definition.IsTidal(surface) ? sea : surface;
                float yaw = AssetModels.YawOf(new float2(h.X, h.Y));
                var at = new Vector3(p.X, y, p.Y);
                if (type.Model != null && AssetModels.Draw(type.Model, at, yaw))
                {
                    continue;
                }

                DrawHull(type, at, yaw);
            }
        }

        void DrawHull(BoatType type, Vector3 at, float yaw)
        {
            Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
            Color hull = HullColours[math.clamp((int)type.Kind, 0, HullColours.Length - 1)];
            float freeboard = math.clamp(type.LengthM * 0.03f, 0.6f, 6f);
            float house = math.max(1f, math.min(type.AirDraughtM - freeboard, type.LengthM * 0.12f));

            // The hull from just under the water to the deck, the superstructure aft of the middle.
            Box(at, turn, new Vector3(0f, freeboard * 0.5f - 0.3f, 0f), new Vector3(type.BeamM, freeboard + 0.6f, type.LengthM), hull);
            Box(at, turn, new Vector3(0f, freeboard + house * 0.5f, -type.LengthM * 0.2f), new Vector3(type.BeamM * 0.8f, house, type.LengthM * 0.3f), DeckColour);
        }

        void Box(Vector3 at, Quaternion turn, Vector3 offset, Vector3 size, Color colour)
        {
            Matrix4x4 m = Matrix4x4.TRS(at + turn * offset, turn, size);
            Graphics.RenderMesh(new RenderParams(CityMaterials.Lit(colour)), m_Cube, 0, m);
        }
    }
}
