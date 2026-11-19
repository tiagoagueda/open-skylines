using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Plays the music tracks found in <c>StreamingAssets/Music</c> (shipped)
    /// and <c>&lt;persistent data&gt;/Music</c> (the player's own): .ogg, .mp3
    /// or .wav, in order or shuffled, with a short pause between tracks. Lives
    /// for the whole session, across the menu and the city.
    /// </summary>
    public sealed class MusicPlayer : MonoBehaviour
    {
        public static readonly string[] Extensions = { ".ogg", ".mp3", ".wav" };
        const float PauseBetweenTracks = 4f;

        static MusicPlayer s_Instance;

        AudioSource m_Source;
        List<string> m_Tracks = new List<string>();
        int m_Index = -1;
        bool m_Loading;
        float m_NextTrackAt;
        System.Random m_Random = new System.Random();

        public static MusicPlayer Instance
        {
            get
            {
                if (s_Instance == null)
                {
                    var go = new GameObject("Music");
                    if (Application.isPlaying)
                    {
                        DontDestroyOnLoad(go);
                    }
                    else
                    {
                        // Settings screens built outside play mode (tests) must not leave it in the scene.
                        go.hideFlags = HideFlags.HideAndDontSave;
                    }

                    s_Instance = go.AddComponent<MusicPlayer>();
                }

                return s_Instance;
            }
        }

        public static bool Enabled { get; set; } = true;
        public static bool Shuffle { get; set; } = true;

        /// <summary>Raised when a track starts or the list changes.</summary>
        public static event Action Changed;

        public IReadOnlyList<string> Tracks => m_Tracks;

        /// <summary>File name of the track playing, or null.</summary>
        public string NowPlaying => m_Source != null && m_Source.clip != null && m_Index >= 0 && m_Index < m_Tracks.Count
            ? Path.GetFileNameWithoutExtension(m_Tracks[m_Index])
            : null;

        public static string[] Folders => new[]
        {
            Path.Combine(Application.streamingAssetsPath, "Music"),
            Path.Combine(Application.persistentDataPath, "Music"),
        };

        public static string UserFolder => Folders[1];

        void Awake()
        {
            m_Source = gameObject.AddComponent<AudioSource>();
            m_Source.playOnAwake = false;
            m_Source.loop = false;
            m_Source.spatialBlend = 0f;
            m_Source.ignoreListenerPause = false;
            GameAudio.Changed += ApplyVolume;
            ApplyVolume();
            Rescan();
        }

        void OnDestroy() => GameAudio.Changed -= ApplyVolume;

        void ApplyVolume()
        {
            if (m_Source != null)
            {
                m_Source.volume = GameAudio.Volume(AudioChannel.Music);
            }
        }

        public void Rescan()
        {
            m_Tracks = Folders
                .Where(Directory.Exists)
                .SelectMany(Directory.GetFiles)
                .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();
            Changed?.Invoke();
        }

        /// <summary>Skips to the next track now.</summary>
        public void Next()
        {
            m_Source.Stop();
            if (m_Source.clip != null)
            {
                Destroy(m_Source.clip);
                m_Source.clip = null;
            }

            m_NextTrackAt = 0f;
        }

        void Update()
        {
            if (!Enabled || m_Tracks.Count == 0)
            {
                if (m_Source.isPlaying) m_Source.Stop();
                return;
            }

            if (m_Source.isPlaying || m_Loading || AudioListener.pause)
            {
                return;
            }

            if (m_Source.clip != null && m_NextTrackAt <= 0f)
            {
                // A track just ended: wait a little before the next.
                m_NextTrackAt = Time.unscaledTime + PauseBetweenTracks;
                Destroy(m_Source.clip);
                m_Source.clip = null;
                return;
            }

            if (Time.unscaledTime < m_NextTrackAt)
            {
                return;
            }

            m_Index = Shuffle && m_Tracks.Count > 1
                ? (m_Index + 1 + m_Random.Next(m_Tracks.Count - 1)) % m_Tracks.Count
                : (m_Index + 1) % m_Tracks.Count;
            StartCoroutine(Load(m_Tracks[m_Index]));
        }

        IEnumerator Load(string path)
        {
            m_Loading = true;
            AudioType type = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".ogg" => AudioType.OGGVORBIS,
                ".mp3" => AudioType.MPEG,
                _ => AudioType.WAV,
            };
            using UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, type);
            ((DownloadHandlerAudioClip)request.downloadHandler).streamAudio = true;
            yield return request.SendWebRequest();
            m_Loading = false;
            m_NextTrackAt = 0f;
            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"OpenSkylines: could not play {path} ({request.error})");
                m_Tracks.Remove(path);
                yield break;
            }

            if (m_Source.clip != null)
            {
                Destroy(m_Source.clip);
            }

            m_Source.clip = DownloadHandlerAudioClip.GetContent(request);
            m_Source.Play();
            Changed?.Invoke();
        }

        void OnApplicationFocus(bool focused)
        {
            AudioListener.pause = !focused && GameAudio.MuteInBackground;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Instance = null;
            Changed = null;
        }
    }
}
