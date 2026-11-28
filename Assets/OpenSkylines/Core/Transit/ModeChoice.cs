using System;

namespace OpenSkylines.Core.Transit
{
    /// <summary>The ways a person can make a trip, as mode choice sees them.</summary>
    public enum TripMode : byte
    {
        Walk,
        Bike,
        Car,
        PublicTransport,

        /// <summary>A taxi from a rank (issue #184). Appended: the values above are saved.</summary>
        Taxi,

        /// <summary>A shared bike or e-scooter from a station (issue #175). Appended.</summary>
        SharedBike,

        /// <summary>Drive to a park-and-ride car park, then public transport (issue #180). Appended.</summary>
        ParkAndRide,

        /// <summary>Cycle to a station's bike racks, then public transport (issue #180). Appended.</summary>
        BikeAndRide,

        /// <summary>A car booked by app: ride-hailing (issue #422) or a robotaxi (issue #423). Appended.</summary>
        RideHail,

        /// <summary>A shared car by the minute, driven by the member (issue #424). Appended.</summary>
        CarShare,
    }

    /// <summary>What a person weighs when choosing how to go.</summary>
    public struct TripOptions
    {
        /// <summary>Straight-line metres from door to door.</summary>
        public float Metres;

        /// <summary>Whether the household has a car this person may take.</summary>
        public bool CarAvailable;

        /// <summary>Seconds driving door to door (from the traffic network when it has one; 0 estimates it).</summary>
        public float CarSeconds;

        /// <summary>What the car costs for this trip: parking at the far end, tolls, cents.</summary>
        public long CarChargesCents;

        /// <summary>The best public transport journey, or null when there is none.</summary>
        public Journey Transit;

        /// <summary>Its fare for this person, cents (0 with a pass or a free concession).</summary>
        public long FareCents;

        /// <summary>
        /// How much longer walking and cycling feel in the weather of the hour
        /// (<c>WeatherEffects.WalkWeatherFactor</c> and <c>BikeWeatherFactor</c>,
        /// issue #339); 0, the default, counts as 1 (fair weather).
        /// </summary>
        public float WalkWeatherFactor;
        public float BikeWeatherFactor;

        /// <summary>
        /// Metres the trip climbs from door to door (the rise from the start's
        /// ground to the end's; 0 going down or on the flat), for the hills on
        /// foot and by bike (issue #178, <see cref="TripComfort"/>).
        /// </summary>
        public float ClimbMetres;

        /// <summary>
        /// Whether a taxi would come (<c>TaxiFleet.Quote</c>, issue #184), the seconds until it
        /// does, and what the meter would show. The ride itself takes <see cref="CarSeconds"/>.
        /// </summary>
        public bool TaxiAvailable;
        public float TaxiWaitSeconds;
        public long TaxiFareCents;

        /// <summary>
        /// The person has no bicycle of their own (<c>Routing.BikeOwnership.HasOwnBike</c>, by household, issue #177):
        /// cycling is then only a shared bike. False, the default, keeps everyone's own bike.
        /// </summary>
        public bool NoOwnBike;

        /// <summary>
        /// Cycling over the streets (issue #177, <c>Routing.BikeRouteCosts</c>): the
        /// route's door-to-door seconds (hills included) and its generalised seconds
        /// (the walk to and from the bike doubled, stretches among cars weighed more
        /// than cycle lanes). 0, the default, estimates them from the straight line
        /// (<see cref="ModeChoice.BikeMinutes"/>).
        /// </summary>
        public float BikeSeconds;
        public float BikeGeneralisedSeconds;

        /// <summary>There are streets, but no way to cycle there on them (motorways only, say): no cycling.</summary>
        public bool NoBikeRoute;

