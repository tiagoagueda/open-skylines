using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Simulation.People;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Orders an area evacuated (issue #358, <see cref="EvacuationLedger"/>):
    /// the households living within <see cref="RadiusM"/> of the point leave
    /// for the nearest shelter with room, else out of town, over the next
    /// hour and a half; most go, some stay. For <see cref="Hours"/> hours
    /// (0: until lifted). The mayor's power as head of the municipal civil
    /// protection: <see cref="Core.Politics.Permissions.ServicesLevel"/>.
    /// </summary>
    public sealed class OrderEvacuationCommand : ISimCommand
    {
        /// <summary>Most hours an order runs before it lifts by itself (a month).</summary>
        public const int MaxHours = 24 * 31;

        public readonly float X, Z, RadiusM;
        public readonly int Hours;

        /// <summary>Why, in English (translated when shown); empty for none.</summary>
        public readonly string Why;

        public bool Done { get; private set; }

        /// <summary>Why it was refused, marked for translation; null when it was not.</summary>
        public string Reason { get; private set; }

        /// <summary>The zone ordered, once applied; -1 when refused.</summary>
        public int ZoneId { get; private set; } = -1;

        public OrderEvacuationCommand(float x, float z, float radiusM, int hours = 0, string why = null)
        {
            X = x;
            Z = z;
            RadiusM = radiusM;
            Hours = hours;
            Why = why ?? string.Empty;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            EvacuationLedger ledger = EvacuationSystem.Of(entityManager.World);
            if (ledger == null)
            {
                Reason = Translations.Mark("There is nobody to evacuate in this game.");
                return;
            }

            if (!(RadiusM >= 1f) || RadiusM > 50_000f || float.IsNaN(X) || float.IsNaN(Z))
            {
                Reason = Translations.Mark("An evacuation zone reaches 1 m to 50 km from its centre.");
                return;
            }

            if (Hours < 0 || Hours > MaxHours)
            {
                Reason = Translations.Mark("An evacuation order runs for up to a month, or until it is lifted.");
                return;
            }

            long now = Now(entityManager);
            var zone = new EvacuationZone
            {
                Reason = Why,
                Source = EvacuationSource.Order,
                UntilMs = Hours > 0 ? now + Hours * Core.Calendar.GameCalendar.MsPerHour : 0,
            };
            zone.Circles.Add(new EvacuationCircle(X, Z, RadiusM));
            ZoneId = ledger.Order(zone, now);
        }

        internal static long Now(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<SimClock>().CalendarMs : 0;
        }
    }

    /// <summary>
    /// Lifts an evacuation order (issue #358): its households go home over
    /// the next three hours. Also one a warning ordered (it is not ordered
    /// again for that warning). <see cref="Core.Politics.Permissions.ServicesLevel"/>.
    /// </summary>
    public sealed class LiftEvacuationCommand : ISimCommand
    {
        public readonly int ZoneId;

        public bool Done { get; private set; }
        public string Reason { get; private set; }

        public LiftEvacuationCommand(int zoneId) => ZoneId = zoneId;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            EvacuationLedger ledger = EvacuationSystem.Of(entityManager.World);
            if (ledger == null || !ledger.Lift(ZoneId, OrderEvacuationCommand.Now(entityManager)))
            {
                Reason = Translations.Mark("No evacuation order in force with that number.");
            }
        }
    }
}
