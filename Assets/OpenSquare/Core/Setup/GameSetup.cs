using System;
using OpenSquare.Core.Calendar;

namespace OpenSquare.Core.Setup
{
    /// <summary>Sandbox (everything open, no objectives) or a scenario with a starting point and objectives.</summary>
    public enum GameMode : byte
    {
        Sandbox,
        Scenario,
    }

    /// <summary>
    /// Cheats are chosen when a game starts and stay for that game. They turn
    /// off some achievements (each achievement declares which it allows).
    /// </summary>
    [Flags]
    public enum Cheats : uint
    {
        None = 0,

        /// <summary>The budget never runs out.</summary>
        UnlimitedMoney = 1 << 0,

        /// <summary>
        /// Natural resources never run out or limit where they are worked:
        /// every site reaches every deposit (aggregates, clay, ore, oil and
        /// gas, forest, fish), so the raw materials they give can be made
        /// anywhere the land use allows, and wells never lower the water
        /// table. Money is the separate <see cref="UnlimitedMoney"/>; goods
        /// are still made and bought. See docs/ECONOMY.md.
        /// </summary>
        UnlimitedResources = 1 << 1,

        /// <summary>Govern the chosen municipality without winning an election.</summary>
        TakeMunicipalityWithoutElection = 1 << 2,

        /// <summary>Construction finishes the moment it is placed.</summary>
        InstantConstruction = 1 << 3,

        /// <summary>Any disaster can be triggered by hand, including unrealistic ones.</summary>
        GodModeDisasters = 1 << 4,

        /// <summary>
        /// God mode: the player also acts as the central government, and may
        /// build, demolish, buy and sell national assets and services
        /// (motorways, heavy rail, the national grid, state health and police)
        /// outside the normal political process.
        /// </summary>
        GodModeGovernment = 1 << 5,

        /// <summary>
        /// Every asset at any date: the calendar no longer limits what can be
        /// built, grown or ordered (a 1900 city with LED street lamps). Bans
        /// by policy still hold. See docs/ASSETS.md "Overriding dates".
        /// </summary>
        AnyEraAssets = 1 << 6,
    }

    /// <summary>Which side a mode drives or runs on.</summary>
    public enum TrafficSide : byte
    {
        Right,
        Left,
    }

    /// <summary>
    /// Side of the road or track per transport mode. Part of the game's rules,
    /// not a display option: lanes, junctions, stations and signals follow it.
    /// </summary>
    [Serializable]
    public struct TrafficSides : IEquatable<TrafficSides>
    {
        public TrafficSide Road;
        public TrafficSide HeavyRail;
        public TrafficSide LightRail;
        public TrafficSide Tram;
        public TrafficSide Metro;

        /// <summary>Roads on the right, heavy rail on the left track, light rail, tram and metro on the right.</summary>
        public static TrafficSides Default => new TrafficSides
        {
            Road = TrafficSide.Right,
            HeavyRail = TrafficSide.Left,
            LightRail = TrafficSide.Right,
            Tram = TrafficSide.Right,
            Metro = TrafficSide.Right,
        };

        public readonly bool Equals(TrafficSides o) =>
            Road == o.Road && HeavyRail == o.HeavyRail && LightRail == o.LightRail && Tram == o.Tram && Metro == o.Metro;

        public override readonly bool Equals(object obj) => obj is TrafficSides o && Equals(o);

        public override readonly int GetHashCode() =>
            (int)Road | (int)HeavyRail << 1 | (int)LightRail << 2 | (int)Tram << 3 | (int)Metro << 4;
    }

    /// <summary>Whether natural disasters happen by themselves.</summary>
    public enum DisasterSetting : byte
    {
        Off,
        On,
    }

