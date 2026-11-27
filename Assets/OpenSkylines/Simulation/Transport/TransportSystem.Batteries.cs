using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Battery buses (issue #189): their charge runs down with the distance
    /// they run (more in the cold and the heat), they charge on their depot's
    /// plugs while they stand there (as spares, overnight when their line does
    /// not run, or held to charge) and under the pantograph of a terminus with
    /// a fast charger (<see cref="TransportFacilityType.ChargerKw"/>) while
    /// they lay over; the depots and chargers draw what they charge from the
    /// power network (<see cref="TractionPower"/>), and charge only while it
    /// feeds them. A bus in service that runs low is taken off its line and
    /// a spare takes its runs (<see cref="TransitFleet.StepBatteries"/>). See
    /// docs/TRANSIT.md "Battery buses".
    /// </summary>
    public sealed partial class TransportSystem
    {
        /// <summary>Stops with an opportunity charger, by key: the facility and its charger's watts. Found when the lines are built.</summary>
        readonly Dictionary<long, (Entity stop, long watts)> m_ChargerStops = new Dictionary<long, (Entity, long)>();

        readonly List<(int vehicle, long stop, long seconds)> m_Layovers = new List<(int, long, long)>();
        readonly Dictionary<int, (bool running, bool powered)> m_BatteryLines = new Dictionary<int, (bool, bool)>();
        readonly List<FleetEvent> m_BatteryEvents = new List<FleetEvent>();

        /// <summary>The calendar day each line last had news of a bus taken off to charge (once a day a line at most; news only, not saved).</summary>
        readonly Dictionary<int, long> m_HeldNews = new Dictionary<int, long>();

        /// <summary>The stops with an opportunity charger among the facilities (in their order).</summary>
        void FindChargers(Dictionary<Entity, long> keys)
        {
            m_ChargerStops.Clear();
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(EntityManager))
            {
                TransportFacilityType type = TransportCatalog.Type(f.Type.ToString());
                if (type != null && type.ChargerKw > 0 && type.IsStop && keys.TryGetValue(e, out long key))
                {
                    m_ChargerStops[key] = (e, type.ChargerKw * 1000L);
                }
            }
        }

        /// <summary>What a kilometre costs battery buses in today's weather, thousandths of a mild day's.</summary>
        int ClimatePermille()
        {
            using EntityQuery query = EntityManager.CreateEntityQuery(typeof(WeatherNow));
            return query.TryGetSingleton(out WeatherNow now) ? BusBatteries.ClimatePermille(now.State.Temperature) : BusBatteries.MildPermille;
        }

        /// <summary>
        /// Charges the buses that pulled in at a terminus with a powered
        /// charger for their layover, and (once a calendar minute) every battery
        /// bus at its depot. Returns whether a bus was taken off the road or
        /// came back, so the lines need their vehicles again.
        /// </summary>
        bool KeepBatteries(long calendarMs)
        {
            m_Layovers.Clear();
            Buses.TakeLayovers(m_Layovers);
            foreach ((int vehicle, long stop, long seconds) in m_Layovers)
            {
                if (m_ChargerStops.TryGetValue(stop, out (Entity stop, long watts) c) && TractionPower.IsPowered(c.stop))
                {
                    Fleet.ChargeAt(vehicle, c.watts, seconds);
                }
            }

            bool due = Fleet.LastChargeMs == long.MinValue || calendarMs < Fleet.LastChargeMs || calendarMs - Fleet.LastChargeMs >= TransitFleet.ChargeStepMs;
            if (!due || Fleet.Vehicles.Count == 0)
            {
                return false;
            }

            // Each line: whether it runs now (else its buses stand at the depot), and whether its depot has power.
            EntityManager em = EntityManager;
            m_BatteryLines.Clear();
            bool anyPowered = false;
            foreach ((Entity _, BusLine line) in TransportEditor.Lines(em))
            {
                BusService.Line running = Buses.LineByNumber(line.Number);
                bool runs = running != null && running.HeadwayNow > 0 && !running.Suspended;
                bool powered = em.Exists(line.Depot) && DepotPowered(em, line.Depot);
                anyPowered |= powered;
                m_BatteryLines[line.Number] = (runs, powered);
            }

            m_BatteryEvents.Clear();
            bool changed = Fleet.StepBatteries(calendarMs, v =>
            {
                if (v.Line != 0)
                {
                    return m_BatteryLines.TryGetValue(v.Line, out (bool running, bool powered) l) ? BusBatteries.DepotWatts(v, l.running, l.powered) : 0;
                }

                // On no line: at whichever depot, charging if any battery depot has power.
                return BusBatteries.DepotWatts(v, true, anyPowered);
            }, m_BatteryEvents);

            long day = Core.Calendar.GameCalendar.DayNumber(calendarMs);
            foreach (FleetEvent e in m_BatteryEvents)
            {
                if (e.Kind != FleetEventKind.HeldToCharge || e.Line == 0 || (m_HeldNews.TryGetValue(e.Line, out long last) && last == day))
                {
                    continue;
                }

                m_HeldNews[e.Line] = day;
                NotificationFeed.Post(calendarMs, NotificationArea.Transport, Importance.Info, Translations.T("Line {0}: a bus is charging", e.Line),
                    Translations.T("Bus {0} ran low on charge and went back to the depot; a spare takes its runs if the line has one. A fast charger at a terminus keeps battery buses on the road.", e.Vehicle));
            }

            return changed;
        }

        /// <summary>Whether a line has battery buses: its type runs on one, or a vehicle of its fleet does (a mixed fleet, #190).</summary>
        bool LineHasBatteries(int lineNumber, TransitVehicleType type)
        {
            if (BusBatteries.HasBattery(type))
            {
                return true;
            }

            foreach (FleetVehicle v in Fleet.Vehicles)
            {
                if (v.Line == lineNumber && BusBatteries.CapacityWh(v) > 0) return true;
            }

            return false;
        }

        /// <summary>What a line's battery buses draw from their depot's plugs now, watts (as if it had power).</summary>
        long DepotChargingWatts(int lineNumber)
        {
            BusService.Line running = Buses.LineByNumber(lineNumber);
            bool runs = running != null && running.HeadwayNow > 0 && !running.Suspended;
            long watts = 0;
            foreach (FleetVehicle v in Fleet.Vehicles)
            {
                if (v.Line != lineNumber) continue;
                long cap = BusBatteries.CapacityWh(v);
                if (cap <= 0) continue;
                watts += BusBatteries.DrawWatts(v.ChargeWh < 0 ? cap : v.ChargeWh, cap, BusBatteries.DepotWatts(v, runs, true));
            }

            return watts;
        }

        /// <summary>
        /// Adds every opportunity charger to the loads on the power network:
        /// what the battery buses standing under it draw now (a mast's standby
        /// when none). Every charger is a load, so the solve says whether it has power.
        /// </summary>
        void AddChargerLoads(EntityManager em)
        {
            if (m_ChargerStops.Count == 0)
            {
                return;
            }

            var standing = new Dictionary<long, long>();
            foreach (BusService.Line line in Buses.Lines)
            {
                List<long> round = null;
                foreach (BusService.Run run in line.Runs)
                {
                    if (run.VehicleId <= 0 || run.Agent >= 0 || run.At < 0)
                    {
                        continue;
                    }

                    FleetVehicle v = Fleet.Find(run.VehicleId);
                    long cap = v != null ? BusBatteries.CapacityWh(v) : 0;
                    if (cap <= 0)
                    {
                        continue;
                    }

                    round ??= line.Def.RoundStops();
                    if (run.At < round.Count && m_ChargerStops.TryGetValue(round[run.At], out (Entity stop, long watts) c))
                    {
                        standing.TryGetValue(round[run.At], out long w);
                        standing[round[run.At]] = w + BusBatteries.DrawWatts(v.ChargeWh < 0 ? cap : v.ChargeWh, cap, c.watts);
                    }
                }
            }

            foreach (KeyValuePair<long, (Entity stop, long watts)> kv in m_ChargerStops)
            {
                Entity e = kv.Value.stop;
                if (!em.Exists(e) || !em.HasComponent<TransportFacility>(e) || m_Traction.ContainsKey(e))
                {
                    continue;
                }

                standing.TryGetValue(kv.Key, out long watts);
                float3 at = em.GetComponentData<TransportFacility>(e).Position;
                m_Traction[e] = (at, watts);
            }
        }
    }
}
