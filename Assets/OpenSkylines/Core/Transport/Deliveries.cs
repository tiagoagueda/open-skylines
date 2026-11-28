using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Transport
{
    /// <summary>The vehicles goods go by on roads, smallest first.</summary>
    public enum DeliveryVehicle : byte
    {
        /// <summary>A 3.5 t panel van: parcels, shops, trades (1.4 t payload).</summary>
        Van,
        /// <summary>An 18 t two-axle box lorry for city deliveries (9 t).</summary>
        RigidLorry,
        /// <summary>A 40 t tractor and semi-trailer (25 t).</summary>
        ArticulatedLorry,
    }

    /// <summary>Where a vehicle stands to load or unload.</summary>
    public enum BayKind : byte
    {
        /// <summary>No bay: a loading zone at the kerb, or double-parked in the street; goods go by hand trolley.</summary>
        Kerbside,
        /// <summary>A yard or lay-by off the street, with a pallet truck.</summary>
        Yard,
        /// <summary>A raised loading dock with a forklift (warehouses, factories, supermarkets).</summary>
        Dock,
    }

    /// <summary>One vehicle of a shipment and its share of the goods.</summary>
    public struct DeliveryLoad
    {
        public DeliveryVehicle Vehicle;
        public long MassKg;
    }

    /// <summary>
    /// How goods are loaded and unloaded: the vehicles a shipment needs, the
    /// bays a building has, and how long a vehicle stands at one. Rates are
    /// typical handling rates of European logistics: about 100 kg a minute by
    /// hand trolley at the kerb, 400 with a pallet truck, 1.5 t with a forklift
    /// at a dock; bulk tips and liquids pump whatever the bay.
    /// </summary>
    public static class Deliveries
    {
        public static long PayloadKg(DeliveryVehicle v) => v switch
        {
            DeliveryVehicle.Van => 1_400,
            DeliveryVehicle.RigidLorry => 9_000,
            _ => 25_000,
        };

        /// <summary>The model in core.europe-vehicles.</summary>
        public static string AssetId(DeliveryVehicle v) => "core.europe-vehicles/" + v switch
        {
            DeliveryVehicle.Van => "panel-van",
            DeliveryVehicle.RigidLorry => "rigid-lorry",
            _ => "articulated-lorry",
        };

        /// <summary>Vehicle length, metres, for queues at the kerb.</summary>
        public static float LengthMetres(DeliveryVehicle v) => v switch
        {
            DeliveryVehicle.Van => 6f,
            DeliveryVehicle.RigidLorry => 10f,
            _ => 16.5f,
        };

        /// <summary>
        /// The vehicles a shipment goes in: full articulated lorries while
        /// the goods fill them, then the smallest vehicle that takes the rest.
        /// Anything goes in at least one vehicle.
        /// </summary>
        public static List<DeliveryLoad> Split(long massKg)
        {
            var loads = new List<DeliveryLoad>();
            long left = Math.Max(1, massKg);
            long artic = PayloadKg(DeliveryVehicle.ArticulatedLorry);
            while (left > artic)
            {
                loads.Add(new DeliveryLoad { Vehicle = DeliveryVehicle.ArticulatedLorry, MassKg = artic });
                left -= artic;
            }

            DeliveryVehicle last = left <= PayloadKg(DeliveryVehicle.Van) ? DeliveryVehicle.Van
                : left <= PayloadKg(DeliveryVehicle.RigidLorry) ? DeliveryVehicle.RigidLorry
                : DeliveryVehicle.ArticulatedLorry;
            loads.Add(new DeliveryLoad { Vehicle = last, MassKg = left });
            return loads;
        }

        /// <summary>
        /// The vehicles a shipment goes in where lorries may not drive (a heavy-traffic ban, issue
        /// #167): vans only, full while the goods fill them, the rest in one more.
        /// </summary>
        public static List<DeliveryLoad> SplitInVans(long massKg)
        {
            var loads = new List<DeliveryLoad>();
            long left = Math.Max(1, massKg);
            long van = PayloadKg(DeliveryVehicle.Van);
            while (left > van)
            {
                loads.Add(new DeliveryLoad { Vehicle = DeliveryVehicle.Van, MassKg = van });
                left -= van;
            }

            loads.Add(new DeliveryLoad { Vehicle = DeliveryVehicle.Van, MassKg = left });
            return loads;
        }

        /// <summary>Kilograms a minute moved on or off at a bay.</summary>
        public static float RateKgPerMinute(CargoClass cargo, BayKind bay)
        {
            switch (cargo)
            {
                case CargoClass.Bulk:
                    return bay == BayKind.Kerbside ? 1_000f : 5_000f;
                case CargoClass.Liquid:
                case CargoClass.Gas:
                    return 1_000f;
                case CargoClass.Vehicles:
                    return 300f;
            }

            float rate = bay switch
            {
                BayKind.Dock => 1_500f,
                BayKind.Yard => 400f,
                _ => 100f,
            };
            return cargo == CargoClass.Refrigerated ? rate * 0.8f : rate;
        }

        /// <summary>Minutes to pull in, open up, do the paperwork and pull out, before any goods move.</summary>
        public static float SetupMinutes(DeliveryVehicle v) => v switch
        {
            DeliveryVehicle.Van => 3f,
            DeliveryVehicle.RigidLorry => 6f,
            _ => 10f,
        };

        /// <summary>Seconds a vehicle stands at a bay to load or unload its goods.</summary>
        public static float HandlingSeconds(DeliveryLoad load, CargoClass cargo, BayKind bay) =>
            (SetupMinutes(load.Vehicle) + load.MassKg / RateKgPerMinute(cargo, bay)) * 60f;

        /// <summary>
        /// Whether a vehicle loads or unloads standing in the traffic lane, blocking it (issue #182):
        /// at the kerb with no loading bay near (it stops at the frontage), or double-parked by a
        /// loading zone whose bays are all taken. Yards, docks and a free loading bay keep it out
        /// of the traffic.
        /// </summary>
        public static bool StandsInLane(BayKind bay, bool atLoadingZone, bool doubleParked) =>
            bay == BayKind.Kerbside && (!atLoadingZone || doubleParked);

        /// <summary>
        /// The bays a firm's premises have, by what it does and its floor area:
        /// producers a dock per 2 000 m² (at least one), shops a yard per
        /// 2 500 m² (small shops none: they unload at the kerb), offices and
        /// services none.
        /// </summary>
        public static (BayKind kind, int count) BaysFor(IndustryKind kind, int floorAreaM2)
        {
            switch (kind)
            {
                case IndustryKind.Producer:
                    return (BayKind.Dock, Math.Max(1, floorAreaM2 / 2_000));
                case IndustryKind.Retail:
                    int yards = floorAreaM2 / 2_500;
                    return yards > 0 ? (BayKind.Yard, yards) : (BayKind.Kerbside, 1);
                default:
                    return (BayKind.Kerbside, 1);
            }
        }
    }

    /// <summary>
    /// The bays of one site and when each is free, so vehicles arriving
    /// together queue: a vehicle takes the bay that frees first and starts
    /// when it does. Kerbside sites have one loading zone; vehicles that find
    /// it busy double-park instead of waiting (counted; they stand in the traffic
    /// lane while they load, issue #182, <see cref="Deliveries.StandsInLane"/>).
    /// Times are movement-clock ticks.
    /// </summary>
    public sealed class BaySchedule
    {
        readonly ulong[] m_FreeAt;

        public BayKind Kind { get; }
        public int Bays => m_FreeAt.Length;

        /// <summary>Tick a bay is free from (saved with the game).</summary>
        public ulong FreeAt(int bay) => m_FreeAt[bay];

        /// <summary>Sets when a bay is free again, for a loaded game.</summary>
        public void SetFreeAt(int bay, ulong tick) => m_FreeAt[bay] = tick;

        public BaySchedule(BayKind kind, int bays)
        {
            Kind = kind;
            m_FreeAt = new ulong[Math.Max(1, bays)];
        }

        /// <summary>
        /// Books a bay for a vehicle that arrives at <paramref name="arrive"/> and
        /// needs <paramref name="durationTicks"/>. Returns the tick it is done;
        /// <paramref name="waited"/> is how long it queued and
        /// <paramref name="doubleParked"/> whether it stood in the street.
        /// </summary>
        public ulong Book(ulong arrive, ulong durationTicks, out ulong waited, out bool doubleParked) =>
            Book(arrive, durationTicks, out waited, out doubleParked, out _);

        /// <summary>As <see cref="Book(ulong, ulong, out ulong, out bool)"/>, with what it took, for <see cref="Cancel"/>.</summary>
        public ulong Book(ulong arrive, ulong durationTicks, out ulong waited, out bool doubleParked, out BayBooking booking)
        {
            booking = BayBooking.None;
            int best = 0;
            for (int i = 1; i < m_FreeAt.Length; i++)
            {
                if (m_FreeAt[i] < m_FreeAt[best])
                {
                    best = i;
                }
            }

            doubleParked = false;
            ulong start = Math.Max(arrive, m_FreeAt[best]);
            if (Kind == BayKind.Kerbside && start > arrive)
            {
                // The loading zone is taken: they stop in the street rather than wait.
                doubleParked = true;
                waited = 0;
                return arrive + durationTicks;
            }

            waited = start - arrive;
            booking = new BayBooking(best, m_FreeAt[best], start + durationTicks);
            m_FreeAt[best] = start + durationTicks;
            return m_FreeAt[best];
        }

        /// <summary>
        /// Gives back a booking for a vehicle that does not come after all (it could not set
        /// off), so the vehicles after it are not kept waiting for it (#541). Only while no
        /// later booking took the bay; returns whether it was given back.
        /// </summary>
        public bool Cancel(in BayBooking booking)
        {
            if (booking.Bay < 0 || booking.Bay >= m_FreeAt.Length || m_FreeAt[booking.Bay] != booking.FreeAt)
            {
                return false;
            }

            m_FreeAt[booking.Bay] = booking.WasFreeAt;
            return true;
        }
    }

    /// <summary>A bay booked by <see cref="BaySchedule.Book(ulong, ulong, out ulong, out bool, out BayBooking)"/>: the bay (-1: none, the vehicle stood in the street), when it was free before and when after.</summary>
    public readonly struct BayBooking
    {
        public readonly int Bay;
        public readonly ulong WasFreeAt;
        public readonly ulong FreeAt;

        public BayBooking(int bay, ulong wasFreeAt, ulong freeAt)
        {
            Bay = bay;
            WasFreeAt = wasFreeAt;
            FreeAt = freeAt;
        }

        public static BayBooking None => new BayBooking(-1, 0, 0);
    }
}
