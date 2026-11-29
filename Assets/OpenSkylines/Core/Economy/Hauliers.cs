using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.Economy
{
    /// <summary>One van or lorry of a haulier's fleet (issue #301).</summary>
    public struct HaulVehicle
    {
        public DeliveryVehicle Kind;

        /// <summary>When it is back at the depot from its last job and free for the next, calendar ms.</summary>
        public long FreeAtMs;
    }

    /// <summary>A haulier's fleet and what it has carried since the game started (issue #301).</summary>
    public sealed class HaulierFleet
    {
        internal readonly List<HaulVehicle> Vehicles = new List<HaulVehicle>();

        public int FirmId { get; internal set; }

        public IReadOnlyList<HaulVehicle> Fleet => Vehicles;

        /// <summary>Jobs taken, vehicle loads they took, thousandths of a tonne-km sold (kg-km), and milliseconds shipments waited for their vehicles all together.</summary>
        public long Jobs { get; internal set; }
        public long Loads { get; internal set; }
        public long KgKm { get; internal set; }
        public long WaitMs { get; internal set; }

        public int Count(DeliveryVehicle kind)
        {
            int n = 0;
            foreach (HaulVehicle v in Vehicles)
            {
                if (v.Kind == kind) n++;
            }

            return n;
        }

        /// <summary>Vehicles out on a job (or on their way back) at a calendar time.</summary>
        public int BusyAt(long calendarMs)
        {
            int n = 0;
            foreach (HaulVehicle v in Vehicles)
            {
                if (v.FreeAtMs > calendarMs) n++;
            }

            return n;
        }
    }

    /// <summary>
    /// Hauliers as agents (issue #301): freight firms whose industry has a
    /// fleet (<see cref="IndustryDef.FleetPerWorkerMilli"/>) carry the road
    /// shipments of the city's firms and sell <see cref="HaulageGoodId"/> by
    /// the tonne-km. A road shipment with a firm paying for it goes with the
    /// local haulier that quotes least (its price per thousand tonne-km times
    /// the route, plus handling) at no more than the outside rate, and can
    /// have its vans and lorries at the seller's door within
    /// <see cref="HaulBookingHorizonMs"/>. The haulier's vehicles each do the
    /// job's loads (<see cref="Deliveries.Split"/>) as round trips from its
    /// depot: out to the pickup, loaded to the delivery, back to the depot.
    /// The goods leave when the last vehicle is at the door; until then the
    /// shipment waits, so a busy fleet delays deliveries. When no local
    /// haulier can, outside hauliers carry it at the outside rate and the
    /// money leaves the city (counted as haulage imported, which is room for
    /// a new haulier). Deterministic: straight-line road times at the road
    /// speed of <see cref="DirectFreight"/>; saved with the economy.
    /// </summary>
    public sealed partial class EconomyWorld
    {
        /// <summary>The good hauliers sell, a thousand tonne-km a unit (so a milli-unit is a tonne-km).</summary>
        public const string HaulageGoodId = "haulage";

        /// <summary>Longest a haulier lets a shipment wait for its vehicles before it turns the job down.</summary>
        public const long HaulBookingHorizonMs = 12 * EconomyMath.MsPerHour;

        readonly SortedDictionary<int, HaulierFleet> m_Fleets = new SortedDictionary<int, HaulierFleet>();
        readonly SortedDictionary<(long pickupMs, long id), Shipment> m_WaitingForVehicles = new SortedDictionary<(long, long), Shipment>();
        List<(int vehicle, long freeAtMs)> m_HaulPlan = new List<(int, long)>();
        List<(int vehicle, long freeAtMs)> m_BestHaulPlan = new List<(int, long)>();
        long[] m_FreeScratch = new long[16];

        /// <summary>Road shipments carried by the city's hauliers, and by outside hauliers, since the game started.</summary>
        public long HaulsByLocalHauliers { get; private set; }
        public long HaulsByOutsideHauliers { get; private set; }

        /// <summary>Shipments sold and waiting for a haulier's vehicles to come and collect them.</summary>
        public int ShipmentsWaitingForVehicles => m_WaitingForVehicles.Count;

        /// <summary>The fleet of a haulier, or null (not a haulier, or it has not been offered a job yet).</summary>
        public HaulierFleet FleetOf(int firmId) => m_Fleets.TryGetValue(firmId, out HaulierFleet f) ? f : null;

        /// <summary>Whether a shipment is still waiting for its haulier's vehicles, and until when.</summary>
        public bool IsWaitingForVehicles(long shipmentId, out long pickupMs)
        {
            foreach (KeyValuePair<(long pickupMs, long id), Shipment> kv in m_WaitingForVehicles)
            {
                if (kv.Key.id != shipmentId) continue;
                pickupMs = kv.Key.pickupMs;
                return true;
            }

            pickupMs = 0;
            return false;
        }

        long RoadMs(MapPoint a, MapPoint b) =>
            a.DistanceTo(b) * Tuning.DetourMilli / 1000 * 1000 / DirectFreight.SpeedMps[(int)TransportMode.Road];

        /// <summary>The vehicles a haulier's workers run, by kind: its fleet per worker, rounded, and at least one.</summary>
        public static int[] FleetFor(IndustryDef industry, int workers)
        {
            var target = new int[3];
            if (industry?.FleetPerWorkerMilli == null || workers <= 0) return target;
            int most = 0;
            for (int k = 0; k < 3; k++)
            {
                target[k] = (int)(((long)workers * industry.FleetPerWorkerMilli[k] + 500) / 1000);
                if (industry.FleetPerWorkerMilli[k] > industry.FleetPerWorkerMilli[most]) most = k;
            }

            if (target[0] + target[1] + target[2] == 0) target[most] = 1;
            return target;
        }

        /// <summary>The haulier's fleet, grown or shrunk to what its workers run now (new vehicles are free at once; the last of a kind goes first).</summary>
        HaulierFleet SyncFleet(Firm f)
        {
            if (!m_Fleets.TryGetValue(f.Id, out HaulierFleet fleet))
            {
                fleet = new HaulierFleet { FirmId = f.Id };
                m_Fleets.Add(f.Id, fleet);
            }

            int[] target = FleetFor(f.Industry, f.Workers);
            for (int k = 0; k < 3; k++)
            {
                var kind = (DeliveryVehicle)k;
                int have = fleet.Count(kind);
                for (; have < target[k]; have++) fleet.Vehicles.Add(new HaulVehicle { Kind = kind, FreeAtMs = NowMs });
                for (; have > target[k]; have--) fleet.Vehicles.RemoveAt(fleet.Vehicles.FindLastIndex(v => v.Kind == kind));
            }

            return fleet;
        }

        /// <summary>
        /// When the fleet's vehicles could be at the pickup for all the loads, and
        /// which vehicle takes each (and is then free again); false when no
        /// vehicle of the fleet is big enough for a load. Changes nothing.
        /// </summary>
        bool PlanHaul(HaulierFleet fleet, Firm depot, in Shipment s, List<DeliveryLoad> loads, List<(int, long)> plan, out long pickupMs)
        {
            plan.Clear();
            pickupMs = NowMs;
            int n = fleet.Vehicles.Count;
            if (n == 0) return false;
            if (m_FreeScratch.Length < n) m_FreeScratch = new long[Math.Max(n, m_FreeScratch.Length * 2)];
            for (int v = 0; v < n; v++) m_FreeScratch[v] = fleet.Vehicles[v].FreeAtMs;

            long toPickup = RoadMs(depot.Position, s.From);
            long loadedLeg = DirectFreight.LoadingMs + RoadMs(s.From, s.To);
            long back = RoadMs(s.To, depot.Position);
            foreach (DeliveryLoad load in loads)
            {
                int best = -1;
                long bestStart = 0;
                for (int v = 0; v < n; v++)
                {
                    DeliveryVehicle kind = fleet.Vehicles[v].Kind;
                    if (Deliveries.PayloadKg(kind) < load.MassKg) continue;
                    long start = Math.Max(NowMs, m_FreeScratch[v]);
                    // The first free; on a tie the smallest vehicle that takes the load.
                    if (best < 0 || start < bestStart || start == bestStart && kind < fleet.Vehicles[best].Kind)
                    {
                        best = v;
                        bestStart = start;
                    }
                }

                if (best < 0) return false;
                long pickup = bestStart + toPickup;
                long free = pickup + loadedLeg + back;
                m_FreeScratch[best] = free;
                plan.Add((best, free));
                pickupMs = Math.Max(pickupMs, pickup);
            }

            return true;
        }

        /// <summary>
        /// Finds the haulier for a road shipment a firm pays <paramref name="outsideCharge"/>
        /// of freight for (at the outside rate), books its vehicles and moves the money:
        /// the haulier is paid its quote and the payer gets back what it saved. Returns
        /// true with the time its vehicles are at the door when a local haulier takes it;
        /// false when outside hauliers carry it (or the economy has no haulage good).
        /// </summary>
        bool ArrangeHaulage(in Shipment s, Firm payer, long outsideCharge, out long pickupMs)
        {
            pickupMs = NowMs;
            GoodDef haulage = Catalog.Good(HaulageGoodId);
            if (haulage == null || payer == null) return false;
            int g = haulage.Index;
            long kgKm = EconomyMath.MulDiv(s.MassKg, s.From.DistanceTo(s.To) * Tuning.DetourMilli / 1000, 1000);
            long handling = EconomyMath.MulDiv(Tuning.HandlingCentsPerTonne, s.MassKg, 1000);
            long outsideRate = Tuning.FreightCentsPerTonneKm[(int)TransportMode.Road] * 1000;
            if (m_OfferingDirty) RebuildOffering();

            Firm best = null;
            long bestCharge = 0;
            List<DeliveryLoad> loads = null;
            foreach (Firm h in m_Offering[g])
            {
                if (!h.Industry.IsHaulier || h == payer || h.State != FirmState.Active || h.Workers == 0 || h.WorkPermille == 0) continue;
                // Its price is per thousand tonne-km (a kilogram-kilometre is a millionth of that), and
                // never more than the outside rate; nor is the charge, whatever the rounding.
                if (h.Price[g] > outsideRate) continue;
                long charge = Math.Min(outsideCharge, handling + EconomyMath.MulDiv(kgKm, h.Price[g], 1_000_000));
                if (best != null && charge > bestCharge) continue;
                loads ??= Deliveries.Split(s.MassKg);
                HaulierFleet fleet = SyncFleet(h);
                if (!PlanHaul(fleet, h, s, loads, m_HaulPlan, out long pickup) || pickup - NowMs > HaulBookingHorizonMs) continue;
                // The cheapest; at the same price the one at the door first (then the older firm, by the order of the offers).
                if (best == null || charge < bestCharge || pickup < pickupMs)
                {
                    best = h;
                    bestCharge = charge;
                    pickupMs = pickup;
                    (m_HaulPlan, m_BestHaulPlan) = (m_BestHaulPlan, m_HaulPlan);
                }
            }

            if (best == null)
            {
                // Outside hauliers: the freight leaves the city, and shows as room for a haulier.
                HaulsByOutsideHauliers++;
                m_ThisMonth[g].ImportedMu += kgKm / 1000;
                m_ThisMonth[g].ImportValueCents += outsideCharge;
                m_ThisMonth[g].ImportCents += outsideCharge;
                pickupMs = NowMs;
                return false;
            }

            HaulierFleet booked = m_Fleets[best.Id];
            foreach ((int vehicle, long freeAtMs) in m_BestHaulPlan)
            {
                HaulVehicle v = booked.Vehicles[vehicle];
                v.FreeAtMs = freeAtMs;
                booked.Vehicles[vehicle] = v;
            }

            booked.Jobs++;
            booked.Loads += m_BestHaulPlan.Count;
            booked.KgKm += kgKm;
            booked.WaitMs += pickupMs - NowMs;
            HaulsByLocalHauliers++;

            long saved = outsideCharge - bestCharge;
            payer.Cash += saved;
            payer.ThisMonth.Freight -= saved;
            best.Cash += bestCharge;
            best.ThisMonth.Sales += bestCharge;
            long tkm = kgKm / 1000;
            best.SoldToday[g] += tkm;
            best.Stock[g] = Math.Max(0, best.Stock[g] - tkm);
            m_ThisMonth[g].ConsumedMu += tkm;
            m_ThisMonth[g].PriceSumCents += best.Price[g];
            m_ThisMonth[g].PriceCount++;
            return true;
        }

        /// <summary>
        /// Whether a shipment whose vehicles are at the door at <paramref name="pickupMs"/> leaves
        /// in the economy's hour that starts now: the vehicles are there before the half hour.
        /// </summary>
        bool CollectedThisHour(long pickupMs) => pickupMs < NowMs + EconomyMath.MsPerHour / 2;

        /// <summary>Holds a shipment until its haulier's vehicles are at the door, unless that is this hour.</summary>
        bool WaitForVehicles(in Shipment s, long pickupMs)
        {
            if (CollectedThisHour(pickupMs)) return false;
            m_WaitingForVehicles.Add((pickupMs, s.Id), s);
            return true;
        }

        /// <summary>Each hour: shipments whose vehicles are at the door this hour leave, in pickup order.</summary>
        void DispatchCollectedHauls()
        {
            while (m_WaitingForVehicles.Count > 0)
            {
                KeyValuePair<(long pickupMs, long id), Shipment> first = Min(m_WaitingForVehicles);
                if (!CollectedThisHour(first.Key.pickupMs)) break;
                m_WaitingForVehicles.Remove(first.Key);
                Shipment s = first.Value;
                s.DispatchedMs = NowMs;
                if (m_InTransit.ContainsKey(s.Id)) m_InTransit[s.Id] = s;
                Services.Freight.Dispatch(s);
            }
        }

        static KeyValuePair<(long, long), Shipment> Min(SortedDictionary<(long, long), Shipment> d)
        {
            foreach (KeyValuePair<(long, long), Shipment> kv in d) return kv;
            throw new InvalidOperationException();
        }

        // ---------------- Saving (economy save version 11) ----------------

        void WriteHauliers(BinaryWriter w)
        {
            w.Write(HaulsByLocalHauliers);
            w.Write(HaulsByOutsideHauliers);
            w.Write(m_Fleets.Count);
            foreach (HaulierFleet f in m_Fleets.Values)
            {
                w.Write(f.FirmId);
                w.Write(f.Jobs);
                w.Write(f.Loads);
                w.Write(f.KgKm);
                w.Write(f.WaitMs);
                w.Write(f.Vehicles.Count);
                foreach (HaulVehicle v in f.Vehicles)
                {
                    w.Write((byte)v.Kind);
                    w.Write(v.FreeAtMs);
                }
            }

            w.Write(m_WaitingForVehicles.Count);
            foreach (KeyValuePair<(long pickupMs, long id), Shipment> kv in m_WaitingForVehicles)
            {
                w.Write(kv.Key.pickupMs);
                WriteShipment(w, kv.Value);
            }
        }

        void ReadHauliers(BinaryReader r)
        {
            ClearHauliers();
            HaulsByLocalHauliers = r.ReadInt64();
            HaulsByOutsideHauliers = r.ReadInt64();
            int fleets = r.ReadInt32();
            for (int i = 0; i < fleets; i++)
            {
                var f = new HaulierFleet
                {
                    FirmId = r.ReadInt32(),
                    Jobs = r.ReadInt64(),
                    Loads = r.ReadInt64(),
                    KgKm = r.ReadInt64(),
                    WaitMs = r.ReadInt64(),
                };
                int vehicles = r.ReadInt32();
                for (int v = 0; v < vehicles; v++)
                {
                    var kind = (DeliveryVehicle)r.ReadByte();
                    f.Vehicles.Add(new HaulVehicle { Kind = kind, FreeAtMs = r.ReadInt64() });
                }

                m_Fleets[f.FirmId] = f;
            }

            int waiting = r.ReadInt32();
            for (int i = 0; i < waiting; i++)
            {
                long pickup = r.ReadInt64();
                Shipment s = ReadShipment(r);
                m_WaitingForVehicles[(pickup, s.Id)] = s;
            }
        }

        /// <summary>Saves from before hauliers (economy version 10 and older): no fleets yet, nothing waiting.</summary>
        void ClearHauliers()
        {
            m_Fleets.Clear();
            m_WaitingForVehicles.Clear();
            HaulsByLocalHauliers = 0;
            HaulsByOutsideHauliers = 0;
        }
    }
}
