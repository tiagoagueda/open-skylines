using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core.Modding;
using OpenSkylines.Simulation;
using UnityEngine;
using UnityEngine.Networking;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// Plays the game's sounds. Lives for the whole session on the "Audio"
    /// object, across the menu and the city. It reads the sounds of the loaded
    /// packages (<see cref="AudioCatalog"/>), loads their files on demand,
    /// plays one-shot sounds (<see cref="Play"/>) on a small pool of sources per
    /// channel, plays a sound for player commands listed in <c>[commands]</c>,
    /// muffles the city while the game is paused or under a menu, and silences
    /// everything while the window is in the background (if the player wants).
    ///
    /// Use <see cref="GameSounds.Play"/> from game code; it does nothing in
    /// tests or before the system exists.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public sealed class AudioSystem : MonoBehaviour
    {
        const int VoicesPerChannel = 10;

        /// <summary>A sound that took longer than this to load is not played: it would come too late.</summary>
        const float MaxLateness = 0.35f;

        /// <summary>The same sound is not started twice within this time.</summary>
        const float RepeatGap = 0.045f;

        /// <summary>The same command sound is not started twice within this time.</summary>
        const float CommandGap = 0.35f;

        static AudioSystem s_Instance;

        readonly Dictionary<string, AudioClip> m_Clips = new Dictionary<string, AudioClip>(StringComparer.Ordinal);
        readonly Dictionary<string, List<Action<AudioClip>>> m_Loading = new Dictionary<string, List<Action<AudioClip>>>(StringComparer.Ordinal);
        readonly HashSet<string> m_Failed = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string, float> m_LastPlayed = new Dictionary<string, float>(StringComparer.Ordinal);
        readonly List<AudioSource>[] m_Voices = { new List<AudioSource>(), new List<AudioSource>(), new List<AudioSource>(), new List<AudioSource>() };
        readonly System.Random m_Random = new System.Random();
        int m_CommandsSeen;

        public static AudioSystem Instance => s_Instance;

        /// <summary>The sounds and music of the loaded packages.</summary>
        public static AudioCatalog Catalog { get; private set; } = AudioCatalog.Empty;

        /// <summary>Problems found reading the packages' audio.</summary>
        public static readonly List<string> Errors = new List<string>();

        /// <summary>Raised after the catalog is (re)loaded.</summary>
        public static event Action CatalogChanged;

        /// <summary>Set by the UI while a full-screen menu covers the city: the city is muffled more.</summary>
        public static bool CoveredByMenu { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Create()
        {
            if (s_Instance != null || !Application.isPlaying)
            {
                return;
            }

            var go = new GameObject("Audio");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<AudioSystem>();
        }

        void Awake()
        {
            s_Instance = this;
            _ = GameAudio.Mixer;
            if (Catalog == AudioCatalog.Empty)
            {
                LoadInstalled();
            }

            gameObject.AddComponent<AmbiencePlayer>();
            gameObject.AddComponent<VehicleSoundPlayer>();
            gameObject.AddComponent<AlertSoundPlayer>();
            m_CommandsSeen = CommandQueue.History.Count;
        }

        // ------------------------------------------------------------------ catalog

        /// <summary>
        /// Reads the audio of every installed package (base game and mods), the
        /// newest compatible versions, the same set a new game uses. If the mods
        /// conflict, only the game's own packages are used.
        /// </summary>
        public static void LoadInstalled()
        {
            var errors = new List<string>();
            List<ModPackage> installed = ModPackage.OpenFolder(ModPaths.BasePackagesFolder, errors);
            installed.AddRange(ModPackage.OpenFolder(ModPaths.UserModsFolder, errors));
            ModResolution resolution = ModResolver.Resolve(installed, installed.Select(p => p.Id).Distinct().Select(id => new ModRequest(id)));
            if (!resolution.Success)
            {
                errors.AddRange(resolution.Errors);
                resolution = ModResolver.Resolve(installed, installed.Where(p => p.Manifest.IsCore).Select(p => p.Id).Distinct().Select(id => new ModRequest(id)));
            }

            Load(resolution.LoadOrder, errors);
        }

        /// <summary>Uses the audio of these packages (in load order), for example the packages of a loaded game.</summary>
        public static void Load(IEnumerable<ModPackage> loadOrder, List<string> earlierErrors = null)
        {
            Errors.Clear();
            if (earlierErrors != null) Errors.AddRange(earlierErrors);
            Catalog = AudioCatalog.Build(loadOrder, Errors);
            foreach (string e in Errors)
            {
                Debug.LogWarning("OpenSkylines audio: " + e);
            }

            if (s_Instance != null)
            {
                s_Instance.ForgetClips();
                s_Instance.Preload("ui.");
                s_Instance.Preload("city."); // build actions: the first one is heard too
            }

            CatalogChanged?.Invoke();
        }

        void ForgetClips()
        {
            StopAllCoroutines();
            foreach (List<AudioSource> voices in m_Voices)
            {
                voices.ForEach(v => { v.Stop(); v.clip = null; });
            }

            foreach (AudioClip clip in m_Clips.Values)
            {
                if (clip != null) Destroy(clip);
            }

            m_Clips.Clear();
            m_Loading.Clear();
            m_Failed.Clear();
        }

        /// <summary>Loads every sound whose id starts with <paramref name="prefix"/>, so the first use is instant.</summary>
        public void Preload(string prefix)
        {
            foreach (SoundDefinition sound in Catalog.Sounds.Values.Where(s => s.Id.StartsWith(prefix, StringComparison.Ordinal)))
            {
                foreach (SoundFile file in sound.Variants)
                {
                    GetClip(file, false, null);
                }
            }
        }

        // ------------------------------------------------------------------ clips

        /// <summary>
        /// Gets the clip of a file, loading it if needed; <paramref name="done"/>
        /// runs with the clip (null if it cannot be read), at once when it is
        /// already loaded. Long sounds (music, ambience loops) should keep
        /// <paramref name="compressed"/> to save memory.
        /// </summary>
        public void GetClip(SoundFile file, bool compressed, Action<AudioClip> done)
        {
            string key = file.Key;
            if (m_Clips.TryGetValue(key, out AudioClip clip))
            {
                done?.Invoke(clip);
                return;
            }

            if (m_Failed.Contains(key))
            {
                done?.Invoke(null);
                return;
            }

            if (m_Loading.TryGetValue(key, out List<Action<AudioClip>> waiting))
            {
                if (done != null) waiting.Add(done);
                return;
            }

            m_Loading[key] = done != null ? new List<Action<AudioClip>> { done } : new List<Action<AudioClip>>();
            StartCoroutine(LoadClip(file, compressed));
        }

        IEnumerator LoadClip(SoundFile file, bool compressed)
        {
            string key = file.Key;
            AudioClip clip = null;
            string path = null;
            try
            {
                path = LocalPath(file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ModException)
            {
                Debug.LogWarning($"OpenSkylines audio: cannot read {file}: {e.Message}");
            }

            if (path != null)
            {
                using UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, TypeOf(path));
                var handler = (DownloadHandlerAudioClip)request.downloadHandler;
                handler.compressed = compressed;
                handler.streamAudio = false;
                yield return request.SendWebRequest();
                if (request.result == UnityWebRequest.Result.Success)
                {
                    clip = DownloadHandlerAudioClip.GetContent(request);
                    if (clip != null) clip.name = file.ToString();
                }
                else
                {
                    Debug.LogWarning($"OpenSkylines audio: cannot play {file} ({request.error})");
                }
            }

            if (clip != null) m_Clips[key] = clip;
            else m_Failed.Add(key);

            if (m_Loading.Remove(key, out List<Action<AudioClip>> waiting))
            {
                foreach (Action<AudioClip> callback in waiting)
                {
                    callback(clip);
                }
            }
        }

        /// <summary>
        /// A file the audio loader can open: the file itself for a package
        /// folder, otherwise a copy in the cache folder (packed .osmod files are
        /// read into memory, and Unity decodes audio only from files).
        /// </summary>
        public static string LocalPath(SoundFile file)
        {
            string location = file.Package.Location;
            if (Directory.Exists(location))
            {
                return Path.Combine(location, file.Path.Replace('/', Path.DirectorySeparatorChar));
            }

            string cached = Path.Combine(Application.temporaryCachePath, "Audio", $"{file.Package.Id}-{file.Package.Version}",
                file.Path.Replace('/', Path.DirectorySeparatorChar));
            byte[] bytes = file.Package.ReadBytes(file.Path);
            var info = new FileInfo(cached);
            if (!info.Exists || info.Length != bytes.Length)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cached));
                File.WriteAllBytes(cached, bytes);
            }

            return cached;
        }

        public static AudioType TypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".ogg" => AudioType.OGGVORBIS,
            ".mp3" => AudioType.MPEG,
            _ => AudioType.WAV,
        };

        // ------------------------------------------------------------------ one-shots

        /// <summary>
        /// Plays a sound of the catalog once: a random variant, at its gain times
        /// <paramref name="volume"/>, panned left (-1) to right (1). Unknown ids
        /// play nothing. Returns whether the sound exists.
        /// </summary>
        public bool Play(string id, float volume = 1f, float pan = 0f, float pitch = 1f, float minGap = RepeatGap)
        {
            if (!Catalog.TryGet(id, out SoundDefinition sound))
            {
                return false;
            }

            float now = Time.unscaledTime;
            if (m_LastPlayed.TryGetValue(id, out float last) && now - last < minGap)
            {
                return true;
            }

            m_LastPlayed[id] = now;
            SoundFile file = sound.Variants[m_Random.Next(sound.Variants.Count)];
            AudioChannel channel = sound.Channel;
            float gain = sound.Gain * volume;
            GetClip(file, false, clip =>
            {
                if (clip != null && Time.unscaledTime - now <= MaxLateness)
                {
                    StartVoice(channel, clip, gain, pan, pitch);
                }
            });
            return true;
        }

        void StartVoice(AudioChannel channel, AudioClip clip, float gain, float pan, float pitch)
        {
            List<AudioSource> voices = m_Voices[(int)channel];
            AudioSource voice = voices.FirstOrDefault(v => !v.isPlaying);
            if (voice == null)
            {
                if (voices.Count < VoicesPerChannel)
                {
                    voice = gameObject.AddComponent<AudioSource>();
                    voice.playOnAwake = false;
                    voice.spatialBlend = 0f;
                    voice.ignoreListenerPause = false;
                    GameAudio.Route(voice, channel);
                    voices.Add(voice);
                }
                else
                {
                    // Steal the voice closest to its end.
                    voice = voices.OrderByDescending(v => v.clip == null ? 1f : v.time / Mathf.Max(0.01f, v.clip.length)).First();
                }
            }

            voice.Stop();
            voice.clip = clip;
            voice.volume = Mathf.Clamp01(gain * GameAudio.SourceGain(channel));
            voice.panStereo = Mathf.Clamp(pan, -1f, 1f);
            voice.pitch = pitch;
            voice.Play();
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            PlayCommandSounds();

            float muffle = CoveredByMenu ? 0.85f : GameSpeed.Paused ? 0.5f : 0f;
            GameAudio.Muffle = AudioMath.Approach(GameAudio.Muffle, muffle, 6f, Time.unscaledDeltaTime);
        }

        void PlayCommandSounds()
        {
            IReadOnlyList<CommandQueue.Entry> history = CommandQueue.History;
            if (history.Count < m_CommandsSeen)
            {
                m_CommandsSeen = 0; // cleared: a new game
            }

            for (int i = System.Math.Max(m_CommandsSeen, CommandQueue.HistoryStart); i < history.Count; i++)
            {
                if (Catalog.CommandSounds.TryGetValue(history[i].Command.GetType().Name, out string id))
                {
                    // Brushes send a command every few frames: one sound per stroke is enough.
                    Play(id, minGap: CommandGap);
                }
            }

            m_CommandsSeen = history.Count;
        }

        void OnApplicationFocus(bool focused)
        {
            AudioListener.pause = !focused && GameAudio.MuteInBackground;
        }

        void OnDestroy()
        {
            if (s_Instance == this)
            {
                s_Instance = null;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Instance = null;
            Catalog = AudioCatalog.Empty;
            CatalogChanged = null;
            CoveredByMenu = false;
            Errors.Clear();
        }
    }

    /// <summary>Plays sounds by name from anywhere; quiet when there is no audio system (tests, batch tools).</summary>
    public static class GameSounds
    {
        /// <summary>See <see cref="AudioSystem.Play"/>.</summary>
        public static bool Play(string id, float volume = 1f, float pan = 0f, float pitch = 1f) =>
            AudioSystem.Instance != null && AudioSystem.Instance.Play(id, volume, pan, pitch);

        /// <summary>Whether the loaded packages define a sound with this id.</summary>
        public static bool Exists(string id) => AudioSystem.Catalog.TryGet(id, out _);
    }
}
