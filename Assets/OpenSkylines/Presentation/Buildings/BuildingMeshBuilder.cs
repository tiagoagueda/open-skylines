using System.Collections.Generic;
using OpenSkylines.Core.Zoning;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenSkylines.Presentation.Buildings
{
    /// <summary>
    /// Turns generated buildings into stylised meshes at true scale: walls in
    /// a palette colour, a shop front on the ground floor, window bands on
    /// each floor, a gable or flat roof; building sites as a dug pit, then a
    /// concrete frame rising with the work, with a crane on tall ones.
    /// One submesh per material slot.
    /// </summary>
    public sealed class BuildingMeshBuilder
    {
        public const int WallSlots = 6;
        public const int ShopFront = WallSlots;
        public const int TileRoof = WallSlots + 1;
        public const int FlatRoof = WallSlots + 2;
        public const int Cladding = WallSlots + 3;
        public const int Concrete = WallSlots + 4;
        public const int Earth = WallSlots + 5;
        public const int Crane = WallSlots + 6;
        public const int Windows = WallSlots + 7;
        public const int SlotCount = WallSlots + 8;

        public static readonly Color[] SlotColours =
        {
            new Color(0.95f, 0.94f, 0.90f), new Color(0.93f, 0.86f, 0.70f), new Color(0.86f, 0.70f, 0.45f),
            new Color(0.80f, 0.52f, 0.40f), new Color(0.78f, 0.79f, 0.80f), new Color(0.72f, 0.80f, 0.86f),
            new Color(0.20f, 0.27f, 0.33f), new Color(0.66f, 0.28f, 0.20f), new Color(0.45f, 0.46f, 0.48f),
            new Color(0.70f, 0.74f, 0.78f), new Color(0.74f, 0.73f, 0.70f), new Color(0.42f, 0.33f, 0.25f),
            new Color(0.95f, 0.75f, 0.15f), new Color(0.28f, 0.34f, 0.40f),
        };

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles = new List<int>[SlotCount];

        public BuildingMeshBuilder()
        {
            for (int i = 0; i < SlotCount; i++) m_Triangles[i] = new List<int>();
        }

        public int VertexCount => m_Vertices.Count;

        public void Clear()
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            foreach (List<int> t in m_Triangles) t.Clear();
        }

        public void ToMesh(Mesh mesh)
        {
            mesh.Clear();
            mesh.indexFormat = m_Vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(m_Vertices);
            mesh.SetNormals(m_Normals);
            mesh.subMeshCount = SlotCount;
            for (int i = 0; i < SlotCount; i++) mesh.SetTriangles(m_Triangles[i], i, false);
            mesh.RecalculateBounds();
        }

        /// <summary>A finished building. lowestGround is the lowest ground under it, for the plinth on slopes.</summary>
        public void AddBuilding(in Building b, float lowestGround)
        {
            Rect2 f = b.Footprint;
            float ground = b.GroundLevel;
            int wall = (int)(b.StyleSeed % WallSlots);
            BuildingUse main = b.MainUse;
            if (main == BuildingUse.Industry || main == BuildingUse.Farming) wall = main == BuildingUse.Industry ? Cladding : WallSlots - 3;

            // Plinth down to the ground on slopes.
            if (ground - lowestGround > 0.05f) AddBox(f, lowestGround, ground, Concrete);

            BuildingUse groundUse = b.GroundFloorUse;
            bool shopFront = groundUse == BuildingUse.Shops || (groundUse == BuildingUse.Offices && main == BuildingUse.Housing);
            AddBox(f, ground, ground + b.GroundFloorHeight, shopFront ? ShopFront : wall, top: b.Floors == 1);
            if (b.Floors > 1) AddBox(f, ground + b.GroundFloorHeight, ground + b.WallHeight, wall, top: true);

            // Window bands, slightly proud of the wall.
            if (main != BuildingUse.Industry)
            {
                var proud = new Rect2(f.Centre, f.Forward, f.HalfSize + 0.04f);
                for (int floor = shopFront ? 1 : 0; floor < b.Floors; floor++)
                {
                    float y0 = ground + (floor == 0 ? 0f : b.GroundFloorHeight + (floor - 1) * b.UpperFloorHeight);
                    float h = floor == 0 ? b.GroundFloorHeight : b.UpperFloorHeight;
                    AddBox(proud, y0 + h * 0.3f, y0 + h * 0.75f, Windows, top: false, bottom: false);
                }
            }

            float eaves = ground + b.WallHeight;
            if (b.Roof == RoofKind.Gable) AddGable(f, eaves, b.RoofHeight, TileRoof, wall);
            else AddBox(new Rect2(f.Centre, f.Forward, f.HalfSize), eaves, eaves + b.RoofHeight, FlatRoof);
        }

        /// <summary>A building site, progress 0 to 1.</summary>
        public void AddSite(in Building b, float progress, float lowestGround)
        {
            Rect2 f = b.Footprint;
            float ground = b.GroundLevel;
            const float dig = 0.15f;

            // The pit stays visible as dark earth around the frame until the work is done.
            var pit = new Rect2(f.Centre, f.Forward, f.HalfSize + 1f);
            AddBox(pit, math.min(lowestGround, ground) - 0.2f, ground + 0.06f, Earth);
            if (progress < dig) return;

            float t = (progress - dig) / (1f - dig);
            float height = math.max(0.5f, b.WallHeight * t);
            AddBox(f, ground, ground + height, Concrete);

            if (b.Floors >= 3)
            {
                // A tower crane beside the building, taller than it will be.
                float mastHeight = b.Height + 8f;
                float2 at = f.Point(new float2(f.HalfSize.x + 3f, -f.HalfSize.y * 0.5f));
                AddBox(new Rect2(at, f.Forward, new float2(0.8f, 0.8f)), ground, ground + mastHeight, Crane);
                float jib = math.max(f.HalfSize.x, f.HalfSize.y) * 2f + 6f;
                float2 jibCentre = at - f.Right * (jib * 0.5f - 4f);
                AddBox(new Rect2(jibCentre, f.Forward, new float2(jib * 0.5f, 0.6f)), ground + mastHeight - 1.5f, ground + mastHeight, Crane);
            }
        }

        void AddGable(in Rect2 f, float eaves, float rise, int roofSlot, int wallSlot)
        {
            // Ridge along the street (the rectangle's width), slopes to the front and back.
            const float overhang = 0.4f;
            float2 r = f.Right * (f.HalfSize.x + overhang);
            float2 front = f.Forward * (f.HalfSize.y + overhang);
            float drop = rise * overhang / math.max(0.1f, f.HalfSize.y);
            Vector3 P(float2 xz, float y) => new Vector3(xz.x, y, xz.y);

            Vector3 ridgeL = P(f.Centre - f.Right * (f.HalfSize.x + overhang), eaves + rise);
            Vector3 ridgeR = P(f.Centre + f.Right * (f.HalfSize.x + overhang), eaves + rise);
            Vector3 frontL = P(f.Centre - r + front, eaves - drop);
            Vector3 frontR = P(f.Centre + r + front, eaves - drop);
            Vector3 backL = P(f.Centre - r - front, eaves - drop);
            Vector3 backR = P(f.Centre + r - front, eaves - drop);
            AddQuad(frontL, frontR, ridgeR, ridgeL, roofSlot);
            AddQuad(backR, backL, ridgeL, ridgeR, roofSlot);

            // Gable ends in the wall colour.
            Vector3 gl0 = P(f.Centre - f.Right * f.HalfSize.x + f.Forward * f.HalfSize.y, eaves);
            Vector3 gl1 = P(f.Centre - f.Right * f.HalfSize.x - f.Forward * f.HalfSize.y, eaves);
            Vector3 gl2 = P(f.Centre - f.Right * f.HalfSize.x, eaves + rise);
            AddTriangle(gl1, gl0, gl2, wallSlot);
            Vector3 gr0 = P(f.Centre + f.Right * f.HalfSize.x + f.Forward * f.HalfSize.y, eaves);
            Vector3 gr1 = P(f.Centre + f.Right * f.HalfSize.x - f.Forward * f.HalfSize.y, eaves);
            Vector3 gr2 = P(f.Centre + f.Right * f.HalfSize.x, eaves + rise);
            AddTriangle(gr0, gr1, gr2, wallSlot);
        }

        /// <summary>An upright box over a rectangle, from y0 to y1.</summary>
        public void AddBox(in Rect2 r, float y0, float y1, int slot, bool top = true, bool bottom = false)
        {
            Span4(r, out float2 a, out float2 b, out float2 c, out float2 d);
            Vector3 P(float2 xz, float y) => new Vector3(xz.x, y, xz.y);
            AddQuad(P(a, y0), P(b, y0), P(b, y1), P(a, y1), slot);
            AddQuad(P(b, y0), P(c, y0), P(c, y1), P(b, y1), slot);
            AddQuad(P(c, y0), P(d, y0), P(d, y1), P(c, y1), slot);
            AddQuad(P(d, y0), P(a, y0), P(a, y1), P(d, y1), slot);
            if (top) AddQuad(P(a, y1), P(b, y1), P(c, y1), P(d, y1), slot);
            if (bottom) AddQuad(P(d, y0), P(c, y0), P(b, y0), P(a, y0), slot);
        }

        /// <summary>Corners clockwise seen from above, so every face points outwards.</summary>
        static void Span4(in Rect2 r, out float2 a, out float2 b, out float2 c, out float2 d)
        {
            a = r.Point(new float2(-r.HalfSize.x, -r.HalfSize.y));
            b = r.Point(new float2(-r.HalfSize.x, r.HalfSize.y));
            c = r.Point(new float2(r.HalfSize.x, r.HalfSize.y));
            d = r.Point(new float2(r.HalfSize.x, -r.HalfSize.y));
            // Make sure the order turns the way the faces expect.
            float cross = (b.x - a.x) * (d.y - a.y) - (b.y - a.y) * (d.x - a.x);
            if (cross > 0f)
            {
                (b, d) = (d, b);
            }
        }

        void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int slot)
        {
            Vector3 n = Vector3.Cross(b - a, d - a).normalized;
            int i = m_Vertices.Count;
            m_Vertices.Add(a);
            m_Vertices.Add(b);
            m_Vertices.Add(c);
            m_Vertices.Add(d);
            for (int k = 0; k < 4; k++) m_Normals.Add(n);
            List<int> t = m_Triangles[slot];
            // Unity's front faces wind clockwise: (a, b, d) and (b, c, d) with the normal (b - a) x (d - a).
            t.Add(i); t.Add(i + 1); t.Add(i + 3);
            t.Add(i + 1); t.Add(i + 2); t.Add(i + 3);
        }

        void AddTriangle(Vector3 a, Vector3 b, Vector3 c, int slot)
        {
            Vector3 n = Vector3.Cross(b - a, c - a).normalized;
            int i = m_Vertices.Count;
            m_Vertices.Add(a);
            m_Vertices.Add(b);
            m_Vertices.Add(c);
            for (int k = 0; k < 3; k++) m_Normals.Add(n);
            List<int> t = m_Triangles[slot];
            t.Add(i); t.Add(i + 1); t.Add(i + 2);
        }
    }
}
