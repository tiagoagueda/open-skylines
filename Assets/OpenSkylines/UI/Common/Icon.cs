using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    public enum IconKind
    {
        None,
        Play,
        Pause,
        Road,
        CurvedRoad,
        Bulldoze,
        Raise,
        Lower,
        Flatten,
        Smooth,
        Restore,
        LandUse,
        Layers,
        Bell,
        Menu,
        Close,
        Search,
        Plus,
        Minus,
        DrawArea,
        Globe,
        Dice,
        Folder,
        Mountain,
    }

    /// <summary>
    /// Vector icons drawn with Painter2D in the element's text colour, so they
    /// follow the button's state (hover, selected) and scale crisply. No image
    /// assets to keep in step with the stylised look.
    /// </summary>
    [UxmlElement]
    public partial class Icon : VisualElement
    {
        IconKind m_Kind;

        [UxmlAttribute]
        public IconKind Kind
        {
            get => m_Kind;
            set
            {
                m_Kind = value;
                MarkDirtyRepaint();
            }
        }

        public Icon() : this(IconKind.None)
        {
        }

        public Icon(IconKind kind)
        {
            m_Kind = kind;
            AddToClassList("os-icon");
            pickingMode = PickingMode.Ignore;
            style.width = 20;
            style.height = 20;
            style.flexShrink = 0;
            generateVisualContent += Draw;
            RegisterCallback<CustomStyleResolvedEvent>(_ => MarkDirtyRepaint());
        }

        void Draw(MeshGenerationContext context)
        {
            Rect r = contentRect;
            if (r.width <= 0f || r.height <= 0f || m_Kind == IconKind.None)
            {
                return;
            }

            float s = Mathf.Min(r.width, r.height);
            var o = new Vector2(r.x + (r.width - s) * 0.5f, r.y + (r.height - s) * 0.5f);
            Vector2 P(float x, float y) => o + new Vector2(x, y) * s;

            Painter2D p = context.painter2D;
            Color c = resolvedStyle.color;
            p.fillColor = c;
            p.strokeColor = c;
            p.lineWidth = Mathf.Max(1.5f, s * 0.1f);
            p.lineCap = LineCap.Round;
            p.lineJoin = LineJoin.Round;

            void Line(params Vector2[] points)
            {
                p.BeginPath();
                p.MoveTo(points[0]);
                for (int i = 1; i < points.Length; i++)
                {
                    p.LineTo(points[i]);
                }

                p.Stroke();
            }

            void Fill(params Vector2[] points)
            {
                p.BeginPath();
                p.MoveTo(points[0]);
                for (int i = 1; i < points.Length; i++)
                {
                    p.LineTo(points[i]);
                }

                p.ClosePath();
                p.Fill();
            }

            void Circle(Vector2 centre, float radius, bool fill)
            {
                p.BeginPath();
                p.Arc(centre, s * radius, Angle.Degrees(0f), Angle.Degrees(360f));
                p.ClosePath();
                if (fill) p.Fill();
                else p.Stroke();
            }

            switch (m_Kind)
            {
                case IconKind.Play:
                    Fill(P(0.28f, 0.18f), P(0.82f, 0.5f), P(0.28f, 0.82f));
                    break;
                case IconKind.Pause:
                    Fill(P(0.25f, 0.18f), P(0.42f, 0.18f), P(0.42f, 0.82f), P(0.25f, 0.82f));
                    Fill(P(0.58f, 0.18f), P(0.75f, 0.18f), P(0.75f, 0.82f), P(0.58f, 0.82f));
                    break;
                case IconKind.Road:
                    Line(P(0.3f, 0.92f), P(0.42f, 0.08f));
                    Line(P(0.7f, 0.92f), P(0.58f, 0.08f));
                    p.lineWidth *= 0.7f;
                    Line(P(0.5f, 0.78f), P(0.5f, 0.64f));
                    Line(P(0.5f, 0.48f), P(0.5f, 0.36f));
                    Line(P(0.5f, 0.22f), P(0.5f, 0.12f));
                    break;
                case IconKind.CurvedRoad:
                    p.BeginPath();
                    p.MoveTo(P(0.12f, 0.9f));
                    p.BezierCurveTo(P(0.12f, 0.4f), P(0.45f, 0.18f), P(0.9f, 0.18f));
                    p.Stroke();
                    p.BeginPath();
                    p.MoveTo(P(0.36f, 0.9f));
                    p.BezierCurveTo(P(0.36f, 0.58f), P(0.58f, 0.42f), P(0.9f, 0.42f));
                    p.Stroke();
                    break;
                case IconKind.Bulldoze:
                    // Blade, body and track.
                    Fill(P(0.06f, 0.42f), P(0.2f, 0.42f), P(0.2f, 0.82f), P(0.06f, 0.82f));
                    Fill(P(0.32f, 0.3f), P(0.62f, 0.3f), P(0.7f, 0.56f), P(0.32f, 0.56f));
                    Line(P(0.2f, 0.6f), P(0.32f, 0.52f));
                    Circle(P(0.42f, 0.74f), 0.1f, false);
                    Circle(P(0.8f, 0.74f), 0.1f, false);
                    Line(P(0.42f, 0.64f), P(0.8f, 0.64f));
                    Line(P(0.42f, 0.84f), P(0.8f, 0.84f));
                    break;
                case IconKind.Raise:
                    Fill(P(0.08f, 0.88f), P(0.5f, 0.42f), P(0.92f, 0.88f));
                    Line(P(0.5f, 0.32f), P(0.5f, 0.06f));
                    Line(P(0.38f, 0.18f), P(0.5f, 0.06f), P(0.62f, 0.18f));
                    break;
                case IconKind.Lower:
                    Fill(P(0.08f, 0.5f), P(0.32f, 0.5f), P(0.5f, 0.88f), P(0.68f, 0.5f), P(0.92f, 0.5f), P(0.92f, 0.92f), P(0.08f, 0.92f));
                    Line(P(0.5f, 0.06f), P(0.5f, 0.36f));
                    Line(P(0.38f, 0.24f), P(0.5f, 0.36f), P(0.62f, 0.24f));
                    break;
                case IconKind.Flatten:
                    Fill(P(0.08f, 0.62f), P(0.92f, 0.62f), P(0.92f, 0.9f), P(0.08f, 0.9f));
                    Line(P(0.2f, 0.18f), P(0.2f, 0.44f));
                    Line(P(0.8f, 0.18f), P(0.8f, 0.44f));
                    Line(P(0.08f, 0.5f), P(0.92f, 0.5f));
                    break;
                case IconKind.Smooth:
                    p.BeginPath();
                    p.MoveTo(P(0.06f, 0.7f));
                    p.BezierCurveTo(P(0.3f, 0.7f), P(0.35f, 0.3f), P(0.5f, 0.3f));
                    p.BezierCurveTo(P(0.65f, 0.3f), P(0.7f, 0.7f), P(0.94f, 0.7f));
                    p.Stroke();
                    p.lineWidth *= 0.6f;
                    Line(P(0.1f, 0.88f), P(0.9f, 0.88f));
                    break;
                case IconKind.Restore:
                    p.BeginPath();
                    p.Arc(P(0.5f, 0.52f), s * 0.32f, Angle.Degrees(-60f), Angle.Degrees(220f));
                    p.Stroke();
                    Fill(P(0.62f, 0.06f), P(0.82f, 0.26f), P(0.56f, 0.32f));
                    break;
                case IconKind.LandUse:
                    Fill(P(0.1f, 0.1f), P(0.46f, 0.1f), P(0.46f, 0.46f), P(0.1f, 0.46f));
                    Fill(P(0.54f, 0.54f), P(0.9f, 0.54f), P(0.9f, 0.9f), P(0.54f, 0.9f));
                    p.lineWidth *= 0.7f;
                    Line(P(0.54f, 0.1f), P(0.9f, 0.1f), P(0.9f, 0.46f), P(0.54f, 0.46f), P(0.54f, 0.1f));
                    Line(P(0.1f, 0.54f), P(0.46f, 0.54f), P(0.46f, 0.9f), P(0.1f, 0.9f), P(0.1f, 0.54f));
                    break;
                case IconKind.Layers:
                    Fill(P(0.5f, 0.12f), P(0.92f, 0.34f), P(0.5f, 0.56f), P(0.08f, 0.34f));
                    Line(P(0.08f, 0.52f), P(0.5f, 0.74f), P(0.92f, 0.52f));
                    Line(P(0.08f, 0.7f), P(0.5f, 0.92f), P(0.92f, 0.7f));
                    break;
                case IconKind.Bell:
                    p.BeginPath();
                    p.MoveTo(P(0.18f, 0.74f));
                    p.LineTo(P(0.26f, 0.62f));
                    p.LineTo(P(0.26f, 0.42f));
                    p.BezierCurveTo(P(0.26f, 0.12f), P(0.74f, 0.12f), P(0.74f, 0.42f));
                    p.LineTo(P(0.74f, 0.62f));
                    p.LineTo(P(0.82f, 0.74f));
                    p.ClosePath();
                    p.Fill();
                    Circle(P(0.5f, 0.82f), 0.08f, true);
                    break;
                case IconKind.Menu:
                    Line(P(0.16f, 0.26f), P(0.84f, 0.26f));
                    Line(P(0.16f, 0.5f), P(0.84f, 0.5f));
                    Line(P(0.16f, 0.74f), P(0.84f, 0.74f));
                    break;
                case IconKind.Close:
                    Line(P(0.22f, 0.22f), P(0.78f, 0.78f));
                    Line(P(0.78f, 0.22f), P(0.22f, 0.78f));
                    break;
                case IconKind.Search:
                    Circle(P(0.42f, 0.42f), 0.24f, false);
                    Line(P(0.6f, 0.6f), P(0.86f, 0.86f));
                    break;
                case IconKind.Plus:
                    Line(P(0.2f, 0.5f), P(0.8f, 0.5f));
                    Line(P(0.5f, 0.2f), P(0.5f, 0.8f));
                    break;
                case IconKind.Minus:
                    Line(P(0.2f, 0.5f), P(0.8f, 0.5f));
                    break;
                case IconKind.DrawArea:
                    p.lineWidth *= 0.8f;
                    Line(P(0.14f, 0.3f), P(0.14f, 0.14f), P(0.3f, 0.14f));
                    Line(P(0.7f, 0.14f), P(0.86f, 0.14f), P(0.86f, 0.3f));
                    Line(P(0.86f, 0.7f), P(0.86f, 0.86f), P(0.7f, 0.86f));
                    Line(P(0.3f, 0.86f), P(0.14f, 0.86f), P(0.14f, 0.7f));
                    Fill(P(0.36f, 0.36f), P(0.64f, 0.36f), P(0.64f, 0.64f), P(0.36f, 0.64f));
                    break;
                case IconKind.Globe:
                    Circle(P(0.5f, 0.5f), 0.38f, false);
                    p.lineWidth *= 0.7f;
                    Line(P(0.12f, 0.5f), P(0.88f, 0.5f));
                    p.BeginPath();
                    p.MoveTo(P(0.5f, 0.12f));
                    p.BezierCurveTo(P(0.24f, 0.36f), P(0.24f, 0.64f), P(0.5f, 0.88f));
                    p.BezierCurveTo(P(0.76f, 0.64f), P(0.76f, 0.36f), P(0.5f, 0.12f));
                    p.Stroke();
                    break;
                case IconKind.Dice:
                    p.lineWidth *= 0.8f;
                    Line(P(0.14f, 0.14f), P(0.86f, 0.14f), P(0.86f, 0.86f), P(0.14f, 0.86f), P(0.14f, 0.14f));
                    foreach (Vector2 d in new[] { new Vector2(0.32f, 0.32f), new Vector2(0.5f, 0.5f), new Vector2(0.68f, 0.68f) })
                    {
                        Circle(P(d.x, d.y), 0.07f, true);
                    }

                    break;
                case IconKind.Folder:
                    Fill(P(0.08f, 0.22f), P(0.4f, 0.22f), P(0.48f, 0.32f), P(0.92f, 0.32f), P(0.92f, 0.82f), P(0.08f, 0.82f));
                    break;
                case IconKind.Mountain:
                    Fill(P(0.04f, 0.86f), P(0.36f, 0.3f), P(0.52f, 0.56f), P(0.66f, 0.4f), P(0.96f, 0.86f));
                    break;
            }
        }
    }
}