        /// <summary>
        /// A shared bike or scooter in reach (<c>BikeShareFleet.QuoteBest</c>, issue #175): the
        /// walk to the station and from the other one, metres, the ride (unlocking and
        /// docking included), seconds, and its fare, cents.
        /// </summary>
        public bool SharedAvailable;
        public float SharedWalkMetres;
        public float SharedRideSeconds;
        public long SharedFareCents;

        /// <summary>
        /// Park-and-ride (issue #180, <c>Routing.ParkAndRidePlanner</c>): the best
        /// drive to a car park with room near a stop and ride on, as generalised
        /// seconds of the whole trip (fuel and the car park's fee in them at the
        /// value of time), and the fare of its public transport part.
        /// </summary>
        public bool ParkAndRideAvailable;
        public float ParkAndRideGeneralisedSeconds;
        public long ParkAndRideFareCents;

        /// <summary>Bike-and-ride (issue #180): cycle to a station's racks and ride on; as <see cref="ParkAndRideAvailable"/>.</summary>
        public bool BikeAndRideAvailable;
        public float BikeAndRideGeneralisedSeconds;
        public long BikeAndRideFareCents;

        /// <summary>
        /// A ride booked by app (issues #422, #423; <c>OnDemandMobility.QuoteRide</c>): the
        /// wait for the car to come and the fare (surge and levy in it). The ride itself
        /// takes <see cref="CarSeconds"/>, with no parking at either end.
        /// </summary>
        public bool RideHailAvailable;
        public float RideHailWaitSeconds;
        public long RideHailFareCents;

        /// <summary>
        /// A shared car (issue #424; <c>OnDemandMobility.QuoteCarShare</c>): the walks to it
        /// and from where it is left, metres, and the fare. The drive takes
        /// <see cref="CarSeconds"/>; it is left in a bay or in the zone, so no search for a space.
        /// </summary>
        public bool CarShareAvailable;
        public float CarShareWalkMetres;
        public long CarShareFareCents;

        /// <summary>
        /// The share of the usual time to find a space and park a driver spends
        /// (issue #423: a self-driving car drops its owner and parks itself away);
        /// 0, the default, counts as 1.
        /// </summary>
        public float CarParkFactor;

        /// <summary>
        /// Thousandths of the household's cars that are electric (issue #575,
        /// <c>CarCosts.ElectricPermille</c>): an electric car's kilometres cost
        /// less, as the household's monthly bill charges them. 0: combustion.
        /// </summary>
        public int CarElectricPermille;
    }

    /// <summary>The result of a choice: the mode and how likely each one was (for statistics).</summary>
    public struct ModeChoiceResult
    {
        public TripMode Mode;
        public float PWalk;
        public float PBike;
        public float PCar;
        public float PTransit;
        public float PTaxi;
        public float PShared;
        public float PParkAndRide;
        public float PBikeAndRide;
        public float PRideHail;
        public float PCarShare;

        public float Probability(TripMode mode) => mode switch
        {
            TripMode.Walk => PWalk,
            TripMode.Bike => PBike,
            TripMode.Car => PCar,
            TripMode.Taxi => PTaxi,
            TripMode.SharedBike => PShared,
            TripMode.ParkAndRide => PParkAndRide,
            TripMode.BikeAndRide => PBikeAndRide,
            TripMode.RideHail => PRideHail,
            TripMode.CarShare => PCarShare,
            _ => PTransit,
        };
    }

    /// <summary>
    /// The tastes of a country's travellers, from the ruleset's <c>transit.mode_choice</c>
    /// table. Constants are in minutes a person would travel longer to use the
    /// mode (negative: minutes they would rather travel longer than use it).
    /// </summary>
    public sealed class ModeChoiceParams
    {
        /// <summary>What a person's time is worth to them, cents an hour (EU 2024: about 10 € for commuting).</summary>
        public long ValueOfTimeCentsPerHour = 1_000;

        /// <summary>Car running cost per kilometre that drivers feel: fuel, mostly. Cents. Households pay the same for the kilometres their cars drive each month (<see cref="Transport.CarCosts"/>, #575).</summary>
        public long CarCostPerKmCents = 12;

