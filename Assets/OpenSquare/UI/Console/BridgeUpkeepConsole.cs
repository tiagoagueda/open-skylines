using OpenSquare.Core.Localization;
using OpenSquare.Core.Roads.Bridges;
using OpenSquare.Core.Setup;
using OpenSquare.Simulation.Roads;

namespace OpenSquare.UI
{
    /// <summary>The <c>bridges</c> console command: the bridges' upkeep, condition, inspections and repairs (<see cref="BridgeUpkeepSession"/>, #153).</summary>
    public static class BridgeUpkeepConsole
    {
        public static void Register() => ConsoleCommands.Register(new ConsoleCommand
        {
            Name = "bridges",
            Help = "Shows the bridges and viaducts: their deck, upkeep, condition, and the inspections and repairs under way or waiting for money.",
            Run = _ => Describe(),
        });

        // After the console's own commands (SubsystemRegistration).
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void RegisterAtStart() => Register();

        /// <summary>The bridges' upkeep and condition in one line.</summary>
        public static string Describe()
        {
            int count = 0, due = 0, inspecting = 0, repairing = 0;
            float worst = 1f;
            foreach (BridgeCell c in BridgeUpkeepSession.Cells.Values)
            {
                count++;
                if (c.RepairFound && c.Works == BridgeWorksKind.None) due++;
                if (c.Works == BridgeWorksKind.Inspection) inspecting++;
                if (c.Works == BridgeWorksKind.Repair) repairing++;
                if (BridgeUpkeep.Condition(c) < worst) worst = BridgeUpkeep.Condition(c);
            }

            return Translations.T("Bridges: {0} segments, {1} m² of deck · the city's upkeep {2} a year · worst at {3} condition · {4} being inspected, {5} due for repair, {6} being repaired, {7} waiting for money · inspections and repairs paid so far {8}",
                count, DisplayUnits.Number(BridgeUpkeepSession.DeckArea, "0"), DisplayUnits.Money(Difficulty.Upkeep(BridgeUpkeepSession.MunicipalUpkeepPerYearCents) / 100.0),
                DisplayUnits.Number(worst * 100f, "0") + " %", inspecting, due, repairing, BridgeUpkeepSession.WaitingForMoney,
                DisplayUnits.Money(BridgeUpkeepSession.PaidCents / 100.0));
        }
    }
}
