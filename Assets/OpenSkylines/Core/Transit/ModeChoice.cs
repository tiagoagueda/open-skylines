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
    }

    /// <summary>The result of a choice: the mode and how likely each one was (for statistics).</summary>
    public struct ModeChoiceResult
    {
        public TripMode Mode;
        public float PWalk;
        public float PBike;
        public float PCar;
        public float PTransit;

        public float Probability(TripMode mode) => mode switch
        {
            TripMode.Walk => PWalk,
            TripMode.Bike => PBike,
            TripMode.Car => PCar,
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

        /// <summary>Car running cost per kilometre that drivers feel: fuel, mostly. Cents.</summary>
        public long CarCostPerKmCents = 12;

        /// <summary>Minutes to find a space, park and walk from it.</summary>
        public float CarParkMinutes = 5f;

        public float BikeSpeed = 4.2f;

        /// <summary>Mode constants: Portugal-like defaults, few people cycle.</summary>
        public float WalkBias = 0f;
        public float BikeBias = -15f;
        public float CarBias = 0f;
        public float TransitBias = -5f;

        /// <summary>How sharply people pick the best option: utility per generalised minute.</summary>
        public float Sensitivity = 0.25f;

        /// <summary>Walks longer than this are hardly ever chosen, metres; cycles longer than <see cref="MaxBikeMetres"/>.</summary>
        public float MaxWalkMetres = 3000f;
        public float MaxBikeMetres = 12000f;

        /// <summary>Netherlands- or Denmark-like cycling.</summary>
        public static ModeChoiceParams CyclingCountry() => new ModeChoiceParams { BikeBias = 5f, CarBias = 0f };
    }

    /// <summary>
    /// Chooses how each trip is made: walking, cycling, driving or public
    /// transport, by a multinomial logit on generalised time (time as people
    /// feel it plus money at their value of time), the standard model of
    /// transport planning. The draw comes from the caller's seeded random
    /// number, so a trip's choice replays the same.
    /// </summary>
    public static class ModeChoice
    {
        /// <summary>Generalised minutes of walking the whole way.</summary>
        public static float WalkMinutes(float metres) => JourneyPlanner.WalkSeconds(metres) / 60f;

        public static float BikeMinutes(float metres, ModeChoiceParams p) => (metres * 1.2f / p.BikeSpeed + 120f) / 60f;

        /// <summary>Estimated driving seconds when traffic has no route to offer: 1.3 times the straight line at 30 km/h in town.</summary>
        public static float EstimateCarSeconds(float metres) => metres * 1.3f / 8.3f;

        public static ModeChoiceResult Choose(in TripOptions o, ModeChoiceParams p, double draw)
        {
            float minuteCents = p.ValueOfTimeCentsPerHour / 60f;
            float uWalk = float.NegativeInfinity, uBike = float.NegativeInfinity, uCar = float.NegativeInfinity, uTransit = float.NegativeInfinity;

            if (o.Metres <= p.MaxWalkMetres)
            {
                // Walking all the way is the trip itself, not a walk to a stop: it counts at face value.
                uWalk = -WalkMinutes(o.Metres) * (o.WalkWeatherFactor > 0f ? o.WalkWeatherFactor : 1f) + p.WalkBias;
            }

            if (o.Metres <= p.MaxBikeMetres)
            {
                uBike = -BikeMinutes(o.Metres, p) * 1.3f * (o.BikeWeatherFactor > 0f ? o.BikeWeatherFactor : 1f) + p.BikeBias;
            }

            if (o.CarAvailable)
            {
                float drive = o.CarSeconds > 0f ? o.CarSeconds : EstimateCarSeconds(o.Metres);
                float cents = o.CarChargesCents + p.CarCostPerKmCents * o.Metres * 1.3f / 1000f;
                uCar = -(drive / 60f + p.CarParkMinutes * 2f + cents / minuteCents) + p.CarBias;
            }

            if (o.Transit != null)
            {
                uTransit = -(o.Transit.GeneralisedSeconds / 60f + o.FareCents / minuteCents) + p.TransitBias;
            }

            float max = Math.Max(Math.Max(uWalk, uBike), Math.Max(uCar, uTransit));
            if (float.IsNegativeInfinity(max))
            {
                // Nothing reasonable: they walk however far it is.
                return new ModeChoiceResult { Mode = TripMode.Walk, PWalk = 1f };
            }

            double eWalk = Exp(uWalk, max, p), eBike = Exp(uBike, max, p), eCar = Exp(uCar, max, p), eTransit = Exp(uTransit, max, p);
            double sum = eWalk + eBike + eCar + eTransit;
            var r = new ModeChoiceResult
            {
                PWalk = (float)(eWalk / sum),
                PBike = (float)(eBike / sum),
                PCar = (float)(eCar / sum),
                PTransit = (float)(eTransit / sum),
            };

            double x = draw * sum;
            if ((x -= eWalk) < 0 && eWalk > 0) r.Mode = TripMode.Walk;
            else if ((x -= eBike) < 0 && eBike > 0) r.Mode = TripMode.Bike;
            else if ((x -= eCar) < 0 && eCar > 0) r.Mode = TripMode.Car;
            else if (eTransit > 0) r.Mode = TripMode.PublicTransport;
            else r.Mode = eCar > 0 ? TripMode.Car : eBike > 0 ? TripMode.Bike : TripMode.Walk;
            return r;
        }

        static double Exp(float u, float max, ModeChoiceParams p) => float.IsNegativeInfinity(u) ? 0.0 : Math.Exp((u - max) * p.Sensitivity);
    }
}
