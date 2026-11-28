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
    /// The <c>survey</c> console command (issue #133): the resource surveys
    /// under way; what a survey would cost and take; commissioning one; and
    /// what surveys know of each resource at a point.
    /// </summary>
    public static class ResourceSurveyConsole
    {
        const string Usage = "Usage: survey | survey quote <geophysics|boreholes> <x> <z> [radius] | survey <geophysics|boreholes> <x> <z> [radius] | survey at <x> <z>";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "survey",
            Usage = "[[quote] <geophysics|boreholes> <x> <z> [radius] | at <x> <z>]",
            Help = "Lists the resource surveys under way; quotes or commissions a survey of a disc of ground (geophysics: cheap and rough, up to 2 km; boreholes: dear and close, up to 500 m); or shows what surveys know of each resource at a point.",
            Run = Run,
        });

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        static string Run(string[] args)
        {
            if (!MapSession.HasMap) return Translations.T("No map is open.");
            ResourceDeposits deposits = ResourceSurveySession.Deposits;
            if (deposits == null) return Translations.T("This map has no geology.");
            if (args.Length == 0) return UnderWay();

            string verb = args[0].ToLowerInvariant();
            if (verb == "at")
            {
                return args.Length >= 3 && TryPoint(args, 1, out float2 at) ? Known(deposits, at) : Usage;
            }

            bool quote = verb == "quote";
            int first = quote ? 1 : 0;
            if (args.Length < first + 3 || !ResourceSurveys.TryParse(args[first], out SurveyMethod method) || !TryPoint(args, first + 1, out float2 centre)) return Usage;
            float radius = ResourceSurveys.DefaultRadius(method);
            if (args.Length > first + 3 && !float.TryParse(args[first + 3], NumberStyles.Float, Inv, out radius)) return Usage;
            radius = ResourceSurveys.ClampRadius(method, radius);
            int cells = ResourceSurveys.Quote(deposits, method, centre.x, centre.y, radius, out long cents, out int days);
            if (quote)
            {
                return Translations.T("Surveying {0} m around by {1}: {2} cells, {3}, {4} days, ± {5} %.", DisplayUnits.Number(radius, "0"), MethodName(method),
                    cells, DisplayUnits.Money(cents / 100.0), days, ResourceSurveys.UncertaintyPermille(method) / 10);
            }

            CommandQueue.Enqueue(new CommissionSurveyCommand(method, centre, radius));
            return Translations.T("Commissioning a survey by {0} of {1} m around: {2}, {3} days.", MethodName(method), DisplayUnits.Number(radius, "0"),
                DisplayUnits.Money(cents / 100.0), days);
        }

        public static string MethodName(SurveyMethod method) =>
            method == SurveyMethod.Boreholes ? Translations.T("boreholes") : Translations.T("geophysics");

        static bool TryPoint(string[] args, int first, out float2 at)
        {
            at = default;
            if (!float.TryParse(args[first], NumberStyles.Float, Inv, out float x) || !float.TryParse(args[first + 1], NumberStyles.Float, Inv, out float z)) return false;
            at = new float2(x, z);
            return true;
        }

        static string UnderWay()
        {
            ResourceSurveys surveys = ResourceSurveySession.Current;
            if (surveys.Jobs.Count == 0) return Translations.T("No surveys under way ({0} finished).", surveys.Finished);
            var sb = new StringBuilder(Translations.T("Surveys under way: {0} ({1} finished).", surveys.Jobs.Count, surveys.Finished));
            foreach (SurveyJob job in surveys.Jobs)
            {
                sb.Append('\n').Append(Translations.T("#{0} {1}, {2} m around ({3}, {4}): {5} of {6} cells, done on day {7}.", job.Id, MethodName(job.Method),
                    DisplayUnits.Number(job.Radius, "0"), DisplayUnits.Number(job.X, "0"), DisplayUnits.Number(job.Z, "0"), job.CellsDone, job.Cells, job.EndDay));
            }

            return sb.ToString();
        }

        static string Known(ResourceDeposits deposits, float2 at)
        {
            deposits.CellOf(at.x, at.y, out int i, out int j);
            var sb = new StringBuilder(Translations.T("What surveys know at ({0}, {1}):", DisplayUnits.Number(at.x, "0"), DisplayUnits.Number(at.y, "0")));
            foreach (ResourceKind kind in ResourceDeposits.Kinds)
            {
                string name = Translations.T(GeologyUnits.Label(kind));
                if (!deposits.IsSurveyed(kind, i, j))
                {
                    sb.Append('\n').Append(Translations.T("{0}: not surveyed.", name));
                    continue;
                }

                float left = deposits.KnownRemaining(kind, i, j);
                string amount = ResourceDeposits.UnitOf(kind) == ResourceUnit.MegawattHours
                    ? Translations.T("{0} MWh", DisplayUnits.Number(left, "#,0"))
                    : Translations.T("{0} t", DisplayUnits.Number(left, "#,0"));
                sb.Append('\n').Append(Translations.T("{0}: about {1} left (± {2} %).", name, amount, deposits.UncertaintyAt(kind, i, j) / 10));
            }

            return sb.ToString();
        }
    }
}
