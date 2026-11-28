using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Transit;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// On-demand mobility in mode choice (issues #422 to #424; docs/TRANSIT.md
    /// "On-demand mobility"): a ride booked by app or a robotaxi, and a shared
    /// car, offered when <see cref="OnDemandSystem"/> has one under the rules at
    /// the trip's start; and private self-driving cars cutting the time drivers
    /// spend parking where they may drive themselves.
    /// </summary>
    public sealed partial class TransitDemandSystem
    {
        /// <summary>Members drive the shared cars: adults only.</summary>
        public const int CarShareMinAge = 18;

        /// <summary>
        /// Adds the ride-hailing, robotaxi and car sharing offers to a trip's options,
        /// and the parking a self-driving car saves its driver. <paramref name="ride"/>
        /// and <paramref name="share"/> are what was quoted, for booking if chosen.
        /// </summary>
        void AddOnDemandOptions(ref TripOptions o, OnDemandSystem onDemand, float3 from, float3 to, int age, long calendarMs, long centsPerHour,
            out RideQuote ride, out CarShareQuote share, out OnDemandPolicy at)
        {
            ride = default;
            share = default;
            at = default;
            if (onDemand == null)
            {
                return;
            }

            at = onDemand.PolicyAt(OnDemandSystem.DistrictAt(from.x, from.z));
            o.CarParkFactor = onDemand.Rules.CarParkFactor(GameCalendar.YearOf(calendarMs), at.Autonomous);
            float drive = o.CarSeconds > 0f ? o.CarSeconds : ModeChoice.EstimateCarSeconds(o.Metres);
            var types = MobilityCatalog.Types;
            // A robotaxi's service area (#423): only rides starting and ending in it are offered.
            ride = onDemand.Mobility.QuoteRide(o.Metres, drive, at, onDemand.Rules, types, centsPerHour, from.x, from.z, to.x, to.z);
            if (ride.Ok)
            {
                o.RideHailAvailable = true;
                o.RideHailWaitSeconds = ride.WaitSeconds;
                o.RideHailFareCents = ride.FareCents;
            }

            if (age >= CarShareMinAge)
            {
                share = onDemand.Mobility.QuoteCarShare(from.x, from.z, to.x, to.z, drive, OnDemandSystem.InZone(from.x, from.z), OnDemandSystem.InZone(to.x, to.z),
                    onDemand.Rules, types, centsPerHour);
                if (share.Ok)
                {
                    o.CarShareAvailable = true;
                    o.CarShareWalkMetres = share.WalkMetres;
                    o.CarShareFareCents = share.FareCents;
                }
            }
        }

        /// <summary>
        /// A trip that chose a ride or a shared car: booked, and reported at once with
        /// its planned time (the wait or walks, and the drive); not driven as a traffic
        /// agent yet. False for any other mode.
        /// </summary>
        bool GoOnDemand(in TripRequest t, TripMode mode, OnDemandSystem onDemand, in TripOptions o, in RideQuote ride, in CarShareQuote share, in OnDemandPolicy at,
            int weight, long calendarMs, DynamicBuffer<TripOutcome> inbox)
        {
            if (onDemand == null || (mode != TripMode.RideHail && mode != TripMode.CarShare))
            {
                return false;
            }

            float drive = o.CarSeconds > 0f ? o.CarSeconds : ModeChoice.EstimateCarSeconds(o.Metres);
            var types = MobilityCatalog.Types;
            float3 from = t.From.Position, to = t.To.Position;
            if (mode == TripMode.RideHail)
            {
                onDemand.Mobility.BookRide(ride, o.Metres, drive, weight, at, types);
                // One car on the traffic for the booked trip: it comes empty from a free car's distance away, the way fixed by the trip (#422).
                float angle = (float)((t.TripId * 0x9E3779B97F4A7C15UL >> 40) % 3600UL) * (math.PI / 1800f);
                onDemand.Mobility.QueueDrive(new OnDemandDrive
                {
                    StartX = from.x + math.cos(angle) * ride.PickupMetres / OnDemandMobility.DetourFactor,
                    StartZ = from.z + math.sin(angle) * ride.PickupMetres / OnDemandMobility.DetourFactor,
                    FromX = from.x, FromZ = from.z, ToX = to.x, ToZ = to.z,
                });
                inbox.Add(Outcome(t, TravelMode.Taxi, (int)math.ceil(ride.WaitSeconds + drive), true));
                return true;
            }

            int taken = onDemand.Mobility.TakeCarShare(share, o.Metres, drive, weight, calendarMs, types);
            if (taken < weight) onDemand.Mobility.Unserved(share.TypeId, weight - taken);
            if (taken > 0) onDemand.Mobility.QueueDrive(new OnDemandDrive { FromX = from.x, FromZ = from.z, ToX = to.x, ToZ = to.z, Shared = true });
            int seconds = (int)math.ceil(JourneyPlanner.WalkSeconds(share.WalkMetres) + drive);
            inbox.Add(Outcome(t, TravelMode.Car, seconds, true));
            return true;
        }
    }
}
