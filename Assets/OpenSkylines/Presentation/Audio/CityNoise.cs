using System;
using System.Collections.Generic;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// The people and vehicles really out in the streets, counted into square
    /// cells of the map for the ambience (#791). The ambience player clears it
    /// and adds the traffic's agents around the camera a couple of times a
    /// second; each is heard in its cell and, more faintly, in the eight around
    /// it. Unity-free so it can be tested.
    /// </summary>
    public sealed class ActivityGrid
    {
        public const float CellSize = 48f;

        /// <summary>People on foot in and around a cell that make a busy shopping street.</summary>
        public const float FullPeople = 5f;

        /// <summary>Moving vehicles in and around a cell that make a jammed avenue.</summary>
        public const float FullVehicles = 6f;

        /// <summary>How much of an agent is heard in each cell next to its own.</summary>
        public const float NeighbourShare = 0.35f;

        /// <summary>A standing vehicle idles: quieter than one driving.</summary>
        public const float StandingShare = 0.45f;

        /// <summary>A lorry or a bus is louder than a car.</summary>
        public const float HeavyShare = 1.5f;

        /// <summary>A train is louder still.</summary>
        public const float TrainShare = 2f;

        /// <summary>At most this many agents are placed at each count; beyond it every few stand for the rest.</summary>
        public const int MostSampled = 3000;

        readonly Dictionary<long, float> m_People = new Dictionary<long, float>();
        readonly Dictionary<long, float> m_Vehicles = new Dictionary<long, float>();

        static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

        static int Cell(float v) => (int)MathF.Floor(v / CellSize);

        /// <summary>Every how many agents one is placed, standing for as many, when <paramref name="count"/> are near.</summary>
        public static int Stride(int count) => count <= MostSampled ? 1 : (count + MostSampled - 1) / MostSampled;

        /// <summary>How much one vehicle counts: nothing for a bicycle, less standing, more when heavy or a train.</summary>
        public static float VehicleWeight(bool bike, bool train, bool heavy, bool moving)
        {
            if (bike) return 0f;
            float size = train ? TrainShare : heavy ? HeavyShare : 1f;
            return moving ? size : size * StandingShare;
        }

        public void Clear()
        {
            m_People.Clear();
            m_Vehicles.Clear();
        }

        public void AddPeople(float x, float z, float weight) => Add(m_People, x, z, weight);

        public void AddVehicles(float x, float z, float weight) => Add(m_Vehicles, x, z, weight);

        static void Add(Dictionary<long, float> cells, float x, float z, float weight)
        {
            if (weight <= 0f) return;
            int cx = Cell(x), cz = Cell(z);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dz = -1; dz <= 1; dz++)
                {
                    long key = Key(cx + dx, cz + dz);
                    cells.TryGetValue(key, out float have);
                    cells[key] = have + (dx == 0 && dz == 0 ? weight : weight * NeighbourShare);
                }
            }
        }

        /// <summary>0 (nobody) to 1 (a busy shopping street).</summary>
        public float People(float x, float z) => Level(m_People, x, z, FullPeople);

        /// <summary>0 (no vehicle) to 1 (a jammed avenue).</summary>
        public float Vehicles(float x, float z) => Level(m_Vehicles, x, z, FullVehicles);

        static float Level(Dictionary<long, float> cells, float x, float z, float full) =>
            cells.TryGetValue(Key(Cell(x), Cell(z)), out float have) ? MathF.Min(1f, have / full) : 0f;
    }

    /// <summary>How sirens, level crossing bells and horns are heard (#793). Unity-free so it can be tested.</summary>
    public static class AlertSoundRules
    {
        /// <summary>The siren of any emergency vehicle; <c>alert.siren.&lt;vehicle kind&gt;</c> replaces it for one kind.</summary>
        public const string Siren = "alert.siren";

        public const string CrossingBell = "alert.crossing-bell";
        public const string Horn = "vehicle.horn";

        /// <summary>Sirens, bells and horn blasts heard at once, at most.</summary>
        public const int SirenVoices = 3;
        public const int BellVoices = 2;

        public const float SirenRange = 600f, SirenNear = 30f, SirenLoudness = 0.8f;
        public const float BellRange = 250f, BellNear = 15f, BellLoudness = 0.6f;
        public const float HornRange = 220f, HornNear = 15f, HornLoudness = 0.55f;

        /// <summary>
        /// The siren of a service vehicle kind ("police", "fire"...): the
        /// kind's own id when a package defines it (an empty list there
        /// silences that kind), the common one otherwise.
        /// </summary>
        public static string SirenId(string vehicleKind, Func<string, bool> defined)
        {
            if (!string.IsNullOrEmpty(vehicleKind))
            {
                string own = Siren + "." + vehicleKind;
                if (defined(own)) return own;
            }

            return Siren;
        }

        /// <summary>Full level within <paramref name="near"/> metres, falling as 1/distance and fading to nothing at <paramref name="range"/>.</summary>
        public static float Attenuation(float distance, float near, float range)
        {
            if (distance >= range) return 0f;
            float fall = near / MathF.Max(near, distance);
            float edge = distance / range;
            return fall * (1f - edge * edge);
        }
    }

    /// <summary>
    /// Which drivers lean on the horn, from what the traffic really does: a
    /// vehicle that has stood long in a queue of several standing ones. Waiting
    /// out a red light is not a jam (only standing longer than a signal's cycle
    /// is), and nobody honks at a lowered level crossing. Horns are bounded:
    /// not closer together than <see cref="MinGap"/>, nor one vehicle again
    /// within <see cref="AgainAfter"/>. Standing is timed on the simulation's
    /// clock, the gaps between horns in real seconds. Presentation only.
    /// </summary>
    public sealed class JamHorns
    {
        /// <summary>Slower than this a vehicle stands, metres per second.</summary>
        public const float StandingSpeed = 0.5f;

        /// <summary>Standing vehicles in a lane that make it a queue.</summary>
        public const int QueueOfAtLeast = 4;

        /// <summary>Simulation seconds standing before a driver in a queue may honk...</summary>
        public const double Patience = 30.0;

        /// <summary>...and when the queue's first waits for a green light: longer than a red.</summary>
        public const double PatienceAtRed = 90.0;

        /// <summary>Real seconds between two horns at least, and before the same vehicle honks again.</summary>
        public const double MinGap = 1.5;
        public const double AgainAfter = 20.0;

        /// <summary>Horns a second per impatient driver, and at most.</summary>
        public const double RatePerDriver = 0.03;
        public const double MostRate = 0.35;

        struct Watch
        {
            public double Since;
            public int Pass;
        }

        readonly Dictionary<int, Watch> m_Standing = new Dictionary<int, Watch>();
        readonly Dictionary<int, double> m_Honked = new Dictionary<int, double>();
        readonly List<int> m_Gone = new List<int>();
        int m_Pass;
        double m_LastHorn = double.NegativeInfinity;

        /// <summary>Vehicles watched standing now.</summary>
        public int Watched => m_Standing.Count;

        public void BeginPass() => m_Pass++;

        /// <summary>
        /// A vehicle seen in this pass, at <paramref name="simSeconds"/>: returns
        /// the simulation seconds it has been seen standing (0 when it moves).
        /// </summary>
        public double See(int vehicle, float speed, double simSeconds)
        {
            if (speed >= StandingSpeed)
            {
                m_Standing.Remove(vehicle);
                return 0.0;
            }

            if (!m_Standing.TryGetValue(vehicle, out Watch watch) || watch.Since > simSeconds)
            {
                watch.Since = simSeconds; // new, or the clock went back (a loaded game)
            }

            watch.Pass = m_Pass;
            m_Standing[vehicle] = watch;
            return simSeconds - watch.Since;
        }

        /// <summary>Forgets the vehicles not seen standing in this pass.</summary>
        public void EndPass()
        {
            m_Gone.Clear();
            foreach (KeyValuePair<int, Watch> pair in m_Standing)
            {
                if (pair.Value.Pass != m_Pass) m_Gone.Add(pair.Key);
            }

            foreach (int id in m_Gone) m_Standing.Remove(id);
        }

        /// <summary>Whether a driver who has stood this long is fed up with the jam.</summary>
        public static bool Impatient(double stood, int standingInQueue, bool firstAtRed, bool firstAtBarrier) =>
            !firstAtBarrier && standingInQueue >= QueueOfAtLeast && stood >= (firstAtRed ? PatienceAtRed : Patience);

        /// <summary>
        /// Whether a horn sounds now, <paramref name="dt"/> real seconds after
        /// the last asking, and which of the impatient drivers sounds it;
        /// <paramref name="roll"/> and <paramref name="pick"/> are random, 0 to 1.
        /// </summary>
        public bool TryHonk(IReadOnlyList<int> impatient, double now, double dt, double roll, double pick, out int vehicle)
        {
            vehicle = -1;
            if (impatient.Count == 0 || now - m_LastHorn < MinGap || roll >= Math.Min(MostRate, RatePerDriver * impatient.Count) * dt)
            {
                return false;
            }

            int start = Math.Min(impatient.Count - 1, Math.Max(0, (int)(pick * impatient.Count)));
            for (int i = 0; i < impatient.Count; i++)
            {
                int id = impatient[(start + i) % impatient.Count];
                if (m_Honked.TryGetValue(id, out double last) && now - last < AgainAfter) continue;
                if (m_Honked.Count > 256) m_Honked.Clear();
                m_Honked[id] = now;
                m_LastHorn = now;
                vehicle = id;
                return true;
            }

            return false;
        }

        public void Clear()
        {
            m_Standing.Clear();
            m_Honked.Clear();
            m_LastHorn = double.NegativeInfinity;
        }
    }
}
