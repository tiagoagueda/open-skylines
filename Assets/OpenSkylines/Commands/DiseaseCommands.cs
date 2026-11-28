using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Starts or ends a flu vaccination campaign (issue #290): 15 points more
    /// of every age take the vaccine (<see cref="DiseaseRules.VaccineUptakePercent"/>)
    /// from the next morning. It belongs to whoever runs the family doctors
    /// (category <c>health</c>): <c>services.level</c>, or <c>state.services</c>
    /// where the state runs them. Refused, with <see cref="Reason"/>, where the
    /// state runs them and the player is not in god mode.
    /// </summary>
    public sealed class SetVaccinationCampaignCommand : ISimCommand, IGovernedCommand
    {
        public readonly bool On;

        public bool Done { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public SetVaccinationCampaignCommand(bool on) => On = on;

        public string Permission => ServiceOwnership.LevelPermission(HealthRules.ClinicCategory);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Epidemics epidemics = DiseaseSystem.Of(entityManager.World);
            if (epidemics == null)
            {
                Reason = Translations.Mark("There is no such public service.");
                return;
            }

            if (!ServiceOwnership.PlayerRuns(HealthRules.ClinicCategory))
            {
                Reason = Translations.Mark("The state runs this service.");
                return;
            }

            epidemics.Campaign = On;
            Done = true;
        }
    }

    /// <summary>
    /// Sets the city's response to epidemics (issue #353,
    /// <see cref="EpidemicResponse"/>): public health advice, shutting the
    /// schools, a lockdown; from the next morning, for every disease. Like the
    /// vaccination campaign it belongs to whoever runs the family doctors
    /// (<c>services.level</c>, or <c>state.services</c> where the state runs
    /// them), and is refused, with <see cref="Reason"/>, where the state runs
    /// them and the player is not in god mode.
    /// </summary>
    public sealed class SetEpidemicResponseCommand : ISimCommand, IGovernedCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Response", (long)Response, (long)EpidemicResponse.None, (long)EpidemicResponse.Lockdown);

        public readonly EpidemicResponse Response;

        public bool Done { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public SetEpidemicResponseCommand(EpidemicResponse response) =>
            Response = (EpidemicResponse)math.clamp((int)response, (int)EpidemicResponse.None, (int)EpidemicResponse.Lockdown);

        public string Permission => ServiceOwnership.LevelPermission(HealthRules.ClinicCategory);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Epidemics epidemics = DiseaseSystem.Of(entityManager.World);
            if (epidemics == null)
            {
                Reason = Translations.Mark("There is no such public service.");
                return;
            }

            if (!ServiceOwnership.PlayerRuns(HealthRules.ClinicCategory))
            {
                Reason = Translations.Mark("The state runs this service.");
                return;
            }

            epidemics.Response = Response;
            Done = true;
        }
    }

    /// <summary>
    /// Reports an epidemic of a chosen type and severity (issue #353,
    /// <see cref="EpidemicLog.Start"/>): it reaches the city after
    /// <see cref="WarningDays"/> (-1: 10 to 20). The console's and the
    /// scenario's, like <see cref="SeedOutbreakCommand"/>: needs no office.
    /// The disaster scheduler's own (<c>disaster epidemic</c>, natural or in
    /// god mode) goes through <c>EpidemicDisaster</c> instead.
    /// </summary>
    public sealed class StartEpidemicCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.First(Severity == EpidemicRules.Clamp(Severity) ? null : "Severity is out of range", CommandLimits.Range("WarningDays", WarningDays, -1, 365));

        public readonly EpidemicType Type;
        public readonly int Severity;
        public readonly int WarningDays;

        /// <summary>The epidemic's number once applied, else 0.</summary>
        public int Number { get; private set; }

        public StartEpidemicCommand(EpidemicType type, int severity, int warningDays = -1)
        {
            Type = type;
            Severity = EpidemicRules.Clamp(severity);
            WarningDays = math.clamp(warningDays, -1, 365);
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Epidemics epidemics = DiseaseSystem.Of(entityManager.World);
            if (epidemics == null) return;
            using EntityQuery q = entityManager.CreateEntityQuery(typeof(OpenSkylines.Core.SimClock));
            if (q.CalculateEntityCount() != 1) return;
            OpenSkylines.Core.SimClock clock = q.GetSingleton<OpenSkylines.Core.SimClock>();
            Number = epidemics.Outbreaks.Start(epidemics, Type, Severity, (int)clock.DayNumber, clock.WorldSeed, WarningDays).Number;
        }
    }

    /// <summary>
    /// Brings cases of a disease into the neighbourhood of a point (issue #290,
    /// <see cref="Epidemics.Seed(Pathogen, float, float, int)"/>): the console's
    /// test, the scenario's, and the way the epidemic disaster (#M9) starts.
    /// <see cref="Pathogen"/> names one the city knows (<c>flu</c>, <c>gastro</c>)
    /// or brings a new one. Needs no office.
    /// </summary>
    public sealed class SeedOutbreakCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("People", People, 0, MaxPeople);

        /// <summary>Most cases brought in at once.</summary>
        public const int MaxPeople = 100_000;

        public readonly string PathogenId;
        public readonly Pathogen Pathogen;
        public readonly float2 At;
        public readonly int People;

        public bool Done { get; private set; }

        /// <summary>Cases of a disease the city knows.</summary>
        public SeedOutbreakCommand(string pathogenId, float2 at, int people)
        {
            PathogenId = pathogenId;
            At = at;
            People = math.clamp(people, 0, MaxPeople);
        }

        /// <summary>Cases of a disease of its own (an epidemic's).</summary>
        public SeedOutbreakCommand(Pathogen pathogen, float2 at, int people)
            : this(pathogen?.Id, at, people)
        {
            Pathogen = pathogen;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Epidemics epidemics = DiseaseSystem.Of(entityManager.World);
            Pathogen pathogen = Pathogen ?? epidemics?.Find(PathogenId);
            if (epidemics == null || pathogen == null || People <= 0) return;
            epidemics.Seed(pathogen, At.x, At.y, People);
            Done = true;
        }
    }
}
