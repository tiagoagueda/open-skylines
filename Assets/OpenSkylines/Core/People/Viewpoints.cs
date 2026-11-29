using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;

namespace OpenSkylines.Core.People
{
    /// <summary>A place marked as worth the view, with the camera's view of it.</summary>
    public struct Viewpoint
    {
        /// <summary>From 1, never used again.</summary>
        public int Id;

        /// <summary>The players' own name for it, not translated.</summary>
        public string Name;

        /// <summary>Where it is, map metres.</summary>
        public float X, Y, Z;

        /// <summary>The camera's view: heading and tilt in degrees, distance in metres.</summary>
        public float Yaw, Distance, Tilt;
    }

    /// <summary>
    /// The city's viewpoints (issue #790): places residents go out to and the
    /// camera flies back to. Simulation state: changed by commands and saved
    /// (<c>people.viewpoints</c>). Unity-free.
    /// </summary>
    public sealed class Viewpoints
    {
        /// <summary>The most a city keeps.</summary>
        public const int MaxCount = 64;

        /// <summary>Daytime outings that go to a viewpoint within reach instead of the household's park, percent.</summary>
        public const int VisitPercent = 20;

        /// <summary>How far from home people go to a view, metres in a straight line: on foot, and with a car.</summary>
        public const int WalkReachMetres = 1_500, CarReachMetres = 8_000;

        /// <summary>People get no nearer a viewpoint than its nearest street, which must be this close, metres.</summary>
        public const float StreetReachMetres = 400f;

        /// <summary>The layout <see cref="Write"/> writes (the save section's version).</summary>
        public const int Layout = 1;

        readonly List<Viewpoint> m_All = new List<Viewpoint>();
        int m_NextId = 1;

        /// <summary>In the order they were marked.</summary>
        public IReadOnlyList<Viewpoint> All => m_All;

        /// <summary>Goes up when they change, so a panel knows to draw again.</summary>
        public uint Revision { get; private set; }

        public bool IsFull => m_All.Count >= MaxCount;

        public void Clear()
        {
            m_All.Clear();
            m_NextId = 1;
            Revision++;
        }

        /// <summary>Adds one (its id is given here, its name cleaned as a street's is); 0 when the city has <see cref="MaxCount"/>.</summary>
        public int Add(Viewpoint viewpoint)
        {
            if (IsFull || m_NextId == int.MaxValue) return 0;
            viewpoint.Id = m_NextId++;
            viewpoint.Name = StreetNames.Clean(viewpoint.Name);
            m_All.Add(viewpoint);
            Revision++;
            return viewpoint.Id;
        }

        public bool TryGet(int id, out Viewpoint viewpoint)
        {
            foreach (Viewpoint v in m_All)
            {
                if (v.Id != id) continue;
                viewpoint = v;
                return true;
            }

            viewpoint = default;
            return false;
        }

        public bool Remove(int id)
        {
            int at = m_All.FindIndex(v => v.Id == id);
            if (at < 0) return false;
            m_All.RemoveAt(at);
            Revision++;
            return true;
        }

        /// <summary>
        /// Fills <paramref name="into"/> with the indexes in <paramref name="among"/>
        /// of the viewpoints within reach of a home.
        /// </summary>
        public static void WithinReach(IReadOnlyList<Viewpoint> among, float homeX, float homeZ, bool car, List<int> into)
        {
            into.Clear();
            double reach = car ? CarReachMetres : WalkReachMetres;
            for (int i = 0; i < among.Count; i++)
            {
                double dx = among[i].X - (double)homeX, dz = among[i].Z - (double)homeZ;
                if (dx * dx + dz * dz <= reach * reach) into.Add(i);
            }
        }

        public void Write(BinaryWriter w)
        {
            w.Write(m_NextId);
            w.Write(m_All.Count);
            foreach (Viewpoint v in m_All)
            {
                w.Write(v.Id);
                w.Write(v.Name ?? string.Empty);
                w.Write(v.X);
                w.Write(v.Y);
                w.Write(v.Z);
                w.Write(v.Yaw);
                w.Write(v.Distance);
                w.Write(v.Tilt);
            }
        }

        public void Read(BinaryReader r)
        {
            Clear();
            m_NextId = r.ReadInt32();
            int count = BoundedRead.Count(r, 29, MaxCount, "the viewpoints");
            for (int i = 0; i < count; i++)
            {
                var v = new Viewpoint
                {
                    Id = r.ReadInt32(), Name = BoundedRead.String(r, 1024), X = Finite(r), Y = Finite(r), Z = Finite(r),
                    Yaw = Finite(r), Distance = Finite(r), Tilt = Finite(r),
                };
                if (v.Id <= 0 || v.Id >= m_NextId) throw new InvalidDataException("The save is damaged (a viewpoint's number).");
                v.Name = StreetNames.Clean(v.Name);
                m_All.Add(v);
            }
        }

        static float Finite(BinaryReader r)
        {
            float f = r.ReadSingle();
            if (float.IsNaN(f) || float.IsInfinity(f)) throw new InvalidDataException("The save is damaged (a viewpoint's place).");
            return f;
        }
    }

    /// <summary>The running game's viewpoints.</summary>
    public static class ViewpointSession
    {
        public static readonly Viewpoints Current = new Viewpoints();
    }
}
