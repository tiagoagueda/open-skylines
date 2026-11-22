using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks.Parallel;
using OpenSkylines.Core.Setup;
using OpenSkylines.Presentation.Tools;
using Unity.Mathematics;
using Unity.Entities;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>parallel</c> console command: shows and edits the template the
    /// parallel tool lays, to the centimetre, saves it, and lays it along a
    /// path given in map metres. Editing is local to this computer; building
    /// goes through the command queue.
    /// </summary>
    static class ParallelConsoleCommands
    {
        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "parallel",
                Usage = "[templates | use <id> | add <kind> <preset> <offset> [spacing] | set <n> offset|preset|spacing|phase|turn|reversed <value> | remove <n> | save [name] | delete <id> | build <x1> <z1> <x2> <z2> [<bend x> <bend z>] | reload]",
                Help = "Shows the template the parallel tool lays (strands, offsets, gaps) and edits it: kinds are road, rail, utility and props; offsets are metres right of the path (negative left). build lays it along a straight or bent path.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            ParallelTemplate t = ParallelTool.Template;
            string sub = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
            switch (sub)
            {
                case "":
                    return Describe();

                case "templates":
                    return string.Join("\n", ParallelTemplates.Ids.Select(id =>
                    {
                        ParallelTemplate x = ParallelTemplates.Get(id);
                        return $"{id} · {Translations.T(x.Name)} · {x.Strands.Count}";
                    }));

                case "use":
                    if (args.Length < 2) return Translations.T("Usage: parallel use <id>");
                    return ParallelTool.Use(args[1]) ? Describe() : Translations.T("No template '{0}'. Type parallel templates for the list.", args[1]);

                case "add":
                {
                    // Rail presets may be words ("heavy single none"): everything between the kind and the numbers at the end.
                    string usage = Translations.T("Usage: parallel add <road|rail|utility|props> <preset> <offset> [spacing]");
                    if (args.Length < 4 || !ParallelStrand.TryParseKind(args[1], out StrandKind kind)) return usage;
                    int end = args.Length;
                    double spacing = 0.0;
                    if (kind == StrandKind.PropRow && args.Length >= 5 && TryNumber(args[end - 1], out spacing) && TryNumber(args[end - 2], out _)) end--;
                    else spacing = 0.0;
                    if (!TryNumber(args[end - 1], out double offset)) return usage;
                    string preset = string.Join(" ", args.Skip(2).Take(end - 3));
                    if (preset.Length == 0) return usage;
                    ParallelTool.Add(kind, preset);
                    ParallelTool.SetOffset(ParallelTool.Selected, offset);
                    if (spacing > 0.0) ParallelTool.SelectedStrand.Spacing = spacing;
                    return Describe();
                }

                case "set":
                {
                    if (args.Length < 4 || !int.TryParse(args[1], out int n) || n < 1 || n > t.Strands.Count)
                        return Translations.T("Usage: parallel set <n> offset|preset|spacing|phase|turn|reversed <value>");
                    ParallelStrand s = t.Strands[n - 1];
                    string value = string.Join(" ", args.Skip(3));
                    ParallelTool.Select(n - 1);
                    switch (args[2].ToLowerInvariant())
                    {
                        case "offset" when TryNumber(value, out double v): ParallelTool.SetOffset(n - 1, v); break;
                        case "preset": ParallelTool.SetPreset(value); break;
                        case "spacing" when TryNumber(value, out double v): s.Spacing = math.max(0.0, v); break;
                        case "phase" when TryNumber(value, out double v): s.Phase = math.max(0.0, v); break;
                        case "turn" when TryNumber(value, out double v): s.Turn = v; break;
                        case "reversed": s.Reversed = value == "on" || value == "true" || value == "yes" || value == "1"; break;
                        default: return Translations.T("Usage: parallel set <n> offset|preset|spacing|phase|turn|reversed <value>");
                    }

                    ParallelTool.Select(n - 1);
                    return Describe();
                }

                case "remove":
                    if (args.Length < 2 || !int.TryParse(args[1], out int r) || r < 1 || r > t.Strands.Count) return Translations.T("Usage: parallel remove <n>");
                    ParallelTool.Select(r - 1);
                    ParallelTool.RemoveSelected();
                    return Describe();

                case "save":
                {
                    string id = ParallelTool.Save(args.Length > 1 ? string.Join(" ", args.Skip(1)) : null, out string problem);
                    return id != null ? Translations.T("Saved as {0} in {1}.", id, ParallelTemplateFiles.Folder) : Translations.T("Not saved: {0}", problem);
                }

                case "delete":
                    if (args.Length < 2) return Translations.T("Usage: parallel delete <id>");
                    return ParallelTemplateFiles.Delete(args[1]) ? Translations.T("Deleted {0}.", args[1]) : Translations.T("{0} is not a template of yours.", args[1]);

                case "reload":
                    ParallelTemplateFiles.LoadAll(force: true);
                    return ParallelTemplateFiles.Problems.Count == 0
                        ? Translations.T("{0} templates.", ParallelTemplates.Ids.Count)
                        : string.Join("\n", ParallelTemplateFiles.Problems);

                case "build":
                {
                    var n = new List<double>();
                    foreach (string a in args.Skip(1))
                    {
                        if (!TryNumber(a, out double v)) return Translations.T("Usage: parallel build <x1> <z1> <x2> <z2> [<bend x> <bend z>]");
                        n.Add(v);
                    }

                    if (n.Count != 4 && n.Count != 6) return Translations.T("Usage: parallel build <x1> <z1> <x2> <z2> [<bend x> <bend z>]");
                    World world = World.DefaultGameObjectInjectionWorld;
                    if (world == null || !world.IsCreated) return Translations.T("No city is open.");
                    var a0 = new PlanarPoint(n[0], n[1]);
                    var d0 = new PlanarPoint(n[2], n[3]);
                    PlanarCubic guide = n.Count == 6 ? PlanarCubic.FromQuadratic(a0, new PlanarPoint(n[4], n[5]), d0) : PlanarCubic.Line(a0, d0);
                    List<StrandPlan> plans = ParallelLayout.Plan(new[] { guide }, t, Core.Networks.ParallelStrandCatalog.Instance, BuildParallelCommand.LeftTraffic);
                    StrandPlan bad = plans.FirstOrDefault(p => !p.Ok);
                    if (bad != null) return Translations.T("Strand {0}: {1}", bad.Index + 1, bad.Problem);
                    CommandQueue.Enqueue(new BuildParallelCommand(new[] { guide }, t, RoadTool.Vertical, false, RoadTool.Dig, RoadTool.Layout, RoadTool.Shape));
                    return Translations.T("Laying {0} along {1} queued.", Translations.T(t.Name), DisplayUnits.Length((float)guide.Length()));
                }

                default:
                    return Translations.T("Unknown option '{0}'. Type help parallel.", args[0]);
            }
        }

        static string Describe()
        {
            ParallelTemplate t = ParallelTool.Template;
            List<StrandPlan> plans = ParallelLayout.Plan(new[] { PlanarCubic.Line(new PlanarPoint(0, 0), new PlanarPoint(0, 100)) }, t,
                Core.Networks.ParallelStrandCatalog.Instance, BuildParallelCommand.LeftTraffic);
            var lines = new List<string> { $"{Translations.T(t.Name)} ({t.Id})" };
            foreach (int i in t.LeftToRight())
            {
                ParallelStrand s = t.Strands[i];
                StrandPlan p = plans[i];
                string line = $"{(i == ParallelTool.Selected ? "*" : " ")}{i + 1}. {ParallelStrand.KindWord(s.Kind)} {s.Preset}: {ParallelTool.StrandName(s)}, " +
                              $"{s.Offset.ToString("0.00", CultureInfo.InvariantCulture)} m, {p.Footprint.Width.ToString("0.##", CultureInfo.InvariantCulture)} m wide";
                if (s.Kind == StrandKind.PropRow) line += $", every {s.Spacing.ToString("0.##", CultureInfo.InvariantCulture)} m from {s.Phase.ToString("0.##", CultureInfo.InvariantCulture)} m";
                if (s.Turn != 0.0) line += $", turned {s.Turn.ToString("0.#", CultureInfo.InvariantCulture)}°";
                if (s.Reversed) line += ", " + Translations.T("reversed");
                if (p.GapRight is double gap) line += ", " + Translations.T("gap {0} m", gap.ToString("0.00", CultureInfo.InvariantCulture));
                if (!p.Ok) line += " ✗ " + p.Problem;
                lines.Add(line);
            }

            return string.Join("\n", lines);
        }

        static bool TryNumber(string s, out double value) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
