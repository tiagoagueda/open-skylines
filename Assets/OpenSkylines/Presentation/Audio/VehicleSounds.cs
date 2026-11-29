using System;
using System.Collections.Generic;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>What a vehicle sounds like. Each kind is one looping sound, <c>vehicle.&lt;kind&gt;</c>.</summary>
    public enum VehicleSoundKind : byte
    {
        /// <summary>Cars and vans: a petrol engine and tyres.</summary>
        Car,

        /// <summary>Lorries (long road vehicles): a slow diesel.</summary>
        Truck,

        /// <summary>Buses and coaches: a diesel and a hiss.</summary>
        Bus,

        /// <summary>Trams and trolleybuses: an electric whine over wheel rumble.</summary>
        Tram,

        /// <summary>Trains: rumble and the clack of rail joints.</summary>
        Train,
    }

    /// <summary>A vehicle as heard from the camera: how loud, at what pitch and from which side.</summary>
    public struct HeardVehicle
    {
        public int Id;
        public VehicleSoundKind Kind;

        /// <summary>0 to 1, before the sound's gain and the Effects volume.</summary>
        public float Volume;

        /// <summary>Playback rate of the loop: 1 at the kind's cruising speed.</summary>
        public float Pitch;

        /// <summary>-1 (left of the camera) to 1 (right).</summary>
        public float Pan;
    }

    /// <summary>
    /// How loud and at what pitch a vehicle is heard, by kind, speed and
    /// distance from the camera. Unity-free so it can be tested.
    /// </summary>
    public static class VehicleSoundRules
    {
        public const int Kinds = 5;

        /// <summary>Closer than this a vehicle is at its full level, in metres.</summary>
        public const float NearDistance = 12f;

        /// <summary>Quieter than this is not worth a voice.</summary>
        public const float Inaudible = 0.004f;

        static readonly string[] s_Ids = { "vehicle.car", "vehicle.truck", "vehicle.bus", "vehicle.tram", "vehicle.train" };

        /// <summary>Level at cruising speed, 0 to 1.</summary>
        static readonly float[] s_Loudness = { 0.35f, 0.6f, 0.55f, 0.45f, 0.9f };

        /// <summary>Level standing still, as a share of the cruising level: engines idle, electric vehicles barely hum.</summary>
        static readonly float[] s_Idle = { 0.3f, 0.4f, 0.4f, 0.1f, 0.15f };

        /// <summary>Speed the loop is recorded at (pitch 1), metres per second.</summary>
        static readonly float[] s_Cruise = { 13.9f, 13.9f, 11.1f, 13.9f, 27.8f };

        /// <summary>Pitch standing still.</summary>
        static readonly float[] s_IdlePitch = { 0.7f, 0.75f, 0.75f, 0.55f, 0.5f };

        /// <summary>Farthest a vehicle of the kind is heard, in metres.</summary>
        static readonly float[] s_Range = { 150f, 220f, 200f, 200f, 450f };

        public static string SoundId(VehicleSoundKind kind) => s_Ids[(int)kind];

        public static float Range(VehicleSoundKind kind) => s_Range[(int)kind];

        /// <summary>The farthest any vehicle is heard: vehicles beyond it need not be looked at.</summary>
        public static float MaxRange => 450f;

        /// <summary>
        /// The kind of sound of a vehicle: by its travel mode and, on the road,
        /// its role and length (a lorry is at least <paramref name="heavyFromLength"/> long).
        /// Null for vehicles that make no sound of their own (bicycles).
        /// </summary>
        public static VehicleSoundKind? KindOf(bool bus, bool tram, bool train, bool bike, string role, float length, float heavyFromLength)
        {
            if (bike) return null;
            if (train) return VehicleSoundKind.Train;
            if (tram || role == "trolleybus") return VehicleSoundKind.Tram;
            if (bus) return VehicleSoundKind.Bus;
            return length >= heavyFromLength ? VehicleSoundKind.Truck : VehicleSoundKind.Car;
        }

        /// <summary>Level of the vehicle itself (no distance), rising from idle to its cruising level and a little past it.</summary>
        public static float Level(VehicleSoundKind kind, float speed)
        {
            int k = (int)kind;
            float s = Clamp(speed / s_Cruise[k], 0f, 1.5f);
            float share = s_Idle[k] + (1f - s_Idle[k]) * MathF.Min(1f, s) + 0.15f * MathF.Max(0f, s - 1f);
            return s_Loudness[k] * share;
        }

        /// <summary>Pitch of the loop: from the idle pitch standing to 1 at cruising speed, and higher (to a limit) when faster.</summary>
        public static float Pitch(VehicleSoundKind kind, float speed)
        {
            int k = (int)kind;
            float s = Clamp(speed / s_Cruise[k], 0f, 1.6f);
            return s_IdlePitch[k] + (1f - s_IdlePitch[k]) * s;
        }

        /// <summary>How much of a sound is left at a distance: full up close, falling as 1/distance, and fading to nothing at the kind's range.</summary>
        public static float Attenuation(VehicleSoundKind kind, float distance)
        {
            float range = s_Range[(int)kind];
            if (distance >= range) return 0f;
            float fall = NearDistance / MathF.Max(NearDistance, distance);
            float edge = distance / range;
            return fall * (1f - edge * edge);
        }

        /// <summary>
        /// Stereo position of a sound at offset (<paramref name="dx"/>, <paramref name="dz"/>)
        /// on the ground from the listener whose right is (<paramref name="rightX"/>, <paramref name="rightZ"/>),
        /// <paramref name="distance"/> away in 3D: from the side it is to one side, overhead or far ahead in the middle.
        /// </summary>
        public static float Pan(float dx, float dz, float rightX, float rightZ, float distance)
        {
            if (distance <= 0.001f) return 0f;
            return Clamp((dx * rightX + dz * rightZ) / distance * 0.8f, -0.8f, 0.8f);
        }

        /// <summary>Everything about one vehicle heard from the camera.</summary>
        public static HeardVehicle Hear(int id, VehicleSoundKind kind, float speed, float distance, float pan) => new HeardVehicle
        {
            Id = id,
            Kind = kind,
            Volume = Level(kind, speed) * Attenuation(kind, distance),
            Pitch = Pitch(kind, speed),
            Pan = pan,
        };

        static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }

    /// <summary>
    /// Picks which vehicles get one of a few voices: the loudest heard, keeping
    /// a voice on the vehicle it already follows while it is nearly as loud as
    /// the quietest that would replace it, so voices do not jump between cars.
    /// Offer every vehicle heard, then <see cref="Assign"/>.
    /// </summary>
    public sealed class VehicleVoiceMixer
    {
        /// <summary>A vehicle keeps its voice while at least this share as loud as the quietest of the loudest.</summary>
        public const float Keep = 0.7f;

        readonly List<HeardVehicle> m_Heard = new List<HeardVehicle>();
        readonly HeardVehicle[] m_Slots;
        readonly bool[] m_Taken;
        readonly HashSet<int> m_Kept = new HashSet<int>();

        public VehicleVoiceMixer(int voices)
        {
            m_Slots = new HeardVehicle[voices];
            m_Taken = new bool[voices];
            for (int i = 0; i < voices; i++) m_Slots[i].Id = -1;
        }

        public int Voices => m_Slots.Length;

        /// <summary>What voice <paramref name="i"/> plays now: <see cref="HeardVehicle.Id"/> is -1 for a silent voice.</summary>
        public HeardVehicle Slot(int i) => m_Slots[i];

        /// <summary>Vehicles offered since the last <see cref="Assign"/>.</summary>
        public int Offered => m_Heard.Count;

        public void Offer(in HeardVehicle vehicle)
        {
            if (vehicle.Volume >= VehicleSoundRules.Inaudible)
            {
                m_Heard.Add(vehicle);
            }
        }

        /// <summary>Hands out the voices to the vehicles offered, and forgets them.</summary>
        public void Assign()
        {
            // Loudest first; ties by id, so the outcome never depends on the order offered.
            m_Heard.Sort((a, b) => a.Volume != b.Volume ? b.Volume.CompareTo(a.Volume) : a.Id.CompareTo(b.Id));
            int n = m_Slots.Length;
            float bar = m_Heard.Count >= n ? m_Heard[n - 1].Volume * Keep : 0f;
            Array.Clear(m_Taken, 0, m_Taken.Length);
            HashSet<int> kept = m_Kept;
            kept.Clear();

            for (int s = 0; s < n; s++)
            {
                int id = m_Slots[s].Id;
                m_Slots[s].Id = -1;
                if (id < 0) continue;
                for (int h = 0; h < m_Heard.Count; h++)
                {
                    if (m_Heard[h].Id != id) continue;
                    if (h < n || m_Heard[h].Volume >= bar)
                    {
                        m_Slots[s] = m_Heard[h];
                        m_Taken[s] = true;
                        kept.Add(id);
                    }

                    break;
                }
            }

            int next = 0;
            for (int s = 0; s < n; s++)
            {
                if (m_Taken[s]) continue;
                while (next < m_Heard.Count && kept.Contains(m_Heard[next].Id)) next++;
                if (next >= m_Heard.Count) break;
                m_Slots[s] = m_Heard[next];
                kept.Add(m_Heard[next].Id);
                next++;
            }

            m_Heard.Clear();
        }
    }

    /// <summary>
    /// Synthesises the vehicle loops from noise and sine waves, for when no
    /// package provides a <c>vehicle.*</c> sound file: deterministic, seamless
    /// (the loop's end runs into its start) and made at load, so the game
    /// ships no recordings for them (CC0, like <c>Tools/audio/synth.py</c>).
    /// </summary>
    public static class VehicleSynth
    {
        public const int SampleRate = 22050;

        /// <summary>Length of each loop, in seconds.</summary>
        public const float Seconds = 2f;

        /// <summary>A mono loop for a kind, samples from -1 to 1.</summary>
        public static float[] Render(VehicleSoundKind kind, int sampleRate = SampleRate, float seconds = Seconds)
        {
            int n = Math.Max(64, (int)(sampleRate * seconds));
            float loop = n / (float)sampleRate;
            var random = new Random(1000 + (int)kind);
            var outSamples = new float[n];

            switch (kind)
            {
                case VehicleSoundKind.Car:
                    AddNoise(outSamples, random, sampleRate, 700f, 0.45f);
                    AddEngine(outSamples, sampleRate, loop, 42f, 0.5f, 6, 0.7f, 21f, 0.25f);
                    break;
                case VehicleSoundKind.Truck:
                    AddNoise(outSamples, random, sampleRate, 450f, 0.5f);
                    AddEngine(outSamples, sampleRate, loop, 27f, 0.6f, 9, 0.8f, 13.5f, 0.5f);
                    break;
                case VehicleSoundKind.Bus:
                    AddNoise(outSamples, random, sampleRate, 500f, 0.45f);
                    AddNoise(outSamples, random, sampleRate, 6000f, 0.06f);
                    AddEngine(outSamples, sampleRate, loop, 31f, 0.55f, 8, 0.75f, 15.5f, 0.4f);
                    break;
                case VehicleSoundKind.Tram:
                    AddNoise(outSamples, random, sampleRate, 300f, 0.5f);
                    AddTone(outSamples, sampleRate, loop, 620f, 0.08f);
                    AddTone(outSamples, sampleRate, loop, 930f, 0.05f);
                    AddTone(outSamples, sampleRate, loop, 1240f, 0.025f);
                    break;
                case VehicleSoundKind.Train:
                    AddNoise(outSamples, random, sampleRate, 350f, 0.7f);
                    AddEngine(outSamples, sampleRate, loop, 24f, 0.3f, 5, 0.6f, 0f, 0f);
                    // The bogies of one car and the next over a rail joint, twice a loop.
                    foreach (float at in new[] { 0.1f, 0.24f, 1.1f, 1.24f })
                    {
                        AddClack(outSamples, random, sampleRate, at / Seconds * loop, 0.7f);
                    }

                    break;
            }

            Normalise(outSamples, 0.9f);
            return outSamples;
        }

        /// <summary>A frequency with a whole number of cycles in the loop, so it joins up.</summary>
        static float Whole(float hz, float loop) => MathF.Max(1f, MathF.Round(hz * loop)) / loop;

        /// <summary>
        /// Low-passed noise that loops: rendered a little longer than the loop,
        /// then the extra tail crossfaded (equal power) into the start, so the
        /// last sample runs on into the first.
        /// </summary>
        internal static void AddNoise(float[] samples, Random random, int sampleRate, float cutoff, float gain)
        {
            int n = samples.Length;
            int fade = Math.Min(n / 4, sampleRate / 10);
            var noise = new float[n + fade];
            float a = 1f - MathF.Exp(-2f * MathF.PI * cutoff / sampleRate);
            float y1 = 0f, y2 = 0f;
            // Warm the filters up so the start is not quieter than the rest.
            for (int i = -sampleRate / 10; i < noise.Length; i++)
            {
                float x = (float)(random.NextDouble() * 2.0 - 1.0);
                y1 += a * (x - y1);
                y2 += a * (y1 - y2);
                if (i >= 0) noise[i] = y2;
            }

            float rms = 0f;
            foreach (float v in noise) rms += v * v;
            rms = MathF.Sqrt(rms / noise.Length);
            float scale = rms > 0f ? gain * 0.3f / rms : 0f;
            for (int i = 0; i < n; i++)
            {
                float v = noise[i];
                if (i < fade)
                {
                    float t = (i + 0.5f) / fade;
                    v = noise[i] * MathF.Sqrt(t) + noise[n + i] * MathF.Sqrt(1f - t);
                }

                samples[i] += v * scale;
            }
        }

        /// <summary>
        /// An engine: a fundamental and its harmonics (each weaker by
        /// <paramref name="rolloff"/>), pulsing at <paramref name="pulseHz"/>
        /// by <paramref name="pulse"/> like the cylinders firing.
        /// </summary>
        static void AddEngine(float[] samples, int sampleRate, float loop, float baseHz, float gain, int harmonics, float rolloff, float pulseHz, float pulse)
        {
            float f0 = Whole(baseHz, loop);
            float pf = pulseHz > 0f ? Whole(pulseHz, loop) : 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float t = i / (float)sampleRate;
                float v = 0f, w = 1f;
                for (int h = 1; h <= harmonics; h++)
                {
                    // Odd phases per harmonic so the peaks do not all line up.
                    v += w * MathF.Sin(2f * MathF.PI * f0 * h * t + h * 1.7f);
                    w *= rolloff;
                }

                float am = pulse > 0f ? 1f - pulse * 0.5f * (1f + MathF.Sin(2f * MathF.PI * pf * t)) : 1f;
                samples[i] += v * am * gain * 0.25f;
            }
        }

        internal static void AddTone(float[] samples, int sampleRate, float loop, float hz, float gain)
        {
            float f = Whole(hz, loop);
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] += gain * MathF.Sin(2f * MathF.PI * f * i / sampleRate);
            }
        }

        /// <summary>A short knock: a burst of noise and a low thud, dying away quickly.</summary>
        internal static void AddClack(float[] samples, Random random, int sampleRate, float atSeconds, float gain)
        {
            int start = (int)(atSeconds * sampleRate);
            int length = sampleRate / 12;
            for (int i = 0; i < length; i++)
            {
                int k = (start + i) % samples.Length;
                float t = i / (float)sampleRate;
                float env = MathF.Exp(-t * 60f);
                float x = (float)(random.NextDouble() * 2.0 - 1.0) * 0.5f + MathF.Sin(2f * MathF.PI * 90f * t);
                samples[k] += gain * env * x;
            }
        }

        internal static void Normalise(float[] samples, float peak)
        {
            float max = 0f;
            foreach (float v in samples) max = MathF.Max(max, MathF.Abs(v));
            if (max <= 0f) return;
            float scale = peak / max;
            for (int i = 0; i < samples.Length; i++) samples[i] *= scale;
        }
    }
}
