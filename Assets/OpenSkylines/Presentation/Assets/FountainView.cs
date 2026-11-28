using System;
using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Sky;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Draws fountains running (#386): the living <c>water</c> effects of the
    /// assets drawn this frame (<see cref="AnimatedParts.Effects"/>), each a
    /// jet of drops thrown up from its point and falling back
    /// (<see cref="LivingMotion.JetDrop"/>), as high and as full as its
    /// driver's value (opening hours by default, easing at opening and
    /// closing) and blown downwind by the wind. Instanced small drops worked
    /// out from the movement clock each frame, so there is nothing to keep,
    /// save or pool. <see cref="AssetModels.Draw(uint, in Matrix4x4, in ModelPose)"/>
    /// hands each drawn asset with living effects to <see cref="Queue"/>.
    /// Presentation only.
    /// </summary>
    public static class FountainView
    {
        public const string Effect = "water";

        const int Batch = 1023;

        /// <summary>At most this many drops a frame, nearest jets first.</summary>
        const int MaxDrops = 12000;

        /// <summary>Beyond this many metres from the camera a jet's drops are too small to see.</summary>
        const float DrawDistance = 700f;

        const float DropSize = 0.11f;

        struct Jet
        {
            public Vector3 At;
            public float Value, Wind;
            public double Seconds;
        }

        static readonly List<(AnimationEffect effect, Vector3 at, float value)> s_Effects = new List<(AnimationEffect, Vector3, float)>();
        static readonly List<Jet> s_Jets = new List<Jet>();
        static readonly List<Matrix4x4> s_Drops = new List<Matrix4x4>();
        static readonly Matrix4x4[] s_Buffer = new Matrix4x4[Batch];
        static Vector3 s_Eye;
        static readonly Comparison<Jet> s_Nearer = (a, b) => (a.At - s_Eye).sqrMagnitude.CompareTo((b.At - s_Eye).sqrMagnitude);
        static Mesh s_Drop;
        static Material s_Material;

        /// <summary>Whether fountains run at all (a graphics setting or a test may turn them off).</summary>
        public static bool Enabled = true;

        /// <summary>Whether an asset has a fountain's water among its living effects.</summary>
        public static bool HasWater(AssetDefinition asset)
        {
            List<AnimationEffect> living = asset?.Animation?.Living;
            if (living == null) return false;
            for (int i = 0; i < living.Count; i++)
            {
                if (string.Equals(living[i].Effect, Effect, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>Queues the water jets of an asset drawn at <paramref name="world"/> in this pose.</summary>
        public static void Queue(AssetDefinition asset, in Matrix4x4 world, in ModelPose pose)
        {
            if (!Enabled || !HasWater(asset)) return;
            s_Effects.Clear();
            AnimatedParts.Effects(asset, world, pose, s_Effects);
            for (int i = 0; i < s_Effects.Count; i++)
            {
                (AnimationEffect effect, Vector3 at, float value) = s_Effects[i];
                if (!string.Equals(effect.Effect, Effect, StringComparison.OrdinalIgnoreCase)) continue;
                s_Jets.Add(new Jet { At = at, Value = value, Wind = pose.Drivers.Wind, Seconds = pose.Drivers.Seconds });
            }

            if (s_Jets.Count > 0) FountainRenderer.EnsureExists();
        }

        /// <summary>Draws the drops of every jet queued this frame.</summary>
        internal static void Flush()
        {
            if (s_Jets.Count == 0) return;
            Camera camera = Camera.main;
            if (camera == null || !Enabled)
            {
                s_Jets.Clear();
                return;
            }

            Vector3 eye = camera.transform.position;
            if (s_Jets.Count * LivingMotion.JetDrops > MaxDrops)
            {
                s_Eye = eye;
                s_Jets.Sort(s_Nearer);
            }

            WindSample wind = WindField.Now(s_Jets[0].Seconds);
            double toX = wind.DownwindX, toZ = wind.DownwindZ;
            float far = DrawDistance * DrawDistance;
            for (int j = 0; j < s_Jets.Count && s_Drops.Count < MaxDrops; j++)
            {
                Jet jet = s_Jets[j];
                if ((jet.At - eye).sqrMagnitude > far) continue;
                int drops = LivingMotion.JetDropCount(jet.Value);
                for (int i = 0; i < drops; i++)
                {
                    LivingMotion.JetDrop(i, jet.Seconds, jet.Value, jet.Wind, toX, toZ, out double x, out double y, out double z);
                    s_Drops.Add(Matrix4x4.TRS(jet.At + new Vector3((float)x, (float)y, (float)z), Quaternion.identity, Vector3.one * DropSize));
                }
            }

            s_Jets.Clear();
            if (s_Drops.Count == 0) return;
            EnsureResources();
            var parameters = new RenderParams(s_Material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false };
            for (int start = 0; start < s_Drops.Count; start += Batch)
            {
                int count = Mathf.Min(Batch, s_Drops.Count - start);
                s_Drops.CopyTo(start, s_Buffer, 0, count);
                parameters.worldBounds = Rendering.InstanceBounds.Of(s_Drop, s_Buffer, 0, count);
                GraphicsGuard.RenderMeshInstanced(parameters, s_Drop, 0, s_Buffer, count);
            }

            s_Drops.Clear();
        }

        static void EnsureResources()
        {
            if (s_Material == null) s_Material = Rendering.CityMaterials.Lit(new Color(0.80f, 0.89f, 0.96f), 0.9f);
            if (s_Drop != null) return;

            // An octahedron of unit diameter: a drop is a few pixels across, so this is round enough.
            s_Drop = new Mesh { name = "Fountain drop" };
            var v = new[]
            {
                new Vector3(0.5f, 0, 0), new Vector3(-0.5f, 0, 0), new Vector3(0, 0.5f, 0),
                new Vector3(0, -0.5f, 0), new Vector3(0, 0, 0.5f), new Vector3(0, 0, -0.5f),
            };
            s_Drop.SetVertices(v);
            s_Drop.SetTriangles(new[]
            {
                2, 4, 0, 2, 0, 5, 2, 5, 1, 2, 1, 4,
                3, 0, 4, 3, 5, 0, 3, 1, 5, 3, 4, 1,
            }, 0);
            s_Drop.RecalculateNormals();
            s_Drop.RecalculateBounds();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Jets.Clear();
            s_Drops.Clear();
            s_Material = null;
            s_Drop = null;
            Enabled = true;
        }
    }

    /// <summary>Draws the fountain jets queued during the frame, after every view has drawn its assets.</summary>
    [DefaultExecutionOrder(10001)]
    public sealed class FountainRenderer : MonoBehaviour
    {
        static FountainRenderer s_Instance;

        internal static void EnsureExists()
        {
            if (s_Instance != null) return;
            var go = new GameObject("Fountain renderer");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<FountainRenderer>();
        }

        void LateUpdate() => FountainView.Flush();

        void OnDestroy()
        {
            if (s_Instance == this) s_Instance = null;
        }
    }
}
