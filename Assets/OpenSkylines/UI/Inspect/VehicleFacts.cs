using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.UI
{
    /// <summary>What kind of vehicle the vehicle inspect panel shows.</summary>
    public enum VehicleKind : byte
    {
        Car,
        ElectricCar,
        Bicycle,
        Van,
        Lorry,
        ArticulatedLorry,
        Bus,
        Trolleybus,
        Coach,
        Tram,
        Train,
    }

    /// <summary>
    /// What the vehicle inspect panel says, Unity-free so it can be tested: the
    /// vehicle's kind, its speed against the limit, why it stands, how full it
    /// is, its battery, its cargo, and where a line's vehicle goes next. Also
    /// how a vehicle is kept as an <see cref="InspectTarget"/> id: a traffic
    /// agent by its id (a car, a delivery, a bicycle), a line's vehicle by its
    /// line and run (it leaves the traffic at every stop, and its next leg is a
    /// new agent). Every text is English marked for translation.
    /// </summary>
    public static class VehicleFacts
    {
        const int RunBits = 20;
        const long RunMask = (1L << RunBits) - 1;

        /// <summary>The target id of a vehicle of line <paramref name="line"/>, run <paramref name="run"/> (below zero).</summary>
        public static long RunTarget(int line, int run) => -1L - (((long)line << RunBits) | ((long)run & RunMask));

        /// <summary>Whether a target id is a line's vehicle (else a traffic agent's id).</summary>
        public static bool IsRun(long id) => id < 0;

        /// <summary>The line and run of a <see cref="RunTarget"/> id.</summary>
        public static (int line, int run) RunOf(long id)
        {
            long v = -1L - id;
            return ((int)(v >> RunBits), (int)(v & RunMask));
        }

        public static string Name(VehicleKind kind) => kind switch
        {
            VehicleKind.ElectricCar => Translations.Mark("Electric car"),
            VehicleKind.Bicycle => Translations.Mark("Bicycle"),
            VehicleKind.Van => Translations.Mark("Delivery van"),
            VehicleKind.Lorry => Translations.Mark("Lorry"),
            VehicleKind.ArticulatedLorry => Translations.Mark("Articulated lorry"),
            VehicleKind.Bus => Translations.Mark("Bus"),
            VehicleKind.Trolleybus => Translations.Mark("Trolleybus"),
            VehicleKind.Coach => Translations.Mark("Coach"),
            VehicleKind.Tram => Translations.Mark("Tram"),
            VehicleKind.Train => Translations.Mark("Train"),
            _ => Translations.Mark("Car"),
        };

        public static VehicleKind OfDelivery(DeliveryVehicle vehicle) => vehicle switch
        {
            DeliveryVehicle.Van => VehicleKind.Van,
            DeliveryVehicle.RigidLorry => VehicleKind.Lorry,
            _ => VehicleKind.ArticulatedLorry,
        };

        public static VehicleKind OfTransit(TransitMode mode) => mode switch
        {
            TransitMode.Trolleybus => VehicleKind.Trolleybus,
            TransitMode.Coach => VehicleKind.Coach,
            TransitMode.Tram or TransitMode.LightRail => VehicleKind.Tram,
            TransitMode.Metro or TransitMode.CommuterRail or TransitMode.HeavyRail or TransitMode.HighSpeedRail or TransitMode.Freight => VehicleKind.Train,
            _ => VehicleKind.Bus,
        };

        /// <summary>Below this, metres per second, a vehicle counts as standing.</summary>
        public const float Standing = 0.3f;

        /// <summary>
        /// How its speed reads against the limit where it is: over it (by more
        /// than a little, km/h rounding aside) is bad, crawling well under it
        /// in traffic a warning, anything else normal. Metres per second.
        /// </summary>
        public static FactTone SpeedTone(float speed, float limit)
        {
            if (limit <= 0f) return FactTone.Normal;
            if (speed > limit * 1.05f + 0.5f) return FactTone.Bad;
            if (speed >= Standing && speed < limit * 0.3f) return FactTone.Warning;
            return FactTone.Normal;
        }

        /// <summary>
        /// Why a vehicle stands at a junction, by the traffic's wait reason
        /// (none, signal, give way, stop sign, conflict, no room, barrier);
        /// null when it is not held there.
        /// </summary>
        public static string Waiting(int reason) => reason switch
        {
            1 => Translations.Mark("Waiting at a red light"),
            2 => Translations.Mark("Giving way"),
            3 => Translations.Mark("Stopped at a stop sign"),
            4 => Translations.Mark("Waiting for crossing traffic"),
            5 => Translations.Mark("Waiting: no room beyond the junction"),
            6 => Translations.Mark("Waiting at a level crossing"),
            _ => null,
        };

        /// <summary>How full a line's vehicle is: seated is good, standing normal, near its capacity a warning, full bad.</summary>
        public static FactTone LoadTone(int passengers, int seats, int capacity)
        {
            if (capacity > 0 && passengers >= capacity) return FactTone.Bad;
            if (capacity > 0 && passengers * 10 >= capacity * 9) return FactTone.Warning;
            return passengers <= seats ? FactTone.Good : FactTone.Normal;
        }

        /// <summary>A battery's charge, per mille: under 15% is bad, under 30% a warning.</summary>
        public static FactTone BatteryTone(int permille) =>
            permille < 150 ? FactTone.Bad : permille < 300 ? FactTone.Warning : FactTone.Normal;

        /// <summary>The kind of load, when the goods themselves are not known.</summary>
        public static string Cargo(CargoClass cargo) => cargo switch
        {
            CargoClass.Bulk => Translations.Mark("Bulk goods"),
            CargoClass.Liquid => Translations.Mark("Liquids"),
            CargoClass.Gas => Translations.Mark("Gas"),
            CargoClass.Refrigerated => Translations.Mark("Chilled goods"),
            CargoClass.Vehicles => Translations.Mark("Vehicles"),
            CargoClass.None => Translations.Mark("Nothing"),
            _ => Translations.Mark("Pallets and parcels"),
        };

        /// <summary>
        /// The place in the round a line's vehicle calls at next: the one after
        /// the place it is at or last left (<paramref name="at"/>, -1 at the
        /// depot, so the first), round the loop.
        /// </summary>
        public static int NextPlace(int at, int count) => count <= 0 ? -1 : at < 0 ? 0 : (at + 1) % count;

        /// <summary>
        /// The terminus a line's vehicle heads for from the place it calls at
        /// next: the first terminus at or after it, round the loop; -1 without one.
        /// </summary>
        public static int Towards(int next, int count, IReadOnlyList<int> termini)
        {
            if (count <= 0 || next < 0 || termini == null || termini.Count == 0) return -1;
            for (int k = 0; k < count; k++)
            {
                int place = (next + k) % count;
                foreach (int t in termini)
                {
                    if (t == place) return place;
                }
            }

            return -1;
        }

        /// <summary>
        /// The number the player knows a stop by (its place in the line's
        /// outbound stops, else in the return ones, from 1), or 0 when it is in neither.
        /// </summary>
        public static int StopNumber(long key, IReadOnlyList<long> outbound, IReadOnlyList<long> back)
        {
            for (int i = 0; i < (outbound?.Count ?? 0); i++)
            {
                if (outbound[i] == key) return i + 1;
            }

            for (int i = 0; i < (back?.Count ?? 0); i++)
            {
                if (back[i] == key) return (outbound?.Count ?? 0) + i + 1;
            }

            return 0;
        }
    }
}
