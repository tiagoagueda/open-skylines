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
    /// The music player: a playlist of the tracks the loaded packages provide
    /// (<c>[music]</c> in their <c>audio.toml</c>, see <see cref="AudioCatalog"/>)
    /// followed by loose .ogg, .mp3 and .wav files in <c>StreamingAssets/Music</c>
    /// and <c>&lt;persistent data&gt;/Music</c> (the player's own). Tracks can be
    /// left out of the playlist (<see cref="Excluded"/>), played in order or
    /// shuffled (every track once before any repeats), skipped forwards and
    /// back, and paused. Tracks fade in and out, with a short pause between
    /// them. Lives for the whole session, across the menu and the city.
    /// </summary>
    public sealed class MusicPlayer : MonoBehaviour
    {
        public static readonly string[] Extensions = { ".ogg", ".mp3", ".wav" };
        const float PauseBetweenTracks = 4f;
        const float FadeIn = 1.5f, FadeOut = 1.2f;

        static MusicPlayer s_Instance;

        readonly MusicQueue m_Queue = new MusicQueue();
        readonly System.Random m_Random = new System.Random();
        AudioSource m_Source;
        List<MusicTrack> m_Tracks = new List<MusicTrack>();
        MusicTrack m_Current;
        bool m_Loading;
        float m_NextTrackAt;
        float m_Fade;
        int m_SkipTo = -1;
        bool m_Skipping;
        bool m_Yielding;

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

        /// <summary>Whether music plays at all (the player's setting).</summary>
        public static bool Enabled { get; set; } = true;

        public static bool Shuffle { get; set; } = true;

        /// <summary>Keys (<see cref="MusicTrack.Key"/>) of the tracks left out of the playlist.</summary>
        public static readonly HashSet<string> Excluded = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Raised when a track starts or stops, or the list changes.</summary>
        public static event Action Changed;

        /// <summary>Paused by the player (the play/pause button), not by settings.</summary>
        public bool Paused { get; private set; }

        /// <summary>Whether the session-long player exists yet (without creating it).</summary>
        public static bool HasInstance => s_Instance != null;

        /// <summary>
        /// Quiet because the music controls point at another app's music
        /// (<see cref="SystemMedia.Controlling"/>), so two tracks never play at
        /// once. The track waits where it was and carries on afterwards.
        /// </summary>
        public bool Yielding
        {
            get => m_Yielding;
            set
            {
                if (m_Yielding == value) return;
                m_Yielding = value;
                if (m_Source == null) return;
                if (value) m_Source.Pause();
                else if (!Paused && m_Source.clip != null) m_Source.UnPause();
                Changed?.Invoke();
            }
        }

        public IReadOnlyList<MusicTrack> Tracks => m_Tracks;

        /// <summary>The track playing or about to play, or null.</summary>
        public MusicTrack Current => m_Current;

        /// <summary>Title of the track playing, or null.</summary>
        public string NowPlaying => m_Source != null && m_Source.clip != null && m_Current != null ? m_Current.Title : null;

        /// <summary>Seconds into the track, and its length (0 when nothing plays).</summary>
        public float Position => m_Source != null && m_Source.clip != null ? m_Source.time : 0f;
        public float Length => m_Source != null && m_Source.clip != null ? m_Source.clip.length : 0f;

        public static string[] Folders => new[]
        {
            Path.Combine(Application.streamingAssetsPath, "Music"),
            Path.Combine(Application.persistentDataPath, "Music"),
        };

        public static string UserFolder => Folders[1];

        public static bool IsIncluded(MusicTrack track) => !Excluded.Contains(track.Key);

        void Awake()
        {
            m_Source = gameObject.AddComponent<AudioSource>();
            m_Source.playOnAwake = false;
            m_Source.loop = false;
            m_Source.spatialBlend = 0f;
            m_Source.ignoreListenerPause = false;
            GameAudio.Route(m_Source, AudioChannel.Music);
            GameAudio.Changed += ApplyVolume;
            AudioSystem.CatalogChanged += Rescan;
            ApplyVolume();
            Rescan();
        }

        void OnDestroy()
        {
            GameAudio.Changed -= ApplyVolume;
            AudioSystem.CatalogChanged -= Rescan;
        }

        void ApplyVolume()
        {
            if (m_Source != null)
            {
                m_Source.volume = GameAudio.SourceGain(AudioChannel.Music) * Mathf.SmoothStep(0f, 1f, m_Fade);
            }
        }

        /// <summary>Reads the playlist again: the packages' music, then the Music folders.</summary>
        public void Rescan()
        {
            string current = m_Current?.Key;
            m_Tracks = AudioSystem.Catalog.Music.ToList();
            m_Tracks.AddRange(Folders
                .Where(Directory.Exists)
                .SelectMany(Directory.GetFiles)
                .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .Select(f => new MusicTrack(f))
                .GroupBy(t => t.Key).Select(g => g.Last()));
            m_Queue.Reset(m_Tracks.Count, m_Tracks.FindIndex(t => t.Key == current));
            Changed?.Invoke();
        }

        /// <summary>Includes or leaves out a track; leaving out the one playing skips it.</summary>
        public void SetIncluded(MusicTrack track, bool included)
        {
            if (included) Excluded.Remove(track.Key);
            else Excluded.Add(track.Key);
            if (!included && m_Current != null && m_Current.Key == track.Key && m_Source.isPlaying)
            {
                Next();
            }

            Changed?.Invoke();
        }

        /// <summary>Skips to the next track (fading out the one playing).</summary>
        public void Next() => SkipTo(-1);

        /// <summary>Back to the start of the track, or to the previous track in its first seconds.</summary>
        public void Previous()
        {
            if (m_Source.clip != null && m_Source.time > 5f)
            {
                m_Source.time = 0f;
                return;
            }

            int previous = m_Queue.Previous(Included());
            if (previous >= 0)
            {
                m_Queue.StepBack();
                SkipTo(previous);
            }
        }

        /// <summary>Plays a track of the list now.</summary>
        public void Play(MusicTrack track)
        {
            int index = m_Tracks.IndexOf(track);
            if (index >= 0)
            {
                Paused = false;
                SkipTo(index);
            }
        }

        public void TogglePause()
        {
            Paused = !Paused;
            if (Paused) m_Source.Pause();
            else if (m_Source.clip != null && !m_Yielding) m_Source.UnPause();
            Changed?.Invoke();
        }

        void SkipTo(int index)
        {
            m_SkipTo = index;
            m_Skipping = true;
            if (!m_Source.isPlaying)
            {
                m_Fade = 0f;
            }
        }

        bool[] Included() => m_Tracks.Select(IsIncluded).ToArray();

        void Update()
        {
            if (m_Source == null)
            {
                return; // being torn down (quitting)
            }

            SystemMedia.Update();
            float dt = Time.unscaledDeltaTime;
            bool wanted = Enabled && !Paused && !m_Yielding && m_Tracks.Count > 0 && !AudioListener.pause;
            if (!Enabled && m_Source.isPlaying)
            {
                m_Source.Stop();
            }

            if (m_Skipping)
            {
                // Fade out what is playing, then start the chosen track at once.
                m_Fade = Mathf.MoveTowards(m_Fade, 0f, dt / FadeOut);
                ApplyVolume();
                if (m_Fade > 0f && m_Source.isPlaying)
                {
                    return;
                }

                m_Skipping = false;
                StopClip();
                if (Enabled && m_Tracks.Count > 0)
                {
                    Begin(m_SkipTo >= 0 ? m_SkipTo : m_Queue.Next(Included(), Shuffle, m_Random));
                }

                m_SkipTo = -1;
                return;
            }

            if (!wanted || m_Loading)
            {
                return;
            }

            if (m_Source.isPlaying)
            {
                AudioClip clip = m_Source.clip;
                if (clip == null)
                {
                    // The clip went away under the source (unloaded while quitting or changing scene).
                    m_Source.Stop();
                    return;
                }

                // A streamed clip may not know its length yet (0): then just fade in.
                float remaining = clip.length > 0f ? clip.length - m_Source.time : float.MaxValue;
                m_Fade = remaining < FadeOut ? Mathf.Clamp01(Mathf.Min(m_Fade, remaining / FadeOut)) : Mathf.MoveTowards(m_Fade, 1f, dt / FadeIn);
                ApplyVolume();
                return;
            }

            if (m_Source.clip != null && m_NextTrackAt <= 0f)
            {
                // A track just ended: wait a little before the next.
                m_NextTrackAt = Time.unscaledTime + PauseBetweenTracks;
                StopClip();
                return;
            }

            if (Time.unscaledTime < m_NextTrackAt)
            {
                return;
            }

            Begin(m_Queue.Next(Included(), Shuffle, m_Random));
        }

        void Begin(int index)
        {
            if (index < 0 || index >= m_Tracks.Count)
            {
                return;
            }

            m_Queue.Played(index);
            m_Current = m_Tracks[index];
            m_NextTrackAt = 0f;
            StopAllCoroutines();
            StartCoroutine(Load(m_Current));
        }

        void StopClip()
        {
            m_Source.Stop();
            if (m_Source.clip != null)
            {
                Destroy(m_Source.clip);
                m_Source.clip = null;
            }
        }

        IEnumerator Load(MusicTrack track)
        {
            m_Loading = true;
            string path = null;
            try
            {
                path = track.LoosePath ?? AudioSystem.LocalPath(track.File);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is OpenSkylines.Core.Modding.ModException)
            {
                Debug.LogWarning($"OpenSkylines: cannot read the track {track.Key} ({e.Message})");
            }

            if (path == null)
            {
                m_Loading = false;
                yield break;
            }

            using UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioSystem.TypeOf(path));
            ((DownloadHandlerAudioClip)request.downloadHandler).streamAudio = true;
            yield return request.SendWebRequest();
            m_Loading = false;
            m_NextTrackAt = 0f;
            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogWarning($"OpenSkylines: could not play {path} ({request.error})");
                m_Tracks.Remove(track);
                m_Queue.Reset(m_Tracks.Count, -1);
                Changed?.Invoke();
                yield break;
            }

            StopClip();
            if (m_Current != track || !Enabled)
            {
                yield break;
            }

            m_Source.clip = DownloadHandlerAudioClip.GetContent(request);
            m_Fade = 0f;
            ApplyVolume();
            m_Source.Play();
            if (Paused || m_Yielding) m_Source.Pause();
            Changed?.Invoke();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Instance = null;
            Changed = null;
        }
    }

    /// <summary>
    /// The order of the playlist: in order, or shuffled like a deck of cards
    /// (every included track once, in random order, then a new deck that does
    /// not start with the track just played), with a history for going back.
    /// </summary>
    public sealed class MusicQueue
    {
        readonly List<int> m_Deck = new List<int>();
        readonly List<int> m_History = new List<int>();
        int m_Count;
        int m_Last = -1;

        public IReadOnlyList<int> History => m_History;

        /// <summary>Starts over for a list of <paramref name="count"/> tracks; <paramref name="current"/> stays the last played.</summary>
        public void Reset(int count, int current)
        {
            m_Count = count;
            m_Deck.Clear();
            m_History.Clear();
            m_Last = current >= 0 && current < count ? current : -1;
            if (m_Last >= 0) m_History.Add(m_Last);
        }

        /// <summary>The track to play next, or -1 if none is included.</summary>
        public int Next(bool[] included, bool shuffle, System.Random random)
        {
            if (m_Count == 0 || !included.Take(m_Count).Any(i => i))
            {
                return -1;
            }

            if (!shuffle)
            {
                for (int step = 1; step <= m_Count; step++)
                {
                    int i = ((m_Last + step) % m_Count + m_Count) % m_Count;
                    if (included[i]) return i;
                }

                return -1;
            }

            m_Deck.RemoveAll(i => i >= m_Count || !included[i]);
            if (m_Deck.Count == 0)
            {
                for (int i = 0; i < m_Count; i++)
                {
                    if (included[i]) m_Deck.Add(i);
                }

                for (int i = m_Deck.Count - 1; i > 0; i--)
                {
                    int j = random.Next(i + 1);
                    (m_Deck[i], m_Deck[j]) = (m_Deck[j], m_Deck[i]);
                }

                if (m_Deck.Count > 1 && m_Deck[0] == m_Last)
                {
                    (m_Deck[0], m_Deck[m_Deck.Count - 1]) = (m_Deck[m_Deck.Count - 1], m_Deck[0]);
                }
            }

            return m_Deck[0];
        }

        /// <summary>Records that a track started.</summary>
        public void Played(int index)
        {
            m_Deck.Remove(index);
            m_Last = index;
            if (m_History.Count == 0 || m_History[m_History.Count - 1] != index)
            {
                m_History.Add(index);
            }

            if (m_History.Count > 200) m_History.RemoveAt(0);
        }

        /// <summary>The track before the current one in the history, or -1.</summary>
        public int Previous(bool[] included)
        {
            for (int h = m_History.Count - 2; h >= 0; h--)
            {
                int i = m_History[h];
                if (i < m_Count && included[i]) return i;
            }

            return -1;
        }

        /// <summary>
        /// Going back: forgets the current track and the one before it, which is
        /// about to play again and be recorded anew, so going back again goes further.
        /// </summary>
        public void StepBack()
        {
            if (m_History.Count > 0) m_History.RemoveAt(m_History.Count - 1);
            if (m_History.Count > 0) m_History.RemoveAt(m_History.Count - 1);
        }
    }
}
