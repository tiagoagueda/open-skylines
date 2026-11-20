using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace OpenSkylines.Core.Cameras
{
    /// <summary>What a camera target is, which decides how the camera follows it by default.</summary>
    public enum CameraTargetKind : byte
    {
        Other,
        Vehicle,
        Citizen,
        Building,
    }

    /// <summary>
    /// Anything the camera can follow: a vehicle, a citizen, a building, a ship.
    /// The camera reads it every frame, so implementations should be cheap views
    /// over the system's own state (an entity lookup, a struct copy), never a copy
    /// kept up to date by hand.
    /// </summary>
    public interface ICameraTarget
    {
        /// <summary>What to call it on screen, in English (translated by the UI) or a proper name.</summary>
        string Name { get; }

        CameraTargetKind Kind { get; }

        /// <summary>False once the thing is gone (despawned, demolished); the camera then stops following.</summary>
        bool IsValid { get; }

        /// <summary>The base point in world space: where the wheels or the feet touch the ground, or the middle of a lot.</summary>
        float3 Position { get; }

        /// <summary>The way it faces or moves, on the ground plane. Zero when it has none (a building).</summary>
        float3 Forward { get; }

        /// <summary>Rough height in metres, so the camera frames it and looks at its middle.</summary>
        float Height { get; }

        /// <summary>Height of the eyes (a person) or the driver's seat above <see cref="Position"/>, for the first-person view.</summary>
        float EyeHeight { get; }
    }

    /// <summary>
    /// A system that owns camera targets (traffic, people, buildings) and lets the
    /// camera find them. Register one with <see cref="CameraTargets.Register"/>.
    /// </summary>
    public interface ICameraTargetSource
    {
        /// <summary>
        /// The target nearest the ray, if one lies within a few metres of it, and how far along the
        /// ray it is. Used for clicks: "follow what is under the cursor".
        /// </summary>
        bool TryPick(float3 origin, float3 direction, float maxDistance, out ICameraTarget target, out float distanceAlongRay);

        /// <summary>Some target of this kind, preferably near <paramref name="near"/>; null when there is none.</summary>
        ICameraTarget Any(CameraTargetKind kind, float3 near, uint seed);
    }

    /// <summary>
    /// The sources of camera targets. The camera asks every source and keeps the
    /// nearest answer, so systems can be added without the camera knowing them.
    /// </summary>
    public static class CameraTargets
    {
        static readonly List<ICameraTargetSource> s_Sources = new List<ICameraTargetSource>();

        public static IReadOnlyList<ICameraTargetSource> Sources => s_Sources;

        public static void Register(ICameraTargetSource source)
        {
            if (source != null && !s_Sources.Contains(source))
            {
                s_Sources.Add(source);
            }
        }

        public static void Unregister(ICameraTargetSource source) => s_Sources.Remove(source);

        /// <summary>The target nearest the camera along a ray, across all sources.</summary>
        public static bool TryPick(float3 origin, float3 direction, float maxDistance, out ICameraTarget target)
        {
            target = null;
            float best = float.PositiveInfinity;
            foreach (ICameraTargetSource source in s_Sources)
            {
                if (source.TryPick(origin, direction, maxDistance, out ICameraTarget found, out float along)
                    && found != null && found.IsValid && along < best)
                {
                    best = along;
                    target = found;
                }
            }

            return target != null;
        }

        /// <summary>A target of a kind from any source, the nearest answer to <paramref name="near"/> first.</summary>
        public static ICameraTarget Any(CameraTargetKind kind, float3 near, uint seed)
        {
            ICameraTarget best = null;
            float bestDistance = float.PositiveInfinity;
            foreach (ICameraTargetSource source in s_Sources)
            {
                ICameraTarget found = source.Any(kind, near, seed);
                if (found == null || !found.IsValid)
                {
                    continue;
                }

                float d = math.distancesq(found.Position, near);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = found;
                }
            }

            return best;
        }

        /// <summary>
        /// Distance from a point to a ray, and how far along the ray the closest point is.
        /// A helper for sources that pick by bounding spheres.
        /// </summary>
        public static float DistanceToRay(float3 point, float3 origin, float3 direction, out float along)
        {
            direction = math.normalizesafe(direction);
            along = math.dot(point - origin, direction);
            if (along < 0f)
            {
                return math.distance(point, origin);
            }

            return math.distance(point, origin + direction * along);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Sources.Clear();
    }

    /// <summary>
    /// A target whose values are set from outside: a fixed place (a building lot, a
    /// notification), or a stand-in in tests and demos.
    /// </summary>
    public sealed class FixedCameraTarget : ICameraTarget
    {
        public string Name { get; set; }
        public CameraTargetKind Kind { get; set; }
        public bool IsValid { get; set; } = true;
        public float3 Position { get; set; }
        public float3 Forward { get; set; }
        public float Height { get; set; } = 10f;
        public float EyeHeight { get; set; } = 1.7f;
    }
}
