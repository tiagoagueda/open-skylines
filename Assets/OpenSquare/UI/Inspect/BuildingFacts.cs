using OpenSquare.Core.Localization;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;

namespace OpenSquare.UI
{
    /// <summary>How a line of an inspect panel is coloured.</summary>
    public enum FactTone : byte
    {
        Normal,
        Good,
        Warning,
        Bad,
    }

    /// <summary>One thing the inspect panel says, in English (translate it when shown), and how good it is.</summary>
    public readonly struct Fact
    {
        public readonly string English;
        public readonly FactTone Tone;

        public Fact(string english, FactTone tone)
        {
            English = english;
            Tone = tone;
        }

        public override string ToString() => $"{English} ({Tone})";
    }

    /// <summary>
    /// What the building inspect panel says about a building's state, Unity-free
    /// so it can be tested: its utilities (an outage told from a building never
    /// connected), its building or demolition stage, the use of its floors.
    /// Every text is English marked for translation; the panel translates it.
    /// </summary>
    public static class BuildingFacts
    {
        /// <summary>Electricity, after the last solve; <paramref name="neverConnected"/> from the building's hookup record.</summary>
        public static Fact Power(PowerService service, bool neverConnected) => service switch
        {
            PowerService.On => new Fact(Translations.Mark("Powered"), FactTone.Good),
            PowerService.Tripped => new Fact(Translations.Mark("Power cut: a line or transformer on the way tripped on overload"), FactTone.Bad),
            PowerService.Shed => new Fact(Translations.Mark("Power cut: not enough supply, so this building was shed"), FactTone.Bad),
            _ => neverConnected
                ? new Fact(Translations.Mark("Never connected to the grid: no power line reaches its street"), FactTone.Bad)
                : new Fact(Translations.Mark("No power: not connected to a line that leads to a supply"), FactTone.Warning),
        };

        /// <summary>Water, after the last solve.</summary>
        public static Fact Water(WaterService service, bool neverConnected) => service switch
        {
            WaterService.Ok => new Fact(Translations.Mark("Water at a good pressure"), FactTone.Good),
            WaterService.LowPressure => new Fact(Translations.Mark("Low water pressure: the upper floors are dry. Ground this high needs a pumping station or a water tower on higher ground to raise it"), FactTone.Warning),
            WaterService.HighPressure => new Fact(Translations.Mark("Water pressure too high: leaks and bursts"), FactTone.Warning),
            WaterService.Short => new Fact(Translations.Mark("Short of water: the pipes or sources are too small"), FactTone.Warning),
            WaterService.Dry => new Fact(Translations.Mark("No water arrives: the ground is higher than the water can rise"), FactTone.Bad),
            WaterService.Untreated => new Fact(Translations.Mark("No drinking water: its main carries raw water that has not been through a treatment works"), FactTone.Bad),
            _ => neverConnected
                ? new Fact(Translations.Mark("Never connected to the water mains: no main reaches its street"), FactTone.Bad)
                : new Fact(Translations.Mark("No water: not connected to a main with water"), FactTone.Warning),
        };

        /// <summary>Wastewater, after the last solve.</summary>
        public static Fact Sewage(DrainService service, bool neverConnected) => service switch
        {
            DrainService.Ok => new Fact(Translations.Mark("Sewage flows away"), FactTone.Good),
            DrainService.NoOutlet => new Fact(Translations.Mark("Sewage has nowhere to go: the sewers lead to no treatment works or outfall"), FactTone.Bad),
            DrainService.BackedUp => new Fact(Translations.Mark("Sewage backs up: more flows in than the sewers take"), FactTone.Bad),
            _ => neverConnected
                ? new Fact(Translations.Mark("Never connected to a sewer: wastewater soaks into the ground"), FactTone.Bad)
                : new Fact(Translations.Mark("No sewer: not connected"), FactTone.Warning),
        };

