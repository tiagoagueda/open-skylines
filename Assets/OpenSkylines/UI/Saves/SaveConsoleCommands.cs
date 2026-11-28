using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.UI
{
    /// <summary>Console commands for saving and loading. Documented in docs/COMMANDS.md.</summary>
    static class SaveConsoleCommands
    {
        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "save", Usage = "[name]", Help = "Saves the city, under the map's name and date when no name is given.",
                Run = args =>
                {
                    var errors = new List<string>();
                    string title = args.Length > 0 ? string.Join(" ", args) : null;
                    string path = SaveGames.Save(title, errors);
                    return path != null ? Translations.T("Saved to {0}", path) : string.Join(" ", errors);
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "load", Usage = "<name>", Help = "Opens a saved game, by its name or file.",
                Run = args =>
                {
                    if (args.Length == 0) return Translations.T("Which save? Type saves for the list.");
                    string name = string.Join(" ", args);
                    string path = SaveGames.Find(name);
                    if (path == null) return Translations.T("No save called '{0}'.", name);
                    var errors = new List<string>();
                    return GameFlow.AskThenLoadGame(path, name, errors) ? Translations.T("Opening {0}", name) : string.Join(" ", errors);
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "exportscenario", Usage = "<package.id> [name] [--nocity]",
                Help = "In the scenario editor: writes the map and the city as a scenario package in the content folder (see docs/RULESETS.md).",
                Run = args =>
                {
                    if (!Core.GameSession.IsScenarioEditor) return Translations.T("Only in the scenario editor.");
                    bool noCity = args.Contains("--nocity");
                    string[] rest = args.Where(a => a != "--nocity").ToArray();
                    if (rest.Length == 0) return Translations.T("Which package id? For example: exportscenario yourname.river-valley River valley");
                    Core.Modding.ScenarioExport export = ScenarioExporter.Defaults();
                    export.PackageId = rest[0];
                    if (rest.Length > 1)
                    {
                        export.Name = string.Join(" ", rest.Skip(1));
                        export.ScenarioId = string.Empty;
                    }

                    var errors = new List<string>();
                    string folder = ScenarioExporter.Export(export, !noCity, replace: true, errors);
                    return folder != null ? Translations.T("Exported to {0}", folder) : string.Join(" ", errors);
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "exportmap", Usage = "<package.id> [name]",
                Help = "In the scenario editor: writes the map alone as a map package in the content folder (see docs/RULESETS.md).",
                Run = args =>
                {
                    if (!Core.GameSession.IsScenarioEditor) return Translations.T("Only in the scenario editor.");
                    if (args.Length == 0) return Translations.T("Which package id? For example: exportmap yourname.river-valley-map River valley");
                    Core.Modding.MapExport export = ScenarioExporter.MapDefaults();
                    export.PackageId = args[0];
                    if (args.Length > 1)
                    {
                        export.Name = string.Join(" ", args.Skip(1));
                        export.MapId = Core.Modding.ScenarioPackage.Slug(export.Name);
                    }

                    var errors = new List<string>();
                    string folder = ScenarioExporter.ExportMap(export, replace: true, errors);
                    return folder != null ? Translations.T("Exported to {0}", folder) : string.Join(" ", errors);
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "saves", Help = "Lists the saved games, newest first.",
                Run = _ =>
                {
                    List<GameEntry> saves = SaveGames.List();
                    return saves.Count == 0
                        ? Translations.T("No saved games yet.")
                        : string.Join("\n", saves.Select(s => $"{s.Title}  ({s.Detail})"));
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "autosave", Usage = "[minutes|off]", Help = "Shows or sets the minutes of play between autosaves.",
                Run = args =>
                {
                    UserSettings settings = UserSettings.Current;
                    if (args.Length > 0)
                    {
                        if (args[0].ToLowerInvariant() == "off") settings.AutosaveMinutes = 0;
                        else if (int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) && m >= 0) settings.AutosaveMinutes = m;
                        else return Translations.T("Give a number of minutes, or off.");
                        settings.Save();
                    }

                    return settings.AutosaveMinutes > 0
                        ? Translations.T("Autosave every {0} minutes of play, keeping {1}.", settings.AutosaveMinutes, settings.AutosaveSlots)
                        : Translations.T("Autosave is off.");
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "statehash", Help = "Shows a hash of the whole simulation state, to compare two runs.",
                Run = _ =>
                {
                    World world = World.DefaultGameObjectInjectionWorld;
                    if (world == null || !world.IsCreated) return Translations.T("There is no city.");
                    return WorldSaver.StateHash(world.EntityManager).ToString("x16", CultureInfo.InvariantCulture);
                },
            });
        }
    }
}