    /// <summary>
    /// How long building takes (issue #633): building permits, private
    /// building and demolition sites, road building and rebuilding, tunnels,
    /// dams and airports. Maintenance, repairs and the calendar itself are
    /// not changed. Saved as a byte: append only.
    /// </summary>
    public enum ConstructionSpeed : byte
    {
        /// <summary>The ruleset's own times: a house takes months.</summary>
        Realistic,

        /// <summary>A fifth of the ruleset's times.</summary>
        Brisk,

        /// <summary>A fiftieth of the ruleset's times: a house takes a few days.</summary>
        Fast,
    }

    /// <summary>
    /// The arithmetic of <see cref="ConstructionSpeed"/>. Integers only, so
    /// every machine gets the same times.
    /// </summary>
    public static class ConstructionSpeeds
    {
        public static bool IsValid(ConstructionSpeed speed) =>
            speed == ConstructionSpeed.Realistic || speed == ConstructionSpeed.Brisk || speed == ConstructionSpeed.Fast;

        /// <summary>The share of the realistic time a build takes, in thousandths.</summary>
        public static int Permille(ConstructionSpeed speed) => speed switch
        {
            ConstructionSpeed.Brisk => 200,
            ConstructionSpeed.Fast => 20,
            _ => 1000,
        };

        /// <summary>A realistic number of days at this speed: rounded up, at least one; none stays none.</summary>
        public static int Days(int realisticDays, ConstructionSpeed speed) =>
            realisticDays <= 0 ? 0 : (int)Math.Max(1L, ((long)realisticDays * Permille(speed) + 999) / 1000);

        /// <summary>
        /// Moves a time of works under way when the speed changes: its distance
        /// from <paramref name="now"/> (ahead or behind) is scaled, so what was
        /// done stays the same share and what is left takes the new speed.
        /// </summary>
        public static long Rescale(long time, long now, ConstructionSpeed from, ConstructionSpeed to) =>
            now + (time - now) * Permille(to) / Permille(from);

        /// <summary>The same for works kept as a start and a whole number of days.</summary>
        public static void Rescale(ref long startMs, ref int days, long now, ConstructionSpeed from, ConstructionSpeed to)
        {
            if (days <= 0 || from == to) return;
            int scaled = (int)Math.Max(1L, ((long)days * Permille(to) + Permille(from) - 1) / Permille(from));
            startMs = now - (now - startMs) * scaled / days;
            days = scaled;
        }
    }

    /// <summary>
    /// The cards the new-game screen offers (issue #644). Not saved: a card
    /// only chooses a <see cref="GameMode"/> and cheats.
    /// </summary>
    public enum NewGameCard : byte
    {
        Creative,
        Sandbox,

        /// <summary>Not playable yet: population milestones (issue #647).</summary>
        Career,
        Scenario,
    }

    public static class NewGameCards
    {
        /// <summary>The cheats a Creative game starts with.</summary>
        public const Cheats CreativeCheats = Cheats.UnlimitedMoney | Cheats.UnlimitedResources | Cheats.InstantConstruction | Cheats.AnyEraAssets;

        public static bool IsAvailable(NewGameCard card) => card != NewGameCard.Career;

        /// <summary>
        /// Goes from one card to another: the game mode, and the cheats, which
        /// Creative brings and takes away again. Otherwise the player's cheats
        /// stand. The same card again, or one that is not available, changes
        /// nothing. Returns the card now chosen.
        /// </summary>
        public static NewGameCard Choose(GameSetup setup, NewGameCard from, NewGameCard to)
        {
            if (!IsAvailable(to) || to == from) return from;
            setup.Mode = to == NewGameCard.Scenario ? GameMode.Scenario : GameMode.Sandbox;
            if (to == NewGameCard.Creative) setup.Cheats = CreativeCheats;
            else if (from == NewGameCard.Creative) setup.Cheats = Cheats.None;
            return to;
        }
    }

    /// <summary>The difficulty presets (issue #645). Not saved: a setup's values say which it is (<see cref="Difficulty.Of"/>).</summary>
    public enum DifficultyPreset : byte
    {
        Relaxed,
        Standard,
        Hard,

