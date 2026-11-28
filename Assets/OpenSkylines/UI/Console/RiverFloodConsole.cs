using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Simulation.Utilities;

namespace OpenSkylines.UI
{
    /// <summary>The <c>riverflood</c> console command (issue #344): the rivers against their banks, warnings and floods; the flood response (see docs/COMMANDS.md).</summary>
    static class RiverFloodConsole
    {
        const string UsageText = "Usage: riverflood [gates on|off]";

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "riverflood",
                Usage = "[gates on|off]",
                Help = "The river flood now: the stretches over their banks or warned of, their flow against bankfull, the floods coming from upstream; or whether the flood gates close on a warning. A flood from upstream is set off with 'disaster flood.river' (god mode).",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            if (args.Length == 0) return RiverFloodSession.Describe();
            if (args.Length == 2 && args[0].ToLowerInvariant() == "gates")
            {
                string v = args[1].ToLowerInvariant();
                if (v != "on" && v != "off") return UsageText;
                CommandQueue.Enqueue(new SetFloodResponseCommand(v == "on"));
                return v == "on"
                    ? Translations.T("Flood gates will close on a flood warning.")
                    : Translations.T("Flood gates will be left as they are on a flood warning.");
            }

            return UsageText;
        }
    }
}
