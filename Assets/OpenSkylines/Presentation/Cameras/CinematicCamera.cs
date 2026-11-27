using System;
using OpenSkylines.Core.Cameras;
using OpenSkylines.Presentation.Tools;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>
    /// The cinematic camera: a path of keyframes recorded from the city camera
    /// and played back as one smooth move (<see cref="CinematicPath"/> does the
    /// maths). Photo mode's panel and the <c>cinematic</c> console command drive
    /// it. While a path plays the camera ignores the mouse and keys
    /// (<see cref="RtsCameraController.Scripted"/>); Esc stops it. A saved game
    /// carries its path (<see cref="CinematicSaveSection"/>); a new game starts
    /// with none.
    /// </summary>
    [DefaultExecutionOrder(-40)] // before the camera, so a played frame is posed before it draws
    public sealed class CinematicCamera : MonoBehaviour
    {
        static CinematicPath s_Path = new CinematicPath();
        static float s_Gap = CinematicPath.DefaultGap;
        static bool s_LoadedFromSave;

        RtsCameraController m_Camera;
        float m_Time;
        bool m_Started;

        /// <summary>The path being recorded and played.</summary>
        public static CinematicPath Path => s_Path;

        public static CinematicCamera Instance { get; private set; }

        /// <summary>Raised when a keyframe is added or removed, a setting changes, or playback starts or stops.</summary>
        public static event Action Changed;

        public static bool IsPlaying { get; private set; }

        /// <summary>Seconds into the shot being played.</summary>
        public static float PlayTime => Instance != null ? Instance.m_Time : 0f;

        /// <summary>Seconds between keyframes: new ones are added this far apart, and changing it spaces all of them evenly.</summary>
        public static float Gap
        {
            get => s_Gap;
            set
            {
                s_Gap = CinematicPath.ClampGap(value);
                s_Path.Retime(s_Gap);
                Changed?.Invoke();
            }
        }

        public static bool Loop
        {
            get => s_Path.Loop;
            set
            {
                s_Path.Loop = value;
                Changed?.Invoke();
            }
        }

        static bool s_CityRuns;

        /// <summary>
        /// Whether photo mode lets the city run while the path plays (traffic and
        /// people moving through the shot); it pauses again when playback stops.
        /// A setting of this computer, not saved with the game.
        /// </summary>
        public static bool CityRuns
        {
            get => s_CityRuns;
            set
            {
                s_CityRuns = value;
                Changed?.Invoke();
            }
        }

        public static CinematicKey ToKey(CameraView view) => new CinematicKey
        {
            X = view.Focus.x, Y = view.Focus.y, Z = view.Focus.z, Yaw = view.Yaw, Distance = view.Distance, Tilt = view.Tilt,
        };

        public static CameraView ToView(CinematicKey key) => new CameraView
        {
            Focus = new float3(key.X, key.Y, key.Z), Yaw = key.Yaw, Distance = key.Distance, Tilt = key.Tilt,
        };

        /// <summary>Adds the camera's current view as the next keyframe. False with no camera, or when the path is full.</summary>
        public static bool AddKeyframe()
        {
            RtsCameraController camera = Instance != null ? Instance.m_Camera : null;
            if (camera == null || IsPlaying || !s_Path.Add(ToKey(camera.CurrentView), s_Gap))
            {
                return false;
            }

            Changed?.Invoke();
            return true;
        }

        public static bool RemoveLastKeyframe()
        {
            if (IsPlaying || !s_Path.RemoveLast())
            {
                return false;
            }

            Changed?.Invoke();
            return true;
        }

        public static void ClearKeyframes()
        {
            Stop();
            s_Path.Clear();
            Changed?.Invoke();
        }

        /// <summary>Flies the camera to keyframe <paramref name="index"/> (from 0), to check or redo it.</summary>
        public static bool GoToKeyframe(int index)
        {
            RtsCameraController camera = Instance != null ? Instance.m_Camera : null;
            if (camera == null || index < 0 || index >= s_Path.Count)
            {
                return false;
            }

            Stop();
            camera.GoTo(ToView(s_Path.Keys[index]));
            return true;
        }

        /// <summary>Plays the path from the start. Needs at least two keyframes.</summary>
        public static bool Play()
        {
            CinematicCamera self = Instance;
            if (self == null || self.m_Camera == null || s_Path.Count < 2)
            {
                return false;
            }

            self.m_Time = 0f;
            IsPlaying = true;
            self.m_Camera.Scripted = true;
            self.m_Camera.Pose(ToView(s_Path.Evaluate(0f)));
            Changed?.Invoke();
            return true;
        }

        /// <summary>Stops playback where it is; the camera is the player's again.</summary>
        public static void Stop()
        {
            if (!IsPlaying)
            {
                return;
            }

            IsPlaying = false;
            if (Instance != null && Instance.m_Camera != null)
            {
                Instance.m_Camera.Scripted = false;
            }

            Changed?.Invoke();
        }

        /// <summary>Called by the save section: a loaded game's path (or none) replaces the current one.</summary>
        public static void LoadedFromSave()
        {
            Stop();
            // Read before the city's camera starts: Start keeps it instead of starting empty.
            s_LoadedFromSave = Instance == null || !Instance.m_Started;
            s_Gap = s_Path.Count >= 2 ? CinematicPath.ClampGap(s_Path.Keys[1].Time - s_Path.Keys[0].Time) : CinematicPath.DefaultGap;
            Changed?.Invoke();
        }

        void Awake() => Instance = this;

        void Start()
        {
            m_Camera = FindAnyObjectByType<RtsCameraController>();
            if (!s_LoadedFromSave)
            {
                // A new city starts with no path.
                s_Path = new CinematicPath();
                s_Gap = CinematicPath.DefaultGap;
            }

            s_LoadedFromSave = false;
            m_Started = true;
            Changed?.Invoke();
        }

        void OnDestroy()
        {
            Stop();
            if (Instance == this)
            {
                Instance = null;
            }
        }

        void Update()
        {
            if (!IsPlaying)
            {
                return;
            }

            if (m_Camera == null)
            {
                Stop();
                return;
            }

            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
            {
                Stop();
                return;
            }

            m_Time += Time.unscaledDeltaTime;
            float duration = s_Path.Duration;
            bool done = !s_Path.Loop && m_Time >= duration;
            m_Camera.Pose(ToView(s_Path.Evaluate(done ? duration : m_Time)));
            if (done)
            {
                Stop();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Path = new CinematicPath();
            s_Gap = CinematicPath.DefaultGap;
            s_LoadedFromSave = false;
            s_CityRuns = false;
            IsPlaying = false;
            Instance = null;
            Changed = null;
        }
    }
}
