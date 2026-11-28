using System.Globalization;
using System.Text;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.Disasters;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>warnings</c> console command (issue #357): the city's warning
    /// facilities and the lead each kind of disaster would get, the warnings
    /// out, and who a warning reached at a point (see docs/COMMANDS.md).
    /// </summary>
    static class WarningConsole
    {
        const string UsageText = "Usage: warnings [x z]";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "warnings",
                Usage = "[x z]",
                Help = "Lists the city's warning facilities, the lead each kind of disaster would get at the map's centre, and the warnings out; with a point, who the warning there reached and how long before.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            WarningCentre centre = WarningSession.Centre;
            WarningNetwork network = WarningSession.Network;
            if (args.Length == 2)
            {
                if (!float.TryParse(args[0], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[1], NumberStyles.Float, Inv, out float z)) return UsageText;
                WarningReach r = centre.ReachAt(x, z);
                if (r.WarningId == 0) return Translations.T("No warning is out there.");
                return r.Siren
                    ? Translations.T("{0} warning: sirens heard, {1}% of the people there warned, {2} before it gets there.", WarningReadout.KindName(r.Kind), r.ShareBp / 100,
                        WarningReadout.Duration(r.LeadMs / 1000d))
                    : Translations.T("{0} warning: {1}% of the people there warned, {2} before it gets there.", WarningReadout.KindName(r.Kind), r.ShareBp / 100,
                        WarningReadout.Duration(r.LeadMs / 1000d));
            }

            if (args.Length != 0) return UsageText;

            var sb = new StringBuilder();
            int working = 0;
            foreach (WarningFacility f in network.Facilities)
            {
                if (f.Working) working++;
            }

            sb.Append(Translations.T("{0} warning facilities, {1} working; civil protection centre: {2}.", network.Facilities.Count, working,
                network.HasCentre ? Translations.T("yes") : Translations.T("no")));
            foreach (string kind in HazardKinds.All)
            {
                if (!WarningRules.Applies(kind)) continue;
                WarningLead lead = network.LeadFor(kind, 0f, 0f);
                sb.Append('\n').Append(Translations.T("{0}: {1}", WarningReadout.KindName(kind), lead.Any
                    ? (lead.Sensed ? Translations.T("warned {0} ahead by the city's sensors", WarningReadout.Duration(lead.Seconds)) : Translations.T("the national notice, {0} ahead", WarningReadout.Duration(lead.Seconds)))
                    : Translations.T("no warning")));
            }

            if (centre.Active.Count == 0) sb.Append('\n').Append(Translations.T("No warning is out."));
            foreach (DisasterWarning w in centre.Active)
            {
                sb.Append('\n').Append(Translations.T("Warning {0}: {1}, {2}, lead {3}, {4} sirens, alerts {5}%.", w.Id.ToString(Inv), WarningReadout.KindName(w.Kind), StageName(w),
                    WarningReadout.Duration(w.LeadSeconds), w.Sirens.Count, w.BroadcastBp / 100));
            }

            sb.Append('\n').Append(Translations.T("Warnings issued: {0}; disasters that struck unwarned: {1}.", centre.IssuedCount, centre.UnwarnedCount));
            return sb.ToString();
        }

        static string StageName(DisasterWarning w) => w.Stage switch
        {
            WarningStage.Pending => w.Planned ? Translations.T("goes out in time") : Translations.T("no warning coming"),
            WarningStage.Issued => Translations.T("out"),
            WarningStage.Struck => Translations.T("struck"),
            _ => Translations.T("over"),
        };
    }
}
