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
    /// each floor, a gable or flat roof; building and demolition sites in
    /// the stages of <see cref="SiteStages"/> (hoarding, dug ground, frame,
    /// scaffolding, crane mast, rubble).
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
        public const int Hoarding = WallSlots + 8;
        public const int Scaffold = WallSlots + 9;
        public const int Netting = WallSlots + 10;
        public const int Rubble = WallSlots + 11;
        public const int SlotCount = WallSlots + 12;

        public static readonly Color[] SlotColours =
        {
            new Color(0.95f, 0.94f, 0.90f), new Color(0.93f, 0.86f, 0.70f), new Color(0.86f, 0.70f, 0.45f),
            new Color(0.80f, 0.52f, 0.40f), new Color(0.78f, 0.79f, 0.80f), new Color(0.72f, 0.80f, 0.86f),
            new Color(0.20f, 0.27f, 0.33f), new Color(0.66f, 0.28f, 0.20f), new Color(0.45f, 0.46f, 0.48f),
            new Color(0.70f, 0.74f, 0.78f), new Color(0.74f, 0.73f, 0.70f), new Color(0.42f, 0.33f, 0.25f),
            new Color(0.95f, 0.75f, 0.15f), new Color(0.28f, 0.34f, 0.40f),
            new Color(0.20f, 0.36f, 0.30f), new Color(0.62f, 0.64f, 0.66f), new Color(0.30f, 0.48f, 0.42f),
            new Color(0.55f, 0.52f, 0.48f),
        };

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles = new List<int>[SlotCount];

        // uv2.x: whose hours the glass keeps (Core.Assets.WindowUse), for the window glow at night; 0 elsewhere.
        // uv2.y: minus the seed of a band of glass (one floor of one building), which the shader cuts into windows.
        readonly List<Vector2> m_Lights = new List<Vector2>();
        float m_WindowUse;
        float m_BandSeed;

        /// <summary>The seed of one floor's band of windows, from 1 to 65536 (<see cref="OpenSkylines.Core.Assets.LitWindows"/>).</summary>
        static float BandSeed(uint styleSeed, int floor) =>
            (OpenSkylines.Core.Assets.LitWindows.Hash(styleSeed * 31u + (uint)floor) & OpenSkylines.Core.Assets.LitWindows.SeedMask) + 1;

        /// <summary>Whose hours a generated building's windows keep, by its main use.</summary>
        public static OpenSkylines.Core.Assets.WindowUse WindowUseOf(BuildingUse use) => use switch
        {
            BuildingUse.Housing => OpenSkylines.Core.Assets.WindowUse.Home,
            BuildingUse.Shops => OpenSkylines.Core.Assets.WindowUse.Shop,
            BuildingUse.Offices => OpenSkylines.Core.Assets.WindowUse.Office,
            _ => OpenSkylines.Core.Assets.WindowUse.Industry,
        };

        public BuildingMeshBuilder()
        {
            for (int i = 0; i < SlotCount; i++) m_Triangles[i] = new List<int>();
        }

        public int VertexCount => m_Vertices.Count;

        public void Clear()
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            m_Lights.Clear();
            m_WindowUse = 0f;
            m_BandSeed = 0f;
            foreach (List<int> t in m_Triangles) t.Clear();
        }

        public void ToMesh(Mesh mesh)
        {
            mesh.Clear();
            mesh.indexFormat = m_Vertices.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(m_Vertices);
            mesh.SetNormals(m_Normals);
            mesh.SetUVs(2, m_Lights);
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
            // The shop front lights up with shop hours (or office hours) at night.
            if (shopFront)
            {
                m_WindowUse = (float)WindowUseOf(groundUse);
                m_BandSeed = BandSeed(b.StyleSeed, 0);
            }

            AddBox(f, ground, ground + b.GroundFloorHeight, shopFront ? ShopFront : wall, top: b.Floors == 1);
            m_WindowUse = 0f;
            m_BandSeed = 0f;
            if (b.Floors > 1) AddBox(f, ground + b.GroundFloorHeight, ground + b.WallHeight, wall, top: true);

            // Window bands, slightly proud of the wall.
            if (main != BuildingUse.Industry)
            {
                m_WindowUse = (float)WindowUseOf(main);
                var proud = new Rect2(f.Centre, f.Forward, f.HalfSize + 0.04f);
                for (int floor = shopFront ? 1 : 0; floor < b.Floors; floor++)
                {
                    float y0 = ground + (floor == 0 ? 0f : b.GroundFloorHeight + (floor - 1) * b.UpperFloorHeight);
                    float h = floor == 0 ? b.GroundFloorHeight : b.UpperFloorHeight;
                    m_BandSeed = BandSeed(b.StyleSeed, floor);
                    AddBox(proud, y0 + h * 0.3f, y0 + h * 0.75f, Windows, top: false, bottom: false);
                }

                m_WindowUse = 0f;
                m_BandSeed = 0f;
            }

            float eaves = ground + b.WallHeight;
            if (b.Roof == RoofKind.Gable) AddGable(f, eaves, b.RoofHeight, TileRoof, wall);
            else AddBox(new Rect2(f.Centre, f.Forward, f.HalfSize), eaves, eaves + b.RoofHeight, FlatRoof);
        }

        /// <summary>
        /// A building or demolition site as <see cref="SiteStages"/> describes
        /// it: hoarding round the plot, the dug ground, basement slab, the
        /// bare frame (floor slabs and columns), scaffolding (netted on a
        /// demolition), a tower crane's mast and a rubble heap. The finished
        /// building itself, when the look shows it, the crane's turning jib
        /// and the site kit are drawn by the caller.
        /// </summary>
        public void AddSite(in Building b, in SiteLook look, float lowestGround)
        {
            Rect2 f = b.Footprint;
            float ground = b.GroundLevel;

            if (look.Hoarding)
            {
                // 2.4 m site hoarding just inside the plot edge.
                Rect2 plot = b.Plot;
                var inner = new Rect2(plot.Centre, plot.Forward, plot.HalfSize - 0.3f);
                AddFence(inner, PlotGround(lowestGround, ground), 2.4f, 0.08f, Hoarding);
            }

            // Bare, worked ground over the footprint and a margin, until the building or its slab covers it.
            bool slabDone = look.FloorsUp > 0 || look.ShowBuilding;
            if (!slabDone)
            {
                var pad = new Rect2(f.Centre, f.Forward, f.HalfSize + 1f);
                AddBox(pad, math.min(lowestGround, ground) - 0.2f, ground + 0.06f, Earth);
            }

            if (look.PitDepth > 0f && !look.IsDemolition)
            {
                // Spoil heap beside the pit, growing with the dig.
                float heap = math.min(4f, look.PitDepth * 0.6f);
                float2 at = f.Point(new float2(-f.HalfSize.x * 0.5f, -f.HalfSize.y - 2.5f));
                AddHeap(new Rect2(at, f.Forward, new float2(math.max(2f, f.HalfSize.x * 0.4f), 2f)), ground, heap, Earth);
            }

            if (look.Phase == SitePhase.Foundations && look.PitDepth > 0f)
            {
                // The slab spreads back to front as the foundations are cast.
                float share = math.saturate(1f - look.BasementTopDepth / look.PitDepth);
                if (share > 0.02f)
                {
                    float depth = f.HalfSize.y * share;
                    var cast = new Rect2(f.Point(new float2(0f, -f.HalfSize.y + depth)), f.Forward, new float2(f.HalfSize.x, depth));
                    AddBox(cast, ground - 0.1f, ground + 0.25f, Concrete);
                }
            }

            if (look.FloorsUp > 0 && !look.ShowBuilding)
            {
                AddFrame(b, look.FloorsUp, look.FrameHeight, lowestGround);
            }

            if (look.ScaffoldHeight > 0f)
            {
                var around = new Rect2(f.Centre, f.Forward, f.HalfSize + 0.9f);
                AddScaffold(around, ground, ground + look.ScaffoldHeight, look.Netting);
            }

            if (look.TowerCrane)
            {
                float2 at = CraneBase(f);
                AddBox(new Rect2(at, f.Forward, new float2(2.4f, 2.4f)), ground - 0.3f, ground + 0.4f, Concrete);
                AddLattice(new Rect2(at, f.Forward, new float2(0.8f, 0.8f)), ground + 0.4f, ground + look.CraneHeight, Crane);
            }

            if (look.RubbleHeight > 0.05f)
            {
                var heap = new Rect2(f.Centre, f.Forward, f.HalfSize * math.max(0.2f, look.RubbleSpread));
                AddHeap(heap, ground, look.RubbleHeight, Rubble);
            }
        }

        /// <summary>Where a tower crane stands: beside the building, on its right, a third of the way back.</summary>
        public static float2 CraneBase(in Rect2 footprint) =>
            footprint.Point(new float2(footprint.HalfSize.x + 3.5f, -footprint.HalfSize.y * 0.33f));

        static float PlotGround(float lowest, float ground) => math.min(lowest, ground);

        /// <summary>The bare concrete frame: a slab at each floor and columns about every 6 m.</summary>
        void AddFrame(in Building b, int floors, float top, float lowestGround)
        {
            Rect2 f = b.Footprint;
            float ground = b.GroundLevel;
            if (ground - lowestGround > 0.05f) AddBox(f, lowestGround, ground, Concrete);
            AddBox(f, ground - 0.1f, ground + 0.25f, Concrete);
            float floorHeight = top / math.max(1, floors);
            for (int i = 1; i <= floors; i++)
            {
                float y = ground + i * floorHeight;
                AddBox(f, y - 0.3f, y, Concrete);
            }

            int nx = math.max(2, (int)math.ceil(f.HalfSize.x * 2f / 6f) + 1);
            int nz = math.max(2, (int)math.ceil(f.HalfSize.y * 2f / 6f) + 1);
            for (int ix = 0; ix < nx; ix++)
            {
                for (int iz = 0; iz < nz; iz++)
                {
                    bool edge = ix == 0 || iz == 0 || ix == nx - 1 || iz == nz - 1;
                    if (!edge && (ix + iz) % 2 == 1) continue; // fewer inner columns
                    float2 local = new float2(-f.HalfSize.x + 0.25f + ix * (f.HalfSize.x * 2f - 0.5f) / (nx - 1),
                        -f.HalfSize.y + 0.25f + iz * (f.HalfSize.y * 2f - 0.5f) / (nz - 1));
                    AddBox(new Rect2(f.Point(local), f.Forward, new float2(0.22f, 0.22f)), ground, ground + top, Concrete, top: false);
                }
            }

            // The lift and stair core runs a storey ahead of the slabs.
            float2 core = f.Point(new float2(0f, -f.HalfSize.y * 0.3f));
            float coreTop = math.min(b.Height, top + floorHeight);
            AddBox(new Rect2(core, f.Forward, math.min(new float2(2.5f, 2.5f), f.HalfSize * 0.4f)), ground, ground + coreTop, Concrete);
        }

        /// <summary>Tube scaffolding round a rectangle: standards every 2.5 m, a boarded lift every 2 m, wrapped in netting when asked.</summary>
        void AddScaffold(in Rect2 r, float y0, float y1, bool netting)
        {
            Span4(r, out float2 a, out float2 b, out float2 c, out float2 d);
            float2[] corners = { a, b, c, d };
            for (int s = 0; s < 4; s++)
            {
                float2 p0 = corners[s], p1 = corners[(s + 1) % 4];
                float length = math.length(p1 - p0);
                if (length < 0.1f) continue;
                float2 dir = (p1 - p0) / length;
                int bays = math.max(1, (int)math.round(length / 2.5f));
                for (int i = 0; i < bays; i++)
                {
                    float2 at = p0 + dir * (i * length / bays);
                    AddBox(new Rect2(at, dir, new float2(0.05f, 0.05f)), y0, y1, Scaffold, top: false);
                }

                float2 mid = (p0 + p1) * 0.5f;
                var board = new Rect2(mid, dir, new float2(0.6f, length * 0.5f));
                for (float y = y0 + 2f; y <= y1 - 0.2f; y += 2f)
                {
                    AddBox(board, y - 0.06f, y, Scaffold, top: true);
                }

                if (netting)
                {
                    // The net hangs on the outside face of the scaffold.
                    float2 outward = new float2(dir.y, -dir.x);
                    if (math.dot(outward, mid - r.Centre) < 0f) outward = -outward;
                    AddBox(new Rect2(mid + outward * 0.65f, dir, new float2(0.02f, length * 0.5f + 0.65f)), y0 + 0.2f, y1, Netting, top: false);
                }
            }
        }

        /// <summary>A fence of panels along the edge of a rectangle.</summary>
        void AddFence(in Rect2 r, float y0, float height, float thickness, int slot)
        {
            Span4(r, out float2 a, out float2 b, out float2 c, out float2 d);
            float2[] corners = { a, b, c, d };
            for (int s = 0; s < 4; s++)
            {
                float2 p0 = corners[s], p1 = corners[(s + 1) % 4];
                float length = math.length(p1 - p0);
                if (length < 0.1f) continue;
                float2 dir = (p1 - p0) / length;
                AddBox(new Rect2((p0 + p1) * 0.5f, dir, new float2(thickness, length * 0.5f)), y0, y0 + height, slot);
            }
        }

        /// <summary>A square lattice mast: four legs and cross-bracing every few metres, drawn as solid boxes.</summary>
        public void AddLattice(in Rect2 r, float y0, float y1, int slot)
        {
            Span4(r, out float2 a, out float2 b, out float2 c, out float2 d);
            float2[] legs = { a, b, c, d };
            foreach (float2 leg in legs)
            {
                AddBox(new Rect2(leg, r.Forward, new float2(0.09f, 0.09f)), y0, y1, slot, top: false);
            }

            for (float y = y0 + 2.5f; y < y1; y += 2.5f)
            {
                AddFence(r, y - 0.08f, 0.16f, 0.05f, slot);
            }
        }

        /// <summary>A heap: a truncated pyramid over a rectangle, its top half as wide.</summary>
        public void AddHeap(in Rect2 r, float y0, float height, int slot)
        {
            Span4(r, out float2 a, out float2 b, out float2 c, out float2 d);
            float2 m = r.Centre;
            Vector3 P(float2 xz, float y) => new Vector3(xz.x, y, xz.y);
            float2 ta = m + (a - m) * 0.45f, tb = m + (b - m) * 0.45f, tc = m + (c - m) * 0.45f, td = m + (d - m) * 0.45f;
            float y1 = y0 + height;
            AddQuad(P(a, y0), P(b, y0), P(tb, y1), P(ta, y1), slot);
            AddQuad(P(b, y0), P(c, y0), P(tc, y1), P(tb, y1), slot);
            AddQuad(P(c, y0), P(d, y0), P(td, y1), P(tc, y1), slot);
            AddQuad(P(d, y0), P(a, y0), P(ta, y1), P(td, y1), slot);
            AddQuad(P(ta, y1), P(tb, y1), P(tc, y1), P(td, y1), slot);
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
            for (int k = 0; k < 4; k++) m_Lights.Add(new Vector2(m_WindowUse, -m_BandSeed));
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
            for (int k = 0; k < 3; k++) m_Lights.Add(new Vector2(m_WindowUse, -m_BandSeed));
            List<int> t = m_Triangles[slot];
            t.Add(i); t.Add(i + 1); t.Add(i + 2);
        }
    }
}