        /// <summary>Minutes to find a space, park and walk from it.</summary>
        public float CarParkMinutes = 5f;

        public float BikeSpeed = 4.2f;

        /// <summary>Mode constants: Portugal-like defaults, few people cycle.</summary>
        public float WalkBias = 0f;
        public float BikeBias = -15f;
        public float CarBias = 0f;
        public float TransitBias = -5f;

        /// <summary>Taxis: few people think of one for an everyday trip.</summary>
        public float TaxiBias = -5f;

        /// <summary>Shared bikes and scooters (issue #175): a little less at hand than one's own bike.</summary>
        public float SharedBias = -10f;

        /// <summary>
        /// Park-and-ride and bike-and-ride (issue #180): changing from the car or
        /// bike to a train is a bother on top of what the route weighs.
        /// </summary>
        public float ParkAndRideBias = -10f;
        public float BikeAndRideBias = -15f;

        /// <summary>Ride-hailing and robotaxis (issues #422, #423): booked by app, a little more at hand than a taxi.</summary>
        public float RideHailBias = -4f;

        /// <summary>Shared cars (issue #424): a membership and a booking, so less at hand than one's own car.</summary>
        public float CarShareBias = -8f;

        /// <summary>Share of households with bicycles, 0 to 1 (Portugal: about half; issue #177); people in the rest cycle only on shared bikes.</summary>
        public float OwnBikeShare = 0.5f;

        /// <summary>
        /// Ages people ride a bicycle at, years (issue #177): younger children and the
        /// very old do not cycle, on their own bike or a shared one. Ownership itself is
        /// by household (<c>Routing.BikeOwnership</c>): <see cref="OwnBikeShare"/> of
        /// households own bikes, and everyone of cycling age in them has one.
        /// </summary>
        public int BikeMinAge = 8;
        public int BikeMaxAge = 80;

        /// <summary>How sharply people pick the best option: utility per generalised minute.</summary>
        public float Sensitivity = 0.25f;

        /// <summary>Walks longer than this are hardly ever chosen, metres; cycles longer than <see cref="MaxBikeMetres"/>.</summary>
        public float MaxWalkMetres = 3000f;
        public float MaxBikeMetres = 12000f;

        /// <summary>How crowding, hills and the weather at open stops weigh (issue #178).</summary>
        public ComfortParams Comfort = new ComfortParams();

        /// <summary>Netherlands- or Denmark-like cycling.</summary>
        public static ModeChoiceParams CyclingCountry() => new ModeChoiceParams { BikeBias = 5f, CarBias = 0f, BikeAndRideBias = -5f };
    }

    /// <summary>
    /// Chooses how each trip is made: walking, cycling, driving, public
    /// transport or a taxi, by a multinomial logit on generalised time (time as people
    /// feel it plus money at their value of time), the standard model of
    /// transport planning. The draw comes from the caller's seeded random
    /// number, so a trip's choice replays the same.
    /// </summary>
    public static class ModeChoice
    {
        /// <summary>Generalised minutes of walking the whole way.</summary>
        public static float WalkMinutes(float metres) => JourneyPlanner.WalkSeconds(metres) / 60f;

        public static float BikeMinutes(float metres, ModeChoiceParams p) => (metres * 1.2f / p.BikeSpeed + 120f) / 60f;

        /// <summary>
        /// Generalised minutes of cycling the trip (issue #177): the route over the
        /// streets when there is one (<see cref="TripOptions.BikeGeneralisedSeconds"/>),
        /// otherwise the straight-line estimate. Before the effort and weather factors.
        /// </summary>
        public static float BikeFeltMinutes(in TripOptions o, ModeChoiceParams p) =>
            o.BikeGeneralisedSeconds > 0f ? o.BikeGeneralisedSeconds / 60f : BikeMinutes(o.Metres, p);

