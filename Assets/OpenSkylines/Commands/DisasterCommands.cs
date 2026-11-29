using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Simulation.Disasters;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets a disaster off now (issue #343): god mode's trigger for any kind,
    /// realistic or not, at a point (<see cref="At"/>; its reach from the
    /// kind unless <see cref="RadiusM"/> says) or, with no point, where the
    /// kind would pick; at <see cref="Severity"/> 0 to 1, or drawn when NaN.
    /// Needs the <c>GodModeDisasters</c> cheat (the cheat is the permission:
    /// ungoverned), unless <see cref="Scripted"/> (a scenario's script, the
    /// game's own code). Works whether disasters are on or off. See
    /// docs/design/DISASTERS.md "God mode".
    /// </summary>
    public sealed class TriggerDisasterCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(double.IsNaN(Severity) ? null : CommandLimits.Range("Severity", Severity, 0.0, 1.0), CommandLimits.Range("RadiusM", RadiusM, 0f, 100_000f));

        public readonly string KindId;
        [Net.AllowNonFinite] public readonly double Severity;
        public readonly float2? At;
        public readonly float RadiusM;

        /// <summary>From a scenario or the game itself, not the player: no god mode needed.</summary>
        [Net.RulesOnly] public bool Scripted;

        public bool Done { get; private set; }
        public string Reason { get; private set; }

        /// <summary>The disaster set off, once applied.</summary>
        public int DisasterId { get; private set; }

        public TriggerDisasterCommand(string kindId, double severity = double.NaN, float2? at = null, float radiusM = 0f)
        {
            KindId = kindId;
            Severity = double.IsNaN(severity) ? double.NaN : math.saturate(severity);
            At = at;
            RadiusM = math.max(0f, radiusM);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            DisasterScheduler s = DisasterSession.Scheduler;
            if (s == null)
            {
                Reason = Translations.Mark("No map is open.");
                return;
            }

            DisasterSession.Configure();
            if (!Scripted && (Reason = s.CannotTrigger(KindId)) != null) return;

            DisasterPlace? place = At is float2 p ? new DisasterPlace(p.x, p.y, RadiusM) : (DisasterPlace?)null;
            Disaster d = DisasterSession.Trigger(KindId, Severity, place, Scripted ? DisasterOrigin.Scripted : DisasterOrigin.ByHand,
                WaterworksCommandRules.NowMs(entityManager), out string reason);
            if (d == null)
            {
                Reason = reason;
                return;
            }

            DisasterId = d.Id;
        }
    }

    /// <summary>
    /// Turns natural disasters on or off during play and says how often they
    /// come (issue #765): the game's <c>GameSetup.Disasters</c> and
    /// <c>DisasterFrequency</c> (1 = realistic). Those already coming or
    /// striking run their course.
    /// </summary>
    public sealed class SetDisastersCommand : ISimCommand, IValidatedCommand
    {
        public const float MinFrequency = 0.1f, MaxFrequency = 5f;

        public string Validate() => CommandLimits.Range("Frequency", Frequency, MinFrequency, MaxFrequency);

        public readonly bool Natural;
        public readonly float Frequency;

        public SetDisastersCommand(bool natural, float frequency)
        {
            Natural = natural;
            Frequency = frequency;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (Validate() != null) return;
            GameSetup setup = GameSetup.Current;
            setup.Disasters = Natural ? DisasterSetting.On : DisasterSetting.Off;
            setup.DisasterFrequency = Frequency;
            DisasterSession.Configure();
        }
    }

    /// <summary>
    /// Chooses whether a kind of disaster happens in this game and how often
    /// (issue #765, <see cref="DisasterChoices"/>): a percent of its usual
    /// rate, 0 for never (nor brought on by another disaster; set off by hand
    /// in god mode it still happens). Those already coming or striking run
    /// their course.
    /// </summary>
    public sealed class SetDisasterKindCommand : ISimCommand, IValidatedCommand
    {
        public string Validate() => !HazardKinds.IsValid(KindId)
            ? "KindId is not a disaster's id"
            : CommandLimits.Range("Percent", (long)Percent, DisasterChoices.Never, DisasterChoices.Most);

        public readonly string KindId;
        public readonly int Percent;

        public SetDisasterKindCommand(string kindId, int percent)
        {
            KindId = kindId;
            Percent = percent;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (Validate() != null || !DisasterChoices.Offered(DisasterRegistry.Default.Get(KindId))) return;
            GameSetup setup = GameSetup.Current;
            setup.DisasterKinds = DisasterChoices.With(setup.DisasterKinds, KindId, Percent);
            DisasterSession.Configure();
        }
    }

    /// <summary>
    /// Chooses what the city repairs first after a disaster (issue #767,
    /// <see cref="CityDamage.Priority"/>). Public works are a municipal
    /// service: it needs <see cref="Core.Politics.Permissions.ServicesLevel"/>.
    /// </summary>
    public sealed class SetRepairPriorityCommand : ISimCommand, IValidatedCommand
    {
        public readonly RepairPriority First;

        public SetRepairPriorityCommand(RepairPriority first) => First = first;

        public string Validate() => CommandLimits.Range("First", (long)First, (long)RepairPriority.None, (long)RepairPriority.CityHousing);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (Validate() == null) DisasterDamage.City.Priority = First;
        }
    }

    /// <summary>Ends a disaster now, whatever its phase (god mode, a scenario): its kind gets the callbacks it missed.</summary>
    public sealed class EndDisasterCommand : ISimCommand
    {
        public readonly int DisasterId;

        /// <summary>From a scenario or the game itself: no god mode needed.</summary>
        [Net.RulesOnly] public bool Scripted;

        public bool Done { get; private set; }
        public string Reason { get; private set; }

        public EndDisasterCommand(int disasterId) => DisasterId = disasterId;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            DisasterScheduler s = DisasterSession.Scheduler;
            if (s == null)
            {
                Reason = Translations.Mark("No map is open.");
                return;
            }

            DisasterSession.Configure();
            if (!Scripted && !s.Settings.GodMode)
            {
                Reason = Translations.Mark("Disasters can only be set off by hand in god mode.");
                return;
            }

            if (!s.End(DisasterId, WaterworksCommandRules.NowMs(entityManager))) Reason = Translations.Mark("There is no such disaster going on.");
        }
    }
}
