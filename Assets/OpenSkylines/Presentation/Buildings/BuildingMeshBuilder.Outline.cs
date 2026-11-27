using System.Collections.Generic;
using OpenSkylines.Core.Zoning;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Buildings
{
    /// <summary>
    /// Buildings on footprints that aren't rectangles (issue #263): walls
    /// along every edge of the outline, courtyard walls facing in, window
    /// bands per floor on each edge long enough for windows, and a roof over
    /// the polygon: flat behind a parapet, or for a pitched roof an
    /// approximation of a hipped one (every edge slopes up to the outline
    /// moved in, which is capped flat), flat when the outline is too narrow
    /// for even a shallow one.
    /// </summary>
    public sealed partial class BuildingMeshBuilder
    {
        /// <summary>Edges shorter than this get no window band, metres.</summary>
        const float MinWindowEdge = 2f;

        /// <summary>How far in a pitched roof tries to slope, as shares of the footprint's half depth, widest first.</summary>
        static readonly float[] HipInsets = { 0.8f, 0.6f, 0.4f, 0.25f };

        /// <summary>
        /// A finished building on its real outline; the rectangle as
        /// the two-argument AddBuilding draws it when
        /// <paramref name="outline"/> is null. On slopes the base is the outline
        /// in concrete down to the lowest ground (no stepped lower floors yet).
        /// </summary>
        public void AddBuilding(in Building b, in SlopeSurvey groundUnder, FootprintOutline outline)
        {
            if (outline == null)
            {
                AddBuilding(b, groundUnder);
                return;
            }

            float ground = b.GroundLevel;
            int wall = WallSlotOf(b, Style, StyleFallbackYear);
            BuildingStyleEra era = EraOf(b);
            BuildingUse main = b.MainUse;

            if (SlopedSite.BaseFor(groundUnder, ground) != SlopeBase.None)
            {
                AddPrism(outline, groundUnder.Lowest - 0.3f, ground, Concrete, top: false);
            }

            BuildingUse groundUse = b.GroundFloorUse;
            bool shopFront = groundUse == BuildingUse.Shops || (groundUse == BuildingUse.Offices && main == BuildingUse.Housing);
            if (shopFront)
            {
                m_WindowUse = (float)WindowUseOf(groundUse);
                m_BandSeed = BandSeed(b.StyleSeed, 0);
            }

            AddPrism(outline, ground, ground + b.GroundFloorHeight, shopFront ? ShopFront : wall, top: false);
            m_WindowUse = 0f;
            m_BandSeed = 0f;
            if (b.Floors > 1) AddPrism(outline, ground + b.GroundFloorHeight, ground + b.WallHeight, wall, top: false);

            if (main != BuildingUse.Industry)
            {
                m_WindowUse = (float)WindowUseOf(main);
                for (int floor = shopFront ? 1 : 0; floor < b.Floors; floor++)
                {
                    float y0 = ground + (floor == 0 ? 0f : b.GroundFloorHeight + (floor - 1) * b.UpperFloorHeight);
                    float h = floor == 0 ? b.GroundFloorHeight : b.UpperFloorHeight;
                    m_BandSeed = BandSeed(b.StyleSeed, floor);
                    AddWindowBands(outline, y0 + h * (era?.WindowSill ?? 0.3f), y0 + h * (era?.WindowHead ?? 0.75f));
                }

                m_WindowUse = 0f;
                m_BandSeed = 0f;
            }

            AddOutlineRoof(b, outline, ground + b.WallHeight, era);
        }

        /// <summary>The roof over an outline, the way <c>AddRoof</c> picks it for a rectangle.</summary>
        void AddOutlineRoof(in Building b, FootprintOutline outline, float eaves, BuildingStyleEra era)
        {
            if (b.Roof != RoofKind.Gable)
            {
                AddPrism(outline, eaves, eaves + b.RoofHeight, FlatRoof, top: true);
                return;
            }

            StyleRoof form = era?.PitchedRoof ?? StyleRoof.AlongStreet;
            float rise = b.RoofHeight * math.saturate(era?.RoofRise ?? 1f);
            float parapet = math.min(b.RoofHeight, BuildingGenerator.ParapetHeight);
            if (form == StyleRoof.Flat || rise < 0.3f)
            {
                AddPrism(outline, eaves, eaves + parapet, FlatRoof, top: true);
                return;
            }

            // The pitch a rectangle of the footprint's depth would have, sloping in as far as the outline allows.
            float halfDepth = math.max(0.5f, math.min(b.Footprint.HalfSize.x, b.Footprint.HalfSize.y));
            float slope = rise / halfDepth;
            foreach (float share in HipInsets)
            {
                float inset = halfDepth * share;
                FootprintOutline top = outline.Inset(inset);
                if (top == null) continue;
                List<int> cap = top.Triangulate(out float[] capPoints);
                if (cap.Count == 0) continue;

                float y1 = eaves + slope * inset;
                for (int r = 0; r < outline.RingCount; r++)
                {
                    float[] low = outline.Ring(r), high = top.Ring(r);
                    int n = low.Length / 2;
                    for (int i = 0; i < n; i++)
                    {
                        int j = (i + 1) % n;
                        var a = new Vector3(low[2 * i], eaves, low[2 * i + 1]);
                        var c = new Vector3(low[2 * j], eaves, low[2 * j + 1]);
                        var d = new Vector3(high[2 * j], y1, high[2 * j + 1]);
                        var e = new Vector3(high[2 * i], y1, high[2 * i + 1]);
                        AddQuadFacing(a, c, d, e, Vector3.up, TileRoof);
                    }
                }

                AddCap(cap, capPoints, y1, FlatRoof);
                return;
            }

            AddPrism(outline, eaves, eaves + parapet, FlatRoof, top: true);
        }

        /// <summary>Upright walls along every edge of an outline from y0 to y1, facing out (into the courtyard for a hole); capped when asked.</summary>
        void AddPrism(FootprintOutline outline, float y0, float y1, int slot, bool top)
        {
            for (int r = 0; r < outline.RingCount; r++)
            {
                float[] ring = outline.Ring(r);
                int n = ring.Length / 2;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    AddWall(new float2(ring[2 * i], ring[2 * i + 1]), new float2(ring[2 * j], ring[2 * j + 1]), y0, y1, slot, 0f);
                }
            }

            if (top)
            {
                List<int> cap = outline.Triangulate(out float[] points);
                AddCap(cap, points, y1, slot);
            }
        }

        /// <summary>A band of glass on each edge long enough for windows, slightly proud of the wall.</summary>
        void AddWindowBands(FootprintOutline outline, float y0, float y1)
        {
            for (int r = 0; r < outline.RingCount; r++)
            {
                float[] ring = outline.Ring(r);
                int n = ring.Length / 2;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    var p = new float2(ring[2 * i], ring[2 * i + 1]);
                    var q = new float2(ring[2 * j], ring[2 * j + 1]);
                    float length = math.length(q - p);
                    if (length < MinWindowEdge) continue;
                    // Stop short of the corners, so bands on neighbouring edges do not cross.
                    float2 along = (q - p) / length * 0.3f;
                    AddWall(p + along, q - along, y0, y1, Windows, 0.04f);
                }
            }
        }

        /// <summary>A wall on the edge p to q, its outside on the edge's right (outer rings turn counter-clockwise), pushed out by proud metres.</summary>
        void AddWall(float2 p, float2 q, float y0, float y1, int slot, float proud)
        {
            float2 e = q - p;
            float length = math.length(e);
            if (length < 1e-4f) return;
            float2 outward = new float2(e.y, -e.x) / length;
            p += outward * proud;
            q += outward * proud;
            AddQuadFacing(new Vector3(p.x, y0, p.y), new Vector3(q.x, y0, q.y), new Vector3(q.x, y1, q.y), new Vector3(p.x, y1, p.y),
                new Vector3(outward.x, 0f, outward.y), slot);
        }

        /// <summary>Flat triangles at height y, facing up.</summary>
        void AddCap(List<int> triangles, float[] points, float y, int slot)
        {
            for (int t = 0; t + 2 < triangles.Count; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                var pa = new Vector3(points[2 * a], y, points[2 * a + 1]);
                var pb = new Vector3(points[2 * b], y, points[2 * b + 1]);
                var pc = new Vector3(points[2 * c], y, points[2 * c + 1]);
                if (Vector3.Cross(pb - pa, pc - pa).y < 0f) AddTriangle(pa, pc, pb, slot);
                else AddTriangle(pa, pb, pc, slot);
            }
        }

        /// <summary>A quad turned to face the given way (its corners in order round it).</summary>
        void AddQuadFacing(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 facing, int slot)
        {
            if (Vector3.Dot(Vector3.Cross(b - a, d - a), facing) < 0f) AddQuad(d, c, b, a, slot);
            else AddQuad(a, b, c, d, slot);
        }
    }
}
