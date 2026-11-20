using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Plays the ambience loops (<see cref="AmbienceLayer"/>) at the volumes the
    /// <see cref="AmbienceListener"/> hears around the camera, a few times a
    /// second, smoothly; and now and then a detail sound of a layer on top (a
    /// gull over the sea, a bird in the woods, a horn in traffic), more often
    /// the louder that layer is. Silent in the menu (no map).
    /// </summary>
    public sealed class AmbiencePlayer : MonoBehaviour
    {
        const float ListenInterval = 0.25f;
        const float Sharpness = 1.2f;
        const float SilentBelow = 0.002f;

        /// <summary>Detail sounds per second of a layer at full volume.</summary>
        static readonly float[] s_DetailRate = { 0f, 0.12f, 0.05f, 0.6f, 0.15f, 0.08f, 0.05f, 0.04f, 0f };

        static readonly string[] s_Ids = BuildIds();

        readonly AudioSource[] m_Sources = new AudioSource[AmbienceListener.Layers];
        readonly float[] m_Volume = new float[AmbienceListener.Layers];
        readonly float[] m_Pan = new float[AmbienceListener.Layers];
        readonly AmbienceListener m_Listener = new AmbienceListener();
        readonly List<IAmbienceSource> m_SourceList = new List<IAmbienceSource>();
        readonly System.Random m_Random = new System.Random();
        float m_NextListen;
        EntityQuery m_ClockQuery, m_NetworkQuery, m_SegmentQuery;
        World m_QueryWorld;

        /// <summary>The volumes playing now, by layer, for the developer overlay and tests.</summary>
        public static readonly float[] Playing = new float[AmbienceListener.Layers];

        static string[] BuildIds()
        {
            var ids = new string[AmbienceListener.Layers];
            for (int i = 0; i < ids.Length; i++)
            {
                ids[i] = "ambience." + ((AmbienceLayer)i).ToString().ToLowerInvariant();
            }

            return ids;
        }

        /// <summary>Sound id of a layer's loop; its detail sound adds <c>.detail</c>.</summary>
        public static string SoundId(AmbienceLayer layer) => s_Ids[(int)layer];

        /// <summary>Traffic and industry are city sounds; the rest is ambience.</summary>
        public static AudioChannel ChannelOf(AmbienceLayer layer) =>
            layer == AmbienceLayer.Traffic || layer == AmbienceLayer.Industry ? AudioChannel.Effects : AudioChannel.Ambience;

        void OnEnable()
        {
            AudioSystem.CatalogChanged += LoadLoops;
            GameAudio.Changed += ApplyVolumes;
            LoadLoops();
        }

        void OnDisable()
        {
            AudioSystem.CatalogChanged -= LoadLoops;
            GameAudio.Changed -= ApplyVolumes;
        }

        void LoadLoops()
        {
            for (int i = 0; i < m_Sources.Length; i++)
            {
                if (m_Sources[i] == null)
                {
                    AudioSource source = gameObject.AddComponent<AudioSource>();
                    source.playOnAwake = false;
                    source.loop = true;
                    source.spatialBlend = 0f;
                    source.volume = 0f;
                    GameAudio.Route(source, ChannelOf((AmbienceLayer)i));
                    m_Sources[i] = source;
                }

                AudioSource s = m_Sources[i];
                s.Stop();
                s.clip = null;
                if (AudioSystem.Instance == null || !AudioSystem.Catalog.TryGet(s_Ids[i], out SoundDefinition sound))
                {
                    continue;
                }

                SoundFile file = sound.Variants[m_Random.Next(sound.Variants.Count)];
                AudioSystem.Instance.GetClip(file, true, clip =>
                {
                    if (clip == null || s == null) return;
                    s.clip = clip;
                    // Start each loop somewhere else, so two layers never line up the same way twice.
                    s.time = (float)(m_Random.NextDouble() * Math.Max(0.0, clip.length - 0.1));
                });
            }
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (Time.unscaledTime >= m_NextListen)
            {
                m_NextListen = Time.unscaledTime + ListenInterval;
                Listen();
            }

            for (int i = 0; i < m_Sources.Length; i++)
            {
                m_Volume[i] = AudioMath.Approach(m_Volume[i], m_Listener.Volume[i], Sharpness, dt);
                m_Pan[i] = AudioMath.Approach(m_Pan[i], m_Listener.Pan[i], Sharpness, dt);
                Playing[i] = m_Volume[i];
                MaybeDetail((AmbienceLayer)i, dt);
            }

            ApplyVolumes();
        }

        void ApplyVolumes()
        {
            for (int i = 0; i < m_Sources.Length; i++)
            {
                AudioSource s = m_Sources[i];
                if (s == null || s.clip == null)
                {
                    continue;
                }

                float gain = AudioSystem.Catalog.TryGet(s_Ids[i], out SoundDefinition sound) ? sound.Gain : 1f;
                s.volume = Mathf.Clamp01(m_Volume[i] * gain * GameAudio.SourceGain(ChannelOf((AmbienceLayer)i)));
                s.panStereo = m_Pan[i];
                bool audible = m_Volume[i] > SilentBelow;
                if (audible && !s.isPlaying) s.Play();
                else if (!audible && s.isPlaying) s.Pause();
            }
        }

        void MaybeDetail(AmbienceLayer layer, float dt)
        {
            float rate = s_DetailRate[(int)layer] * m_Volume[(int)layer];
            if (layer == AmbienceLayer.Rain && WeatherReport.HasWeather)
            {
                // Thunder: about one clap heard for every few strikes over the map this hour.
                rate = math.min(0.2f, WeatherReport.Current.LightningStrikes / 3600f * 4f);
            }
            if (rate <= 0f || m_Random.NextDouble() > rate * dt)
            {
                return;
            }

            float pan = math.clamp(m_Pan[(int)layer] + (float)(m_Random.NextDouble() * 1.2 - 0.6), -0.9f, 0.9f);
            float volume = m_Volume[(int)layer] * (0.5f + 0.5f * (float)m_Random.NextDouble());
            float pitch = 0.92f + 0.16f * (float)m_Random.NextDouble();
            GameSounds.Play(s_Ids[(int)layer] + ".detail", volume, pan, pitch);
        }

        void Listen()
        {
            TerrainMap map = MapSession.Current;
            Camera camera = Camera.main;
            if (map == null || camera == null)
            {
                m_Listener.Listen(Array.Empty<IAmbienceSource>(), default, float3.zero, 0f, 0f);
                return;
            }

            UpdateRoads();
            float3 position = camera.transform.position;
            float3 forward = camera.transform.forward;
            if (!map.Raycast(position, forward, 20000f, out float3 focus))
            {
                focus = new float3(position.x, map.HeightAt(position.xz), position.z);
            }

            float yaw = math.degrees(math.atan2(forward.x, forward.z));
            float height = math.max(1f, position.y - focus.y);
            m_SourceList.Clear();
            m_SourceList.AddRange(AmbienceSources.All());
            float rain = 0f, wind = float.NaN;
            if (WeatherReport.HasWeather)
            {
                WeatherState weather = WeatherReport.Current;
                rain = weather.PrecipitationKind == PrecipitationKind.Rain || weather.PrecipitationKind == PrecipitationKind.Sleet ? weather.PrecipitationRate : 0f;
                wind = weather.WindSpeed;
            }

            m_Listener.Listen(m_SourceList, new AmbienceContext(map, HourOfDay(), rain, wind), focus, yaw, height);
        }

        bool EnsureQueries()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            if (m_QueryWorld != world)
            {
                m_QueryWorld = world;
                m_ClockQuery = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
                m_NetworkQuery = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<RoadNetwork>());
                m_SegmentQuery = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<RoadSegment>());
            }

            return true;
        }

        float HourOfDay()
        {
            if (!EnsureQueries() || !m_ClockQuery.TryGetSingleton(out SimClock clock))
            {
                return 12f;
            }

            return clock.MsOfDay / (float)GameCalendar.MsPerHour;
        }

        void UpdateRoads()
        {
            if (!EnsureQueries() || !m_NetworkQuery.TryGetSingleton(out RoadNetwork network))
            {
                if (AmbienceSources.Roads.Version != uint.MaxValue) AmbienceSources.Roads.Clear();
                return;
            }

            if (network.Version == AmbienceSources.Roads.Version)
            {
                return;
            }

            using NativeArray<RoadSegment> segments = m_SegmentQuery.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            var lines = new List<IReadOnlyList<float3>>(segments.Length);
            foreach (RoadSegment segment in segments)
            {
                int steps = math.clamp((int)(segment.Length / RoadDensityGrid.CellSize) + 1, 1, 64);
                var points = new float3[steps + 1];
                for (int k = 0; k <= steps; k++)
                {
                    points[k] = segment.Curve.Position(k / (float)steps);
                }

                lines.Add(points);
            }

            AmbienceSources.Roads.Rebuild(lines, network.Version);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Array.Clear(Playing, 0, Playing.Length);
    }
}
