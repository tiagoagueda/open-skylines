using System.Text;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Localization;
using OpenSkylines.Simulation.Transport;

namespace OpenSkylines.UI
{
    /// <summary>The <c>flights</c> console command: the planes at and over the airports (see docs/COMMANDS.md and docs/AVIATION.md, "Flights").</summary>
    static class FlightConsoleCommands
    {
        internal static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "flights",
                Usage = "",
                Help = "Lists the planes at and over each airport: what each is doing, its speed and height, and the take-offs and landings so far.",
                Run = Run,
            });
        }

        static string Run(string[] args)
        {
            AirTraffic traffic = AirTrafficSession.Traffic;
            var sb = new StringBuilder();
            sb.Append(Translations.T("{0} planes; {1} take-offs and {2} landings so far.", traffic.Aircraft.Count, traffic.TakeOffs, traffic.Landings)).Append('\n');
            foreach (Airfield f in AirTrafficSession.Airfields)
            {
                AirTraffic.AirfieldState state = traffic.StateOf(f.Id);
                int runway = f.LongestRunway;
                bool fromA = state == null || runway < 0 || runway >= state.Runways.Count || state.Runways[runway].FromA;
                double heading = 0;
                if (runway >= 0)
                {
                    f.Runways[runway].Direction(fromA, out double ux, out double uz);
                    heading = FlightPlans.BearingOf(ux, uz);
                }

                sb.Append(Translations.T("Airport {0}: {1} stands, {2:0.#} movements an hour, planes taking off and landing heading {3:0}°.",
                    f.Id, f.Stands.Count, f.MovementsPerHourOrDefault, heading)).Append('\n');
                foreach (Aircraft a in traffic.Aircraft)
                {
                    if (a.AirfieldId != f.Id) continue;
                    FlightPose p = a.PoseOn(f);
                    double height = runway >= 0 ? p.Y - f.Runways[runway].Elevation : p.Y;
                    sb.Append(' ', 2).Append(Translations.T("Plane {0}, {1}: {2}, stand {3}, {4:0} km/h, {5:0} m up, at {6:0}, {7:0}.",
                        a.Id, a.Type?.FullId ?? a.TypeKey.ToString(), PhaseName(a.Phase), a.Stand + 1, a.Agent.Speed * 3.6, height, p.X, p.Z)).Append('\n');
                }
            }

            return sb.ToString().TrimEnd();
        }

        static string PhaseName(FlightPhase phase)
        {
            switch (phase)
            {
                case FlightPhase.Approach: return Translations.T("on the approach");
                case FlightPhase.Landing: return Translations.T("landing");
                case FlightPhase.TaxiIn: return Translations.T("taxiing in");
                case FlightPhase.AtStand: return Translations.T("parked");
                case FlightPhase.Pushback: return Translations.T("pushing back");
                case FlightPhase.TaxiOut: return Translations.T("taxiing out");
                case FlightPhase.Holding: return Translations.T("holding short of the runway");
                case FlightPhase.LineUp: return Translations.T("lining up");
                case FlightPhase.TakeOffRoll: return Translations.T("taking off");
                default: return Translations.T("climbing out");
            }
        }
    }
}
