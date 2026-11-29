using System.Globalization;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Cameras;
using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Presentation.Debugging;
using OpenSkylines.Presentation.Terrain;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The camera's part of the interface: the Camera group on the toolbar (follow,
    /// citizen cam, photo mode), the chip that shows what the camera follows,
    /// short messages (screenshot saved, bookmark saved), the console commands,
    /// and hiding the whole interface for photo mode and screenshots.
    /// Added by the <see cref="Hud"/> next to itself.
    /// </summary>
    public sealed class CameraHud : MonoBehaviour
    {
        RtsCameraController m_Camera;
        PhotoMode m_PhotoMode;
        VisualElement m_Root;
        VisualElement m_FollowChip;
        Icon m_FollowIcon;
        Label m_FollowName;
        Button m_ViewButton;
        Icon m_ViewIcon;
        Button m_EyesButton;
        Label m_Toast;
        float m_ToastUntil;
        bool m_HiddenByPhoto;
        bool m_HiddenByShot;

        void Start()
        {
            m_Camera = FindAnyObjectByType<RtsCameraController>();
            var photo = new GameObject("Photo mode");
            photo.transform.SetParent(transform, false);
            m_PhotoMode = photo.AddComponent<PhotoMode>();

            var overlay = new GameObject("Camera overlay");
            overlay.transform.SetParent(transform, false);
            m_Root = Ui.CreateDocument(overlay, sortingOrder: 10);
            Build();

            RegisterTools();
            RtsCameraController.FollowChanged += OnFollowChanged;
            RtsCameraController.TargetLost += OnTargetLost;
            Screenshots.HideInterface += OnShooting;
            Screenshots.Saved += OnScreenshotSaved;
            CameraBookmarks.Used += OnBookmarkUsed;
            Translations.Changed += Build;
        }

        void OnDestroy()
        {
            RtsCameraController.FollowChanged -= OnFollowChanged;
            RtsCameraController.TargetLost -= OnTargetLost;
            Screenshots.HideInterface -= OnShooting;
            Screenshots.Saved -= OnScreenshotSaved;
            CameraBookmarks.Used -= OnBookmarkUsed;
            Translations.Changed -= Build;
            ViewpointsPanel.Unregister();
        }

        void RegisterTools()
        {
            RtsCameraController camera = m_Camera;
            if (camera == null)
            {
                return;
            }

            HudRegistry.Register(new HudTool
            {
                Id = "camera.follow", Group = "Camera", Order = 90, Name = "Follow a vehicle, a person or a building", Icon = IconKind.Follow, Key = "F",
                IsActive = () => camera.IsFollowing || camera.IsPicking,
                Toggle = () =>
                {
                    if (camera.IsFollowing || camera.IsPicking) camera.StopFollowing();
                    else camera.SetPicking(true);
                },
                Hint = () => camera.IsPicking
                    ? Translations.T("Click a vehicle, a person or a building to follow it. Right click or Esc cancels.")
                    : Translations.T("V changes the view, the wheel zooms, moving the camera or Esc stops following."),
            });
            HudRegistry.Register(new HudTool
            {
                Id = "camera.citizen", Group = "Camera", Order = 90, Name = "Citizen cam: through a resident's eyes", Icon = IconKind.Eye, Key = "C",
                IsActive = () => camera.IsFollowing && camera.View == FollowView.Eyes,
                Toggle = () =>
                {
                    if (camera.IsFollowing && camera.View == FollowView.Eyes) camera.StopFollowing();
                    else if (!camera.CitizenCam()) Toast(Translations.T("No residents to ride along with yet."));
                },
                Hint = () => Translations.T("Right-drag looks around. C: another resident. Wheel out: step back."),
            });
            PhotoMode photo = m_PhotoMode;
            HudRegistry.Register(new HudTool
            {
                Id = "camera.photo", Group = "Camera", Order = 90, Name = "Photo mode", Icon = IconKind.Camera, Key = "F11",
                IsActive = () => photo != null && photo.IsOpen,
                Toggle = () => photo.Toggle(),
            });
            ViewpointsPanel.Register(camera); // places residents go to see and the camera flies back to (#790)
        }

        // ---------- Layout ----------

        void Build()
        {
            m_Root.Clear();

            m_FollowChip = Ui.Box("os-panel", "os-follow");
            m_FollowIcon = new Icon(IconKind.Follow).Classes("os-lead");
            m_FollowChip.Add(m_FollowIcon);
            m_FollowName = Ui.Raw(string.Empty, "os-follow-name");
            m_FollowChip.Add(m_FollowName);
            m_ViewButton = Ui.IconButton(IconKind.SwitchView, "Change the view: around, behind, through the eyes (V)", () => m_Camera?.CycleFollowView());
            m_ViewIcon = m_ViewButton.Q<Icon>();
            m_FollowChip.Add(m_ViewButton);
            m_EyesButton = Ui.IconButton(IconKind.Eye, "Through the eyes", () => m_Camera?.SetFollowView(FollowView.Eyes));
            m_FollowChip.Add(m_EyesButton);
            m_FollowChip.Add(Ui.IconButton(IconKind.Close, "Stop following (Esc)", () => m_Camera?.StopFollowing()));
            m_Root.Add(m_FollowChip);

            var toastLayer = Ui.Box("os-toast-layer");
            toastLayer.pickingMode = PickingMode.Ignore;
            m_Toast = Ui.Raw(string.Empty, "os-hint", "os-toast");
            m_Toast.pickingMode = PickingMode.Ignore;
            toastLayer.Add(m_Toast);
            m_Root.Add(toastLayer);

            Tooltips.Enable(m_Root);
            RefreshFollow();
            m_Toast.SetShown(false);
        }

        void OnFollowChanged(ICameraTarget target) => RefreshFollow();

        void RefreshFollow()
        {
            ICameraTarget target = m_Camera != null ? m_Camera.Target : null;
            bool shown = target != null && !m_HiddenByShot;
            m_FollowChip.SetShown(shown);
            if (target == null)
            {
                return;
            }

            m_FollowIcon.Kind = target.Kind switch
            {
                CameraTargetKind.Vehicle => IconKind.Traffic,
                CameraTargetKind.Citizen => IconKind.Residents,
                CameraTargetKind.Building => IconKind.Building,
                _ => IconKind.Follow,
            };
            m_FollowName.text = Translations.T(target.Name ?? "?");
            m_EyesButton.SetShown(target.Kind != CameraTargetKind.Building && m_Camera.View != FollowView.Eyes);
            if (m_ViewIcon != null)
            {
                m_ViewIcon.Kind = m_Camera.View == FollowView.Eyes ? IconKind.Eye : IconKind.SwitchView;
            }
        }

        void OnTargetLost(string name) => Toast(Translations.T("{0} is gone.", Translations.T(name ?? "?")));

        void OnScreenshotSaved(string path) => Toast(Translations.T("Screenshot saved: {0}", System.IO.Path.GetFileName(path)));

        void OnBookmarkUsed(int slot, bool saved)
        {
            if (saved)
            {
                Toast(Translations.T("View {0} saved. Alt+{0} comes back to it.", slot));
            }
        }

        /// <summary>A short message in the middle of the screen for a few seconds; null hides it.</summary>
        public void Toast(string text)
        {
            if (m_Toast == null)
            {
                return;
            }

            m_Toast.text = text ?? string.Empty;
            m_Toast.SetShown(!string.IsNullOrEmpty(text) && !m_HiddenByShot);
            m_ToastUntil = Time.unscaledTime + 3f;
        }

        // ---------- Hiding the interface ----------

        /// <summary>Hides the HUD, the console and the follow chip (photo mode); the photo panel stays.</summary>
        public void SetInterfaceHidden(bool hidden)
        {
            m_HiddenByPhoto = hidden;
            ApplyHidden();
        }

        void OnShooting(bool hide)
        {
            m_HiddenByShot = hide;
            ApplyHidden();
            if (hide)
            {
                m_Toast?.SetShown(false);
            }

            RefreshFollow();
        }

        void ApplyHidden()
        {
            bool hidden = m_HiddenByPhoto || m_HiddenByShot;
            var hud = GetComponent<UIDocument>();
            if (hud != null && hud.rootVisualElement != null)
            {
                hud.rootVisualElement.style.display = hidden ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }

        void Update()
        {
            if (m_Toast != null && Time.unscaledTime > m_ToastUntil && !m_Toast.ClassListContains("os-hidden"))
            {
                m_Toast.SetShown(false);
            }

            if (m_FollowChip != null && m_Camera != null && m_Camera.Target != null)
            {
                bool eyes = m_Camera.View == FollowView.Eyes;
                m_EyesButton.SetShown(m_Camera.Target.Kind != CameraTargetKind.Building && !eyes);
                if (m_ViewIcon != null) m_ViewIcon.Kind = eyes ? IconKind.Eye : IconKind.SwitchView;
            }
        }
    }

    /// <summary>The camera's console commands. See docs/COMMANDS.md.</summary>
    static class CameraCommands
    {
        static RtsCameraController Camera => Object.FindAnyObjectByType<RtsCameraController>();

        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "follow", Usage = "[vehicle|citizen|building|stop]",
                Help = "Follows something of that kind near the view, or stops following. Without an argument, says what the camera follows.",
                Run = Follow,
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "view", Usage = "orbit|chase|eyes",
                Help = "How the camera follows: around the target, behind it, or through its eyes.",
                Run = args =>
                {
                    RtsCameraController camera = Camera;
                    if (camera == null || !camera.IsFollowing) return Translations.T("The camera follows nothing.");
                    if (args.Length == 0 || !System.Enum.TryParse(args[0], true, out FollowView view))
                    {
                        return Translations.T("Usage: view orbit|chase|eyes");
                    }

                    camera.SetFollowView(view);
                    return Translations.T("View: {0}.", camera.View.ToString().ToLowerInvariant());
                },
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "citizencam", Usage = string.Empty,
                Help = "Looks through the eyes of a resident near the view; again for another one.",
                Run = _ => Camera != null && Camera.CitizenCam()
                    ? Translations.T("Riding along with {0}.", Translations.T(Camera.Target.Name))
                    : Translations.T("No residents to ride along with yet."),
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "photo", Usage = string.Empty,
                Help = "Opens or closes photo mode.",
                Run = _ =>
                {
                    if (PhotoMode.Instance == null) return Translations.T("Photo mode works in a city.");
                    PhotoMode.Instance.Toggle();
                    return PhotoMode.Instance.IsOpen ? Translations.T("Photo mode on. F11 or Esc leaves it.") : Translations.T("Photo mode off.");
                },
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "screenshot", Usage = "[1|2|4] [ui]",
                Help = "Takes a screenshot, at 1, 2 or 4 times the screen size; with ui, the interface stays in the picture.",
                Run = Screenshot,
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "bookmark", Usage = "[save|go|clear <1-9> [name]]",
                Help = "Lists the saved views, or saves, goes to or clears one. Ctrl+1..9 saves and Alt+1..9 goes back too.",
                Run = Bookmark,
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "camera", Usage = "[goto <x> <z> [yaw] [distance]|demo]",
                Help = "Shows where the camera looks; goto moves it (map metres); demo adds cars, people and a tower to follow.",
                Run = CameraCommand,
            });
        }

        static string Follow(string[] args)
        {
            RtsCameraController camera = Camera;
            if (camera == null)
            {
                return Translations.T("The camera works in a city.");
            }

            if (args.Length == 0)
            {
                return camera.IsFollowing
                    ? Translations.T("Following {0} ({1}).", Translations.T(camera.Target.Name), camera.View.ToString().ToLowerInvariant())
                    : Translations.T("The camera follows nothing.");
            }

            if (args[0].Equals("stop", System.StringComparison.OrdinalIgnoreCase))
            {
                camera.StopFollowing();
                return Translations.T("Stopped following.");
            }

            if (!System.Enum.TryParse(args[0], true, out CameraTargetKind kind) || kind == CameraTargetKind.Other)
            {
                return Translations.T("Usage: follow vehicle|citizen|building|stop");
            }

            ICameraTarget target = CameraTargets.Any(kind, camera.Focus, (uint)Time.frameCount);
            if (target == null)
            {
                return Translations.T("Nothing of that kind to follow yet.");
            }

            camera.Follow(target);
            return Translations.T("Following {0}.", Translations.T(target.Name));
        }

        static string Screenshot(string[] args)
        {
            int size = Screenshots.SuperSize;
            bool ui = false;
            foreach (string a in args)
            {
                if (a.Equals("ui", System.StringComparison.OrdinalIgnoreCase)) ui = true;
                else if (int.TryParse(a, out int s) && (s == 1 || s == 2 || s == 4)) size = s;
                else return Translations.T("Usage: screenshot [1|2|4] [ui]");
            }

            int before = Screenshots.SuperSize;
            Screenshots.SuperSize = size;
            bool started = Screenshots.Take(ui);
            if (!PhotoModeControls.IsOpen)
            {
                // A size given here is for this shot only, outside photo mode.
                if (started)
                {
                    Screenshots.Saved += Restore;
                }
                else
                {
                    Screenshots.SuperSize = before;
                }

                void Restore(string _)
                {
                    Screenshots.SuperSize = before;
                    Screenshots.Saved -= Restore;
                }
            }

            return started ? Translations.T("Screenshot going to {0}", Screenshots.Folder) : Translations.T("A screenshot is already being taken.");
        }

        static string Bookmark(string[] args)
        {
            RtsCameraController camera = Camera;
            if (args.Length == 0)
            {
                var list = new StringBuilder();
                for (int slot = 1; slot <= CameraBookmarks.Count; slot++)
                {
                    if (CameraBookmarks.TryGet(slot, out CameraView v))
                    {
                        list.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0}  {1}  x {2:0} z {3:0}, {4}",
                            slot, CameraBookmarks.NameOf(slot) ?? string.Empty, v.Focus.x, v.Focus.z, Core.Setup.DisplayUnits.Length(v.Distance)));
                    }
                }

                return list.Length > 0 ? list.ToString().TrimEnd() : Translations.T("No saved views. Ctrl+1..9 saves one.");
            }

            if (args.Length < 2 || !int.TryParse(args[1], out int n) || n < 1 || n > CameraBookmarks.Count)
            {
                return Translations.T("Usage: bookmark save|go|clear <1-9> [name]");
            }

            switch (args[0].ToLowerInvariant())
            {
                case "save":
                    if (camera == null) return Translations.T("The camera works in a city.");
                    CameraBookmarks.Save(n, camera.CurrentView, string.Join(" ", args.Skip(2)));
                    return Translations.T("View {0} saved.", n);
                case "go":
                    if (camera == null) return Translations.T("The camera works in a city.");
                    if (!CameraBookmarks.TryGet(n, out CameraView view)) return Translations.T("View {0} is empty.", n);
                    camera.GoTo(view);
                    return Translations.T("Going to view {0}.", n);
                case "clear":
                    CameraBookmarks.Clear(n);
                    return Translations.T("View {0} cleared.", n);
                default:
                    return Translations.T("Usage: bookmark save|go|clear <1-9> [name]");
            }
        }

        static string CameraCommand(string[] args)
        {
            RtsCameraController camera = Camera;
            if (camera == null)
            {
                return Translations.T("The camera works in a city.");
            }

            if (args.Length == 0)
            {
                CameraView v = camera.CurrentView;
                // i18n-ignore: developer read-out of the camera state, like the debug overlay
                // units-ignore: the same read-out is metric, as the camera commands are typed
                return string.Format(CultureInfo.InvariantCulture, "x {0:0.0} z {1:0.0} (ground {2:0.0} m), yaw {3:0}°, distance {4:0.0} m, tilt {5:+0;-0;0}°",
                    v.Focus.x, v.Focus.z, v.Focus.y, v.Yaw, v.Distance, v.Tilt);
            }

            switch (args[0].ToLowerInvariant())
            {
                case "demo":
                    CameraDemoTargets.Spawn(MapBootstrap.StartPoint);
                    return Translations.T("Demo cars, residents and a tower are by the start point. F follows what is under the cursor.");
                case "goto":
                    float[] v = args.Skip(1).Select(a => float.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : float.NaN).ToArray();
                    if (v.Length < 2 || v.Any(float.IsNaN))
                    {
                        return Translations.T("Usage: camera goto <x> <z> [yaw] [distance]");
                    }

                    CameraView view = camera.CurrentView;
                    view.Focus = new float3(v[0], 0f, v[1]);
                    if (v.Length > 2) view.Yaw = v[2];
                    if (v.Length > 3) view.Distance = v[3];
                    camera.GoTo(view);
                    return Translations.T("On the way.");
                default:
                    return Translations.T("Usage: camera [goto <x> <z> [yaw] [distance]|demo]");
            }
        }
    }
}
