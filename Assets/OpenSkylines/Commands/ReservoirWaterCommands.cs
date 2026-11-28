using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets the lowest offtake of the drinking water intakes on a dam (issue
    /// #397): they cannot draw water from below <see cref="Level"/> (metres
    /// above sea level; NaN: down to the dead storage), so the water under it
    /// is kept back for the other purposes or a drier month. A dam the state
    /// keeps needs <see cref="Permissions.StateGrid"/>; the municipality's
    /// <see cref="Permissions.UtilitiesBuild"/>.
    /// </summary>
    public sealed class SetIntakeLevelCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly int DamId;
        [Net.AllowNonFinite] public readonly float Level;

        public bool Done { get; private set; }
        public string Reason { get; private set; }

        public SetIntakeLevelCommand(int damId, float level)
        {
            DamId = damId;
            Level = level;
        }

        public string PermissionIn(EntityManager em)
        {
            Dam dam = DamSession.Current?.Get(DamId);
            return dam != null && DamSession.StateOwned(dam) ? Permissions.StateGrid : Permissions.UtilitiesBuild;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            Dam dam = DamSession.Current?.Get(DamId);
            if (dam == null)
            {
                Reason = Translations.Mark("No dam there.");
                return;
            }

            if (!float.IsNaN(Level) && (Level < dam.BedLevel || Level > dam.FullLevel))
            {
                Reason = Translations.Mark("The intake must lie between the bed and the full level.");
                return;
            }

            if (!ReservoirWaterSession.SetIntakeLevel(dam, Level))
            {
                Reason = Translations.Mark("No drinking water intake draws on this dam yet.");
            }
        }
    }

    /// <summary>
    /// Sets the city's drought policy for drinking water (issue #397):
    /// automatic restrictions as the reservoirs run low, never, or
    /// restrictions in force. Needs <see cref="Permissions.UtilitiesOperator"/>.
    /// </summary>
    public sealed class SetWaterRationingCommand : ISimCommand, IGovernedCommand
    {
        public readonly RationingPolicy Policy;

        public bool Done { get; private set; }

        public string Permission => Permissions.UtilitiesOperator;

        public SetWaterRationingCommand(RationingPolicy policy) => Policy = policy;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            ReservoirWaterSession.Policy = Policy;
            Done = true;
        }
    }
}
