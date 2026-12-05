using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Modding;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Setup;
using OpenSquare.Simulation;
using Unity.Entities;

namespace OpenSquare.UI
{
    /// <summary>One console command: a name, how to use it and what it does.</summary>
    public sealed class ConsoleCommand
    {
        public string Name;

        /// <summary>Arguments, for help: "on|off".</summary>
        public string Usage = string.Empty;

        /// <summary>What it does, in English; <c>help</c> translates it.</summary>
        [Localised] public string Help;

        /// <summary>Runs with the words after the name; returns the text to print.</summary>
        public Func<string[], string> Run;
    }

    /// <summary>
    /// The console's commands. Systems add theirs with <see cref="Register"/>.
    /// A command that changes the simulation must enqueue an
    /// <see cref="ISimCommand"/>, never change state itself, so the game
    /// stays deterministic and replays the same; local things (game speed,
    /// what the menus show) can change directly.
    /// </summary>
    public static class ConsoleCommands
    {
        static readonly SortedDictionary<string, ConsoleCommand> s_Commands = new SortedDictionary<string, ConsoleCommand>(StringComparer.Ordinal);

        public static IEnumerable<ConsoleCommand> All => s_Commands.Values;

        public static void Register(ConsoleCommand command) => s_Commands[command.Name.ToLowerInvariant()] = command;

        /// <summary>Runs a line of input. Returns the text to print.</summary>
        public static string Execute(string line)
        {
            string[] words = (line ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                return string.Empty;
            }

            if (!s_Commands.TryGetValue(words[0].ToLowerInvariant(), out ConsoleCommand command))
            {
                return Translations.T("Unknown command '{0}'. Type help for the list.", words[0]);
            }

            try
            {
                return command.Run(words.Skip(1).ToArray()) ?? string.Empty;
            }
            catch (Exception e)
            {
                return Translations.T("{0} failed: {1}", command.Name, e.Message);
            }
        }

        /// <summary>Commands whose name starts with <paramref name="prefix"/>, for Tab completion.</summary>
        public static List<string> Complete(string prefix) =>
            s_Commands.Keys.Where(k => k.StartsWith(prefix.ToLowerInvariant(), StringComparison.Ordinal)).ToList();

        static string Usage(ConsoleCommand c) => string.IsNullOrEmpty(c.Usage) ? c.Name : c.Name + " " + c.Usage;

        static bool TryGetClock(out SimClock clock)
        {
            clock = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out clock);
        }

