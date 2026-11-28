using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>heightlimit</c> console command (issue #119): the height limit
    /// at a point and what sets it; the runways and protected views; and
    /// declaring and lifting protected views (<see cref="ProtectViewCommand"/>,
    /// <see cref="RemoveProtectedViewCommand"/>).
    /// </summary>
    public static class HeightLimitConsole
    {
        const string Usage = "Usage: heightlimit [<x> <z>] | view <eye x> <eye z> <target x> <target z> [target height] [half width] [name] | unview <id>";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "heightlimit",
            Usage = "[<x> <z>] | view <eye x> <eye z> <target x> <target z> [target height] [half width] [name] | unview <id>",
            Help = "Shows the height limits (airport cones and protected views) over the map or at a point; protects the view from a viewpoint to a landmark (keeping it in sight from the given height above its ground, 0 by default, in a corridor that half width wide at the landmark, 40 m by default); or lifts a protected view.",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            if (args.Length == 0) return Overview();
            string verb = args[0].ToLowerInvariant();
            if (verb == "view")
            {
                if (args.Length < 5 || !TryPoint(args, 1, out float2 eye) || !TryPoint(args, 3, out float2 target)) return Usage;
                float height = 0f, halfWidth = 40f;
                if (args.Length > 5 && !float.TryParse(args[5], NumberStyles.Float, Inv, out height)) return Usage;
                if (args.Length > 6 && !float.TryParse(args[6], NumberStyles.Float, Inv, out halfWidth)) return Usage;
                string name = args.Length > 7 ? string.Join(" ", args, 7, args.Length - 7) : string.Empty;
                CommandQueue.Enqueue(new ProtectViewCommand(name, eye, target, height, halfWidth));
                return Translations.T("Protecting the view over {0}.", DisplayUnits.Number(math.distance(eye, target), "0") + " m");
            }

            if (verb == "unview")
            {
                if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)) return Usage;
                CommandQueue.Enqueue(new RemoveProtectedViewCommand(id));
                return Translations.T("Lifting protected view {0}.", id);
            }

            if (args.Length >= 2 && TryPoint(args, 0, out float2 point)) return AtPoint(point);
            return Usage;
        }

        static bool TryPoint(string[] args, int first, out float2 at)
        {
            at = default;
            if (!float.TryParse(args[first], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[first + 1], NumberStyles.Float, Inv, out float z)) return false;
            at = new float2(x, z);
            return true;
        }

        static string Overview()
        {
            HeightLimitSet limits = MapSession.Current.HeightLimits;
            if (limits.IsEmpty) return Translations.T("No height limits: no airport runways and no protected views.");
            var text = new StringBuilder();
            text.Append(Translations.T("Height limits: {0} runways and {1} protected views.", limits.Runways.Count, limits.Views.Count));
            foreach (ProtectedView v in limits.Views)
            {
                text.Append('\n').Append(Translations.T("View {0} {1}: from ({2}, {3}) to ({4}, {5}), {6}", v.Id, v.Name,
                    DisplayUnits.Number(v.EyeX, "0"), DisplayUnits.Number(v.EyeZ, "0"), DisplayUnits.Number(v.TargetX, "0"), DisplayUnits.Number(v.TargetZ, "0"),
                    DisplayUnits.Number(v.Length, "0") + " m"));
            }

            return text.ToString();
        }

        static string AtPoint(float2 at)
        {
            HeightLimitSet limits = MapSession.Current.HeightLimits;
            float limit = limits.LimitAt(at.x, at.y);
            if (float.IsPositiveInfinity(limit)) return Translations.T("No height limit here.");
            string room = DisplayUnits.Height(HeightLimits.Headroom(limit, MapSession.Current.HeightAt(at)));
            return limits.SourceAt(at.x, at.y) == HeightLimitSource.ProtectedView
                ? Translations.T("A protected view leaves {0} above the ground here.", room)
                : Translations.T("The airport's surfaces leave {0} above the ground here.", room);
        }
    }
}
