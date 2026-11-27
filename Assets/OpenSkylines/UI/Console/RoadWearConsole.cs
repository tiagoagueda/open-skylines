using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Roads;

namespace OpenSkylines.UI
{
    /// <summary>The <c>roadwear</c> console command: how worn the roads are and the repairs under way (<see cref="RoadWearSession"/>).</summary>
    public static class RoadWearConsole
    {
        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "roadwear",
            Help = "Shows how worn the roads are, how many slow their traffic, and the repairs under way or waiting for money.",
            Run = _ => Describe(),
        });

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        /// <summary>The roads' wear and repairs in one line.</summary>
        public static string Describe()
        {
            int worn = 0, slowed = 0, due = 0, repairing = 0;
            float worst = 0f;
            foreach (RoadWearCell c in RoadWearSession.Cells.Values)
            {
                worn++;
                if (RoadWear.SpeedLossPermille(c.Wear) > 0) slowed++;
                if (RoadWear.NeedsRepair(c)) due++;
                if (c.Repairing) repairing++;
                if (c.Wear > worst) worst = c.Wear;
            }

            return Translations.T("Roads: {0} worn, worst at {1} condition · {2} slow their traffic · {3} due for repair, {4} being repaired, {5} waiting for money · resurfacing paid so far {6}",
                worn, DisplayUnits.Number((1f - worst) * 100f, "0") + " %", slowed, due, repairing, RoadWearSession.WaitingForMoney,
                DisplayUnits.Money(RoadWearSession.RepairsPaidCents / 100.0));
        }
    }
}
