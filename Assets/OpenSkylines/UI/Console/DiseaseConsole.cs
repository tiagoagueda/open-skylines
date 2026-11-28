using System.Globalization;
using System.Text;
using OpenSkylines.Commands;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The <c>disease</c> console command (issue #290): the city's diseases
    /// and this month's cases, absences, admissions and deaths; bringing cases
    /// of a disease in at a point; and the flu vaccination campaign.
    /// </summary>
    public static class DiseaseConsole
    {
        const string Usage = "Usage: disease | seed <flu|gastro> <x> <z> [people] | campaign on|off | response none|advice|schools|lockdown | epidemic influenza|cholera [severity 1-3] [days]";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly string[] Responses = { "none", "advice", "schools", "lockdown" };

        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "disease",
            Usage = "[seed <flu|gastro> <x> <z> [people] | campaign on|off | response none|advice|schools|lockdown | epidemic influenza|cholera [severity] [days]]",
            Help = "Shows the city's diseases: people infected and immune, and this month's cases, days off work and school, hospital admissions and deaths, and the epidemics; brings cases of a disease into the neighbourhood of a point (10 by default); starts and ends a flu vaccination campaign; sets the epidemic response; or reports an epidemic (severity 1 to 3, arriving after so many days).",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            Epidemics epidemics = DiseaseSystem.Of(World.DefaultGameObjectInjectionWorld);
            if (epidemics == null) return Translations.T("No city is running.");
            if (args.Length == 0) return Overview(epidemics);
            string verb = args[0].ToLowerInvariant();
            if (verb == "campaign" && args.Length == 2 && (args[1] == "on" || args[1] == "off"))
            {
                bool on = args[1] == "on";
                CommandQueue.Enqueue(new SetVaccinationCampaignCommand(on));
                return on ? Translations.T("Starting a flu vaccination campaign.") : Translations.T("Ending the flu vaccination campaign.");
            }

            if (verb == "response" && args.Length == 2)
            {
                int level = System.Array.IndexOf(Responses, args[1].ToLowerInvariant());
                if (level < 0) return Usage;
                CommandQueue.Enqueue(new SetEpidemicResponseCommand((EpidemicResponse)level));
                return Translations.T("Epidemic response from tomorrow: {0}.", ResponseName((EpidemicResponse)level));
            }

            if (verb == "epidemic" && args.Length >= 2)
            {
                string kind = args[1].ToLowerInvariant();
                if (kind != "influenza" && kind != "cholera") return Usage;
                int severity = 2, days = -1;
                if (args.Length > 2 && !int.TryParse(args[2], NumberStyles.Integer, Inv, out severity)) return Usage;
                if (args.Length > 3 && !int.TryParse(args[3], NumberStyles.Integer, Inv, out days)) return Usage;
                CommandQueue.Enqueue(new StartEpidemicCommand(kind == "cholera" ? EpidemicType.Cholera : EpidemicType.Influenza, severity, days));
                return Translations.T("An epidemic is reported.");
            }

            if (verb == "seed" && args.Length >= 4)
            {
                Pathogen pathogen = epidemics.Find(args[1]);
                if (pathogen == null) return Translations.T("No such disease: {0}.", args[1]);
                if (!float.TryParse(args[2], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[3], NumberStyles.Float, Inv, out float z)) return Usage;
                int people = 10;
                if (args.Length > 4 && !int.TryParse(args[4], NumberStyles.Integer, Inv, out people)) return Usage;
                CommandQueue.Enqueue(new SeedOutbreakCommand(pathogen.Id, new float2(x, z), people));
                return Translations.T("{0} cases of {1} brought in.", people, Translations.T(pathogen.Name));
            }

            return Usage;
        }

        static string Overview(Epidemics e)
        {
            var text = new StringBuilder();
            foreach (Pathogen p in e.Pathogens)
            {
                text.Append(Translations.T("{0}: {1} infected, {2} immune.", Translations.T(p.Name),
                    DisplayUnits.Number(e.Infected(p.Id)), DisplayUnits.Number(e.Immune(p.Id)))).Append('\n');
            }

            DiseaseStats m = e.Month;
            text.Append(Translations.T("This month: {0} infections, {1} fell ill (at most {2} on one day), {3} days off work, {4} off school, {5} ambulances, {6} admitted, {7} deaths.",
                DisplayUnits.Number(m.Infections), m.Cases, m.PeakIll, m.WorkAbsences, m.SchoolAbsences, m.Critical, m.Admitted, m.Deaths)).Append('\n');
            text.Append(Translations.T("In hospital with disease: {0}. Flu vaccination campaign: {1}.", e.Inpatients,
                e.Campaign ? Translations.T("on") : Translations.T("off")));
            text.Append('\n').Append(Translations.T("Epidemic response: {0}.", ResponseName(e.Response)));
            foreach (Epidemic ep in e.Outbreaks.All)
            {
                string phase = ep.Phase == EpidemicPhase.Reported ? Translations.T("reported abroad")
                    : ep.Phase == EpidemicPhase.Spreading ? Translations.T("in the city") : Translations.T("over");
                text.Append('\n').Append(Translations.T("Epidemic {0}: {1}, severity {2}, {3}; {4} fell ill (at most {5} on one day), {6} died.",
                    ep.Number, Translations.T(ep.Name), ep.Severity, phase, ep.Totals.Cases, ep.Totals.PeakIll, ep.Totals.Deaths));
            }

            return text.ToString();
        }

        static string ResponseName(EpidemicResponse r)
        {
            switch (r)
            {
                case EpidemicResponse.Advice: return Translations.T("public health advice");
                case EpidemicResponse.SchoolsClosed: return Translations.T("schools shut");
                case EpidemicResponse.Lockdown: return Translations.T("lockdown");
                default: return Translations.T("none");
            }
        }
    }
}
