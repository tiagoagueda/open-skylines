using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Politics.Policies
{
    /// <summary>What a mechanism accepts: where, and the values it can carry out.</summary>
    public struct MechanismLimits
    {
        public PolicyScopes Scopes;

        /// <summary>Whether a policy driving it must have a value.</summary>
        public bool NeedsValue;

        public int Min;
        public int Max;
    }

    /// <summary>
    /// The game's first policies (issue #319): lower speed limits, parking charges, time limits
    /// and residents' permits, property tax by district, heavy-traffic bans and low-traffic
    /// neighbourhoods, each a <see cref="PolicyDefinition"/> driving the mechanism the game has
    /// for it. Packages may replace any of them by id or add their own.
    /// </summary>
    public static class PolicyDefaults
    {
        public const string SpeedLimit = "speed_limit";
        public const string ParkingCharges = "parking_charges";
        public const string ParkingTimeLimit = "parking_time_limit";
        public const string ResidentsParking = "residents_parking";
        public const string DistrictPropertyTax = "district_property_tax";
        public const string LorryBan = "lorry_ban";
        public const string LowTraffic = "low_traffic";
        public const string RideHailCap = "ride_hailing_cap";
        public const string RideHailLevy = "ride_hailing_levy";
        public const string AutonomousVehicles = "autonomous_vehicles";
        public const string CarShareLicence = "car_share_licence";
        public const string CarShareZone = "car_share_zone";

        /// <summary>Where each mechanism works and the values it can carry out.</summary>
        public static MechanismLimits LimitsOf(PolicyMechanism m)
        {
            switch (m)
            {
                case PolicyMechanism.SpeedLimit: return new MechanismLimits { Scopes = PolicyScopes.Both, NeedsValue = true, Min = 10, Max = 130 };
                case PolicyMechanism.ParkingCharge: return new MechanismLimits { Scopes = PolicyScopes.District, NeedsValue = true, Min = 0, Max = 2_000 };
                case PolicyMechanism.ParkingTimeLimit: return new MechanismLimits { Scopes = PolicyScopes.District, NeedsValue = true, Min = 15, Max = 24 * 60 };
                case PolicyMechanism.ResidentsParking: return new MechanismLimits { Scopes = PolicyScopes.District, NeedsValue = true, Min = 1, Max = 2 };
                case PolicyMechanism.PropertyTax: return new MechanismLimits { Scopes = PolicyScopes.District, NeedsValue = true, Min = -100, Max = 200 };
                case PolicyMechanism.LorryBan: return new MechanismLimits { Scopes = PolicyScopes.District, NeedsValue = true, Min = 1, Max = 2 };
                case PolicyMechanism.LowTraffic: return new MechanismLimits { Scopes = PolicyScopes.District, NeedsValue = true, Min = 1, Max = 2 };
                case PolicyMechanism.RideHailCap: return new MechanismLimits { Scopes = PolicyScopes.Both, NeedsValue = true, Min = 0, Max = 1_000 };
                case PolicyMechanism.RideHailLevy: return new MechanismLimits { Scopes = PolicyScopes.City, NeedsValue = true, Min = 0, Max = 2_000 };
                case PolicyMechanism.AutonomousVehicles: return new MechanismLimits { Scopes = PolicyScopes.Both, NeedsValue = true, Min = 0, Max = 2 };
                case PolicyMechanism.CarShareLicence: return new MechanismLimits { Scopes = PolicyScopes.City, NeedsValue = true, Min = 0, Max = 500_000 };
                case PolicyMechanism.CarShareZone: return new MechanismLimits { Scopes = PolicyScopes.District, NeedsValue = false, Min = int.MinValue, Max = int.MaxValue };
                default: return new MechanismLimits { Scopes = PolicyScopes.Both, NeedsValue = false, Min = int.MinValue, Max = int.MaxValue };
            }
        }

        /// <summary>A fresh copy of every built-in policy, in a fixed order.</summary>
        public static List<PolicyDefinition> All()
        {
            var all = new List<PolicyDefinition>();

            PolicyDefinition speed = Make(SpeedLimit, Translations.Mark("Lower speed limit"),
                Translations.Mark("Local streets and collectors keep to a lower limit; main roads keep theirs."),
                "traffic", PolicyScopes.Both, PolicyMechanism.SpeedLimit, new Ideology(0, 20, -10, 10));
            speed.Value = Number(30, 20, 40, 10, 50, "km/h");
            Feel(speed.ResidentImpactBp, (Topic.Noise, 800), (Topic.Safety, 1_000), (Topic.Pollution, 200), (Topic.Commute, -400));
            Feel(speed.TownImpactBp, (Topic.Safety, 300), (Topic.Commute, -300));
            all.Add(speed);

            PolicyDefinition charges = Make(ParkingCharges, Translations.Mark("Parking charges"),
                Translations.Mark("Drivers pay by the hour to park on the district's streets."),
                "parking", PolicyScopes.District, PolicyMechanism.ParkingCharge, new Ideology(-10, 20, 0, 0));
            charges.Value = Number(150, 50, 500, 50, 0, "€/h");
            charges.Decision = Decisions.Fees; // a charge, decided as municipal fees are
            Feel(charges.ResidentImpactBp, (Topic.Commute, -300), (Topic.Taxes, -400), (Topic.Pollution, 200));
            Feel(charges.TownImpactBp, (Topic.Commute, -200), (Topic.Taxes, 200));
            all.Add(charges);

            PolicyDefinition limit = Make(ParkingTimeLimit, Translations.Mark("Parking time limit"),
                Translations.Mark("Cars may stay only so long on the district's streets, so bays turn over for shoppers and visitors."),
                "parking", PolicyScopes.District, PolicyMechanism.ParkingTimeLimit, new Ideology(0, 10, 10, 0));
            limit.Value = Number(120, 30, 480, 30, 120, "min");
            Feel(limit.ResidentImpactBp, (Topic.Commute, -200));
            Feel(limit.TownImpactBp, (Topic.Jobs, 100));
            all.Add(limit);

            PolicyDefinition permits = Make(ResidentsParking, Translations.Mark("Residents' parking permits"),
                Translations.Mark("Residents with a permit park on their own streets; others pay and keep to the limit, or may not park at all."),
                "parking", PolicyScopes.District, PolicyMechanism.ResidentsParking, new Ideology(0, 10, -10, -10));
            permits.Value = Choice(1, 1, Translations.Mark("Residents park free"), Translations.Mark("Residents only"));
            Feel(permits.ResidentImpactBp, (Topic.Commute, 500), (Topic.Noise, 200));
            Feel(permits.TownImpactBp, (Topic.Commute, -200));
            all.Add(permits);

            PolicyDefinition tax = Make(DistrictPropertyTax, Translations.Mark("Property tax by district"),
                Translations.Mark("Property taxes on the district's homes and premises are raised or cut against the town's rate."),
                "taxes", PolicyScopes.District, PolicyMechanism.PropertyTax, new Ideology(-30, 0, 0, 0));
            tax.Value = Number(10, -50, 50, 5, 0, "%");
            tax.Decision = Decisions.TaxRate; // decided as tax rates are
            Feel(tax.ResidentImpactBp, (Topic.Taxes, -1_500), (Topic.Services, 300));
            Feel(tax.TownImpactBp, (Topic.Services, 200));
            all.Add(tax);

            PolicyDefinition lorries = Make(LorryBan, Translations.Mark("Heavy-traffic ban"),
                Translations.Mark("Lorries keep off the district's roads: only to load and unload there, or not at all (vans serve it)."),
                "traffic", PolicyScopes.District, PolicyMechanism.LorryBan, new Ideology(0, 30, -20, 0));
            lorries.Value = Choice(1, 1, Translations.Mark("No through lorries"), Translations.Mark("No lorries"));
            Feel(lorries.ResidentImpactBp, (Topic.Noise, 1_000), (Topic.Pollution, 500), (Topic.Safety, 500), (Topic.Jobs, -300));
            Feel(lorries.TownImpactBp, (Topic.Jobs, -300), (Topic.Commute, -100));
            all.Add(lorries);

            PolicyDefinition ltn = Make(LowTraffic, Translations.Mark("Low-traffic neighbourhood"),
                Translations.Mark("Filters on the district's inner streets stop through traffic; every home is still reached by car from one side."),
                "traffic", PolicyScopes.District, PolicyMechanism.LowTraffic, new Ideology(0, 40, -10, 20));
            ltn.Value = Choice(1, 1, Translations.Mark("Bollards"), Translations.Mark("Bus gates"));
            Feel(ltn.ResidentImpactBp, (Topic.Noise, 1_200), (Topic.Safety, 1_200), (Topic.Pollution, 600), (Topic.Commute, -800));
            Feel(ltn.TownImpactBp, (Topic.Commute, -400));
            all.Add(ltn);

            // On-demand mobility (#422 to #424).
            PolicyDefinition cap = Make(RideHailCap, Translations.Mark("Ride-hailing cap"),
                Translations.Mark("Ride-hailing apps may run only so many cars for the town's people; none bans them."),
                "transport", PolicyScopes.Both, PolicyMechanism.RideHailCap, new Ideology(-20, 10, 10, 0));
            cap.Value = Number(10, 0, 50, 5, 50, "/10k");
            Feel(cap.ResidentImpactBp, (Topic.Commute, -300), (Topic.Pollution, 200), (Topic.Jobs, -200));
            Feel(cap.TownImpactBp, (Topic.Commute, -100));
            all.Add(cap);

            PolicyDefinition levy = Make(RideHailLevy, Translations.Mark("Ride-hailing levy"),
                Translations.Mark("Each ride booked by app pays the municipality a levy, passed on in the fare."),
                "transport", PolicyScopes.City, PolicyMechanism.RideHailLevy, new Ideology(-20, 10, 0, 0));
            levy.Value = Number(100, 25, 500, 25, 0, "€/trip");
            levy.Decision = Decisions.Fees;
            Feel(levy.ResidentImpactBp, (Topic.Commute, -200), (Topic.Taxes, -200));
            Feel(levy.TownImpactBp, (Topic.Taxes, 200));
            all.Add(levy);

            PolicyDefinition av = Make(AutonomousVehicles, Translations.Mark("Self-driving vehicles"),
                Translations.Mark("Whether self-driving cars, robotaxis and shuttles may run on the streets, and with or without a safety operator aboard."),
                "transport", PolicyScopes.Both, PolicyMechanism.AutonomousVehicles, new Ideology(10, -10, 20, 0));
            av.Value = Choice(2, 0, Translations.Mark("Banned"), Translations.Mark("With a safety operator"), Translations.Mark("Driverless"));
            av.Value.Neutral = 1;
            Feel(av.ResidentImpactBp, (Topic.Commute, 400), (Topic.Safety, -300), (Topic.Jobs, -300));
            Feel(av.TownImpactBp, (Topic.Commute, 200), (Topic.Jobs, -200));
            all.Add(av);

            PolicyDefinition licence = Make(CarShareLicence, Translations.Mark("Car sharing licence"),
                Translations.Mark("Car sharing operators pay a licence and the bays for each shared car a year."),
                "transport", PolicyScopes.City, PolicyMechanism.CarShareLicence, new Ideology(-10, 0, 0, 0));
            licence.Value = Number(30_000, 0, 200_000, 5_000, 20_000, "€/car/yr");
            licence.Decision = Decisions.Fees;
            Feel(licence.ResidentImpactBp, (Topic.Taxes, 100), (Topic.Commute, -100));
            Feel(licence.TownImpactBp, (Topic.Taxes, 100));
            all.Add(licence);

            PolicyDefinition zone = Make(CarShareZone, Translations.Mark("Free-floating car sharing zone"),
                Translations.Mark("Shared cars may be picked up and left anywhere on the district's streets."),
                "transport", PolicyScopes.District, PolicyMechanism.CarShareZone, new Ideology(0, 10, 10, 10));
            Feel(zone.ResidentImpactBp, (Topic.Commute, 300), (Topic.Pollution, 100));
            Feel(zone.TownImpactBp, (Topic.Commute, 100));
            all.Add(zone);

            return all;
        }

        static PolicyDefinition Make(string id, string name, string description, string category, PolicyScopes scopes, PolicyMechanism mechanism, Ideology stance) =>
            new PolicyDefinition
            {
                Id = id,
                Name = name,
                Description = description,
                Category = category,
                Scopes = scopes,
                Mechanism = mechanism,
                Stance = stance,
            };

        static PolicyValue Number(int def, int min, int max, int step, int neutral, string unit) =>
            new PolicyValue { Has = true, Default = def, Min = min, Max = max, Step = step, Neutral = neutral, Unit = unit, Choices = System.Array.Empty<string>() };

        static PolicyValue Choice(int def, int min, params string[] names) =>
            new PolicyValue { Has = true, Default = def, Min = min, Max = min + names.Length - 1, Step = 1, Neutral = def, Unit = string.Empty, Choices = names };

        static void Feel(int[] into, params (Topic topic, int bp)[] effects)
        {
            foreach ((Topic topic, int bp) in effects) into[(int)topic] = bp;
        }
    }
}
