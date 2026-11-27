using System;
using System.Globalization;
using System.IO;
using System.Text;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Tools;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>
    /// Nine saved camera views per map. Ctrl+1..9 saves the current view, Alt+1..9
    /// flies back to it. A saved game carries its own
    /// (<see cref="CameraBookmarksSaveSection"/>). Each map also keeps the last
    /// ones used on it, on this computer, in
    /// <c>&lt;persistent data&gt;/Bookmarks/&lt;map&gt;.json</c>: a new game starts
    /// with those, and so does a save made before saves carried bookmarks.
    /// </summary>
    public sealed class CameraBookmarks : MonoBehaviour
    {
        public const int Count = 9;

        [Serializable]
        sealed class Slot
        {
            public bool Set;
            public string Name;
            public float X, Y, Z, Yaw, Distance, Tilt;
        }

        [Serializable]
        sealed class File
        {
            public Slot[] Slots;
        }

        static Slot[] s_Slots = NewSlots();
        static string s_MapKey;

        // The map a saved game's bookmarks were loaded for, until the city
        // opens: it keeps them instead of reading the map's file.
        static string s_SavedForMap;

        /// <summary>Raised when a bookmark is saved, cleared or loaded.</summary>
        public static event Action Changed;

        /// <summary>Raised with the slot number (1..9) and whether it was saved (true) or recalled (false).</summary>
        public static event Action<int, bool> Used;

        public static bool Has(int slot) => Valid(slot) && s_Slots[slot - 1].Set;

        public static string NameOf(int slot) => Has(slot) ? s_Slots[slot - 1].Name : null;

        public static bool TryGet(int slot, out CameraView view)
        {
            view = default;
            if (!Has(slot))
            {
                return false;
            }

            Slot s = s_Slots[slot - 1];
            view = new CameraView { Focus = new float3(s.X, s.Y, s.Z), Yaw = s.Yaw, Distance = s.Distance, Tilt = s.Tilt };
            return true;
        }

        public static void Save(int slot, CameraView view, string name = null)
        {
            if (!Valid(slot))
            {
                throw new ArgumentOutOfRangeException(nameof(slot), "Bookmarks are numbered 1 to 9.");
            }

            s_Slots[slot - 1] = new Slot
            {
                Set = true, Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim(),
                X = view.Focus.x, Y = view.Focus.y, Z = view.Focus.z, Yaw = view.Yaw, Distance = view.Distance, Tilt = view.Tilt,
            };
            Store();
            Changed?.Invoke();
        }

        public static void Clear(int slot)
        {
            if (Has(slot))
            {
                s_Slots[slot - 1] = new Slot();
                Store();
                Changed?.Invoke();
            }
        }

        /// <summary>All bookmarks as JSON, as the map's file keeps them.</summary>
        public static string ToJson() => JsonUtility.ToJson(new File { Slots = s_Slots });

        /// <summary>Replaces the bookmarks with ones from <see cref="ToJson"/>; an empty or broken text clears them.</summary>
        public static void LoadJson(string json)
        {
            s_Slots = NewSlots();
            try
            {
                File file = string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<File>(json);
                if (file?.Slots != null)
                {
                    for (int i = 0; i < Count && i < file.Slots.Length; i++)
                    {
                        s_Slots[i] = file.Slots[i] ?? new Slot();
                    }
                }
            }
            catch (ArgumentException)
            {
                // A damaged file loses its bookmarks, not the game.
            }

            Changed?.Invoke();
        }

        /// <summary>
        /// Replaces the bookmarks with a saved game's: <paramref name="views"/>
        /// and <paramref name="names"/> by slot (index 0 is slot 1), null for an
        /// empty slot. The city that opens next keeps them instead of reading
        /// the map's file. Null arrays (a save without bookmarks) clear them and
        /// let the city read the map's file as before.
        /// </summary>
        public static void LoadSaved(CameraView?[] views, string[] names)
        {
            s_Slots = NewSlots();
            s_SavedForMap = views == null ? null : MapKey() ?? string.Empty;
            for (int i = 0; views != null && i < Count && i < views.Length; i++)
            {
                if (views[i] is CameraView view)
                {
                    s_Slots[i] = new Slot
                    {
                        Set = true, Name = names != null && i < names.Length ? names[i] : null,
                        X = view.Focus.x, Y = view.Focus.y, Z = view.Focus.z, Yaw = view.Yaw, Distance = view.Distance, Tilt = view.Tilt,
                    };
                }
            }

            Changed?.Invoke();
        }

        static bool Valid(int slot) => slot >= 1 && slot <= Count;

        static Slot[] NewSlots()
        {
            var slots = new Slot[Count];
            for (int i = 0; i < Count; i++) slots[i] = new Slot();
            return slots;
        }

        /// <summary>A file name that tells maps apart: the map's name, size and place.</summary>
        static string MapKey()
        {
            if (!MapSession.HasMap)
            {
                return null;
            }

            MapDefinition d = MapSession.Current.Definition;
            string raw = string.Format(CultureInfo.InvariantCulture, "{0}_{1:0}x{2:0}", MapSession.Name ?? "map", d.Width, d.Length);
            if (d.IsGeographic)
            {
                raw += string.Format(CultureInfo.InvariantCulture, "_{0:0.0000}_{1:0.0000}", d.CentreLatitude, d.CentreLongitude);
            }

            var safe = new StringBuilder(raw.Length);
            foreach (char c in raw)
            {
                safe.Append(char.IsLetterOrDigit(c) || c == '-' || c == '.' || c == '_' ? c : '_');
            }

            return safe.ToString();
        }

        static string PathFor(string key) => Path.Combine(Application.persistentDataPath, "Bookmarks", key + ".json");

        static void Store()
        {
            if (s_MapKey == null)
            {
                return;
            }

            try
            {
                string path = PathFor(s_MapKey);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                System.IO.File.WriteAllText(path, ToJson());
            }
            catch (IOException e)
            {
                Debug.LogWarning($"OpenSkylines: could not save the camera bookmarks: {e.Message}");
            }
            catch (UnauthorizedAccessException e)
            {
                Debug.LogWarning($"OpenSkylines: could not save the camera bookmarks: {e.Message}");
            }
        }

        static void LoadForMap()
        {
            s_MapKey = MapKey();
            string path = s_MapKey == null ? null : PathFor(s_MapKey);
            string json = null;
            try
            {
                if (path != null && System.IO.File.Exists(path))
                {
                    json = System.IO.File.ReadAllText(path);
                }
            }
            catch (IOException)
            {
            }

            LoadJson(json);
        }

        RtsCameraController m_Camera;

        void Start()
        {
            m_Camera = FindAnyObjectByType<RtsCameraController>();
            if (s_SavedForMap != null && s_SavedForMap == (MapKey() ?? string.Empty))
            {
                // A saved game was just loaded: keep its bookmarks, and write
                // them to the map's file when they change.
                s_MapKey = MapKey();
            }
            else
            {
                LoadForMap();
            }

            s_SavedForMap = null;
            MapSession.Opened += OnMapOpened;
        }

        void OnDestroy() => MapSession.Opened -= OnMapOpened;

        void OnMapOpened(TerrainMap map) => LoadForMap();

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard == null || m_Camera == null)
            {
                return;
            }

            bool save = keyboard.ctrlKey.isPressed && !keyboard.shiftKey.isPressed;
            bool recall = keyboard.altKey.isPressed && !keyboard.ctrlKey.isPressed;
            if (!save && !recall)
            {
                return;
            }

            for (int slot = 1; slot <= Count; slot++)
            {
                if (!DigitPressed(keyboard, slot))
                {
                    continue;
                }

                if (save)
                {
                    Save(slot, m_Camera.CurrentView);
                    Used?.Invoke(slot, true);
                }
                else if (TryGet(slot, out CameraView view))
                {
                    m_Camera.GoTo(view);
                    Used?.Invoke(slot, false);
                }
            }
        }

        static bool DigitPressed(Keyboard keyboard, int digit)
        {
            Key key = Key.Digit1 + (digit - 1);
            Key pad = Key.Numpad1 + (digit - 1);
            return keyboard[key].wasPressedThisFrame || keyboard[pad].wasPressedThisFrame;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Slots = NewSlots();
            s_MapKey = null;
            s_SavedForMap = null;
            Changed = null;
            Used = null;
        }
    }
}
