using System;
using System.Collections.Generic;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>One clap on its way to the camera.</summary>
    public struct ThunderClap
    {
        /// <summary>When it is heard, in the seconds of the clock given to the queue.</summary>
        public float Due;

        public float Volume;

        /// <summary>Stereo position, -1 (left) to 1 (right).</summary>
        public float Pan;

        public float Pitch;
    }

    /// <summary>
    /// How the thunder of a lightning flash is heard: late by the time sound
    /// takes to cover the distance, quieter and deeper from further off, and
    /// from the side the flash was on.
    /// </summary>
    public static class ThunderRules
    {
        public const float SpeedOfSound = 343f;

        /// <summary>A flash this close or closer is heard at full volume.</summary>
        public const float NearDistance = 300f;

        /// <summary>A flash this far or further is as faint and deep as thunder gets.</summary>
        public const float FarDistance = 6000f;

        public const float FarVolume = 0.3f;

        /// <summary>A flash that would clap within this many seconds of another is heard as part of it.</summary>
        public const float MinGap = 2f;

        /// <summary>Seconds from the flash to its thunder, for a distance in metres.</summary>
        public static float DelaySeconds(float distance) => Math.Max(0f, distance) / SpeedOfSound;

        /// <summary>0 near, 1 far.</summary>
        static float Farness(float distance) => Math.Min(1f, Math.Max(0f, (distance - NearDistance) / (FarDistance - NearDistance)));

        public static float Volume(float distance) => 1f - (1f - FarVolume) * Farness(distance);

        public static float Pitch(float distance) => 1.08f - 0.23f * Farness(distance);

        /// <summary>
        /// Stereo position of a flash <paramref name="east"/> and
        /// <paramref name="north"/> metres from the camera, which looks along
        /// <paramref name="yawDegrees"/> (0 north, 90 east).
        /// </summary>
        public static float Pan(float east, float north, float yawDegrees)
        {
            double length = Math.Sqrt(east * (double)east + north * (double)north);
            if (length < 1e-3)
            {
                return 0f;
            }

            double yaw = yawDegrees * Math.PI / 180.0;
            double side = (east * Math.Cos(yaw) - north * Math.Sin(yaw)) / length;
            return (float)(0.8 * side);
        }
    }

    /// <summary>The claps still on their way, in the order the flashes were seen.</summary>
    public sealed class ThunderQueue
    {
        readonly List<ThunderClap> m_Pending = new List<ThunderClap>();
        float m_LastDue = float.NegativeInfinity;

        public int Count => m_Pending.Count;

        /// <summary>
        /// A flash seen at <paramref name="now"/> seconds. False when its clap
        /// merges with one already on its way (or just heard).
        /// </summary>
        public bool Flash(float now, float distance, float east, float north, float yawDegrees)
        {
            float due = now + ThunderRules.DelaySeconds(distance);
            if (Math.Abs(due - m_LastDue) < ThunderRules.MinGap)
            {
                return false;
            }

            foreach (ThunderClap other in m_Pending)
            {
                if (Math.Abs(due - other.Due) < ThunderRules.MinGap)
                {
                    return false;
                }
            }

            m_Pending.Add(new ThunderClap
            {
                Due = due,
                Volume = ThunderRules.Volume(distance),
                Pan = ThunderRules.Pan(east, north, yawDegrees),
                Pitch = ThunderRules.Pitch(distance),
            });
            return true;
        }

        /// <summary>Takes one clap that is due by <paramref name="now"/>; call until false.</summary>
        public bool TryTake(float now, out ThunderClap clap)
        {
            int best = -1;
            for (int i = 0; i < m_Pending.Count; i++)
            {
                if (m_Pending[i].Due <= now && (best < 0 || m_Pending[i].Due < m_Pending[best].Due))
                {
                    best = i;
                }
            }

            if (best < 0)
            {
                clap = default;
                return false;
            }

            clap = m_Pending[best];
            m_Pending.RemoveAt(best);
            m_LastDue = clap.Due;
            return true;
        }

        public void Clear()
        {
            m_Pending.Clear();
            m_LastDue = float.NegativeInfinity;
        }
    }
}