        /// <summary>The player's own values.</summary>
        Custom,
    }

    /// <summary>
    /// How hard a game is (issue #645): the starting money, the demand and the
    /// upkeep as percentages of what the ruleset says (so a ruleset's own
    /// figures stay its region's), the construction speed and how often
    /// disasters come. Chosen when the game starts and saved with it.
    /// Integer arithmetic for money, so every machine gets the same figures.
    /// </summary>
    public static class Difficulty
    {
        public const int Usual = 100;

        public const int MinStartMoney = 25, MaxStartMoney = 400, StartMoneyStep = 25;
        public const int MinDemand = 50, MaxDemand = 200, DemandStep = 5;
        public const int MinUpkeep = 50, MaxUpkeep = 200, UpkeepStep = 5;

        /// <summary>A percentage within a range; none given (0 or less) is the usual 100.</summary>
        public static int Clamp(int percent, int min, int max) => percent <= 0 ? Usual : Math.Max(min, Math.Min(max, percent));

        /// <summary>The nearest step of a slider within its range.</summary>
        public static int Snap(int percent, int min, int max, int step) => Clamp((percent + step / 2) / step * step, min, max);

        /// <summary>An amount (not negative) at a percentage; none given (0 or less) leaves it as it is.</summary>
        public static long Scale(long amount, int percent) => percent <= 0 || percent == Usual ? amount : amount * percent / Usual;

        /// <summary>
        /// A running cost of the municipality at this game's upkeep, as the
        /// budget books it (<c>MunicipalBudget.SetRecurring</c>). For panels
        /// that work a cost out themselves, so they show what the city pays.
        /// </summary>
        public static long Upkeep(long cents) => Scale(cents, GameSetup.Current.UpkeepPercent);

        /// <summary>
        /// Sets a preset's values; <see cref="DifficultyPreset.Custom"/> changes
        /// nothing. Standard is what a new game starts from
        /// (<see cref="GameSetup.ForNewGame"/>).
        /// </summary>
        public static void Apply(GameSetup setup, DifficultyPreset preset)
        {
            if (preset == DifficultyPreset.Custom) return;
            bool relaxed = preset == DifficultyPreset.Relaxed, hard = preset == DifficultyPreset.Hard;
            setup.StartMoneyPercent = relaxed ? 200 : hard ? 50 : Usual;
            setup.ConstructionSpeed = hard ? ConstructionSpeed.Brisk : GameSetup.NewGameConstructionSpeed;
            setup.DemandPercent = relaxed ? 125 : hard ? 75 : Usual;
            setup.UpkeepPercent = relaxed ? 75 : hard ? 125 : Usual;
            setup.Disasters = hard ? DisasterSetting.On : DisasterSetting.Off;
            setup.DisasterFrequency = hard ? 1.5f : 1f;
        }

        /// <summary>The preset a setup's values are, or <see cref="DifficultyPreset.Custom"/>. With disasters off their frequency does not count.</summary>
        public static DifficultyPreset Of(GameSetup setup)
        {
            for (DifficultyPreset preset = DifficultyPreset.Relaxed; preset < DifficultyPreset.Custom; preset++)
            {
                var of = new GameSetup();
                Apply(of, preset);
                if (setup.StartMoneyPercent == of.StartMoneyPercent && setup.ConstructionSpeed == of.ConstructionSpeed &&
                    setup.DemandPercent == of.DemandPercent && setup.UpkeepPercent == of.UpkeepPercent && setup.Disasters == of.Disasters &&
                    (of.Disasters == DisasterSetting.Off || Math.Abs(setup.DisasterFrequency - of.DisasterFrequency) < 0.01f))
                {
                    return preset;
                }
            }

            return DifficultyPreset.Custom;
        }
    }

