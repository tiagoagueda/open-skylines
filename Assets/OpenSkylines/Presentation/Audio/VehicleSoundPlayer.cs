using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Sounds of the vehicles near the camera: a few looping voices, each
    /// following one of the loudest vehicles heard (<see cref="VehicleVoiceMixer"/>),
    /// with the loop of its kind (<c>vehicle.car</c>, <c>.truck</c>, <c>.bus</c>,
    /// <c>.tram</c>, <c>.train</c>) played faster and louder the faster it goes
    /// (<see cref="VehicleSoundRules"/>). The traffic is looked at ten times a
    /// second; volumes, pitch and stereo position glide in between. A package
    /// can replace each loop through its id; without one the loop is
    /// synthesised at load (<see cref="VehicleSynth"/>). From high up nothing
    /// is near enough and the ambience's traffic layer carries the city's hum.
    /// Reads the simulation only.
    /// </summary>
    public sealed class VehicleSoundPlayer : MonoBehaviour
    {
        const int Voices = 8;
        const float LookInterval = 0.1f;
        const float Sharpness = 8f;

        /// <summary>A voice handed to another vehicle first fades out this fast, then switches.</summary>
        const float SwitchSharpness = 30f;
        const float SilentBelow = 0.002f;

        readonly VehicleVoiceMixer m_Mixer = new VehicleVoiceMixer(Voices);
        readonly Voice[] m_Voices = new Voice[Voices];
        readonly AudioClip[] m_Clips = new AudioClip[VehicleSoundRules.Kinds];
        readonly float[] m_Gains = new float[VehicleSoundRules.Kinds];

        /// <summary>The loops made here, kept across catalog reloads.</summary>
        static readonly AudioClip[] s_Synth = new AudioClip[VehicleSoundRules.Kinds];

        readonly System.Random m_Random = new System.Random();
        float m_NextLook;

        /// <summary>Vehicles heard and voices playing at the last look, for the developer console.</summary>
        public static int Heard, Playing;

        sealed class Voice
        {
            public AudioSource Source;
            public int Id = -1;
            public VehicleSoundKind Kind;
            public float Volume, Pitch = 1f, Pan;
            public float TargetVolume, TargetPitch = 1f, TargetPan;

            /// <summary>The vehicle it switches to once faded out, or -1.</summary>
            public HeardVehicle Next;
            public bool Switching;
        }

        void OnEnable()
        {
            AudioSystem.CatalogChanged += LoadClips;
            for (int i = 0; i < m_Voices.Length; i++)
            {
                if (m_Voices[i] != null) continue;
                AudioSource source = gameObject.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.loop = true;
                source.spatialBlend = 0f;
                source.volume = 0f;
                source.dopplerLevel = 0f;
                GameAudio.Route(source, AudioChannel.Effects);
                m_Voices[i] = new Voice { Source = source };
            }

            LoadClips();
        }

        void OnDisable()
        {
            AudioSystem.CatalogChanged -= LoadClips;
        }

        /// <summary>The loop of each kind: a package's file if one is given, silence for an empty list, the synthesised loop otherwise.</summary>
        void LoadClips()
        {
            foreach (Voice v in m_Voices)
            {
                if (v == null) continue;
                v.Source.Stop();
                v.Source.clip = null;
                v.Id = -1;
                v.Volume = 0f;
                v.Switching = false;
            }

            for (int k = 0; k < m_Clips.Length; k++)
            {
                var kind = (VehicleSoundKind)k;
                string id = VehicleSoundRules.SoundId(kind);
                m_Clips[k] = null;
                m_Gains[k] = 1f;
                if (AudioSystem.Catalog.Sounds.TryGetValue(id, out SoundDefinition sound))
                {
                    m_Gains[k] = sound.Gain;
                    if (sound.Variants.Count == 0 || AudioSystem.Instance == null)
                    {
                        continue; // silenced by a package
                    }

                    int slot = k;
                    SoundFile file = sound.Variants[m_Random.Next(sound.Variants.Count)];
                    AudioSystem.Instance.GetClip(file, false, clip =>
                    {
                        if (this != null) m_Clips[slot] = clip != null ? clip : Synthesised(kind);
                    });
                    continue;
                }

                m_Clips[k] = Synthesised(kind);
            }
        }

        static AudioClip Synthesised(VehicleSoundKind kind)
        {
            ref AudioClip clip = ref s_Synth[(int)kind];
            if (clip == null)
            {
                float[] samples = VehicleSynth.Render(kind);
                clip = AudioClip.Create(VehicleSoundRules.SoundId(kind) + " (synthesised)", samples.Length, 1, VehicleSynth.SampleRate, false);
                clip.SetData(samples, 0);
                clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }

            return clip;
        }

        void Update()
        {
            if (Time.unscaledTime >= m_NextLook)
            {
                m_NextLook = Time.unscaledTime + LookInterval;
                Look();
            }

            float dt = Time.unscaledDeltaTime;
            float channel = GameAudio.SourceGain(AudioChannel.Effects);
            int playing = 0;
            foreach (Voice v in m_Voices)
            {
                if (v.Switching)
                {
                    v.Volume = AudioMath.Approach(v.Volume, 0f, SwitchSharpness, dt);
                    if (v.Volume <= SilentBelow || !v.Source.isPlaying) Switch(v);
                }
                else
                {
                    v.Volume = AudioMath.Approach(v.Volume, v.TargetVolume, Sharpness, dt);
                }

                v.Pitch = AudioMath.Approach(v.Pitch, v.TargetPitch, Sharpness * 0.5f, dt);
                v.Pan = AudioMath.Approach(v.Pan, v.TargetPan, Sharpness, dt);

                AudioSource s = v.Source;
                if (s.clip == null)
                {
                    if (s.isPlaying) s.Stop();
                    continue;
                }

                s.volume = Mathf.Clamp01(v.Volume * m_Gains[(int)v.Kind] * channel);
                s.pitch = v.Pitch;
                s.panStereo = v.Pan;
                bool audible = v.Volume > SilentBelow;
                if (audible)
                {
                    playing++;
                    if (!s.isPlaying) s.Play();
                }
                else if (s.isPlaying && v.TargetVolume <= SilentBelow)
                {
                    s.Stop();
                }
            }

            Playing = playing;
        }

        /// <summary>Looks at the traffic near the camera and hands out the voices.</summary>
        void Look()
        {
            Camera camera = Camera.main;
            TrafficSim sim = MapSession.Current != null && camera != null ? SimOf() : null;
            if (sim != null)
            {
                float3 at = camera.transform.position;
                float3 right = camera.transform.right;
                float2 side = math.normalizesafe(right.xz, new float2(1f, 0f));
                float reach = VehicleSoundRules.MaxRange * VehicleSoundRules.MaxRange;
                bool paused = GameSpeed.Paused;
                IReadOnlyList<int> active = sim.Active;
                for (int i = 0; i < active.Count; i++)
                {
                    TrafficAgent agent = sim.Agents[active[i]];
                    if (agent.Finished || !agent.IsVehicle) continue;
                    AgentProfile profile = agent.Profile;
                    VehicleSoundKind? kind = VehicleSoundRules.KindOf(agent.Mode == TravelMode.Bus, agent.Mode == TravelMode.Tram,
                        agent.Mode == TravelMode.Train, agent.Mode == TravelMode.Bike, profile.Role, profile.Length, AgentProfile.HeavyFromLength);
                    if (kind == null) continue;

                    // Only vehicles whose lane comes within hearing are placed, each queue once a frame (#554).
                    if (!sim.MayBeNear(agent, at.xz, VehicleSoundRules.MaxRange)) continue;
                    sim.GetDrawPose(agent, out float3 position, out _);
                    float3 offset = position - at;
                    float d2 = math.lengthsq(offset);
                    if (d2 >= reach) continue;
                    float distance = math.sqrt(d2);
                    if (distance >= VehicleSoundRules.Range(kind.Value)) continue;

                    float speed = paused ? 0f : agent.CurrentSpeed;
                    float pan = VehicleSoundRules.Pan(offset.x, offset.z, side.x, side.y, distance);
                    m_Mixer.Offer(VehicleSoundRules.Hear(agent.Id, kind.Value, speed, distance, pan));
                }
            }

            Heard = m_Mixer.Offered;
            m_Mixer.Assign();
            for (int i = 0; i < m_Voices.Length; i++)
            {
                Retarget(m_Voices[i], m_Mixer.Slot(i));
            }
        }

        static TrafficSim SimOf()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            return world != null && world.IsCreated ? world.GetExistingSystemManaged<TrafficSystem>()?.Sim : null;
        }

        void Retarget(Voice v, HeardVehicle heard)
        {
            if (heard.Id < 0)
            {
                // Nothing for this voice: fade out where it is.
                v.Switching = false;
                v.TargetVolume = 0f;
                if (v.Volume <= SilentBelow) v.Id = -1;
                return;
            }

            if (heard.Id == v.Id && !v.Switching)
            {
                Aim(v, heard);
                return;
            }

            if (v.Id < 0 || v.Volume <= SilentBelow)
            {
                v.Next = heard;
                Switch(v);
                return;
            }

            // Another vehicle: fade the old one out quickly first.
            v.Next = heard;
            v.Switching = true;
        }

        void Switch(Voice v)
        {
            v.Switching = false;
            HeardVehicle heard = v.Next;
            v.Id = heard.Id;
            v.Volume = 0f;
            AudioSource s = v.Source;
            AudioClip clip = m_Clips[(int)heard.Kind];
            if (s.clip != clip || v.Kind != heard.Kind)
            {
                s.Stop();
                s.clip = clip;
            }

            v.Kind = heard.Kind;
            v.Pitch = heard.Pitch;
            v.Pan = heard.Pan;
            if (clip != null)
            {
                // Each vehicle starts the loop somewhere else, so two cars never sound in step.
                if (!s.isPlaying) s.time = (float)(m_Random.NextDouble() * Math.Max(0.0, clip.length - 0.05));
            }

            Aim(v, heard);
        }

        static void Aim(Voice v, HeardVehicle heard)
        {
            v.TargetVolume = heard.Volume;
            v.TargetPitch = heard.Pitch;
            v.TargetPan = heard.Pan;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Heard = 0;
            Playing = 0;
            Array.Clear(s_Synth, 0, s_Synth.Length);
        }
    }
}
