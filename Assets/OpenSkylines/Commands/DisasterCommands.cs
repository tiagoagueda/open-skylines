using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Localization;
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
