using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Politics.Policies
{
    /// <summary>Where a policy may be in force. A definition allows one or both.</summary>
    [Flags]
    public enum PolicyScopes : byte
    {
        None = 0,

        /// <summary>The whole municipality.</summary>
        City = 1,

        /// <summary>One district (<see cref="Districts.DistrictSet"/>).</summary>
        District = 2,

        Both = City | District,
    }

    /// <summary>
    /// What a policy does in the game besides what people think of it: the mechanism it
    /// drives, with its <see cref="PolicyDefinition.Value"/> in that mechanism's unit. The
    /// game knows these; a package's policy names one (or <see cref="None"/>, for a policy
    /// that only changes opinion and maybe bans assets). Part of the format: append only.
    /// </summary>
    public enum PolicyMechanism : byte
    {
        /// <summary>Nothing on the ground: opinion (and <see cref="PolicyDefinition.AssetDates"/>) only.</summary>
        None = 0,

        /// <summary>A lower speed limit, km/h, on local streets and collectors (<see cref="PolicyEffects.SpeedCapKmh"/>).</summary>
        SpeedLimit = 1,

        /// <summary>An hourly charge on the district's kerbs, cents (issue #183's parking rules).</summary>
        ParkingCharge = 2,

        /// <summary>A time limit on the district's kerbs, minutes (issue #183).</summary>
        ParkingTimeLimit = 3,

        /// <summary>A residents' permit scheme: 1 residents exempt, 2 residents only (issue #183).</summary>
        ResidentsParking = 4,

        /// <summary>Property taxes on homes and premises in the district raised or cut, per cent of the rate.</summary>
        PropertyTax = 5,

        /// <summary>A heavy-traffic ban: 1 no through lorries, 2 no lorries at all (issue #167).</summary>
        LorryBan = 6,

        /// <summary>A low-traffic neighbourhood: modal filters stop through traffic on its streets (issue #168); the value is the filter, 1 bollards, 2 bus gates.</summary>
        LowTraffic = 7,

        /// <summary>Ride-hailing cars allowed per 10 000 residents; 0 bans ride-hailing (issue #422, <see cref="PolicyEffects.RideHailCapPer10k"/>).</summary>
        RideHailCap = 8,

        /// <summary>A levy on each ride-hailing or robotaxi trip, cents, to the municipality (issue #422).</summary>
        RideHailLevy = 9,

        /// <summary>Self-driving vehicles: 0 banned, 1 with a safety operator, 2 driverless (issue #423, <see cref="Transit.AutonomousPermit"/>).</summary>
        AutonomousVehicles = 10,

        /// <summary>What a car sharing operator pays a shared car a year, cents (issue #424).</summary>
        CarShareLicence = 11,

        /// <summary>A free-floating car sharing zone: shared cars may be left anywhere in the district (issue #424).</summary>
        CarShareZone = 12,
    }

    /// <summary>The adjustable number of a policy: its range, default and unit.</summary>
    public struct PolicyValue
    {
        /// <summary>Whether the policy has one; a policy without is simply on or off (its value is 0).</summary>
        public bool Has;

        public int Default;
        public int Min;
        public int Max;

        /// <summary>The value steps in the UI; values need not be on a step.</summary>
        public int Step;

        /// <summary>
        /// The value at which the policy would change nothing (50 km/h for a speed limit, 0 %
        /// for a tax change). Opinion effects are given at <see cref="Default"/> and scale with
        /// the distance from here (see <see cref="PolicyDefinition.EffectScaleBp"/>).
        /// </summary>
        public int Neutral;

        /// <summary>Shown after the number: "km/h", "%", "min"... (not translated: units and symbols).</summary>
        public string Unit;

        /// <summary>
        /// English names of the values from <see cref="Min"/> up, for a policy whose value is a
        /// choice (a permit scheme, a kind of ban); empty for a number.
        /// </summary>
        public IReadOnlyList<string> Choices;

        public bool IsChoice => Choices != null && Choices.Count > 0;
    }

    /// <summary>
    /// A policy as data (issue #318): a rule the municipality can put in force city-wide or in
    /// a district, through politics (decision kind <see cref="Decisions.Policy"/> unless it
    /// names another), that residents feel while it is in force. Built-in ones are in
    /// <see cref="PolicyDefaults"/>; packages add or replace them with <c>policies</c> files
    /// (<see cref="PolicyReader"/>, format in docs/POLITICS.md "Policies").
    /// </summary>
    public sealed class PolicyDefinition
    {
        /// <summary>Stable id ("speed_limit"); a package's own are "package/id" when it replaces nothing.</summary>
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>English, translated when shown.</summary>
        public string Description;

        /// <summary>A group for the UI: "traffic", "parking", "taxes"...</summary>
        public string Category = "general";

        public PolicyScopes Scopes = PolicyScopes.Both;

        /// <summary>The ruleset's approvals kind that decides it.</summary>
        public string Decision = Decisions.Policy;

        public PolicyMechanism Mechanism;

        public PolicyValue Value;

        /// <summary>Where it pushes the town on the ideology axes, when proposed.</summary>
        public Ideology Stance;

        /// <summary>
        /// What residents living where it is in force feel, per topic (index by
        /// <see cref="Topic"/>), satisfaction basis points at the default value. Felt as long as
        /// it is in force; the same numbers say what its neighbours expect when it is proposed.
        /// </summary>
        public readonly int[] ResidentImpactBp = new int[Topics.Count];

        /// <summary>What the whole town expects of it, per topic, when it is proposed (a district's policy is mostly a local matter).</summary>
        public readonly int[] TownImpactBp = new int[Topics.Count];

        /// <summary>
        /// Asset date lines it puts in force while enacted ("core.europe-vehicles/city-bus =
        /// never"), as <c>SetAssetDateOverridesCommand</c> takes them (docs/ASSETS.md). City-wide
        /// only: assets have no district.
        /// </summary>
        public IReadOnlyList<string> AssetDates = Array.Empty<string>();

        /// <summary>The package that declared it; null for the built-in ones.</summary>
        public string Package;

        public bool Allows(byte district) => district == 0 ? (Scopes & PolicyScopes.City) != 0 : (Scopes & PolicyScopes.District) != 0;

        /// <summary>Whether a value is one this policy takes (0 for a policy without a value).</summary>
        public bool InRange(int value) => Value.Has ? value >= Value.Min && value <= Value.Max : value == 0;

        /// <summary>The value enacted when none is given.</summary>
        public int DefaultValue => Value.Has ? Value.Default : 0;

        /// <summary>
        /// How strongly it is felt at <paramref name="value"/>, in basis points of the effects
        /// as given (at the default): the distance from neutral over the default's, from -2x
        /// to 2x. A policy without a value, a choice, or one whose default is neutral is felt as given.
        /// </summary>
        public int EffectScaleBp(int value)
        {
            if (!Value.Has || Value.IsChoice || Value.Default == Value.Neutral)
            {
                return 10_000;
            }

            long scale = (long)(value - Value.Neutral) * 10_000 / (Value.Default - Value.Neutral);
            return (int)Math.Max(-20_000, Math.Min(20_000, scale));
        }

        /// <summary>Whether its number is a speed: content gives it in km/h.</summary>
        public bool IsSpeed => Value.Has && !Value.IsChoice && Value.Unit == "km/h"; // units-ignore: the unit content names it in

        /// <summary>A value as the player reads it: the choice's English name, or the number and unit ("30 km/h", "+10 %").</summary>
        public string ValueText(int value)
        {
            if (!Value.Has)
            {
                return string.Empty;
            }

            if (Value.IsChoice)
            {
                int i = value - Value.Min;
                return i >= 0 && i < Value.Choices.Count ? Value.Choices[i] : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            // A charge is held in cents; its unit starts with the base money's "€" ("€/h"), shown as the
            // ruleset's currency shows money (issue #772), with what the charge is per after it.
            if (Mechanism == PolicyMechanism.ParkingCharge || Mechanism == PolicyMechanism.RideHailLevy || Mechanism == PolicyMechanism.CarShareLicence)
            {
                string per = (Value.Unit ?? string.Empty).TrimStart('€');
                return Setup.DisplayUnits.Money(value / 100.0, Mechanism == PolicyMechanism.CarShareLicence ? "#,0" : "#,0.00") + per;
            }

            string number = (Mechanism == PolicyMechanism.PropertyTax && value > 0 ? "+" : string.Empty) + value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (IsSpeed) return Setup.DisplayUnits.Speed(value); // in the reader's units (#776)

            return string.IsNullOrEmpty(Value.Unit) ? number : number + " " + Value.Unit;
        }

        public override string ToString() => Id;
    }
}
