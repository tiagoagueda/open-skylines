using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Cameras
{
    /// <summary>
    /// One keyframe of a cinematic camera path: a whole camera view (focus point,
    /// yaw, distance and tilt, as <c>CameraView</c> has them) and when the camera
    /// passes through it, in seconds from the start of the shot.
    /// </summary>
    public struct CinematicKey
    {
        public float Time;
        public float X, Y, Z;
        public float Yaw;
        public float Distance;
        public float Tilt;
    }

    /// <summary>
    /// A camera path for cinematic shots: keyframes recorded from the camera,
    /// played back as one smooth move. Kept free of Unity so it is unit tested
    /// in .NET (<c>CinematicPathTests</c>).
    ///
    /// Between keyframes every value follows a cubic Hermite curve whose slopes
    /// come from the neighbouring keyframes (Catmull-Rom with the real times),
    /// so the camera passes through each keyframe without a jolt in speed. It
    /// starts and stops gently (zero slope at both ends); a looping path closes
    /// back on its first keyframe and never stops. Yaw takes the short way
    /// round, and the distance moves on a log scale, so a move from the street
    /// to the whole city zooms at an even pace.
    /// </summary>
    public sealed class CinematicPath
    {
        /// <summary>The most keyframes a path keeps.</summary>
        public const int MaxKeys = 64;

        /// <summary>Seconds between keyframes when nothing says otherwise.</summary>
        public const float DefaultGap = 4f;

        public const float MinGap = 0.5f;
        public const float MaxGap = 60f;

        /// <summary>The layout <see cref="Write"/> produces.</summary>
        public const int SaveVersion = 1;

        readonly List<CinematicKey> m_Keys = new List<CinematicKey>();
        float m_LoopGap = DefaultGap;

        public IReadOnlyList<CinematicKey> Keys => m_Keys;

        public int Count => m_Keys.Count;

        /// <summary>Whether playback goes round and round, from the last keyframe back to the first.</summary>
        public bool Loop { get; set; }

        /// <summary>Seconds from the last keyframe back to the first, when looping.</summary>
        public float LoopGap
        {
            get => m_LoopGap;
            set => m_LoopGap = ClampGap(value);
        }

        /// <summary>
        /// Seconds the whole shot lasts: from the first keyframe to the last, plus
        /// the way back to the first when looping. Zero with fewer than two keyframes.
        /// </summary>
        public float Duration
        {
            get
            {
                if (m_Keys.Count < 2)
                {
                    return 0f;
                }

                float span = m_Keys[m_Keys.Count - 1].Time - m_Keys[0].Time;
                return Loop ? span + m_LoopGap : span;
            }
        }

        public static float ClampGap(float seconds) =>
            float.IsNaN(seconds) ? DefaultGap : Math.Min(MaxGap, Math.Max(MinGap, seconds));

        /// <summary>
        /// Adds a keyframe <paramref name="gap"/> seconds after the last one (the
        /// first is at 0; the time in <paramref name="key"/> is ignored). False
        /// when the path is full.
        /// </summary>
        public bool Add(CinematicKey key, float gap = DefaultGap)
        {
            if (m_Keys.Count >= MaxKeys)
            {
                return false;
            }

            key.Time = m_Keys.Count == 0 ? 0f : m_Keys[m_Keys.Count - 1].Time + ClampGap(gap);
            m_Keys.Add(key);
            return true;
        }

        /// <summary>Removes the last keyframe; false when there was none.</summary>
        public bool RemoveLast()
        {
            if (m_Keys.Count == 0)
            {
                return false;
            }

            m_Keys.RemoveAt(m_Keys.Count - 1);
            return true;
        }

        public void Clear() => m_Keys.Clear();

        /// <summary>Spaces every keyframe evenly, <paramref name="gap"/> seconds apart (the loop's way back too).</summary>
        public void Retime(float gap)
        {
            gap = ClampGap(gap);
            for (int i = 0; i < m_Keys.Count; i++)
            {
                CinematicKey key = m_Keys[i];
                key.Time = i * gap;
                m_Keys[i] = key;
            }

            m_LoopGap = gap;
        }

        /// <summary>
        /// The view at <paramref name="seconds"/> from the start. Before the start
        /// it is the first keyframe; after the end, the last one (or, looping, the
        /// time goes round again). The returned key's Time is the time asked.
        /// </summary>
        public CinematicKey Evaluate(float seconds)
        {
            int n = m_Keys.Count;
            if (n == 0)
            {
                return new CinematicKey { Time = seconds, Distance = 1f };
            }

            if (n == 1)
            {
                CinematicKey only = m_Keys[0];
                only.Time = seconds;
                return only;
            }

            float t0 = m_Keys[0].Time;
            float duration = Duration;
            float t = seconds;
            if (Loop)
            {
                t %= duration;
                if (t < 0f) t += duration;
            }
            else
            {
                t = Math.Min(Math.Max(t, 0f), duration);
            }

            t += t0;

            // The segment from keyframe i to i + 1; when looping, i = n - 1 is the way back to the first.
            int last = Loop ? n - 1 : n - 2;
            int seg = 0;
            while (seg < last && Sample(seg + 1).Time <= t)
            {
                seg++;
            }

            Pose p1 = Sample(seg);
            Pose p2 = Sample(seg + 1);
            float h = p2.Time - p1.Time;
            float u = h > 0f ? Math.Min(Math.Max((t - p1.Time) / h, 0f), 1f) : 1f;
            Pose m1 = Slope(seg);
            Pose m2 = Slope(seg + 1);

            float u2 = u * u, u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = u3 - 2f * u2 + u;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = u3 - u2;

            Pose v = p1 * h00 + m1 * (h10 * h) + p2 * h01 + m2 * (h11 * h);
            float yaw = v.Yaw % 360f;
            if (yaw < 0f) yaw += 360f;
            return new CinematicKey
            {
                Time = seconds, X = v.X, Y = v.Y, Z = v.Z, Yaw = yaw, Distance = (float)Math.Exp(v.LogDistance), Tilt = v.Tilt,
            };
        }

        // ---------- Saving ----------

        /// <summary>Writes the path: version, loop, loop gap, then each keyframe.</summary>
        public void Write(BinaryWriter o)
        {
            o.Write(SaveVersion);
            o.Write(Loop);
            o.Write(m_LoopGap);
            o.Write(m_Keys.Count);
            foreach (CinematicKey k in m_Keys)
            {
                o.Write(k.Time);
                o.Write(k.X);
                o.Write(k.Y);
                o.Write(k.Z);
                o.Write(k.Yaw);
                o.Write(k.Distance);
                o.Write(k.Tilt);
            }
        }

        /// <summary>Replaces this path with one from <see cref="Write"/>.</summary>
        public void Read(BinaryReader i)
        {
            int version = i.ReadInt32();
            if (version < 1 || version > SaveVersion)
            {
                throw new InvalidDataException($"Unknown cinematic camera path version {version}.");
            }

            bool loop = i.ReadBoolean();
            float loopGap = i.ReadSingle();
            int count = i.ReadInt32();
            if (count < 0 || count > MaxKeys)
            {
                throw new InvalidDataException($"A cinematic camera path with {count} keyframes.");
            }

            m_Keys.Clear();
            float previous = float.NegativeInfinity;
            for (int k = 0; k < count; k++)
            {
                var key = new CinematicKey
                {
                    Time = i.ReadSingle(), X = i.ReadSingle(), Y = i.ReadSingle(), Z = i.ReadSingle(),
                    Yaw = i.ReadSingle(), Distance = i.ReadSingle(), Tilt = i.ReadSingle(),
                };

                // Times only go forward; a damaged one is put just after the previous keyframe.
                if (!(key.Time > previous))
                {
                    key.Time = k == 0 ? 0f : previous + MinGap;
                }

                previous = key.Time;
                m_Keys.Add(key);
            }

            // The shot starts at its first keyframe.
            float start = m_Keys.Count > 0 ? m_Keys[0].Time : 0f;
            for (int k = 0; k < m_Keys.Count && start != 0f; k++)
            {
                CinematicKey key = m_Keys[k];
                key.Time -= start;
                m_Keys[k] = key;
            }

            Loop = loop;
            LoopGap = loopGap;
        }

        // ---------- Interpolation ----------

        /// <summary>The values that are interpolated: position, unwrapped yaw, log distance and tilt.</summary>
        struct Pose
        {
            public float Time, X, Y, Z, Yaw, LogDistance, Tilt;

            public static Pose operator *(Pose a, float s) => new Pose
            {
                Time = a.Time * s, X = a.X * s, Y = a.Y * s, Z = a.Z * s, Yaw = a.Yaw * s, LogDistance = a.LogDistance * s, Tilt = a.Tilt * s,
            };

            public static Pose operator +(Pose a, Pose b) => new Pose
            {
                Time = a.Time + b.Time, X = a.X + b.X, Y = a.Y + b.Y, Z = a.Z + b.Z, Yaw = a.Yaw + b.Yaw,
                LogDistance = a.LogDistance + b.LogDistance, Tilt = a.Tilt + b.Tilt,
            };

            public static Pose operator -(Pose a, Pose b) => a + b * -1f;
        }

        /// <summary>
        /// Keyframe <paramref name="k"/> with its yaw unwrapped so each step turns
        /// the short way. When looping, indexes outside 0..n-1 wrap round, a lap
        /// later (or earlier) in time and in yaw.
        /// </summary>
        Pose Sample(int k)
        {
            int n = m_Keys.Count;
            int lap = 0;
            if (Loop)
            {
                while (k < 0) { k += n; lap--; }
                while (k >= n) { k -= n; lap++; }
            }
            else
            {
                k = Math.Min(Math.Max(k, 0), n - 1);
            }

            float yaw = m_Keys[0].Yaw;
            for (int j = 1; j <= k; j++)
            {
                yaw += DeltaAngle(yaw, m_Keys[j].Yaw);
            }

            CinematicKey key = m_Keys[k];
            var pose = new Pose
            {
                Time = key.Time, X = key.X, Y = key.Y, Z = key.Z, Yaw = yaw,
                LogDistance = (float)Math.Log(Math.Max(key.Distance, 0.01f)), Tilt = key.Tilt,
            };

            if (lap != 0)
            {
                // One lap: the last keyframe's unwrapped yaw, plus the short turn back to the first.
                float lastYaw = m_Keys[0].Yaw;
                for (int j = 1; j < n; j++)
                {
                    lastYaw += DeltaAngle(lastYaw, m_Keys[j].Yaw);
                }

                float lapYaw = lastYaw + DeltaAngle(lastYaw, m_Keys[0].Yaw) - m_Keys[0].Yaw;
                float lapTime = Duration;
                pose.Yaw += lap * lapYaw;
                pose.Time += lap * lapTime;
            }

            return pose;
        }

        /// <summary>The slope at keyframe <paramref name="k"/>, per second: flat at the ends of a path that does not loop.</summary>
        Pose Slope(int k)
        {
            int n = m_Keys.Count;
            if (!Loop && (k <= 0 || k >= n - 1))
            {
                return default;
            }

            Pose before = Sample(k - 1);
            Pose after = Sample(k + 1);
            float dt = after.Time - before.Time;
            return dt > 0f ? (after - before) * (1f / dt) : default;
        }

        /// <summary>Signed difference b - a between two angles in degrees, in (-180, 180].</summary>
        static float DeltaAngle(float a, float b)
        {
            float d = (b - a) % 360f;
            if (d > 180f) d -= 360f;
            if (d <= -180f) d += 360f;
            return d;
        }
    }
}