        /// <summary>Gas, district heat, fibre, telephone or cable television: served, cut, or not there.</summary>
        public static Fact Line(PowerService service) => service switch
        {
            PowerService.On => new Fact(Translations.Mark("Connected"), FactTone.Good),
            PowerService.Tripped or PowerService.Shed => new Fact(Translations.Mark("Cut"), FactTone.Bad),
            _ => new Fact(Translations.Mark("Not connected"), FactTone.Normal),
        };

        /// <summary>What heats the building, by its <c>HeatSource</c> number (electricity 0, gas 1, district heat 2), and whether that is cut.</summary>
        public static Fact Heating(int source, bool cut) => source switch
        {
            2 => cut
                ? new Fact(Translations.Mark("Heating cut: district heat does not reach it"), FactTone.Bad)
                : new Fact(Translations.Mark("Heated by district heating"), FactTone.Good),
            1 => cut
                ? new Fact(Translations.Mark("Heating cut: gas does not reach it"), FactTone.Bad)
                : new Fact(Translations.Mark("Heated by gas"), FactTone.Good),
            _ => new Fact(Translations.Mark("Heated by electricity"), FactTone.Normal),
        };

        /// <summary>The step a building site is at.</summary>
        public static string Phase(SitePhase phase) => phase switch
        {
            SitePhase.SetUp => Translations.Mark("Setting up the site"),
            SitePhase.Excavation => Translations.Mark("Digging the basements"),
            SitePhase.Foundations => Translations.Mark("Foundations"),
            SitePhase.Structure => Translations.Mark("Structure going up"),
            SitePhase.Envelope => Translations.Mark("Walls, windows and roof"),
            SitePhase.Finishing => Translations.Mark("Finishing"),
            _ => Translations.Mark("Finished"),
        };

        /// <summary>The step a demolition is at.</summary>
        public static string Demolition(DemolitionPhase phase) => phase switch
        {
            DemolitionPhase.StripOut => Translations.Mark("Stripping out"),
            DemolitionPhase.TakeDown => Translations.Mark("Coming down"),
            DemolitionPhase.Clearance => Translations.Mark("Clearing the site"),
            _ => Translations.Mark("Gone"),
        };

        /// <summary>A use of floor area, by its <c>BuildingUse</c> number (housing 0 to farming 4).</summary>
        public static string Use(int use) => use switch
        {
            0 => Translations.Mark("Homes"),
            1 => Translations.Mark("Shops"),
            2 => Translations.Mark("Offices"),
            3 => Translations.Mark("Industry"),
            4 => Translations.Mark("Farming"),
            _ => Translations.Mark("Other"),
        };

        /// <summary>What holds a firm back today (<c>Firm.Hindered</c>), in English marked for translation, or null.</summary>
        public static string FirmHindrance(string hindered) => hindered switch
        {
            null => null,
            "no power" => Translations.Mark("Held back today: no power"),
            "no water" => Translations.Mark("Held back today: no water"),
            "slow broadband" => Translations.Mark("Held back today: slow broadband"),
            "flood repairs" => Translations.Mark("Held back today: flood repairs"),
            _ => Translations.Mark("Held back today"),
        };

        /// <summary>
        /// A building a flood damaged (issue #241), as an English format for
        /// the inspect panel. Under water still: {0} the water inside, {1} the
        /// damage so far. Being repaired: {0} the damage, {1} the days left.
        /// </summary>
        public static Fact FloodDamage(bool underWater) => underWater
            ? new Fact(Translations.Mark("Flooded: {0} of water inside, {1} of damage so far"), FactTone.Bad)
            : new Fact(Translations.Mark("Flood repairs: {0} of damage, {1} more days"), FactTone.Warning);

        /// <summary>Broadband speed in the largest unit that keeps it readable: kbit/s, Mbit/s or Gbit/s, as (value, English unit format).</summary>
        public static (double value, string format) Speed(long kbps) =>
            kbps >= 1_000_000 ? (kbps / 1_000_000.0, Translations.Mark("{0} Gbit/s"))
            : kbps >= 1_000 ? (kbps / 1_000.0, Translations.Mark("{0} Mbit/s"))
            : (kbps, Translations.Mark("{0} kbit/s"));
    }
}
