using System;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Roads
{
    /// <summary>
    /// Least curve radius per road class, from its design speed (the ruleset's
    /// <c>min_curve_radius</c>, or R = V² / (127 (e + f)) without one). Rural
    /// roads, trunk roads and motorways may not curve tighter (the road tool
    /// refuses); urban streets may, and traffic slows to the advised speed for
    /// the radius, so tight street corners stay possible. A road signed slower
    /// than its class's design speed is designed for its limit instead. Read by
    /// the road editor and when the lane network is built.
    /// </summary>
    public static class RoadCurves
    {
        /// <summary>Superelevation (bank) assumed by the default radii, as a fraction.</summary>
        public const float Superelevation = 0.07f;

        static readonly float[] s_DesignKmh = new float[8];
        static readonly float[] s_Radius = new float[8];
        static readonly bool[] s_Strict = new bool[8];
        static bool s_Set;

        /// <summary>Side friction a design speed allows (0.158 at 40 km/h, 0.094 at 120 km/h).</summary>
        public static float SideFriction(float designKmh) => Math.Max(0.08f, Math.Min(0.19f, 0.19f - 0.0008f * designKmh));

        /// <summary>The standard least radius for a design speed in km/h: R = V² / (127 (e + f)), metres.</summary>
        public static float RadiusFor(float designKmh) =>
            designKmh <= 0f ? 0f : designKmh * designKmh / (127f * (Superelevation + SideFriction(designKmh)));

        /// <summary>
        /// The speed a curve of this radius is good for, in km/h, on a road
        /// designed for <paramref name="designKmh"/> with least radius
        /// <paramref name="minRadius"/>: the same e + f, so V = V_d √(R / R_min).
        /// The design speed itself when the curve is no tighter than the least radius.
        /// </summary>
        public static float AdvisedSpeedKmh(float designKmh, float minRadius, float radius)
        {
            if (minRadius <= 0f || radius >= minRadius)
            {
                return designKmh;
            }

            return designKmh * (float)Math.Sqrt(Math.Max(0f, radius) / minRadius);
        }

        /// <summary>Design speed of a class when no ruleset gives one, km/h.</summary>
        public static float DefaultDesignSpeedKmh(RoadClass roadClass) => roadClass switch
        {
            RoadClass.Footway => 20f,
            RoadClass.Collector => 50f,
            RoadClass.Arterial => 60f,
            RoadClass.Rural => 70f,
            RoadClass.Trunk => 90f,
            RoadClass.Motorway => 120f,
            _ => 40f,
        };

        /// <summary>Classes whose least radius is a hard limit when no ruleset says: roads outside towns.</summary>
        public static bool DefaultStrict(RoadClass roadClass) =>
            roadClass == RoadClass.Rural || roadClass == RoadClass.Trunk || roadClass == RoadClass.Motorway;

        /// <summary>
        /// Sets the limits from the ruleset in force: <paramref name="limits"/>
        /// gives a class's design speed (km/h), least radius (metres) and whether
        /// that radius is a hard limit, or null when the ruleset does not cover
        /// it. Uncovered collectors and footways take the local street's; any
        /// other class the defaults.
        /// </summary>
        public static void Set(Func<RoadClass, (float designKmh, float radius, bool strict)?> limits)
        {
            if (limits == null)
            {
                Reset();
                return;
            }

            (float, float, bool)? local = limits(RoadClass.Local);
            for (int i = 0; i < s_Radius.Length; i++)
            {
                var c = (RoadClass)i;
                (float designKmh, float radius, bool strict)? l = limits(c);
                if (l == null && (c == RoadClass.Collector || c == RoadClass.Footway))
                {
                    l = local;
                }

                s_DesignKmh[i] = l?.designKmh ?? DefaultDesignSpeedKmh(c);
                s_Radius[i] = l?.radius ?? RadiusFor(DefaultDesignSpeedKmh(c));
                s_Strict[i] = l?.strict ?? DefaultStrict(c);
            }

            s_Set = true;
        }

        public static void Reset() => s_Set = false;

        static bool Covered(RoadClass roadClass) => s_Set && (int)roadClass < s_Radius.Length;

        /// <summary>Design speed of a road of this class, km/h.</summary>
        public static float DesignSpeedKmh(RoadClass roadClass) =>
            Covered(roadClass) ? s_DesignKmh[(int)roadClass] : DefaultDesignSpeedKmh(roadClass);

        /// <summary>Least curve radius of a road of this class for its design speed, metres.</summary>
        public static float MinRadius(RoadClass roadClass) =>
            Covered(roadClass) ? s_Radius[(int)roadClass] : RadiusFor(DefaultDesignSpeedKmh(roadClass));

        /// <summary>True when a curve tighter than the least radius is refused, not just driven slower.</summary>
        public static bool Strict(RoadClass roadClass) =>
            Covered(roadClass) ? s_Strict[(int)roadClass] : DefaultStrict(roadClass);

        /// <summary>
        /// Design speed of a road of this class signed at <paramref name="speedLimitKmh"/>:
        /// the class's, or the speed limit when lower (a country lane is not designed
        /// like a rural main road). A limit of 0 or less means none.
        /// </summary>
        public static float DesignSpeedKmh(RoadClass roadClass, float speedLimitKmh)
        {
            float design = DesignSpeedKmh(roadClass);
            return speedLimitKmh > 0f && speedLimitKmh < design ? speedLimitKmh : design;
        }

        /// <summary>
        /// Least curve radius of a road of this class signed at <paramref name="speedLimitKmh"/>,
        /// metres: the class's, scaled by the square of the speed when the limit is below
        /// the class's design speed (same e + f).
        /// </summary>
        public static float MinRadius(RoadClass roadClass, float speedLimitKmh)
        {
            float design = DesignSpeedKmh(roadClass), speed = DesignSpeedKmh(roadClass, speedLimitKmh);
            float least = MinRadius(roadClass);
            return speed < design && design > 0f ? least * speed * speed / (design * design) : least;
        }

        /// <summary>True when a road of this class (signed at <paramref name="speedLimitKmh"/>, 0 for none) may not be built with a curve of this radius (metres).</summary>
        public static bool Refuses(RoadClass roadClass, float radius, float speedLimitKmh = 0f) =>
            Strict(roadClass) && radius < MinRadius(roadClass, speedLimitKmh);

        /// <summary>
        /// The speed traffic keeps to on a curve of this radius on a road of this
        /// class (signed at <paramref name="speedLimitKmh"/>, 0 for none), in km/h,
        /// or +∞ when the curve is no tighter than the least radius (the speed
        /// limit alone applies). Never below <see cref="MinAdvisedSpeedKmh"/>.
        /// </summary>
        public static float AdvisedSpeedKmh(RoadClass roadClass, float radius, float speedLimitKmh = 0f)
        {
            float least = MinRadius(roadClass, speedLimitKmh);
            return float.IsNaN(radius) || radius >= least
                ? float.PositiveInfinity
                : Math.Max(MinAdvisedSpeedKmh, AdvisedSpeedKmh(DesignSpeedKmh(roadClass, speedLimitKmh), least, radius));
        }

        /// <summary>Traffic is never advised slower than this on a curve, km/h (a street corner at walking pace would stall it).</summary>
        public const float MinAdvisedSpeedKmh = 15f;

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }
}
