using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Sirens, level crossing bells and horns near the camera (#793), all from
    /// the traffic as it is: the sirens of the service vehicles driving to an
    /// emergency (<see cref="ServiceDispatcher.IsEmergency"/>), a bell at each
    /// level crossing whose barriers are down, and the horns of drivers stuck
    /// in a jam (<see cref="JamHorns"/>). A few voices only
    /// (<see cref="AlertSoundRules"/>), handed to the loudest. Silent while
    /// paused. Reads the simulation only. The cranes and drills of building
    /// sites are in AlertSoundPlayer.Sites.cs (#794).
    /// </summary>
    public sealed partial class AlertSoundPlayer : MonoBehaviour
    {
        const float LookInterval = 0.2f;
        const float Sharpness = 6f;
        const float SilentBelow = 0.002f;

        readonly LoopVoices m_Sirens = new LoopVoices(AlertSoundRules.SirenVoices);
        readonly LoopVoices m_Bells = new LoopVoices(AlertSoundRules.BellVoices);
        readonly JamHorns m_Horns = new JamHorns();
        readonly Dictionary<int, string> m_SirenIds = new Dictionary<int, string>();
        readonly List<int> m_Impatient = new List<int>();
        readonly Dictionary<int, HeardVehicle> m_HornHeard = new Dictionary<int, HeardVehicle>();

        /// <summary>Per traversable looked at in this pass: standing vehicles, and what its first waits for.</summary>
        readonly Dictionary<int, (int standing, WaitReason first)> m_Queues = new Dictionary<int, (int, WaitReason)>();

        readonly Dictionary<string, AudioClip> m_Clips = new Dictionary<string, AudioClip>(StringComparer.Ordinal);
        readonly System.Random m_Random = new System.Random();
        TrafficNetwork m_CrossingsFor;
        HashSet<int> m_Crossings;
        TrafficSim m_Sim;
        float m_NextLook, m_LastLook;
        int m_CatalogVersion;

        /// <summary>One looping source and what it plays.</summary>
        sealed class Voice
        {
            public AudioSource Source;
            public int Id = -1;
            public string Sound;
            public float Volume, Pan, TargetVolume, TargetPan, Gain = 1f;
        }

        /// <summary>A few looping voices, each following one of the loudest things offered.</summary>
        sealed class LoopVoices
        {
            public readonly VehicleVoiceMixer Mixer;
            public readonly Voice[] Voices;

            public LoopVoices(int voices)
            {
                Mixer = new VehicleVoiceMixer(voices);
                Voices = new Voice[voices];
            }
        }

        void OnEnable()
        {
            AudioSystem.CatalogChanged += Forget;
            AddSources(m_Sirens);
            AddSources(m_Bells);
            AddSources(m_Cranes);
            AddSources(m_Drills);
        }

        void OnDisable()
        {
            AudioSystem.CatalogChanged -= Forget;
        }

        void AddSources(LoopVoices loops)
        {
            for (int i = 0; i < loops.Voices.Length; i++)
            {
                if (loops.Voices[i] != null) continue;
                AudioSource source = gameObject.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.loop = true;
                source.spatialBlend = 0f;
                source.volume = 0f;
                source.dopplerLevel = 0f;
                GameAudio.Route(source, AudioChannel.Effects);
                loops.Voices[i] = new Voice { Source = source };
            }
        }

        /// <summary>The sounds were read again: the clips are gone.</summary>
        void Forget()
        {
            m_CatalogVersion++;
            m_Clips.Clear();
            foreach (LoopVoices loops in new[] { m_Sirens, m_Bells, m_Cranes, m_Drills })
            {
                foreach (Voice v in loops.Voices)
                {
                    if (v == null) continue;
                    v.Source.Stop();
                    v.Source.clip = null;
                    v.Id = -1;
                    v.Sound = null;
                    v.Volume = v.TargetVolume = 0f;
                }
            }
        }

        void Update()
        {
            if (Time.unscaledTime >= m_NextLook)
            {
                float since = Mathf.Min(1f, Time.unscaledTime - m_LastLook);
                m_LastLook = Time.unscaledTime;
                m_NextLook = Time.unscaledTime + LookInterval;
                Look(since);
            }

            float dt = Time.unscaledDeltaTime;
            Glide(m_Sirens, dt);
            Glide(m_Bells, dt);
            Glide(m_Cranes, dt);
            Glide(m_Drills, dt);
        }

        void Glide(LoopVoices loops, float dt)
        {
            float channel = GameAudio.SourceGain(AudioChannel.Effects);
            foreach (Voice v in loops.Voices)
            {
                v.Volume = AudioMath.Approach(v.Volume, v.TargetVolume, Sharpness, dt);
                v.Pan = AudioMath.Approach(v.Pan, v.TargetPan, Sharpness, dt);
                AudioSource s = v.Source;
                if (s.clip == null) continue;
                s.volume = Mathf.Clamp01(v.Volume * v.Gain * channel);
                s.panStereo = v.Pan;
                if (v.Volume > SilentBelow)
                {
                    if (!s.isPlaying) s.Play();
                }
                else if (s.isPlaying && v.TargetVolume <= SilentBelow)
                {
                    s.Stop();
                }
            }
        }

        void Look(float seconds)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            Camera camera = Camera.main;
            TrafficSim sim = MapSession.Current != null && camera != null && world != null && world.IsCreated ? TrafficSystem.Of(world) : null;
            if (sim != m_Sim)
            {
                // A road edit keeps the vehicles' ids; another game does not.
                if (sim == null || sim.Predecessor != m_Sim) m_Horns.Clear();
                m_Sim = sim;
            }

            if (sim == null || GameSpeed.Paused)
            {
                Hand(m_Sirens, null);
                Hand(m_Bells, null);
                Hand(m_Cranes, null);
                Hand(m_Drills, null);
                return;
            }

            float3 at = camera.transform.position;
            float2 right = math.normalizesafe(((float3)camera.transform.right).xz, new float2(1f, 0f));
            LookAtSites(world, at, right);
            ServiceDispatchSystem services = world.GetExistingSystemManaged<ServiceDispatchSystem>();
            ServiceDispatcher dispatcher = services != null && services.Roads != null && services.Roads.Bound == sim ? services.Dispatcher : null;

            OfferSirens(sim, dispatcher, at, right);
            Hand(m_Sirens, id => m_SirenIds.TryGetValue(id, out string sound) ? sound : AlertSoundRules.Siren);
            OfferBells(sim, at, right);
            Hand(m_Bells, _ => AlertSoundRules.CrossingBell);
            Honk(sim, dispatcher, at, right, seconds);
        }

        void OfferSirens(TrafficSim sim, ServiceDispatcher dispatcher, float3 at, float2 right)
        {
            m_SirenIds.Clear();
            if (dispatcher == null || dispatcher.VehiclesOut == 0) return;
            foreach (ServiceVehicle v in dispatcher.Vehicles)
            {
                if (v.Agent < 0 || v.Agent >= sim.Agents.Count || !dispatcher.IsEmergency(v.Agent)) continue;
                TrafficAgent agent = sim.Agents[v.Agent];
                if (agent.Finished || !sim.MayBeNear(agent, at.xz, AlertSoundRules.SirenRange)) continue;
                sim.GetDrawPose(agent, out float3 position, out _);
                if (!Hear(v.Id, position, at, right, AlertSoundRules.SirenLoudness, AlertSoundRules.SirenNear, AlertSoundRules.SirenRange,
                        out HeardVehicle heard))
                {
                    continue;
                }

                string kind = dispatcher.Registry.Find(v.TypeId)?.Vehicles?.Kind;
                m_SirenIds[v.Id] = AlertSoundRules.SirenId(kind, AudioSystem.Catalog.Sounds.ContainsKey);
                m_Sirens.Mixer.Offer(heard);
            }
        }

        void OfferBells(TrafficSim sim, float3 at, float2 right)
        {
            if (m_CrossingsFor != sim.Network)
            {
                m_CrossingsFor = sim.Network;
                m_Crossings = BusService.LevelCrossings(sim.Network);
            }

            foreach (int junction in m_Crossings)
            {
                if (!sim.IsCrossingClosed(junction)) continue;
                if (Hear(junction, sim.Network.Intersections[junction].Position, at, right, AlertSoundRules.BellLoudness,
                        AlertSoundRules.BellNear, AlertSoundRules.BellRange, out HeardVehicle heard))
                {
                    m_Bells.Mixer.Offer(heard);
                }
            }
        }

        static bool Hear(int id, float3 position, float3 at, float2 right, float loudness, float near, float range, out HeardVehicle heard)
        {
            float3 offset = position - at;
            float distance = math.length(offset);
            heard = new HeardVehicle
            {
                Id = id,
                Volume = loudness * AlertSoundRules.Attenuation(distance, near, range),
                Pitch = 1f,
                Pan = VehicleSoundRules.Pan(offset.x, offset.z, right.x, right.y, distance),
            };
            return heard.Volume >= VehicleSoundRules.Inaudible;
        }

        /// <summary>Gives each voice what the mixer chose for it; with <paramref name="soundOf"/> null, fades all out.</summary>
        void Hand(LoopVoices loops, Func<int, string> soundOf)
        {
            if (soundOf != null) loops.Mixer.Assign();
            for (int i = 0; i < loops.Voices.Length; i++)
            {
                Voice v = loops.Voices[i];
                HeardVehicle heard = soundOf != null ? loops.Mixer.Slot(i) : new HeardVehicle { Id = -1 };
                if (heard.Id < 0)
                {
                    v.TargetVolume = 0f;
                    if (v.Volume <= SilentBelow) v.Id = -1;
                    continue;
                }

                string sound = soundOf(heard.Id);
                if (heard.Id != v.Id && v.Id >= 0 && v.Volume > SilentBelow)
                {
                    v.TargetVolume = 0f; // fade the old one out first; the new one takes the voice at a later look
                    continue;
                }

                if (heard.Id != v.Id || v.Sound != sound || v.Source.clip == null)
                {
                    v.Id = heard.Id;
                    Load(v, sound);
                }

                v.TargetVolume = heard.Volume;
                v.TargetPan = heard.Pan;
            }
        }

        /// <summary>Puts a sound's loop on a voice, loading it the first time; an unknown or silenced sound leaves it silent.</summary>
        void Load(Voice v, string id)
        {
            if (v.Sound != id)
            {
                v.Source.Stop();
                v.Source.clip = null;
                v.Volume = 0f;
                v.Sound = id;
            }

            if (SiteSoundRules.IsSiteSound(id) && !AudioSystem.Catalog.Sounds.ContainsKey(id))
            {
                // No package gives it a file or silences it: the synthesised loop.
                v.Gain = 1f;
                v.Source.clip = SiteClip(id);
                return;
            }

            if (AudioSystem.Instance == null || !AudioSystem.Catalog.TryGet(id, out SoundDefinition sound)) return;
            v.Gain = sound.Gain;
            if (m_Clips.TryGetValue(id, out AudioClip clip))
            {
                if (v.Source.clip != clip) v.Source.clip = clip;
                return;
            }

            int version = m_CatalogVersion;
            AudioSystem.Instance.GetClip(sound.Variants[0], false, loaded =>
            {
                if (this == null || loaded == null || version != m_CatalogVersion) return;
                m_Clips[id] = loaded;
                if (v.Sound == id) v.Source.clip = loaded;
            });
        }

        /// <summary>Watches the vehicles in earshot for jams, and now and then lets one of the stuck drivers honk.</summary>
        void Honk(TrafficSim sim, ServiceDispatcher dispatcher, float3 at, float2 right, float seconds)
        {
            m_Horns.BeginPass();
            m_Impatient.Clear();
            m_HornHeard.Clear();
            m_Queues.Clear();
            double simSeconds = sim.Tick / (double)SimConstants.TicksPerSecond;
            IReadOnlyList<int> active = sim.Active;
            for (int i = 0; i < active.Count; i++)
            {
                TrafficAgent agent = sim.Agents[active[i]];
                // Drivers of cars, vans and lorries honk: not buses, trams, trains or bicycles.
                if (agent.Finished || !agent.Spawned || agent.Mode != TravelMode.Car || agent.Standing) continue;
                if (!sim.MayBeNear(agent, at.xz, AlertSoundRules.HornRange)) continue;
                double stood = m_Horns.See(agent.Id, agent.CurrentSpeed, simSeconds);
                if (stood < JamHorns.Patience) continue;
                if (sim.IsStoppedByIncident(agent) || (dispatcher != null && dispatcher.IsEmergency(agent.Id))) continue;

                (int standing, WaitReason first) queue = QueueAt(sim, agent.CurrentStep.Traversable);
                if (!JamHorns.Impatient(stood, queue.standing, queue.first == WaitReason.Signal, queue.first == WaitReason.Barrier)) continue;
                sim.GetDrawPose(agent, out float3 position, out _);
                if (!Hear(agent.Id, position, at, right, AlertSoundRules.HornLoudness, AlertSoundRules.HornNear, AlertSoundRules.HornRange,
                        out HeardVehicle heard))
                {
                    continue;
                }

                m_Impatient.Add(agent.Id);
                m_HornHeard[agent.Id] = heard;
            }

            m_Horns.EndPass();
            if (m_Horns.TryHonk(m_Impatient, Time.unscaledTime, seconds, m_Random.NextDouble(), m_Random.NextDouble(), out int who))
            {
                HeardVehicle heard = m_HornHeard[who];
                GameSounds.Play(AlertSoundRules.Horn, heard.Volume, heard.Pan, 0.9f + 0.2f * (float)m_Random.NextDouble());
            }
        }

        (int standing, WaitReason first) QueueAt(TrafficSim sim, int traversable)
        {
            if (m_Queues.TryGetValue(traversable, out (int, WaitReason) known)) return known;
            IReadOnlyList<int> queue = sim.QueueOf(traversable);
            int standing = 0;
            for (int i = 0; i < queue.Count; i++)
            {
                if (sim.Agents[queue[i]].CurrentSpeed < JamHorns.StandingSpeed) standing++;
            }

            (int, WaitReason) result = (standing, queue.Count > 0 ? sim.Agents[queue[0]].Waiting : WaitReason.None);
            m_Queues[traversable] = result;
            return result;
        }
    }
}