        static void RegisterBuiltIns()
        {
            RoadConsoleCommands.Register();
            ParallelConsoleCommands.Register();
            RailConsoleCommands.Register();
            ZoningConsole.Register();
            AssetConsole.Register();

            Register(new ConsoleCommand
            {
                Name = "help", Usage = "[command]", Help = "Lists the commands, or explains one.",
                Run = args =>
                {
                    if (args.Length > 0 && s_Commands.TryGetValue(args[0].ToLowerInvariant(), out ConsoleCommand one))
                    {
                        return $"{Usage(one)}\n  {Translations.T(one.Help)}";
                    }

                    var text = new StringBuilder();
                    foreach (ConsoleCommand c in s_Commands.Values)
                    {
                        text.Append(Usage(c)).Append("  —  ").Append(Translations.T(c.Help)).Append('\n');
                    }

                    return text.ToString().TrimEnd();
                },
            });

            Register(new ConsoleCommand
            {
                Name = "clear", Help = "Empties the console.",
                Run = _ => GameConsole.ClearToken,
            });

            Register(new ConsoleCommand
            {
                Name = "debug", Usage = "[on|off]",
                Help = "Shows or hides the developer overlay (frame time, tick, map, terrain streaming), like F3; without an argument, switches it.",
                Run = args =>
                {
                    bool on = !Presentation.Debugging.SimDebugOverlay.Visible;
                    if (args.Length > 0)
                    {
                        bool? chosen = args[0].ToLowerInvariant() switch
                        {
                            "on" or "show" or "1" or "true" => true,
                            "off" or "hide" or "0" or "false" => false,
                            _ => null,
                        };
                        if (chosen == null) return Translations.T("Use: debug, debug on or debug off.");
                        on = chosen.Value;
                    }

                    Presentation.Debugging.SimDebugOverlay.Visible = on;
                    return on ? Translations.T("Developer overlay shown (F3 hides it).") : Translations.T("Developer overlay hidden (F3 shows it).");
                },
            });

            Register(new ConsoleCommand
            {
                Name = "cheats", Help = "Says which cheats this game has.",
                Run = _ =>
                {
                    Cheats active = GameSetup.Current.Cheats;
                    string inGame = active == Cheats.None
                        ? Translations.T("This game has no cheats.")
                        : Translations.T("This game's cheats: {0}", GameFlow.CheatList(active));
                    return inGame + "\n" + Translations.T("Cheats are chosen on the new-game screen and stay for that game.");
                },
            });

            Register(new ConsoleCommand
            {
                Name = "pause", Help = "Pauses or resumes the game.",
                Run = _ =>
                {
                    bool pausing = !GameSpeed.Paused;
                    GameSpeed.TogglePause();
                    if (GameSpeed.Shared)
                    {
                        // In a multiplayer game the pace changes when the request applies, on every machine at once.
                        return pausing ? Translations.T("Asked to pause the game.") : Translations.T("Asked to run the game at {0}×.", GameSpeed.Multiplier);
                    }

                    return GameSpeed.Paused ? Translations.T("Paused.") : Translations.T("Running at {0}×.", GameSpeed.Multiplier);
                },
            });

            Register(new ConsoleCommand
            {
                Name = "speed", Usage = "<1-16>", Help = "Sets the game speed on this computer (the top bar's speed button cycles through pause, 1, 2, 4, 8 and 16).",
                Run = args =>
                {
                    if (args.Length == 0 || !int.TryParse(args[0].TrimEnd('x', '×'), NumberStyles.Integer, CultureInfo.InvariantCulture, out int speed))
                    {
                        return Translations.T("Speed is {0}×. Use: speed 2", GameSpeed.Multiplier);
                    }

                    speed = Math.Clamp(speed, 1, GameSpeed.MaxMultiplier);
                    RunUntil.Abandon(); // a speed chosen here ends a run, as the speed button does (#635)
                    if (GameSpeed.Shared)
                    {
                        // Issue #549: a multiplayer game's pace is shared; local writes change nothing, so ask through the session.
                        if (GameSpeed.RequestPace == null)
                        {
                            return Translations.T("The game speed cannot be changed now.");
                        }

                        GameSpeed.RequestPace(false, speed);
                        return Translations.T("Asked to run the game at {0}×.", speed);
                    }

                    GameSpeed.Multiplier = speed;
                    GameSpeed.Paused = false;
                    return Translations.T("Running at {0}×.", GameSpeed.Multiplier);
                },
            });

            Register(new ConsoleCommand
            {
                Name = "pace", Usage = "day|week|month|quarter", Help = "Sets how much calendar time passes in an hour of play.",
                Run = args =>
                {
                    CalendarPace? pace = args.Length == 0 ? null : args[0].ToLowerInvariant() switch
                    {
                        "day" or "1" => CalendarPace.DayPerHour,
                        "week" or "7" => CalendarPace.WeekPerHour,
                        "month" or "30" => CalendarPace.MonthPerHour,
                        "quarter" or "90" => CalendarPace.QuarterPerHour,
                        _ => (CalendarPace?)null,
                    };
                    if (pace == null)
                    {
                        return TryGetClock(out SimClock clock)
                            ? Translations.T("Time runs at {0}. Use: pace week", GameFlow.PaceName(clock.Pace)) + "\n" + GameFlow.PaceMeaning(clock.Pace)
                            : Translations.T("Use: pace day, pace week or pace month.");
                    }

                    // The pace changes simulation results, so it goes through the command queue.
                    CommandQueue.Enqueue(new SetCalendarPaceCommand(pace.Value));
                    return Translations.T("Time will run at {0} from the next tick.", GameFlow.PaceName(pace.Value));
                },
            });

            Register(new ConsoleCommand
            {
                Name = "run-until", Usage = "[info|notable|warning|critical|off]",
                Help = "Runs at the fastest speed until a notification of that importance or more, then pauses (warning when not said).",
                Run = args =>
                {
                    string word = args.Length == 0 ? "warning" : args[0].ToLowerInvariant();
                    if (word == "off")
                    {
                        RunUntil.Cancel();
                        return Translations.T("Not running to a notification.");
                    }

                    Core.Notifications.Importance? minimum = word switch
                    {
                        "info" => Core.Notifications.Importance.Info,
                        "notable" => Core.Notifications.Importance.Notable,
                        "warning" => Core.Notifications.Importance.Warning,
                        "critical" => Core.Notifications.Importance.Critical,
                        _ => (Core.Notifications.Importance?)null,
                    };
                    if (minimum == null)
                    {
                        return Translations.T("Use: run-until info, notable, warning, critical or off.");
                    }

                    return RunUntil.Start(minimum.Value)
                        ? Translations.T("Running at {0}× until a notification of this importance or more: {1}.", GameSpeed.Fastest, SettingsPage.ImportanceName(minimum.Value))
                        : Translations.T("The game speed cannot be changed now.");
                },
            });

            Register(new ConsoleCommand
            {
                Name = "date", Help = "Shows the calendar date and the simulation tick.",
                Run = _ => TryGetClock(out SimClock clock)
                    ? $"{GameDates.Day(clock.CalendarMs)} {GameDates.Time(clock.CalendarMs)} · tick {clock.Tick} · {GameFlow.PaceName(clock.Pace)}"
                    : Translations.T("No game is running."),
            });

            Register(new ConsoleCommand
            {
                Name = "notify", Usage = "info|notable|warning|critical <text>", Help = "Posts a test notification to the timeline.",
                Run = args =>
                {
                    if (args.Length < 2 || !Enum.TryParse(args[0], true, out Importance importance))
                    {
                        return Translations.T("Use: notify warning Something happened");
                    }

                    TryGetClock(out SimClock clock);
                    NotificationFeed.Post(clock.CalendarMs, NotificationArea.General, importance, string.Join(" ", args.Skip(1)));
                    return Translations.T("Posted.");
                },
            });

            Register(new ConsoleCommand
            {
                Name = "language", Usage = "[code]",
                Help = "Lists the languages, or switches to one. qps-ploc is a made-up language that shows which text is not translated.",
                Run = args =>
                {
                    List<TranslationSource> sources = UserSettings.LanguageSources;
                    List<string> available = Translations.Available(sources, includePseudo: true);
                    if (args.Length == 0)
                    {
                        return Translations.T("Language: {0}. Available: {1}", Translations.Language, string.Join(", ", available));
                    }

                    string code = UserSettings.NormaliseLanguage(args[0]);
                    if (!available.Contains(code))
                    {
                        return Translations.T("There is no {0} translation. Available: {1}", code, string.Join(", ", available));
                    }

                    UserSettings settings = UserSettings.Current;
                    settings.Language = code;
                    settings.Apply();
                    settings.Save();
                    return Translations.T("Language: {0} ({1}).", Translations.NativeName(code, sources), code);
                },
            });

            Register(new ConsoleCommand
            {
                Name = "version", Help = "Shows the game and Unity versions.",
                Run = _ => $"OpenSquare {GameVersion.Current} · Unity {UnityEngine.Application.unityVersion}",
            });

            SaveConsoleCommands.Register();
            SkyConsoleCommands.Register();
            AudioConsole.Register();
            TrafficConsoleCommands.Register();
            TransportConsoleCommands.Register();
            UndergroundConsoleCommands.Register();
            TunnelConsoleCommands.Register();
            MallConsoleCommands.Register();
            FunicularConsoleCommands.Register();
            AirportConsoleCommands.Register();
            FlightConsoleCommands.Register(); // planes (#220)
            CableCarConsoleCommands.Register();
            FerryConsoleCommands.Register(); // ferry lines (#215)
            MonorailConsoleCommands.Register(); // monorails (#199)
            AirTourConsoleCommands.Register(); // balloons and airships (#222)
            HeliConsoleCommands.Register(); // helicopter shuttles (#425)
            RobotaxiConsoleCommands.Register(); // robotaxi service areas (#423)
            StreetLiftConsoleCommands.Register();
            // follow, view, citizencam, photo, screenshot, bookmark, camera.
            CameraCommands.Register();
            CinematicCommands.Register();
            UtilityConsole.Register();
            UtilityTradeConsole.Register();
            GeologyConsole.Register();
            DamConsole.Register();
            DamSafetyConsole.Register();
            RiverFloodConsole.Register();
            EvacuationConsole.Register(); // shelters and evacuation (#358)
            DisasterConsole.Register(); // issues #342, #343
            WarningConsole.Register(); // warning systems (#357)
            StormConsole.Register(); // storms and thunderstorms (#348)
            IrrigationConsole.Register();
            ReservoirWaterConsole.Register();
            PolicyConsole.Register(); // issues #318, #319
            TerritoryConsole.Register();
            AgreementsConsole.Register();
            ProtectedAreaConsole.Register();
            GovernanceConsole.Register();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Commands.Clear();
            RegisterBuiltIns();
        }

        static ConsoleCommands() => RegisterBuiltIns();
    }
}
