using System;
using System.Globalization;
using OpenSkylines.Core.Cameras;
using OpenSkylines.Core.Localization;
using OpenSkylines.Presentation.Cameras;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The cinematic camera's rows in photo mode's panel: record the view as a
    /// keyframe, take the last one back, clear them, play the path (Esc stops),
    /// loop it, keep the city running while it plays, and the seconds between
    /// keyframes. See <see cref="CinematicCamera"/> and docs/CAMERA.md.
    /// </summary>
    static class CinematicPanel
    {
        /// <summary>The rows, kept up to date with the path while they are on screen.</summary>
        public static VisualElement Rows()
        {
            var rows = Ui.Box("os-col");
            var status = Ui.Box("os-col");
            rows.Add(status);
            void Refresh() => FillStatus(status);
            Refresh();
            rows.RegisterCallback<AttachToPanelEvent>(_ => CinematicCamera.Changed += Refresh);
            rows.RegisterCallback<DetachFromPanelEvent>(_ => CinematicCamera.Changed -= Refresh);

            var gap = Ui.Box("os-photo-row");
            gap.Add(new Icon(IconKind.Clock).Classes("os-icon-spaced"));
            var slider = new Slider(CinematicPath.MinGap, 30f) { value = CinematicCamera.Gap };
            var value = Ui.Raw(Seconds(CinematicCamera.Gap), "os-photo-value");
            slider.RegisterValueChangedCallback(e =>
            {
                // Half-second steps; every keyframe is spaced evenly again.
                float seconds = (float)Math.Round(e.newValue * 2f) / 2f;
                value.text = Seconds(seconds);
                if (seconds != CinematicCamera.Gap)
                {
                    CinematicCamera.Gap = seconds;
                }
            });
            Ui.LocaliseTooltip(gap, "Seconds between keyframes");
            gap.Add(slider);
            gap.Add(value);
            rows.Add(gap);
            return rows;
        }

        static void FillStatus(VisualElement status)
        {
            status.Clear();
            var title = Ui.Box("os-photo-row");
            title.Add(new Icon(IconKind.Camera).Classes("os-icon-spaced"));
            title.Add(Ui.Text("Cinematic camera", "os-grow"));
            title.Add(Ui.Raw(Summary(), "os-photo-value"));
            status.Add(title);

            var buttons = Ui.Box("os-photo-row");
            buttons.Add(Ui.IconButton(IconKind.Plus, "Add the view as the next keyframe", () => CinematicCamera.AddKeyframe()));
            buttons.Add(Ui.IconButton(IconKind.Minus, "Remove the last keyframe", () => CinematicCamera.RemoveLastKeyframe()));
            buttons.Add(Ui.IconButton(IconKind.Remove, "Remove every keyframe", CinematicCamera.ClearKeyframes));

            Button play = Ui.IconButton(CinematicCamera.IsPlaying ? IconKind.Pause : IconKind.Play,
                "Play the path, hiding this panel (Esc stops)", () =>
                {
                    if (CinematicCamera.IsPlaying) CinematicCamera.Stop();
                    else CinematicCamera.Play();
                });
            play.SetEnabled(CinematicCamera.Path.Count >= 2);
            buttons.Add(play);

            Button loop = Ui.IconButton(IconKind.ResetView, "Loop: from the last keyframe back to the first, round and round",
                () => CinematicCamera.Loop = !CinematicCamera.Loop);
            loop.EnableInClassList("os-on", CinematicCamera.Loop);
            buttons.Add(loop);

            Button city = Ui.IconButton(IconKind.Pace, "Keep the city running while the path plays",
                () => CinematicCamera.CityRuns = !CinematicCamera.CityRuns);
            city.EnableInClassList("os-on", CinematicCamera.CityRuns);
            buttons.Add(city);
            status.Add(buttons);
        }

        static string Seconds(float s) => Translations.T("{0:0.#} s", s);

        static string Summary()
        {
            CinematicPath path = CinematicCamera.Path;
            if (path.Count == 0)
            {
                return Translations.T("No keyframes");
            }

            return Translations.N(path.Count, "{0} key, {1:0.#} s", "{0} keys, {1:0.#} s", path.Duration);
        }
    }

    /// <summary>The <c>cinematic</c> console command. See docs/COMMANDS.md.</summary>
    static class CinematicCommands
    {
        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "cinematic", Usage = "[add|undo|clear|play|stop|loop|go <n>|seconds <s>]",
                Help = "The cinematic camera: lists the keyframes, or adds the view as one, removes the last, clears them, plays or stops the path, loops it, flies to keyframe n, or sets the seconds between keyframes.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            if (CinematicCamera.Instance == null)
            {
                return Translations.T("The cinematic camera works in a city.");
            }

            CinematicPath path = CinematicCamera.Path;
            string verb = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
            switch (verb)
            {
                case "list":
                    if (path.Count == 0)
                    {
                        return Translations.T("No keyframes. cinematic add records the view as one.");
                    }

                    var text = new System.Text.StringBuilder();
                    text.Append(Translations.N(path.Count, "{0} keyframe, {1:0.#} s, {2}.", "{0} keyframes, {1:0.#} s, {2}.",
                        path.Duration,
                        path.Loop ? Translations.T("looping") : Translations.T("once")));
                    for (int i = 0; i < path.Count; i++)
                    {
                        CinematicKey k = path.Keys[i];
                        text.Append('\n').Append(Translations.T("{0}. at {1:0.#} s: x {2:0}, z {3:0}, facing {4:0}°, {5} away",
                            i + 1, k.Time, k.X, k.Z, k.Yaw, Core.Setup.DisplayUnits.Length(k.Distance)));
                    }

                    return text.ToString();
                case "add":
                    return CinematicCamera.AddKeyframe()
                        ? Translations.T("Keyframe {0} added.", path.Count)
                        : Translations.T("No keyframe added: the path is full ({0}) or playing.", CinematicPath.MaxKeys);
                case "undo":
                    return CinematicCamera.RemoveLastKeyframe()
                        ? Translations.T("Last keyframe removed.")
                        : Translations.T("No keyframe to remove.");
                case "clear":
                    CinematicCamera.ClearKeyframes();
                    return Translations.T("Keyframes cleared.");
                case "play":
                    return CinematicCamera.Play()
                        ? Translations.T("Playing {0:0.#} s. Esc stops.", path.Duration)
                        : Translations.T("A path needs two keyframes at least.");
                case "stop":
                    CinematicCamera.Stop();
                    return Translations.T("Stopped.");
                case "loop":
                    CinematicCamera.Loop = !CinematicCamera.Loop;
                    return CinematicCamera.Loop ? Translations.T("The path loops.") : Translations.T("The path plays once.");
                case "go":
                    if (args.Length > 1 && int.TryParse(args[1], out int n) && CinematicCamera.GoToKeyframe(n - 1))
                    {
                        return Translations.T("At keyframe {0}.", n);
                    }

                    return Translations.T("Usage: cinematic go <1-{0}>", Math.Max(1, path.Count));
                case "seconds":
                    if (args.Length > 1 && float.TryParse(args[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float s))
                    {
                        CinematicCamera.Gap = s;
                        return Translations.T("{0:0.#} s between keyframes.", CinematicCamera.Gap);
                    }

                    return Translations.T("Usage: cinematic seconds <0.5-60>");
                default:
                    return Translations.T("Usage: cinematic [add|undo|clear|play|stop|loop|go <n>|seconds <s>]");
            }
        }
    }
}
