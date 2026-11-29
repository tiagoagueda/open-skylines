using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Tools;
using OpenSkylines.Simulation;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Photo mode (F11): the game pauses, the interface goes away and a small
    /// panel poses the shot: field of view, depth of field (aperture and focus,
    /// automatic or by hand), exposure, the time of day and the weather, and the
    /// picture size. The camera keeps its usual mouse controls and may tilt up
    /// to the sky. F12 or the panel's button takes the picture without the panel.
    ///
    /// Time and weather come from <see cref="PhotoModeControls"/>: the sky and
    /// weather system registers "time" and "weather" there. Until it does, the
    /// time slider only turns the sun, and the weather row says it is coming.
    /// </summary>
    public sealed class PhotoMode : MonoBehaviour
    {
        // Full-frame sensor height in millimetres, to turn a field of view into a focal length for the bokeh.
        const float SensorHeightMm = 24f;

        RtsCameraController m_Camera;
        CameraHud m_Hud;
        VisualElement m_Root;
        VisualElement m_Panel;
        VisualElement m_Rows;
        Label m_FocusValue;
        Slider m_FocusSlider;
        bool m_PanelHidden;

        // Whether Esc belonged to the camera last frame (it stops following first).
        bool m_CameraBusy;

        // What photo mode changed, to put back.
        bool m_PausedBefore;
        float m_FovBefore;
        bool m_PostBefore;
        UniversalAdditionalCameraData m_CameraData;
        Volume m_Volume;
        VolumeProfile m_Profile;
        DepthOfField m_Dof;
        ColorAdjustments m_Colour;
        Light m_Sun;
        Quaternion m_SunRotationBefore;
        float m_SunIntensityBefore;

        // Settings, kept between openings.
        float m_Fov = 50f;
        bool m_DofOn;
        float m_Aperture = 2.8f;
        bool m_AutoFocus = true;
        float m_FocusDistance = 100f;
        float m_Exposure;
        float m_SunHour = -1f;
        bool m_SunMoved;

        public static PhotoMode Instance { get; private set; }

        public bool IsOpen => PhotoModeControls.IsOpen;

        void Awake() => Instance = this;

        void Start()
        {
            m_Camera = FindAnyObjectByType<RtsCameraController>();
            m_Hud = FindAnyObjectByType<CameraHud>();
            m_Root = Ui.CreateDocument(gameObject, sortingOrder: 20);
            PhotoModeControls.Changed += OnControlsChanged;
            Translations.Changed += OnControlsChanged;
            Screenshots.HideInterface += OnShooting;
            CinematicCamera.Changed += OnCinematicChanged;
        }

        void OnDestroy()
        {
            SetOpen(false);
            PhotoModeControls.Changed -= OnControlsChanged;
            Translations.Changed -= OnControlsChanged;
            Screenshots.HideInterface -= OnShooting;
            CinematicCamera.Changed -= OnCinematicChanged;
            if (Instance == this) Instance = null;
        }

        void OnControlsChanged()
        {
            if (IsOpen)
            {
                Build();
            }
        }

        void OnShooting(bool hide)
        {
            if (m_Panel != null)
            {
                m_Panel.style.display = hide || m_PanelHidden || CinematicCamera.IsPlaying ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        // A playing cinematic path hides the panel, so the whole screen is the shot.
        void OnCinematicChanged() => OnShooting(false);

        public void Toggle() => SetOpen(!IsOpen);

        public void SetOpen(bool open)
        {
            if (open == IsOpen || (open && m_Camera == null))
            {
                return;
            }

            if (open)
            {
                Enter();
            }
            else
            {
                Leave();
            }
        }

        void Enter()
        {
            ToolCoordinator.Activate(this);
            m_PausedBefore = GameSpeed.Paused;
            GameSpeed.Paused = true;
            m_Camera.PhotoMode = true;

            Camera camera = m_Camera.Camera;
            m_FovBefore = camera.fieldOfView;
            if (m_Fov <= 0f) m_Fov = m_FovBefore;
            camera.fieldOfView = m_Fov;

            // Depth of field and exposure are post effects: turn them on for this camera, on a volume of our own.
            m_CameraData = camera.GetUniversalAdditionalCameraData();
            m_PostBefore = m_CameraData.renderPostProcessing;
            m_CameraData.renderPostProcessing = true;
            m_Profile = ScriptableObject.CreateInstance<VolumeProfile>();
            m_Dof = m_Profile.Add<DepthOfField>(true);
            m_Dof.mode.Override(DepthOfFieldMode.Bokeh);
            m_Colour = m_Profile.Add<ColorAdjustments>(true);
            var host = new GameObject("Photo mode volume");
            host.transform.SetParent(transform, false);
            m_Volume = host.AddComponent<Volume>();
            m_Volume.isGlobal = true;
            m_Volume.priority = 100f;
            m_Volume.sharedProfile = m_Profile;

            m_Sun = RenderSettings.sun;
            if (m_Sun != null)
            {
                m_SunRotationBefore = m_Sun.transform.rotation;
                m_SunIntensityBefore = m_Sun.intensity;
            }

            m_SunMoved = false;
            if (TryGetHour(out float hour))
            {
                m_SunHour = hour;
            }
            else if (m_SunHour < 0f)
            {
                m_SunHour = 12f;
            }

            m_PanelHidden = false;
            PhotoModeControls.NotifyOpen(true);
            m_Hud?.SetInterfaceHidden(true);
            Build();
            ApplyEffects();
        }

        void Leave()
        {
            PhotoModeControls.NotifyOpen(false);
            if (m_Camera != null)
            {
                m_Camera.PhotoMode = false;
                if (m_Camera.Camera != null) m_Camera.Camera.fieldOfView = m_FovBefore;
            }

            if (m_CameraData != null) m_CameraData.renderPostProcessing = m_PostBefore;
            if (m_Volume != null) Destroy(m_Volume.gameObject);
            if (m_Profile != null) Destroy(m_Profile);
            m_Volume = null;
            m_Profile = null;

            if (m_Sun != null && m_SunMoved)
            {
                m_Sun.transform.rotation = m_SunRotationBefore;
                m_Sun.intensity = m_SunIntensityBefore;
            }

            CinematicCamera.Stop();
            GameSpeed.Paused = m_PausedBefore;
            m_Panel?.RemoveFromHierarchy();
            m_Panel = null;
            m_Hud?.SetInterfaceHidden(false);
        }

        // ---------- Panel ----------

        void Build()
        {
            m_Panel?.RemoveFromHierarchy();
            m_Panel = Ui.Box("os-panel", "os-photo");
            m_Panel.style.display = m_PanelHidden ? DisplayStyle.None : DisplayStyle.Flex;

            var header = Ui.Box("os-photo-header");
            header.Add(new Icon(IconKind.Camera).Classes("os-lead"));
            header.Add(Ui.Text("Photo mode", "os-grow"));
            header.Add(Ui.IconButton(IconKind.Screenshot, "Take the picture (F12)", () => Screenshots.Take()));
            header.Add(Ui.IconButton(IconKind.EyeOff, "Hide this panel (H)", () => SetPanelHidden(true)));
            header.Add(Ui.IconButton(IconKind.Close, "Leave photo mode (F11 or Esc)", () => SetOpen(false)));
            m_Panel.Add(header);

            m_Rows = Ui.Box("os-col");
            m_Panel.Add(m_Rows);

            SliderRow(IconKind.FieldOfView, "Field of view", 10f, 100f, () => m_Fov, v => { m_Fov = v; ApplyEffects(); }, v => $"{v:0}°");

            var dofRow = Ui.Box("os-photo-row");
            Button dofToggle = null;
            dofToggle = Ui.IconButton(IconKind.Aperture, "Depth of field", () =>
            {
                m_DofOn = !m_DofOn;
                dofToggle.EnableInClassList("os-on", m_DofOn);
                ApplyEffects();
            });
            dofToggle.EnableInClassList("os-on", m_DofOn);
            dofRow.Add(dofToggle);
            // Aperture on a log scale: f/1.4 to f/22, wide open on the left.
            var aperture = new Slider(math.log(1.4f), math.log(22f)) { value = math.log(m_Aperture) };
            var apertureValue = Ui.Raw($"f/{m_Aperture:0.0}", "os-photo-value");
            aperture.RegisterValueChangedCallback(e =>
            {
                m_Aperture = math.exp(e.newValue);
                apertureValue.text = $"f/{m_Aperture:0.0}";
                ApplyEffects();
            });
            Ui.LocaliseTooltip(aperture, "Aperture: wide open blurs more");
            dofRow.Add(aperture);
            dofRow.Add(apertureValue);
            m_Rows.Add(dofRow);

            var focusRow = Ui.Box("os-photo-row");
            Button autoFocus = null;
            autoFocus = Ui.IconButton(IconKind.Focus, "Focus on what the camera looks at (on) or by hand (off)", () =>
            {
                m_AutoFocus = !m_AutoFocus;
                autoFocus.EnableInClassList("os-on", m_AutoFocus);
                m_FocusSlider.SetEnabled(!m_AutoFocus);
                ApplyEffects();
            });
            autoFocus.EnableInClassList("os-on", m_AutoFocus);
            focusRow.Add(autoFocus);
            m_FocusSlider = new Slider(math.log(0.5f), math.log(5000f)) { value = math.log(m_FocusDistance) };
            m_FocusSlider.SetEnabled(!m_AutoFocus);
            m_FocusValue = Ui.Raw(string.Empty, "os-photo-value");
            m_FocusSlider.RegisterValueChangedCallback(e =>
            {
                if (!m_AutoFocus)
                {
                    m_FocusDistance = math.exp(e.newValue);
                    ApplyEffects();
                }
            });
            Ui.LocaliseTooltip(m_FocusSlider, "Focus distance");
            focusRow.Add(m_FocusSlider);
            focusRow.Add(m_FocusValue);
            m_Rows.Add(focusRow);

            SliderRow(IconKind.Exposure, "Exposure", -3f, 3f, () => m_Exposure, v => { m_Exposure = v; ApplyEffects(); }, v => $"{v:+0.0;-0.0;0} EV");

            PresetRow();

            // Time of day: the sky's own control when it has one, else just the sun.
            PhotoSlider time = PhotoModeControls.Sliders.FirstOrDefault(s => s.Id == "time");
            if (time == null)
            {
                SliderRow(IconKind.Clock, "Time of day (turns the sun; the full sky arrives with the weather system)", 0f, 24f,
                    () => m_SunHour, v => { m_SunHour = v; MoveSun(); }, Hour);
            }

            foreach (PhotoSlider s in PhotoModeControls.Sliders)
            {
                PhotoSlider slider = s;
                SliderRow(IconFor(slider.Icon, IconKind.Clock), slider.Name, slider.Min, slider.Max, slider.Get, slider.Set,
                    slider.Format ?? (v => v.ToString("0.0")));
            }

            if (!PhotoModeControls.Choices.Any(c => c.Id == "weather"))
            {
                var weather = Ui.Box("os-photo-row");
                var icon = new Icon(IconKind.Weather).Classes("os-icon-spaced");
                weather.Add(icon);
                Label coming = Ui.Text("Weather arrives with the sky and weather system.", "os-dim", "os-small", "os-wrap");
                coming.AddToClassList("os-shrink");
                weather.Add(coming);
                m_Rows.Add(weather);
            }

            foreach (PhotoChoice c in PhotoModeControls.Choices)
            {
                PhotoChoice choice = c;
                var row = Ui.Box("os-photo-row");
                var icon = new Icon(IconFor(choice.Icon, IconKind.Weather)).Classes("os-icon-spaced");
                Ui.LocaliseTooltip(row, choice.Name);
                row.Add(icon);
                VisualElement options = Ui.Segmented(choice.Options.Select((english, i) => (i, english)).ToList(), choice.Get, choice.Set);
                options.AddToClassList("os-shrink");
                row.Add(options);
                m_Rows.Add(row);
            }

            var size = Ui.Box("os-photo-row");
            size.Add(new Icon(IconKind.Screenshot).Classes("os-icon-spaced"));
            Ui.LocaliseTooltip(size, "Picture size, in multiples of the screen");
            size.Add(Ui.Segmented(new List<(int, string)> { (1, "×1"), (2, "×2"), (4, "×4") },
                () => Screenshots.SuperSize, v => Screenshots.SuperSize = v));
            m_Rows.Add(size);

            m_Rows.Add(CinematicPanel.Rows());

            m_Root.Add(m_Panel);
            Tooltips.Enable(m_Root);
        }

        // The one-click light presets (golden hour, blue hour...); the sliders below then show what was set.
        void PresetRow()
        {
            if (PhotoModeControls.Presets.Count == 0)
            {
                return;
            }

            var row = Ui.Box("os-photo-row", "os-wrap-items");
            foreach (PhotoPreset p in PhotoModeControls.Presets)
            {
                PhotoPreset preset = p;
                row.Add(Ui.Button(preset.Name, () =>
                {
                    preset.Apply();
                    Build();
                }, "os-quiet", "os-small"));
            }

            m_Rows.Add(row);
        }

        void SliderRow(IconKind icon, [Localised] string english, float min, float max, Func<float> get, Action<float> set, Func<float, string> format)
        {
            var row = Ui.Box("os-photo-row");
            var i = new Icon(icon).Classes("os-icon-spaced");
            row.Add(i);
            var slider = new Slider(min, max) { value = get() };
            var value = Ui.Raw(format(get()), "os-photo-value");
            slider.RegisterValueChangedCallback(e =>
            {
                set(e.newValue);
                value.text = format(e.newValue);
            });
            Ui.LocaliseTooltip(row, english);
            row.Add(slider);
            row.Add(value);
            m_Rows.Add(row);
        }

        static IconKind IconFor(string lucide, IconKind fallback)
        {
            foreach (KeyValuePair<IconKind, string> pair in Icon.Lucide)
            {
                if (pair.Value == lucide)
                {
                    return pair.Key;
                }
            }

            return fallback;
        }

        static string Hour(float hours)
        {
            int minutes = (int)math.round(hours * 60f) % (24 * 60);
            return $"{minutes / 60:00}:{minutes % 60:00}";
        }

        void SetPanelHidden(bool hidden)
        {
            m_PanelHidden = hidden;
            if (m_Panel != null)
            {
                m_Panel.style.display = hidden ? DisplayStyle.None : DisplayStyle.Flex;
            }

            m_Hud?.Toast(hidden ? Translations.T("H shows the panel again.") : null);
        }

        // ---------- Effects ----------

        void ApplyEffects()
        {
            if (!IsOpen || m_Dof == null)
            {
                return;
            }

            m_Camera.Camera.fieldOfView = m_Fov;
            m_Dof.active = m_DofOn;
            m_Dof.aperture.Override(m_Aperture);
            float fovRadians = math.radians(m_Fov);
            m_Dof.focalLength.Override(math.clamp(SensorHeightMm * 0.5f / math.tan(fovRadians * 0.5f), 1f, 300f));
            UpdateFocus();
            m_Colour.postExposure.Override(m_Exposure);
        }

        void UpdateFocus()
        {
            if (m_AutoFocus && m_Camera != null)
            {
                // What the camera looks at: the followed target, else the focus point on the ground.
                float3 at = m_Camera.Target != null && m_Camera.Target.IsValid
                    ? m_Camera.Target.Position + new float3(0f, m_Camera.Target.Height * 0.5f, 0f)
                    : m_Camera.Focus;
                m_FocusDistance = math.max(0.5f, math.distance((float3)m_Camera.transform.position, at));
                if (m_Camera.View == FollowView.Eyes && m_Camera.Target != null)
                {
                    m_FocusDistance = 25f;
                }

                m_FocusSlider?.SetValueWithoutNotify(math.log(m_FocusDistance));
            }

            m_Dof.focusDistance.Override(m_FocusDistance);
            if (m_FocusValue != null)
            {
                m_FocusValue.text = m_FocusDistance < 1000f
                    ? Core.Setup.DisplayUnits.Height(m_FocusDistance)
                    : Core.Setup.DisplayUnits.Length(m_FocusDistance);
            }
        }

        void MoveSun()
        {
            if (m_Sun == null)
            {
                return;
            }

            // A simple arc: rises in the east at 6:00, highest (60°) at noon, sets in the west at 18:00.
            float elevation = 60f * math.sin(math.PI * (m_SunHour - 6f) / 12f);
            float azimuth = m_SunHour / 24f * 360f - 180f;
            m_Sun.transform.rotation = Quaternion.Euler(math.max(elevation, -10f), azimuth, 0f);
            m_Sun.intensity = m_SunIntensityBefore * math.saturate((elevation + 4f) / 14f);
            m_SunMoved = true;
        }

        static bool TryGetHour(out float hour)
        {
            hour = 0f;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            if (!query.TryGetSingleton(out SimClock clock))
            {
                return false;
            }

            hour = clock.MsOfDay / (float)GameCalendar.MsPerHour;
            return true;
        }

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard != null && !keyboard.ctrlKey.isPressed && !keyboard.altKey.isPressed)
            {
                if (keyboard.f11Key.wasPressedThisFrame)
                {
                    Toggle();
                }
                else if (IsOpen && keyboard.escapeKey.wasPressedThisFrame && !m_CameraBusy)
                {
                    SetOpen(false);
                }
                else if (IsOpen && keyboard.hKey.wasPressedThisFrame)
                {
                    SetPanelHidden(!m_PanelHidden);
                }
            }

            if (IsOpen)
            {
                // Keep the game paused: the space bar must not start the city under a posed shot.
                // A cinematic path may let it run while it plays.
                GameSpeed.Paused = !(CinematicCamera.IsPlaying && CinematicCamera.CityRuns);
                if (m_AutoFocus && m_Dof != null)
                {
                    UpdateFocus();
                }
            }
        }

        void LateUpdate() => m_CameraBusy = CinematicCamera.IsPlaying || (m_Camera != null && (m_Camera.IsFollowing || m_Camera.IsPicking));
    }
}
