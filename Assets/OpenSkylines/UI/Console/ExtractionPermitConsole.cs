using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Economy;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>permit</c> console command (issue #136): the environmental
    /// permits granted, asking for one (<see cref="RequestExtractionPermitCommand"/>,
    /// which goes through politics) and revoking one
    /// (<see cref="RevokeExtractionPermitCommand"/>).
    /// </summary>
    public static class ExtractionPermitConsole
    {
        const string Usage = "Usage: permit | permit <aggregates|clay|metal_ore|coal|salt|oil_gas|geothermal> <x> <z> [radius] | permit revoke <id>";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "permit",
            Usage = "[<resource> <x> <z> [radius] | revoke <id>]",
            Help = "Lists the environmental permits extraction sites need to open, asks for one for a resource over a disc around a map point (300 m by default; politics decides), or revokes one.",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            if (args.Length == 0) return List();
            if (args[0].ToLowerInvariant() == "revoke")
            {
                if (args.Length < 2 || !int.TryParse(args[1], NumberStyles.Integer, Inv, out int id)) return Usage;
                CommandQueue.Enqueue(new RevokeExtractionPermitCommand(id));
                return Translations.T("Revoking permit {0}.", id);
            }

            string resource = args[0].ToLowerInvariant();
            if (args.Length < 3 || !ExtractionPermits.Needed(resource)) return Usage;
            if (!float.TryParse(args[1], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[2], NumberStyles.Float, Inv, out float z)) return Usage;
            int radius = ExtractionPermits.DefaultRadiusM;
            if (args.Length > 3 && !int.TryParse(args[3], NumberStyles.Integer, Inv, out radius)) return Usage;
            CommandQueue.Enqueue(new RequestExtractionPermitCommand(resource, new float2(x, z), radius));
            return Translations.T("Asking for an environmental permit for {0} within {1} m.", Translations.T(ExtractionPermits.Label(resource)),
                DisplayUnits.Number(ExtractionPermits.ClampRadius(radius), "0"));
        }

        static string List()
        {
            ExtractionPermits permits = ExtractionPermitSession.Current;
            if (permits.Count == 0) return Translations.T("No environmental permits: no quarry, mine or field can open.");
            var text = new StringBuilder();
            foreach (ExtractionPermit p in permits.All)
            {
                if (text.Length > 0) text.Append('\n');
                text.Append(Translations.T("Permit {0}: {1} within {2} m of ({3}, {4})", p.Id, Translations.T(ExtractionPermits.Label(p.Resource)),
                    DisplayUnits.Number(p.RadiusM, "0"), p.Centre.X, p.Centre.Z));
                if (p.Grandfathered) text.Append(' ').Append(Translations.T("(already working before permits)"));
            }

            return text.ToString();
        }
    }
}
