using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Breaks a dam now (issue #401): the dam and its reservoir go, the water
    /// held goes down the valley as a flood wave
    /// (<see cref="DamSafetySession.Break"/>). A realistic but very rare
    /// disaster; this is god mode's way of setting it off (and the
    /// scenario's, and M9's disasters'): it needs the state's office
    /// (<see cref="Permissions.StateGrid"/>).
    /// </summary>
    public sealed class BreakDamCommand : ISimCommand, IGovernedCommand
    {
        public readonly int DamId;

        public bool Done { get; private set; }
        public string Reason { get; private set; }

        /// <summary>The wave sent down the valley, once applied.</summary>
        public DamBreakWave Wave { get; private set; }

        public string Permission => Permissions.StateGrid;

        public BreakDamCommand(int damId) => DamId = damId;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            Dam dam = DamSession.Current?.Get(DamId);
            if (dam == null || !dam.Built)
            {
                Reason = Translations.Mark("No finished dam there.");
                return;
            }

            using EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            long now = q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs : 0;
            Wave = DamSafetySession.Break(DamId, DamFailureCause.Triggered, now);
            if (Wave == null) Reason = Translations.Mark("No finished dam there.");
        }
    }

    /// <summary>
    /// Sets a dam's safety (issue #401): the flood its spillway is sized for
    /// (<see cref="ReturnYears"/>: 100, 1 000 or 10 000 years; a larger
    /// spillway is paid for, the difference from the water sources' budget),
    /// whether its inspections are made, and whether it keeps sirens and an
    /// evacuation plan for the valley below. Unset fields keep what it has.
    /// A dam the state keeps needs the state's office
    /// (<see cref="Permissions.StateGrid"/>), else <see cref="Permissions.UtilitiesBuild"/>.
    /// </summary>
    public sealed class SetDamSafetyCommand : ISimCommand, IWorldGovernedCommand
    {
        public readonly int DamId;

        public int? ReturnYears;
        public bool? Inspections;
        public bool? WarningPlan;

        public bool Done { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        public SetDamSafetyCommand(int damId) => DamId = damId;

        public string PermissionIn(EntityManager em)
        {
            Dam dam = DamSession.Current?.Get(DamId);
            return dam != null && DamSession.StateOwned(dam) ? Permissions.StateGrid : Permissions.UtilitiesBuild;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            Dam dam = DamSession.Current?.Get(DamId);
            DamSafety s = dam?.Safety ?? DamSafetySession.Current?.Of(DamId);
            if (dam == null || s == null)
            {
                Reason = Translations.Mark("No dam there, or it is not finished yet.");
                return;
            }

            if (ReturnYears is int years)
            {
                if (System.Array.IndexOf(DamFloodDesign.ReturnPeriods, years) < 0)
                {
                    Reason = Translations.Mark("A spillway is sized for the 100, 1000 or 10000 year flood.");
                    return;
                }

                long cost = DamFloodDesign.ExtraCostCents(s.MeanM3s, s.CatchmentM2, years) - DamFloodDesign.ExtraCostCents(s.MeanM3s, s.CatchmentM2, s.ReturnYears);
                bool state = DamSession.StateOwned(dam);
                if (cost > 0 && !state && (Reason = PlaceUtilityFacilityCommand.CannotAfford(entityManager, UtilityLayer.WaterSources, cost, false)) != null)
                {
                    return;
                }

                if (cost > 0 && !state) CostCents = PlaceUtilityFacilityCommand.Charge(entityManager, UtilityLayer.WaterSources, cost, false);
                DamSafetyWorks.Size(s, dam, years, s.MeanM3s, s.CatchmentM2);
            }

            if (Inspections is bool inspections) s.Inspections = inspections;
            if (WarningPlan is bool warning) s.WarningPlan = warning;
        }
    }
}
