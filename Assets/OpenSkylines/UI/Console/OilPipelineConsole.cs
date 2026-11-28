using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Economy;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>pipeline</c> console command (issue #255): the city's oil
    /// pipelines and their networks, laying one
    /// (<see cref="BuildOilPipelineCommand"/>) and taking one out
    /// (<see cref="RemoveOilPipelineCommand"/>).
    /// </summary>
    public static class OilPipelineConsole
    {
        const string Usage = "Usage: pipeline | pipeline types | pipeline <type> <x1> <z1> <x2> <z2> | pipeline remove <id>";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "pipeline",
            Usage = "[types | <type> <x1> <z1> <x2> <z2> | remove <id>]",
            Help = "Lists the oil pipelines and their networks, the kinds there are, lays one between two map points (the oil companies build it; ends join pipelines within 25 m, and one at the map edge connects to the outside), or takes one out.",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            if (args.Length == 0) return List();
            string first = args[0].ToLowerInvariant();
            if (first == "types") return Types();
            if (first == "remove")
            {
                if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)) return Usage;
                CommandQueue.Enqueue(new RemoveOilPipelineCommand(id));
                return Translations.T("Taking out pipeline {0}.", id);
            }

            PipelineType type = OilPipelines.Type(first);
            if (type == null || args.Length < 5) return Usage;
            if (!float.TryParse(args[1], NumberStyles.Float, Inv, out float x1) || !float.TryParse(args[2], NumberStyles.Float, Inv, out float z1)
                || !float.TryParse(args[3], NumberStyles.Float, Inv, out float x2) || !float.TryParse(args[4], NumberStyles.Float, Inv, out float z2)) return Usage;
            CommandQueue.Enqueue(new BuildOilPipelineCommand(type.Id, new float2(x1, z1), new float2(x2, z2)));
            return Translations.T("Laying pipeline: {0}.", type.Label);
        }

        static string Types()
        {
            var text = new StringBuilder();
            foreach (PipelineType t in OilPipelines.Types)
            {
                if (text.Length > 0) text.Append('\n');
                text.Append(Translations.T("{0}: {1}, up to {2} t a day", t.Id, t.Label, DisplayUnits.Number(t.CapacityKgPerDay / 1000, "0")));
            }

            return text.ToString();
        }

        static string List()
        {
            OilPipelines pipelines = OilPipelineSession.Current;
            if (pipelines.Segments.Count == 0) return Translations.T("No oil pipelines: crude oil and fuel go by road, rail or sea.");
            var text = new StringBuilder();
            foreach (PipelineSegment s in pipelines.Segments)
            {
                if (text.Length > 0) text.Append('\n');
                text.Append(Translations.T("Pipeline {0}: {1}, ({2}, {3}) to ({4}, {5}), {6} m", s.Id, s.Type.Label, s.A.X, s.A.Z, s.B.X, s.B.Z,
                    DisplayUnits.Number(s.LengthM, "0")));
                if (pipelines.AtEdge(s.A) || pipelines.AtEdge(s.B)) text.Append(' ').Append(Translations.T("(leaves the map)"));
            }

            foreach (PipelineNetwork n in pipelines.Networks)
            {
                text.Append('\n').Append(Translations.T("Network {0}: {1} segments, {2} m, up to {3} t a day", n.Id, n.Segments.Count,
                    DisplayUnits.Number(n.LengthM, "0"), DisplayUnits.Number(n.CapacityKgPerDay / 1000, "0")));
            }

            return text.ToString();
        }
    }
}