    /// <summary>
    /// Everything chosen on the new-game screen that changes how the game
    /// plays. It belongs to the game (it will be stored in the save), so the
    /// simulation may read it; changing it during play goes through commands.
    /// Display preferences (language, units) are not here: they belong to the
    /// player's machine.
    /// </summary>
    [Serializable]
    public sealed class GameSetup
    {
        public const uint DefaultSeed = 2026;

        public GameMode Mode = GameMode.Sandbox;

        /// <summary>Scenario package and id when <see cref="Mode"/> is Scenario; empty in sandbox.</summary>
        public string ScenarioId = string.Empty;

        public Cheats Cheats = Cheats.None;

        public CalendarPace Pace = GameCalendar.DefaultPace;

        /// <summary>The speed the new-game screen offers first: a first house in minutes of play.</summary>
        public const ConstructionSpeed NewGameConstructionSpeed = ConstructionSpeed.Fast;

        /// <summary>
        /// How long building takes (<see cref="ConstructionSpeeds"/>); changed
        /// during play by <c>SetConstructionSpeedCommand</c>. A setup nobody
        /// chose (older saves, tests) is realistic; new games start from
        /// <see cref="ForNewGame"/>.
        /// </summary>
        public ConstructionSpeed ConstructionSpeed = ConstructionSpeed.Realistic;

        /// <summary>The setup a new game starts from before the player chooses anything.</summary>
        public static GameSetup ForNewGame() => new GameSetup { ConstructionSpeed = NewGameConstructionSpeed };

        public TrafficSides TrafficSides = TrafficSides.Default;

        public DisasterSetting Disasters = DisasterSetting.Off;

        /// <summary>Disasters per simulated decade, relative to a realistic rate (1 = realistic).</summary>
        public float DisasterFrequency = 1f;

        /// <summary>
        /// The money the game starts with, in percent of the ruleset's
        /// (<see cref="Difficulty"/>, #645); a scenario's own sum is not changed.
        /// </summary>
        public int StartMoneyPercent = Difficulty.Usual;

        /// <summary>How many want to move in, and how much space firms look for, in percent of usual (<see cref="Difficulty"/>, #645).</summary>
        public int DemandPercent = Difficulty.Usual;

        /// <summary>The municipality's monthly running costs, in percent of usual (<see cref="Difficulty"/>, #645).</summary>
        public int UpkeepPercent = Difficulty.Usual;

        /// <summary>
        /// A new generated map also gets a planned starter area by its road to
        /// the outside (the quick start, #636). Read only when the game starts,
        /// so not saved: what was planned is.
        /// </summary>
        [NonSerialized] public bool StarterArea;

        /// <summary>
        /// What the quick start plays (#636): a new game's usual choices, with
        /// the starter area, keeping from the player's last game only what
        /// belongs to where they play: the ruleset, the sides of the road and
        /// the packages.
        /// </summary>
        public static GameSetup QuickStart(GameSetup last)
        {
            GameSetup setup = ForNewGame();
            setup.StarterArea = true;
            if (last == null) return setup;
            setup.RulesetId = last.RulesetId ?? string.Empty;
            setup.TrafficSides = last.TrafficSides;
            setup.EnabledMods = (string[])(last.EnabledMods ?? Array.Empty<string>()).Clone();
            setup.LoadLast = (string[])(last.LoadLast ?? Array.Empty<string>()).Clone();
            return setup;
        }

        /// <summary>
        /// Which kinds of disaster happen, and how often (issue #765), as
        /// "kind id=percent" lines in ordinal order, only for kinds not at 100
        /// (<c>Core.Disasters.DisasterChoices</c>): 0 never happens, 200 twice
        /// as often. Empty: every kind as usual (as in older saves). Replaced,
        /// never changed in place; changed during play by
        /// <c>SetDisasterKindCommand</c>.
        /// </summary>
        public string[] DisasterKinds = Array.Empty<string>();