        /// <summary>Estimated driving seconds when traffic has no route to offer: 1.3 times the straight line at 30 km/h in town.</summary>
        public static float EstimateCarSeconds(float metres) => metres * 1.3f / 8.3f;

        public static ModeChoiceResult Choose(in TripOptions o, ModeChoiceParams p, double draw)
        {
            float minuteCents = p.ValueOfTimeCentsPerHour / 60f;
            float uWalk = float.NegativeInfinity, uBike = float.NegativeInfinity, uCar = float.NegativeInfinity, uTransit = float.NegativeInfinity, uTaxi = float.NegativeInfinity, uShared = float.NegativeInfinity;

            if (o.Metres <= p.MaxWalkMetres)
            {
                // Walking all the way is the trip itself, not a walk to a stop: it counts at face value.
                uWalk = -WalkMinutes(o.Metres) * (o.WalkWeatherFactor > 0f ? o.WalkWeatherFactor : 1f) + p.WalkBias - WalkComfortMinutes(o, p);
            }

            if (o.Metres <= p.MaxBikeMetres && !o.NoOwnBike && !o.NoBikeRoute)
            {
                uBike = -BikeFeltMinutes(o, p) * 1.3f * (o.BikeWeatherFactor > 0f ? o.BikeWeatherFactor : 1f) + p.BikeBias - BikeComfortMinutes(o, p);
            }

            if (o.CarAvailable)
            {
                float drive = o.CarSeconds > 0f ? o.CarSeconds : EstimateCarSeconds(o.Metres);
                // The per-km cost the household's bill charges (issue #575): less for its electric cars.
                float perKm = o.CarElectricPermille > 0
                    ? OpenSkylines.Core.Transport.CarCosts.PerKmMilliCents(o.CarElectricPermille, p.CarCostPerKmCents) / 1000f
                    : p.CarCostPerKmCents;
                float cents = o.CarChargesCents + perKm * o.Metres * (OpenSkylines.Core.Transport.CarCosts.DetourPermille / 1000f) / 1000f;
                float park = p.CarParkMinutes * 2f * (o.CarParkFactor > 0f ? o.CarParkFactor : 1f);
                uCar = -(drive / 60f + park + cents / minuteCents) + p.CarBias;
            }

            if (o.Transit != null)
            {
                uTransit = -(o.Transit.GeneralisedSeconds / 60f + o.FareCents / minuteCents) + p.TransitBias;
            }

            if (o.TaxiAvailable)
            {
                // No parking at either end; the wait counts, and the meter at the value of time.
                float ride = o.CarSeconds > 0f ? o.CarSeconds : EstimateCarSeconds(o.Metres);
                uTaxi = -((o.TaxiWaitSeconds + ride) / 60f + o.TaxiFareCents / minuteCents) + p.TaxiBias;
            }

            if (o.SharedAvailable && o.Metres <= p.MaxBikeMetres)
            {
                // Walking to and from the stations counts double, as to a stop; the ride as cycling does, in the weather; the fare at the value of time.
                float walk = JourneyPlanner.WalkSeconds(o.SharedWalkMetres) * JourneyPlanner.WalkWeight / 60f * (o.WalkWeatherFactor > 0f ? o.WalkWeatherFactor : 1f);
                float ride = o.SharedRideSeconds / 60f * 1.3f * (o.BikeWeatherFactor > 0f ? o.BikeWeatherFactor : 1f);
                uShared = -(walk + ride + o.SharedFareCents / minuteCents) + p.SharedBias - SharedComfortMinutes(o, p);
            }

            CombinedUtilities(o, p, minuteCents, out float uParkRide, out float uBikeRide);
            OnDemandUtilities(o, p, minuteCents, out float uRideHail, out float uCarShare);
            float max = Math.Max(Math.Max(Math.Max(uWalk, uBike), Math.Max(uCar, uTransit)), Math.Max(Math.Max(uTaxi, uShared), Math.Max(uParkRide, uBikeRide)));
            max = Math.Max(max, Math.Max(uRideHail, uCarShare));
            if (float.IsNegativeInfinity(max))
            {
                // Nothing reasonable: they walk however far it is.
                return new ModeChoiceResult { Mode = TripMode.Walk, PWalk = 1f };
            }

            double eWalk = Exp(uWalk, max, p), eBike = Exp(uBike, max, p), eCar = Exp(uCar, max, p), eTransit = Exp(uTransit, max, p), eTaxi = Exp(uTaxi, max, p), eShared = Exp(uShared, max, p);
            double eParkRide = Exp(uParkRide, max, p), eBikeRide = Exp(uBikeRide, max, p);
            double eRideHail = Exp(uRideHail, max, p), eCarShare = Exp(uCarShare, max, p);
            double sum = eWalk + eBike + eCar + eTransit + eTaxi + eShared + eParkRide + eBikeRide + eRideHail + eCarShare;
            var r = new ModeChoiceResult
            {
                PWalk = (float)(eWalk / sum),
                PBike = (float)(eBike / sum),
                PCar = (float)(eCar / sum),
                PTransit = (float)(eTransit / sum),
                PTaxi = (float)(eTaxi / sum),
                PShared = (float)(eShared / sum),
                PParkAndRide = (float)(eParkRide / sum),
                PBikeAndRide = (float)(eBikeRide / sum),
                PRideHail = (float)(eRideHail / sum),
                PCarShare = (float)(eCarShare / sum),
            };

            // The on-demand modes (#422-#424) come last: without them every draw falls as before.
            double eOnDemand = eRideHail + eCarShare;
            double x = draw * sum;
            if ((x -= eWalk) < 0 && eWalk > 0) r.Mode = TripMode.Walk;
            else if ((x -= eBike) < 0 && eBike > 0) r.Mode = TripMode.Bike;
            else if ((x -= eCar) < 0 && eCar > 0) r.Mode = TripMode.Car;
            else if ((x -= eTransit) < 0 && eTransit > 0) r.Mode = TripMode.PublicTransport;
            else if ((x -= eTaxi) < 0 && eTaxi > 0) r.Mode = TripMode.Taxi;
            else if (eShared > 0 && ((x -= eShared) < 0 || eParkRide + eBikeRide + eOnDemand == 0)) r.Mode = TripMode.SharedBike; // last, so without one every draw falls as before
            else if (eParkRide > 0 && ((x -= eParkRide) < 0 || eBikeRide + eOnDemand == 0)) r.Mode = TripMode.ParkAndRide; // after the others: without combined trips every draw falls as before
            else if (eBikeRide > 0 && ((x -= eBikeRide) < 0 || eOnDemand == 0)) r.Mode = TripMode.BikeAndRide;
            else if (eRideHail > 0 && ((x -= eRideHail) < 0 || eCarShare == 0)) r.Mode = TripMode.RideHail;
            else if (eCarShare > 0) r.Mode = TripMode.CarShare;
            else if (eBikeRide > 0) r.Mode = TripMode.BikeAndRide;
            else if (eParkRide > 0) r.Mode = TripMode.ParkAndRide;
            else if (eShared > 0) r.Mode = TripMode.SharedBike;
            else if (eTaxi > 0) r.Mode = TripMode.Taxi; // last, so without a taxi every draw falls as before
            else if (eTransit > 0) r.Mode = TripMode.PublicTransport;
            else r.Mode = eCar > 0 ? TripMode.Car : eBike > 0 ? TripMode.Bike : TripMode.Walk;
            return r;
        }

