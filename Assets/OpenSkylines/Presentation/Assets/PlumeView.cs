using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Sky;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Draws chimney smoke and steam (#382): the living <c>smoke</c> and
    /// <c>steam</c> effects of the assets drawn this frame
    /// (<see cref="AnimatedParts.Effects"/>), as soft camera-facing puffs,
    /// instanced. <see cref="AssetModels.Draw(uint, in Matrix4x4, in ModelPose)"/>
    /// hands each drawn asset with living effects to <see cref="Queue"/>;
    /// once a frame, after every view has drawn, the puffs are worked out
    /// from the movement clock (<see cref="Plumes"/>), so there is nothing
    /// to keep between frames, save or pool. Presentation only.
    /// </summary>
    public static class PlumeView
    {
        const int Batch = 1023;

        /// <summary>At most this many puffs a frame, nearest plumes first in a city of many chimneys.</summary>
        const int MaxPuffs = 6000;

        struct Emitter
        {
            public Vector3 At;
            public PlumeStyle Style;
            public float Value, Seed;
            public double Seconds;
        }

        static readonly List<(AnimationEffect effect, Vector3 at, float value)> s_Effects = new List<(AnimationEffect, Vector3, float)>();
        static readonly List<Emitter> s_Emitters = new List<Emitter>();
        static readonly List<Matrix4x4> s_Puffs = new List<Matrix4x4>();
        static readonly Matrix4x4[] s_Buffer = new Matrix4x4[Batch];
        static Material s_Material;
        static Vector3 s_Eye;
        static readonly System.Comparison<Emitter> s_Nearer = (a, b) => (a.At - s_Eye).sqrMagnitude.CompareTo((b.At - s_Eye).sqrMagnitude);
        static Mesh s_Quad;

        /// <summary>Whether plumes are drawn at all (a graphics setting or a test may turn them off).</summary>
        public static bool Enabled = true;

        /// <summary>
        /// Queues the smoke and steam of an asset drawn at <paramref name="world"/> in this pose: each
        /// effect's strength is its driver's value (use, for a chimney); the wind (<see cref="WindField.Now"/>) carries it.
        /// </summary>
        public static void Queue(AssetDefinition asset, in Matrix4x4 world, in ModelPose pose)
        {
            if (!Enabled || asset?.Animation == null || asset.Animation.Living.Count == 0) return;
            s_Effects.Clear();
            AnimatedParts.Effects(asset, world, pose, s_Effects);
            for (int i = 0; i < s_Effects.Count; i++)
            {
                (AnimationEffect effect, Vector3 at, float value) = s_Effects[i];
                if (!Plumes.TryStyle(effect.Effect, out PlumeStyle style)) continue;
                s_Emitters.Add(new Emitter
                {
                    At = at,
                    Style = style,
                    Value = value,
                    Seed = Plumes.Seed(at.x, at.y, at.z),
                    Seconds = pose.Drivers.Seconds,
                });
            }

            PlumeRenderer.EnsureExists();
        }

        /// <summary>
        /// Queues one plume of <paramref name="style"/> from a point in the world at this strength (0 to 1),
        /// at <paramref name="seconds"/> of the movement clock: a burning building's smoke (issue #391, <see cref="DamageMarks.FireSmoke"/>).
        /// </summary>
        public static void QueuePlume(Vector3 at, in PlumeStyle style, float value, double seconds)
        {
            if (!Enabled || value <= 0f) return;
            s_Emitters.Add(new Emitter { At = at, Style = style, Value = value, Seed = Plumes.Seed(at.x, at.y, at.z), Seconds = seconds });
            PlumeRenderer.EnsureExists();
        }

        /// <summary>Draws the puffs of every plume queued this frame, faded by the camera's distance.</summary>
        internal static void Flush()
        {
            if (s_Emitters.Count == 0) return;
            Camera camera = Camera.main;
            if (camera == null || !Enabled)
            {
                s_Emitters.Clear();
                return;
            }

            Vector3 eye = camera.transform.position;
            double windAt = double.NaN;
            WindSample wind = WindField.Calm;
            if (s_Emitters.Count * 8 > MaxPuffs)
            {
                s_Eye = eye;
                s_Emitters.Sort(s_Nearer);
            }

            for (int e = 0; e < s_Emitters.Count && s_Puffs.Count < MaxPuffs; e++)
            {
                Emitter em = s_Emitters[e];
                float fade = Plumes.DistanceFade(Vector3.Distance(eye, em.At));
                if (fade <= 0f) continue;
                if (em.Seconds != windAt)
                {
                    windAt = em.Seconds;
                    wind = WindField.Now(em.Seconds);
                }

                for (int i = 0; i < em.Style.Puffs; i++)
                {
                    Puff p = Plumes.At(em.Style, i, em.Seconds, em.Seed, em.Value, wind);
                    float opacity = p.Opacity * fade;
                    if (opacity < 0.01f) continue;

                    // The shader reads the puff from its matrix: radius along X, opacity along Y, shade along Z.
                    var m = Matrix4x4.identity;
                    m.m00 = p.Radius;
                    m.m11 = opacity;
                    m.m22 = Mathf.Max(0.02f, em.Style.Shade);
                    m.m03 = em.At.x + p.X;
                    m.m13 = em.At.y + p.Y;
                    m.m23 = em.At.z + p.Z;
                    s_Puffs.Add(m);
                }
            }

            s_Emitters.Clear();
            if (s_Puffs.Count == 0) return;
            if (!EnsureResources())
            {
                s_Puffs.Clear();
                return;
            }

            var parameters = new RenderParams(s_Material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
            for (int start = 0; start < s_Puffs.Count; start += Batch)
            {
                int count = Mathf.Min(Batch, s_Puffs.Count - start);
                s_Puffs.CopyTo(start, s_Buffer, 0, count);
                parameters.worldBounds = Rendering.InstanceBounds.Of(s_Quad, s_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, s_Quad, 0, s_Buffer, count);
            }

            s_Puffs.Clear();
        }

        static bool EnsureResources()
        {
            if (s_Material != null && s_Quad != null) return true;
            Shader shader = Resources.Load<Shader>("Shaders/Plume");
            if (shader == null) return false;
            s_Material = new Material(shader) { name = "Plume puff", enableInstancing = true };
            s_Quad = new Mesh { name = "Plume puff" };
            s_Quad.SetVertices(new[] { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(1, 1, 0), new Vector3(-1, 1, 0) });
            s_Quad.SetUVs(0, new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) });
            s_Quad.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            s_Quad.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
            return true;
        }
    }

    /// <summary>Draws the plumes queued during the frame, after every view has drawn its assets.</summary>
    [DefaultExecutionOrder(10001)]
    public sealed class PlumeRenderer : MonoBehaviour
    {
        static PlumeRenderer s_Instance;

        internal static void EnsureExists()
        {
            if (s_Instance != null) return;
            var go = new GameObject("Plume renderer");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<PlumeRenderer>();
        }

        void LateUpdate() => PlumeView.Flush();

        void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
        }
    }
}