        /// <summary>
        /// Abandoned, burnt-out and destroyed buildings are pulled down on
        /// their own (issue #690). Off by default; changed during play by
        /// <c>SetClearRuinsCommand</c>.
        /// </summary>
        public bool ClearRuins;

        /// <summary>
        /// Climate change: off by default (decided 19 November 2026). When on,
        /// the climate warms from the start year (hotter, drier summers,
        /// heavier storms); see docs/SKY.md.
        /// </summary>
        public bool ClimateChange;

        /// <summary>
        /// On a real place, the new game starts with the existing city from
        /// OpenStreetMap: its streets, buildings and census population
        /// (issue #151; docs/MAPS.md "Importing the existing city"). Off by
        /// default (a real place brings land and water only: decided in the
        /// roadmap); the new-game screen remembers the last choice. Read only
        /// when the game starts, so not saved: what was imported is.
        /// </summary>
        public bool ImportExistingCity;

        /// <summary>Seed every random stream of the game derives from.</summary>
        public uint Seed = DefaultSeed;

        /// <summary>Calendar date the game starts on, in calendar milliseconds.</summary>
        public long StartCalendarMs = GameCalendar.DefaultStartMs;

        /// <summary>Money the municipality starts with, in cents, as a scenario sets it; -1 for the ruleset's default. Read by the budget once it exists.</summary>
        public long StartMoneyCents = -1;

        /// <summary>Lua ruleset the player picked, or empty for the game's default.</summary>
        public string RulesetId = string.Empty;

        /// <summary>Packages the player switched on, as "id" lines; core packages are always on.</summary>
        public string[] EnabledMods = Array.Empty<string>();

        /// <summary>
        /// Packages the player chose to win where enabled packages provide the
        /// same content (#410, an overlap's winner): they load after the
        /// others, the last named last; dependencies still load first. The
        /// resolved order is recorded in each save, which keeps it.
        /// </summary>
        public string[] LoadLast = Array.Empty<string>();

        /// <summary>
        /// Achievements ("package/id") whose unlocks this game has: those of
        /// the player's profile when the game started, plus those earned in
        /// it, in ordinal order. Assets and features an achievement unlocks
        /// stay locked until it is here (docs/ACHIEVEMENTS.md "Unlocks").
        /// Saved with the game, so every machine gates the same content.
        /// Replaced, never changed in place, when it grows.
        /// </summary>
        public string[] Achievements = Array.Empty<string>();

        /// <summary>
        /// The city's own name (issue #626), cleaned
        /// (<c>Core.Naming.CityNameCatalog.Clean</c>); empty to go by the
        /// map's name (a real place's, and older saves). Chosen on the
        /// new-game screen, changed during play by <c>SetCityNameCommand</c>.
        /// </summary>
        public string CityName = string.Empty;

        /// <summary>What the city is called: its own name, else <paramref name="mapName"/>.</summary>
        public string CityNameOr(string mapName) => string.IsNullOrEmpty(CityName) ? mapName : CityName;

        public bool Has(Cheats cheat) => (Cheats & cheat) == cheat;

        public GameSetup Clone()
        {
            var copy = (GameSetup)MemberwiseClone();
            copy.EnabledMods = (string[])EnabledMods.Clone();
            copy.LoadLast = (string[])(LoadLast ?? Array.Empty<string>()).Clone();
            copy.Achievements = (string[])(Achievements ?? Array.Empty<string>()).Clone();
            copy.DisasterKinds = (string[])(DisasterKinds ?? Array.Empty<string>()).Clone();
            return copy;
        }

        /// <summary>
        /// The setup of the running game. Set by the start menu before the city
        /// opens; a game started straight from a scene (the editor's Play button
        /// on the sandbox scene) gets the defaults.
        /// </summary>
        public static GameSetup Current { get; set; } = new GameSetup();

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Current = new GameSetup();
    }
}
