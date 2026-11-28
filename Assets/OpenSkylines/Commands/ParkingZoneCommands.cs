using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Transport;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// A district's on-street parking rules (issue #183; docs/design/TRAFFIC.md,
    /// "Parking rules by zone"): the hourly charge on its kerbs (or the city's),
    /// a time limit, a residents' permit scheme and the permit's yearly price.
    /// <see cref="ParkingZoneRules.Default"/> takes the rules away. Needs
    /// <c>roads.traffic</c>, like junctions and tolls. Once policies exist
    /// (issue #318) an enacted parking policy issues this.
    /// </summary>
    public sealed class SetDistrictParkingCommand : ISimCommand
    {
        public readonly byte District;
        public readonly ParkingZoneRules Rules;

        /// <summary>Why it was refused (English, marked for translation), or null once applied.</summary>
        public string Refusal { get; private set; } = Translations.Mark("Not applied yet.");

        public SetDistrictParkingCommand(byte district, ParkingZoneRules rules)
        {
            District = district;
            Rules = rules;
        }

        public SetDistrictParkingCommand(byte district, long feePerHourCents, int maxStayMinutes, ParkingPermits permits, long permitCentsPerYear = 0)
            : this(district, new ParkingZoneRules(feePerHourCents, maxStayMinutes, permits, permitCentsPerYear))
        {
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap || !MapSession.Current.Districts.Contains(District))
            {
                Refusal = Translations.Mark("There is no such district.");
                return;
            }

            string check = Rules.Check();
            if (check != null)
            {
                Refusal = check;
                return;
            }

            ParkingTraffic parking = TransportSystem.Of(entityManager.World)?.Parking;
            if (parking == null)
            {
                Refusal = Translations.Mark("No parking yet.");
                return;
            }

            parking.Zones.Set(District, Rules);
            Refusal = null;
        }
    }
}
