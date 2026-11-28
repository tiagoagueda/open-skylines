using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>wall</c>, <c>canal</c> and <c>highwater</c> console commands
    /// (issue #38): building and listing retaining walls, flood walls, levees,
    /// quays and canals (<see cref="BuildWallCommand"/>, <see cref="DigCanalCommand"/>),
    /// their gates and repairs, and bringing a storm surge or river flood
    /// (<see cref="StartHighWaterCommand"/>) to try them against.
    /// </summary>
    public static class WaterworksConsole
    {
        const string WallUsage = "Usage: wall list | flood|levee <height> <x z>... | retaining <left|right> [gravity|cantilever|sheetpile] <x z>... | quay <berth depth> <x z>... | gate <id> <x> <z> [width] | open|close <id> [gate] | repair <id> | remove <id>";
        const string CanalUsage = "Usage: canal list | <navigation|drainage|irrigation|millrace|storm> <width> <depth> <earth|walled> <x z>... | reshape <id> <width> <depth> [x z] | remove <id>";
        const string HighWaterUsage = "Usage: highwater <surge|river> <x> <z> <rise> [hours] [radius]";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "wall",
                Usage = "list | flood|levee <height> <x z>... | retaining <left|right> [type] <x z>... | quay <depth> <x z>... | gate | open | close | repair | remove",
                Help = "Builds a flood wall or levee standing a height over the highest ground under its line, a retaining wall holding the high ground on one side, or a quay dredged to a berth depth below low water; adds, opens and closes gates; repairs breaches; lists and removes walls.",
                Run = RunWall,
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "canal",
                Usage = "list | <use> <width> <depth> <earth|walled> <x z>... | remove <id>",
                Help = "Digs a canal along a line at a width and depth (metres), navigable with locks or a drainage, irrigation, mill or storm channel with weirs, filling from the water at its first point; lists and removes canals.",
                Run = RunCanal,
            });
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "highwater",
                Usage = "<surge|river> <x> <z> <rise> [hours] [radius]",
                Help = "Brings a storm surge on the sea, or a flood on the river nearest a point, rising by some metres for some hours (24 by default) over a radius (1500 m by default), to try the flood defences.",
                Run = RunHighWater,
            });
        }

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string RunWall(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            Waterworks works = WaterworksSession.Current;
            if (args.Length == 0) return WallUsage;
            string verb = args[0].ToLowerInvariant();
            switch (verb)
            {
                case "list":
                    return ListWalls(works);
                case "remove":
                    if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int removeId)) return WallUsage;
                    CommandQueue.Enqueue(new RemoveWallCommand(removeId));
                    return Translations.T("Removing wall {0}.", removeId);
                case "repair":
                    if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int repairId)) return WallUsage;
                    CommandQueue.Enqueue(new RepairWallCommand(repairId));
                    return Translations.T("Repairing wall {0} for {1}.", repairId, DisplayUnits.Money(Waterworks.RepairCents(works.Wall(repairId)) / 100.0));
                case "gate":
                    if (args.Length < 4 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int gateWall) || !TryPoint(args, 2, out float2 at)) return WallUsage;
                    float width = 10f;
                    if (args.Length > 4 && !float.TryParse(args[4], NumberStyles.Float, Inv, out width)) return WallUsage;
                    CommandQueue.Enqueue(new FloodGateCommand(gateWall, at, width));
                    return Translations.T("Adding a gate {0} m wide to wall {1}.", DisplayUnits.Number(width, "0"), gateWall);
                case "open":
                case "close":
                    if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int gw)) return WallUsage;
                    int gate = -1;
                    if (args.Length > 2 && !int.TryParse(args[2], NumberStyles.Integer, Inv, out gate)) return WallUsage;
                    CommandQueue.Enqueue(new FloodGateCommand(gw, gate, verb == "close"));
                    return verb == "close" ? Translations.T("Closing the gates of wall {0}.", gw) : Translations.T("Opening the gates of wall {0}.", gw);
                case "flood":
                case "levee":
                {
                    if (args.Length < 6 || !float.TryParse(args[1], NumberStyles.Float, Inv, out float height) || !TryLine(args, 2, out float2[] line)) return WallUsage;
                    WallKind kind = verb == "flood" ? WallKind.FloodWall : WallKind.Levee;
                    float crest = WaterworksSession.CrestFor(line, height);
                    return Quote(new BuildWallCommand(kind, line, crest), WaterworksSession.PlanWall(kind, null, line, crest, float.NaN, true, float.NaN, Core.GameSession.IsScenarioEditor));
                }
                case "retaining":
                {
                    if (args.Length < 6) return WallUsage;
                    bool left = args[1].ToLowerInvariant() == "left";
                    if (!left && args[1].ToLowerInvariant() != "right") return WallUsage;
                    int first = 2;
                    RetainingType? type = null;
                    switch (args[2].ToLowerInvariant())
                    {
                        case "gravity": type = RetainingType.Gravity; first = 3; break;
                        case "cantilever": type = RetainingType.Cantilever; first = 3; break;
                        case "sheetpile": type = RetainingType.SheetPile; first = 3; break;
                    }

                    if (!TryLine(args, first, out float2[] line)) return WallUsage;
                    return Quote(new BuildWallCommand(WallKind.Retaining, line, float.NaN, float.NaN, type, left),
                        WaterworksSession.PlanWall(WallKind.Retaining, type, line, float.NaN, float.NaN, left, float.NaN, Core.GameSession.IsScenarioEditor));
                }
                case "quay":
                {
                    if (args.Length < 6 || !float.TryParse(args[1], NumberStyles.Float, Inv, out float depth) || !TryLine(args, 2, out float2[] line)) return WallUsage;
                    return Quote(new BuildWallCommand(WallKind.Quay, line, float.NaN, depth),
                        WaterworksSession.PlanWall(WallKind.Quay, null, line, float.NaN, depth, true, float.NaN, Core.GameSession.IsScenarioEditor));
                }
                default:
                    return WallUsage;
            }
        }

        static string Quote(ISimCommand command, WallPlan plan)
        {
            if (plan == null) return Translations.T("No map is open.");
            if (plan.Reason != null) return Translations.T(plan.Reason);
            CommandQueue.Enqueue(command);
            string text = Translations.T("Building a {0} {1} long, up to {2} high, for {3}.", Translations.T(WaterworksSession.KindName(plan.Kind)).ToLowerInvariant(),
                DisplayUnits.Length(plan.LengthM), DisplayUnits.Height(plan.MaxHeightM), DisplayUnits.Money(plan.CostCents / 100.0));
            if (plan.Kind == WallKind.Quay)
            {
                text += " " + Translations.T("Its berth has {0} of water at low tide; {1} bollards.", DisplayUnits.Height(plan.WaterY - plan.TideFallM - plan.FootY), plan.Bollards);
            }

            return text;
        }

        static string ListWalls(Waterworks works)
        {
            if (works == null || works.Walls.Count == 0) return Translations.T("No walls, levees or quays.");
            var sb = new StringBuilder();
            foreach (WaterWall w in works.Walls)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(Translations.T("{0} {1}: {2} long, crest at {3}, up to {4} high.", Translations.T(WaterworksSession.KindName(w.Kind)), w.Id,
                    DisplayUnits.Length(w.LengthM), DisplayUnits.Height(w.TopY), DisplayUnits.Height(w.MaxHeightM)));
                if (w.Gates.Count > 0)
                {
                    int closed = 0;
                    foreach (WallGate g in w.Gates) if (g.Closed) closed++;
                    sb.Append(' ').Append(Translations.T("Gates: {0}, {1} closed.", w.Gates.Count, closed));
                }

                if (w.Breached) sb.Append(' ').Append(Translations.T("Breached."));
                if (w.Kind == WallKind.Quay) sb.Append(' ').Append(Translations.T("Moors vessels drawing up to {0}.", DisplayUnits.Height(w.MaxDraughtM)));
            }

            return sb.ToString();
        }

        static string RunCanal(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            Waterworks works = WaterworksSession.Current;
            if (args.Length == 0) return CanalUsage;
            string verb = args[0].ToLowerInvariant();
            if (verb == "list") return ListCanals(works);
            if (verb == "remove")
            {
                if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)) return CanalUsage;
                CommandQueue.Enqueue(new RemoveCanalCommand(id));
                return Translations.T("Removing canal {0}.", id);
            }

            // canal reshape <id> <width> <depth> [<x> <z>]: the whole canal, or the point of its line nearest x, z (#571).
            if (verb == "reshape")
            {
                if (args.Length < 4 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)
                    || !float.TryParse(args[2], NumberStyles.Float, Inv, out float w) || !float.TryParse(args[3], NumberStyles.Float, Inv, out float d))
                {
                    return CanalUsage;
                }

                WaterCanal canal = works?.Canal(id);
                if (canal == null) return Translations.T("No such canal.");
                float[] ws = { w }, ds = { d };
                if (args.Length >= 6 && float.TryParse(args[4], NumberStyles.Float, Inv, out float x) && float.TryParse(args[5], NumberStyles.Float, Inv, out float z))
                {
                    (ws, ds) = Waterworks.WithPointProfile(canal, x, z, w, d);
                }

                CanalPlan reshape = WaterworksSession.PlanReprofile(id, ws, ds, Core.GameSession.IsScenarioEditor);
                if (reshape == null) return Translations.T("No map is open.");
                if (reshape.Reason != null) return Translations.T(reshape.Reason);
                CommandQueue.Enqueue(new ReprofileCanalCommand(id, ws, ds));
                return Translations.T("Reshaping canal {0} for {1}.", id, DisplayUnits.Money(reshape.CostCents / 100.0));
            }

            CanalUse use;
            switch (verb)
            {
                case "navigation": use = CanalUse.Navigation; break;
                case "drainage": use = CanalUse.Drainage; break;
                case "irrigation": use = CanalUse.Irrigation; break;
                case "millrace": use = CanalUse.MillRace; break;
                case "storm": use = CanalUse.StormChannel; break;
                default: return CanalUsage;
            }

            if (args.Length < 8 || !float.TryParse(args[1], NumberStyles.Float, Inv, out float width) || !float.TryParse(args[2], NumberStyles.Float, Inv, out float depth)) return CanalUsage;
            string bankText = args[3].ToLowerInvariant();
            if (bankText != "earth" && bankText != "walled") return CanalUsage;
            CanalBank bank = bankText == "walled" ? CanalBank.Walled : CanalBank.Earth;
            if (!TryLine(args, 4, out float2[] line)) return CanalUsage;
            var widths = new[] { width };
            var depths = new[] { depth };
            CanalPlan plan = WaterworksSession.PlanCanal(line, widths, depths, bank, use, Core.GameSession.IsScenarioEditor);
            if (plan == null) return Translations.T("No map is open.");
            if (plan.Reason != null) return Translations.T(plan.Reason);
            CommandQueue.Enqueue(new DigCanalCommand(line, widths, depths, bank, use));
            return Translations.T("Digging a canal {0} long with {1} locks or weirs, for {2}.", DisplayUnits.Length(plan.LengthM), plan.Locks.Count,
                DisplayUnits.Money(plan.CostCents / 100.0));
        }

        static string ListCanals(Waterworks works)
        {
            if (works == null || works.Canals.Count == 0) return Translations.T("No canals.");
            var sb = new StringBuilder();
            foreach (WaterCanal c in works.Canals)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(Translations.T("Canal {0}: {1} long, {2} pounds, {3} locks or weirs.", c.Id, DisplayUnits.Length(c.LengthM), c.Pounds.Count, c.Locks.Count));
                if (c.Navigable)
                {
                    sb.Append(' ').Append(Translations.T("Boats up to {0} wide drawing {1} (waterway class {2}).", DisplayUnits.Height(c.MaxBeamM),
                        DisplayUnits.Height(c.MaxDraughtM), c.WaterwayClass));
                }
            }

            return sb.ToString();
        }

        static string RunHighWater(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            if (args.Length < 4) return HighWaterUsage;
            string kindText = args[0].ToLowerInvariant();
            if (kindText != "surge" && kindText != "river") return HighWaterUsage;
            if (!TryPoint(args, 1, out float2 at) || !float.TryParse(args[3], NumberStyles.Float, Inv, out float rise)) return HighWaterUsage;
            float hours = 24f, radius = 1500f;
            if (args.Length > 4 && !float.TryParse(args[4], NumberStyles.Float, Inv, out hours)) return HighWaterUsage;
            if (args.Length > 5 && !float.TryParse(args[5], NumberStyles.Float, Inv, out radius)) return HighWaterUsage;
            HighWaterKind kind = kindText == "surge" ? HighWaterKind.StormSurge : HighWaterKind.RiverFlood;
            CommandQueue.Enqueue(new StartHighWaterCommand(kind, at, rise, hours, radius));
            return Translations.T("The water rises by {0} for {1} hours.", DisplayUnits.Height(rise), DisplayUnits.Number(hours, "0"));
        }

        static bool TryPoint(string[] args, int first, out float2 at)
        {
            at = default;
            if (args.Length < first + 2) return false;
            if (!float.TryParse(args[first], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[first + 1], NumberStyles.Float, Inv, out float z)) return false;
            at = new float2(x, z);
            return true;
        }

        static bool TryLine(string[] args, int first, out float2[] line)
        {
            line = null;
            int n = args.Length - first;
            if (n < 4 || n % 2 != 0) return false;
            var points = new List<float2>();
            for (int k = first; k < args.Length; k += 2)
            {
                if (!TryPoint(args, k, out float2 p)) return false;
                points.Add(p);
            }

            line = points.ToArray();
            return true;
        }
    }
}