        // Comfort (issue #178). Public transport's (crowding, waits at open stops in the
        // weather, walks to and between stops) is in its journey's generalised seconds,
        // from the route search's RouteComfort; driving and taxis are neutral.

        /// <summary>Generalised minutes the climb adds to walking the whole way, in the weather.</summary>
        public static float WalkComfortMinutes(in TripOptions o, ModeChoiceParams p) =>
            TripComfort.WalkClimbSeconds(o.ClimbMetres, o.WalkWeatherFactor, p.Comfort) / 60f;

        /// <summary>Generalised minutes the climb adds to cycling, in the weather; none when the cycling route's seconds carry the hills already (issue #177).</summary>
        public static float BikeComfortMinutes(in TripOptions o, ModeChoiceParams p) =>
            o.BikeGeneralisedSeconds > 0f ? 0f : TripComfort.BikeClimbSeconds(o.ClimbMetres, o.BikeWeatherFactor, p.Comfort) / 60f;

        /// <summary>Generalised minutes the climb adds to a shared bike or scooter, in the weather.</summary>
        public static float SharedComfortMinutes(in TripOptions o, ModeChoiceParams p) =>
            TripComfort.BikeClimbSeconds(o.ClimbMetres, o.BikeWeatherFactor, p.Comfort) / 60f;

