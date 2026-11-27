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
        const string Usage = "Usage: disease | seed <flu|gastro> <x> <z> [people] | campaign on|off";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "disease",
            Usage = "[seed <flu|gastro> <x> <z> [people] | campaign on|off]",
            Help = "Shows the city's diseases: people infected and immune, and this month's cases, days off work and school, hospital admissions and deaths; brings cases of a disease into the neighbourhood of a point (10 by default); or starts and ends a flu vaccination campaign.",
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
            return text.ToString();
        }
    }
}
