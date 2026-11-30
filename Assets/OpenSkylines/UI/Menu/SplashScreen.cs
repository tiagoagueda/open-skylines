using System.Collections;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation;
using OpenSkylines.Presentation.Debugging;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The game's splash screen (issue #830), over the start menu once per
    /// launch: a city that builds itself, timed by <see cref="SplashPlan"/>. A
    /// click, a key or a gamepad button fades it out. Unity's own splash is
    /// off (the project settings and <c>Editor/PlayerBuild.cs</c>).
    /// </summary>
    public sealed class SplashScreen : MonoBehaviour
    {
        /// <summary>Above every other document of the interface.</summary>
        const int SortingOrder = 1000;

        static bool s_Shown;

        VisualElement m_Cover;
        SplashCity m_City;
        Label m_Title;
        Label m_Line;
        float m_Time;
        float m_FadeFrom = -1f;
        bool m_Reduced;
        int m_Seed;
        string m_Shot;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Shown = false;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (s_Shown || Application.isEditor || SceneManager.GetActiveScene().name != GameFlow.MenuScene
                || !SplashPlan.ShouldShow(System.Environment.GetCommandLineArgs(), Application.isBatchMode))
            {
                return;
            }

            s_Shown = true;
            var host = new GameObject("Splash Screen");
            DontDestroyOnLoad(host);
            host.AddComponent<SplashScreen>();
        }

        void Awake()
        {
            m_Reduced = MotionComfort.Reduced;
            m_Seed = System.Environment.TickCount;
            m_Shot = DevCommandLine.Value(SplashPlan.ShotSwitch);

            VisualElement root = Ui.CreateDocument(gameObject, SortingOrder);
            m_Cover = Ui.Box("os-fill");
            m_Cover.pickingMode = PickingMode.Position; // nothing under it can be clicked
            m_City = new SplashCity().Classes("os-fill");
            m_Cover.Add(m_City);

            m_Title = Ui.Raw("Open<color=#F2B544>Skylines</color>", "os-splash-title"); // i18n-ignore: the name
            m_Cover.Add(m_Title);
            m_Line = Ui.Raw(string.Empty, "os-splash-line");
            m_Cover.Add(m_Line);
            m_Cover.Add(Ui.Text("Click or press any key to skip", "os-splash-skip"));
            root.Add(m_Cover);
            Refresh();
        }

        IEnumerator Start()
        {
            if (m_Shot == null) yield break;
            while (m_Time < SplashPlan.Length(m_Reduced) - 2f * SplashPlan.FadeSeconds) yield return null;
            yield return new WaitForEndOfFrame();
            var texture = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
            texture.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0);
            texture.Apply();
            System.IO.File.WriteAllBytes(m_Shot, texture.EncodeToPNG());
            Destroy(texture);
            Application.Quit();
        }

        void Update()
        {
            // A long first frame (the menu loading) must not eat the animation.
            m_Time += Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            if (m_FadeFrom < 0f && (m_Time >= SplashPlan.Length(m_Reduced) - SplashPlan.FadeSeconds || (m_Shot == null && SkipPressed())))
            {
                m_FadeFrom = m_Time;
            }

            if (m_FadeFrom >= 0f)
            {
                float left = 1f - (m_Time - m_FadeFrom) / SplashPlan.FadeSeconds;
                if (left <= 0f)
                {
                    Destroy(gameObject);
                    return;
                }

                m_Cover.style.opacity = left;
            }

            Refresh();
        }

        static bool SkipPressed()
        {
            if (Keyboard.current?.anyKey.wasPressedThisFrame ?? false) return true;
            Mouse mouse = Mouse.current;
            if (mouse != null && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame)) return true;
            Gamepad pad = Gamepad.current;
            return pad != null && (pad.buttonSouth.wasPressedThisFrame || pad.startButton.wasPressedThisFrame);
        }

        void Refresh()
        {
            float t = SplashPlan.SceneTime(m_Time, m_Reduced);
            m_City.Show(t, m_Reduced ? 0f : m_Time);
            float title = SplashPlan.Title(t);
            m_Title.style.opacity = title;
            m_Title.style.translate = new Translate(0f, (1f - title) * 18f);
            string line = Translations.T(SplashPlan.Line(m_Time, m_Seed));
            if (m_Line.text != line) m_Line.text = line;
        }
    }

    /// <summary>The splash screen's picture: sky, hills, a road with a bus, buildings rising under a crane, trees and lit windows.</summary>
    sealed class SplashCity : VisualElement
    {
        // Each plot's width and full height as shares of the stage, left to right, and its walls.
        static readonly (float Width, float Height, Color Wall)[] s_Plots =
        {
            (0.075f, 0.30f, new Color(0.86f, 0.55f, 0.40f)),
            (0.090f, 0.52f, new Color(0.42f, 0.62f, 0.70f)),
            (0.070f, 0.24f, new Color(0.93f, 0.78f, 0.52f)),
            (0.085f, 0.66f, new Color(0.36f, 0.47f, 0.62f)),
            (0.095f, 0.82f, new Color(0.30f, 0.55f, 0.56f)),
            (0.070f, 0.40f, new Color(0.78f, 0.45f, 0.45f)),
            (0.088f, 0.60f, new Color(0.55f, 0.52f, 0.66f)),
            (0.072f, 0.28f, new Color(0.90f, 0.66f, 0.42f)),
            (0.080f, 0.46f, new Color(0.45f, 0.64f, 0.52f)),
        };

        static readonly Color s_Lit = new Color(1f, 0.86f, 0.45f), s_Dark = new Color(0.12f, 0.19f, 0.27f, 0.75f);

        float m_Time, m_Clock;

        public SplashCity()
        {
            pickingMode = PickingMode.Ignore;
            generateVisualContent += Draw;
        }

        /// <summary>Draws the scene at <paramref name="time"/>; <paramref name="clock"/> moves what keeps moving (0 holds it still).</summary>
        public void Show(float time, float clock)
        {
            m_Time = time;
            m_Clock = clock;
            MarkDirtyRepaint();
        }

        void Draw(MeshGenerationContext context)
        {
            Rect r = contentRect;
            if (r.width <= 0f || r.height <= 0f) return;
            Painter2D p = context.painter2D;

            // Dusk: the longer it runs, the darker, so the windows show.
            float dusk = SplashPlan.Lights(m_Time);
            Quad(p, r.x, r.y, r.width, r.height, Color.Lerp(new Color(0.55f, 0.76f, 0.86f), new Color(0.10f, 0.15f, 0.24f), dusk));
            float street = r.y + r.height * 0.74f;
            Disc(p, new Vector2(r.x + r.width * 0.82f, r.y + r.height * (0.22f + 0.2f * dusk)), r.height * 0.05f,
                Color.Lerp(new Color(1f, 0.86f, 0.45f), new Color(0.98f, 0.62f, 0.35f), dusk));
            Hill(p, r, street, r.x + r.width * 0.2f, r.width * 0.34f, r.height * 0.14f, new Color(0.27f, 0.43f, 0.40f));
            Hill(p, r, street, r.x + r.width * 0.74f, r.width * 0.42f, r.height * 0.18f, new Color(0.22f, 0.37f, 0.36f));
            Quad(p, r.x, street, r.width, r.yMax - street, new Color(0.14f, 0.24f, 0.22f));

            DrawBuildings(p, r, street);
            DrawRoad(p, r, street);
        }

        void DrawBuildings(Painter2D p, Rect r, float street)
        {
            float stage = Mathf.Min(r.width * 0.86f, r.height * 1.5f);
            float tallest = r.height * 0.42f;
            float total = 0f;
            foreach (var plot in s_Plots) total += plot.Width;
            float gap = stage * (1f - total) / (s_Plots.Length - 1);
            float x = r.center.x - stage * 0.5f;
            int craneAt = SplashPlan.CranePlot(m_Time);
            float craneX = 0f, craneTop = 0f, craneWidth = 0f;
            float lights = SplashPlan.Lights(m_Time);

            for (int i = 0; i < s_Plots.Length; i++)
            {
                float width = stage * s_Plots[i].Width;
                float full = tallest * s_Plots[i].Height;
                float risen = SplashPlan.Building(i, m_Time);
                float height = full * risen;
                if (height > 1f)
                {
                    Quad(p, x, street - height, width, height, s_Plots[i].Wall);
                    DrawWindows(p, x, street, width, height, i, lights);
                    if (risen < 0.999f)
                    {
                        // Scaffolding on the floor being built.
                        Line(p, new Vector2(x - 3f, street - height - 6f), new Vector2(x + width + 3f, street - height - 6f), new Color(0.93f, 0.73f, 0.3f), 2f);
                        for (float post = x; post <= x + width + 0.5f; post += width / 3f)
                        {
                            Line(p, new Vector2(post, street - height), new Vector2(post, street - height - 10f), new Color(0.93f, 0.73f, 0.3f), 2f);
                        }
                    }
                    else
                    {
                        Quad(p, x - 2f, street - height - 4f, width + 4f, 4f, new Color(0.10f, 0.16f, 0.2f));
                    }
                }

                if (i == craneAt)
                {
                    craneX = x + width * 0.5f;
                    craneTop = street - full - r.height * 0.09f;
                    craneWidth = width;
                }

                // A tree pops up in the gap once the house beside it is up.
                if (i < s_Plots.Length - 1 && risen > 0.6f)
                {
                    float grown = Mathf.Clamp01((risen - 0.6f) / 0.4f);
                    var at = new Vector2(x + width + gap * 0.5f, street - 24f * grown);
                    Line(p, new Vector2(at.x, street), at, new Color(0.62f, 0.44f, 0.30f), 3f);
                    Disc(p, at + new Vector2(0f, -6f * grown), Mathf.Min(gap * 0.7f, 11f) * grown, new Color(0.36f, 0.66f, 0.38f));
                }

                x += width + gap;
            }

            if (craneAt >= 0)
            {
                var yellow = new Color(0.96f, 0.72f, 0.22f);
                float mast = craneX - craneWidth * 0.75f;
                float swing = Mathf.Sin(m_Clock * 3f) * craneWidth * 0.18f;
                Line(p, new Vector2(mast, street), new Vector2(mast, craneTop), yellow, 4f);
                Line(p, new Vector2(mast - craneWidth * 0.45f, craneTop), new Vector2(craneX + craneWidth * 0.6f, craneTop), yellow, 4f);
                Quad(p, mast - craneWidth * 0.5f, craneTop - 3f, craneWidth * 0.2f, 11f, new Color(0.25f, 0.3f, 0.35f));
                var hook = new Vector2(craneX + swing, craneTop + r.height * 0.045f);
                Line(p, new Vector2(craneX + swing, craneTop), hook, new Color(0.85f, 0.88f, 0.9f), 1.5f);
                Quad(p, hook.x - 11f, hook.y, 22f, 7f, new Color(0.86f, 0.4f, 0.3f));
            }
        }

        static void DrawWindows(Painter2D p, float left, float street, float width, float height, int plot, float lights)
        {
            const float size = 6f, step = 13f;
            int columns = Mathf.Max(1, (int)((width - 8f) / step));
            float start = left + (width - (columns * step - (step - size))) * 0.5f;
            int floor = 0;
            for (float y = street - step; y > street - height + 3f; y -= step, floor++)
            {
                for (int c = 0; c < columns; c++)
                {
                    // Which windows light, and when: fixed by the place, some staying dark.
                    int mix = (plot * 31 + floor * 17 + c * 7) % 23;
                    bool lit = mix < 17 && mix / 17f < lights;
                    Quad(p, start + c * step, y, size, size, lit ? s_Lit : s_Dark);
                }
            }
        }

        void DrawRoad(Painter2D p, Rect r, float street)
        {
            float laid = r.width * SplashPlan.Road(m_Time);
            if (laid <= 0f) return;
            float top = street + 6f, deep = Mathf.Max(18f, r.height * 0.035f);
            Quad(p, r.x, top, laid, deep, new Color(0.22f, 0.24f, 0.28f));
            for (float x = r.x + 12f; x + 18f < r.x + laid; x += 38f)
            {
                Quad(p, x, top + deep * 0.5f - 1.5f, 18f, 3f, new Color(0.93f, 0.9f, 0.75f));
            }

            if (SplashPlan.Road(m_Time) < 0.999f)
            {
                // The paver at the road's end.
                Quad(p, r.x + laid - 8f, top - 8f, 22f, deep + 6f, new Color(0.96f, 0.72f, 0.22f));
                return;
            }

            // The first bus.
            float at = r.x + r.width * (0.18f + 0.2f * Mathf.Repeat(Mathf.Max(0f, m_Time - 1.3f) / SplashPlan.Seconds * 1.6f, 1f));
            Quad(p, at, top - 8f, 46f, 20f, new Color(0.87f, 0.33f, 0.27f));
            for (int w = 0; w < 4; w++) Quad(p, at + 5f + w * 10f, top - 4f, 7f, 7f, new Color(0.82f, 0.93f, 0.97f));
            Disc(p, new Vector2(at + 11f, top + 13f), 4.5f, new Color(0.07f, 0.08f, 0.1f));
            Disc(p, new Vector2(at + 35f, top + 13f), 4.5f, new Color(0.07f, 0.08f, 0.1f));
        }

        static void Quad(Painter2D p, float x, float y, float width, float height, Color colour)
        {
            p.fillColor = colour;
            p.BeginPath();
            p.MoveTo(new Vector2(x, y));
            p.LineTo(new Vector2(x + width, y));
            p.LineTo(new Vector2(x + width, y + height));
            p.LineTo(new Vector2(x, y + height));
            p.ClosePath();
            p.Fill();
        }

        static void Disc(Painter2D p, Vector2 centre, float radius, Color colour)
        {
            if (radius <= 0.2f) return;
            p.fillColor = colour;
            p.BeginPath();
            p.Arc(centre, radius, 0f, 360f);
            p.Fill();
        }

        static void Hill(Painter2D p, Rect r, float baseline, float centre, float half, float height, Color colour)
        {
            p.fillColor = colour;
            p.BeginPath();
            p.MoveTo(new Vector2(centre - half, baseline));
            p.BezierCurveTo(new Vector2(centre - half * 0.4f, baseline - height * 1.3f), new Vector2(centre + half * 0.4f, baseline - height * 1.3f),
                new Vector2(centre + half, baseline));
            p.ClosePath();
            p.Fill();
        }

        static void Line(Painter2D p, Vector2 from, Vector2 to, Color colour, float width)
        {
            p.strokeColor = colour;
            p.lineWidth = width;
            p.BeginPath();
            p.MoveTo(from);
            p.LineTo(to);
            p.Stroke();
        }
    }
}