        /// <summary>
        /// Utilities of park-and-ride and bike-and-ride (issue #180): the combined
        /// route's generalised minutes (drive or cycle, the change, the wait and
        /// ride, fuel and the site's fee) plus the fare at the value of time;
        /// -infinity when not offered. Bike-and-ride needs a bike of one's own.
        /// </summary>
        static void CombinedUtilities(in TripOptions o, ModeChoiceParams p, float minuteCents, out float parkRide, out float bikeRide)
        {
            parkRide = bikeRide = float.NegativeInfinity;
            if (o.ParkAndRideAvailable && o.CarAvailable)
            {
                parkRide = -(o.ParkAndRideGeneralisedSeconds / 60f + o.ParkAndRideFareCents / minuteCents) + p.ParkAndRideBias;
            }

            if (o.BikeAndRideAvailable && !o.NoOwnBike)
            {
                float weather = o.BikeWeatherFactor > 0f ? o.BikeWeatherFactor : 1f;
                bikeRide = -(o.BikeAndRideGeneralisedSeconds / 60f * (0.5f + 0.5f * weather) + o.BikeAndRideFareCents / minuteCents) + p.BikeAndRideBias;
            }
        }

        /// <summary>
        /// Utilities of a ride booked by app and of a shared car (issues #422 to #424); -infinity
        /// when not offered. A ride: the wait, the drive, the fare at the value of time, no
        /// parking. A shared car: the walks to and from it (counted double, in the weather), the
        /// drive, the fare; it needs a driver of the household's means (one who may take a car,
        /// or an adult without one: <see cref="TripOptions.CarShareAvailable"/> is set by the caller).
        /// </summary>
        static void OnDemandUtilities(in TripOptions o, ModeChoiceParams p, float minuteCents, out float rideHail, out float carShare)
        {
            rideHail = carShare = float.NegativeInfinity;
            float drive = o.CarSeconds > 0f ? o.CarSeconds : EstimateCarSeconds(o.Metres);
            if (o.RideHailAvailable)
            {
                rideHail = -((o.RideHailWaitSeconds + drive) / 60f + o.RideHailFareCents / minuteCents) + p.RideHailBias;
            }

            if (o.CarShareAvailable)
            {
                float walk = JourneyPlanner.WalkSeconds(o.CarShareWalkMetres) * JourneyPlanner.WalkWeight / 60f * (o.WalkWeatherFactor > 0f ? o.WalkWeatherFactor : 1f);
                carShare = -(walk + drive / 60f + o.CarShareFareCents / minuteCents) + p.CarShareBias;
            }
        }

        static double Exp(float u, float max, ModeChoiceParams p) => float.IsNegativeInfinity(u) ? 0.0 : Math.Exp((u - max) * p.Sensitivity);
    }
}
