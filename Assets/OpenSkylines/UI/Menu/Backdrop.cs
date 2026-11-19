using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The start menu's background: an evening sky, layered hills and a small
    /// town skyline, drawn as flat shapes in the stylised look. Slowly drifts.
    /// </summary>
    [UxmlElement]
    public partial class Backdrop : VisualElement
    {
        float m_Time;

        public Backdrop()
        {
            pickingMode = PickingMode.Ignore;
            generateVisualContent += Draw;
            schedule.Execute(() =>
            {
                m_Time += 0.05f;
                MarkDirtyRepaint();
            }).Every(50);
        }

        void Draw(MeshGenerationContext context)
        {
            Rect r = contentRect;
            if (r.width <= 0f || r.height <= 0f)
            {
                return;
            }

            DrawSky(context, r);
            Painter2D p = context.painter2D;

            Hills(p, r, 0.52f, 0.06f, 0.9f, 0.13f, new Color(0.2f, 0.29f, 0.36f));
            Hills(p, r, 0.6f, 0.05f, 1.7f, 0.31f, new Color(0.15f, 0.23f, 0.29f));
            Skyline(p, r);
            Hills(p, r, 0.76f, 0.035f, 2.6f, 0.53f, new Color(0.09f, 0.15f, 0.2f));

            // A river catching the light.
            p.fillColor = new Color(0.95f, 0.71f, 0.27f, 0.22f);
            p.BeginPath();
            float baseY = r.y + r.height * 0.88f;
            p.MoveTo(new Vector2(r.x, baseY));
            p.BezierCurveTo(new Vector2(r.x + r.width * 0.3f, baseY - 30f), new Vector2(r.x + r.width * 0.6f, baseY + 40f), new Vector2(r.xMax, baseY - 10f));
            p.LineTo(new Vector2(r.xMax, baseY + 6f));
            p.BezierCurveTo(new Vector2(r.x + r.width * 0.6f, baseY + 50f), new Vector2(r.x + r.width * 0.3f, baseY - 18f), new Vector2(r.x, baseY + 14f));
            p.ClosePath();
            p.Fill();
        }

        static void DrawSky(MeshGenerationContext context, Rect r)
        {
            MeshWriteData mesh = context.Allocate(6, 12);
            var top = new Color32(16, 26, 35, 255);
            var middle = new Color32(43, 58, 78, 255);
            var horizon = new Color32(196, 128, 74, 255);
            float midY = r.y + r.height * 0.42f;
            float horizonY = r.y + r.height * 0.62f;
            mesh.SetNextVertex(new Vertex { position = new Vector3(r.x, r.y, Vertex.nearZ), tint = top });
            mesh.SetNextVertex(new Vertex { position = new Vector3(r.xMax, r.y, Vertex.nearZ), tint = top });
            mesh.SetNextVertex(new Vertex { position = new Vector3(r.x, midY, Vertex.nearZ), tint = middle });
            mesh.SetNextVertex(new Vertex { position = new Vector3(r.xMax, midY, Vertex.nearZ), tint = middle });
            mesh.SetNextVertex(new Vertex { position = new Vector3(r.x, horizonY, Vertex.nearZ), tint = horizon });
            mesh.SetNextVertex(new Vertex { position = new Vector3(r.xMax, horizonY, Vertex.nearZ), tint = horizon });
            // Two quads, clockwise.
            foreach (ushort index in new ushort[] { 0, 1, 2, 2, 1, 3, 2, 3, 4, 4, 3, 5 })
            {
                mesh.SetNextIndex(index);
            }
        }

        void Hills(Painter2D p, Rect r, float level, float amplitude, float frequency, float phase, Color colour)
        {
            p.fillColor = colour;
            p.BeginPath();
            p.MoveTo(new Vector2(r.x, r.yMax));
            const int steps = 48;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float wave = Mathf.Sin((t * frequency * 6.283f) + phase * 10f + m_Time * 0.02f * frequency)
                             + 0.5f * Mathf.Sin(t * frequency * 15.7f + phase * 3f);
                p.LineTo(new Vector2(r.x + t * r.width, r.y + r.height * (level - amplitude * wave)));
            }

            p.LineTo(new Vector2(r.xMax, r.yMax));
            p.ClosePath();
            p.Fill();
        }

        static void Skyline(Painter2D p, Rect r)
        {
            // Deterministic blocks: a town on the middle hills, right of the menu.
            float ground = r.y + r.height * 0.66f;
            float x = r.x + r.width * 0.52f;
            uint state = 12345;
            float Next()
            {
                state = state * 1664525u + 1013904223u;
                return (state >> 8) / 16777216f;
            }

            int i = 0;
            while (x < r.x + r.width * 0.86f)
            {
                float w = r.width * (0.008f + Next() * 0.016f);
                float h = r.height * (0.03f + Next() * Next() * 0.16f);
                p.fillColor = new Color(0.11f, 0.17f, 0.22f);
                p.BeginPath();
                p.MoveTo(new Vector2(x, ground));
                p.LineTo(new Vector2(x, ground - h));
                p.LineTo(new Vector2(x + w, ground - h));
                p.LineTo(new Vector2(x + w, ground));
                p.ClosePath();
                p.Fill();

                // A few lit windows.
                p.fillColor = new Color(0.95f, 0.71f, 0.27f, 0.75f);
                for (float wy = ground - h + 6f; wy < ground - 6f; wy += 9f)
                {
                    if (Next() < 0.28f)
                    {
                        float wx = x + 3f + Next() * Mathf.Max(1f, w - 8f);
                        p.BeginPath();
                        p.MoveTo(new Vector2(wx, wy));
                        p.LineTo(new Vector2(wx + 3f, wy));
                        p.LineTo(new Vector2(wx + 3f, wy + 3f));
                        p.LineTo(new Vector2(wx, wy + 3f));
                        p.ClosePath();
                        p.Fill();
                    }
                }

                x += w + r.width * (0.001f + Next() * 0.004f);
                i++;
            }
        }
    }
}
