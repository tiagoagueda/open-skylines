using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>What a telecommunications technology travels over.</summary>
    public enum TelecomMedium : byte
    {
        /// <summary>Twisted copper pairs from a telephone exchange.</summary>
        Copper,
        /// <summary>Optical fibre from a fibre exchange.</summary>
        Fibre,
        /// <summary>Radio from a mast or transmitter: no line to the building.</summary>
        Air,
        /// <summary>Coaxial cable from a cable television headend.</summary>
        Coax,
        /// <summary>A dish on the building, pointed at a satellite: no network on the ground.</summary>
        Satellite,
    }

    /// <summary>
    /// The technologies of the telecommunications network, wired and over the
    /// air. Each comes into service in a year and may be switched off in
    /// another (<see cref="TelecomEras"/>). Part of the save format: append,
    /// never renumber.
    /// </summary>
    public enum TelecomTechnology : byte
    {
        None,
        /// <summary>The telephone over copper: voice only.</summary>
        Telephone,
        /// <summary>A modem on the telephone line: 56 kbit/s at best, and the phone is busy meanwhile.</summary>
        DialUp,
        /// <summary>ADSL on the telephone line: fast near the exchange, slow and then nothing 5 km out.</summary>
        Adsl,
        /// <summary>ADSL2+: up to 24 Mbit/s, still falling with distance.</summary>
        Adsl2,
        /// <summary>VDSL: 50 to 100 Mbit/s, but only within about 1.5 km of the exchange (or a street cabinet).</summary>
        Vdsl,
        /// <summary>Fibre to the home (GPON): 100 Mbit/s at first, a gigabit later, whatever the distance.</summary>
        Fibre,
        /// <summary>Analogue television from a transmitter: picture only, no data, fading with distance.</summary>
        AnalogTv,
        /// <summary>Digital terrestrial television (DVB-T): more channels, but it fails abruptly at the edge of its range.</summary>
        DigitalTv,
        /// <summary>Television over a broadband line (IPTV), where the line is fast enough.</summary>
        Iptv,
        /// <summary>2G (GSM): voice and text, then a trickle of data (GPRS).</summary>
        Gsm,
        /// <summary>3G (UMTS, then HSPA): mobile internet, a few Mbit/s shared in the cell.</summary>
        Umts,
        /// <summary>4G (LTE): tens of Mbit/s, the cell shared by all in it.</summary>
        Lte,
        /// <summary>5G (NR): hundreds of Mbit/s with a large cell capacity, but short range.</summary>
        Nr,
        /// <summary>Cable television over coaxial cable from a headend: many channels, a clean picture.</summary>
        CableTv,
        /// <summary>Cable broadband (DOCSIS) on the same coax: fast, faster with each generation, shared by the street at the busy hour.</summary>
        Docsis,
        /// <summary>Satellite television to a dish: anywhere the sky is open, no network needed.</summary>
        SatelliteTv,
        /// <summary>Broadband from a geostationary satellite: anywhere, but slow, and the long way up and down makes it lag.</summary>
        SatelliteBroadband,
        /// <summary>Broadband from a low-orbit constellation: fast and with little lag, but a cell's capacity is shared by everyone under it.</summary>
        LeoBroadband,
    }

    /// <summary>What a technology can do: its speed, its cell, its reach.</summary>
    public sealed class TelecomTechnologySpec
    {
        public TelecomTechnology Technology;
        public TelecomMedium Medium;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>Ruleset key (<c>telecom.&lt;key&gt;</c> for the first year, <c>&lt;key&gt;_until</c> for the switch-off).</summary>
        public string Key;

        /// <summary>Default first year in service and year of switch-off (0: never), European averages.</summary>
        public int FromYear, UntilYear;

        /// <summary>Most a single premises gets, kbit/s; 0 for broadcast and voice only.</summary>
        public long PeakKbps;

        /// <summary>Over the air: what one cell carries, kbit/s, shared by the premises using it at the busy hour.</summary>
        public long CellKbps;

        /// <summary>Over the air: how far a macro mast reaches, metres. Copper: how far from the exchange it works at all.</summary>
        public int RangeM;

        /// <summary>Broadcast television rather than data.</summary>
        public bool Television;
    }

    /// <summary>
    /// When each telecommunications technology is in service: the defaults
    /// below (European averages), or the ruleset's <c>telecom</c> table (see
    /// docs/RULESETS.md). The game date decides what can be built and what
    /// premises get.
    /// </summary>
    public sealed class TelecomEras
    {
        static TelecomEras s_Current;

        /// <summary>The eras of the game in progress; <see cref="Default"/> until a ruleset sets them.</summary>
        public static TelecomEras Current
        {
            get => s_Current ??= Default();
            set => s_Current = value;
        }

        readonly Dictionary<TelecomTechnology, (int from, int until)> m_Years = new Dictionary<TelecomTechnology, (int, int)>();

        /// <summary>The year the old analogue television transmitters go dark.</summary>
        public int AnalogSwitchOffYear => Until(TelecomTechnology.AnalogTv);

        public static TelecomEras Default()
        {
            var eras = new TelecomEras();
            foreach (TelecomTechnologySpec spec in Telecom.Specs)
            {
                eras.Set(spec.Technology, spec.FromYear, spec.UntilYear);
            }

            return eras;
        }

        public TelecomEras Clone()
        {
            var copy = new TelecomEras();
            foreach (KeyValuePair<TelecomTechnology, (int from, int until)> kv in m_Years)
            {
                copy.m_Years[kv.Key] = kv.Value;
            }

            return copy;
        }

        /// <summary>Sets the first year in service and the year of switch-off (0: never).</summary>
        public void Set(TelecomTechnology technology, int fromYear, int untilYear) => m_Years[technology] = (fromYear, untilYear);

        public int From(TelecomTechnology technology) => m_Years.TryGetValue(technology, out var y) ? y.from : 0;

        public int Until(TelecomTechnology technology) => m_Years.TryGetValue(technology, out var y) ? y.until : 0;

        /// <summary>In service in <paramref name="year"/>: from its first year until (not including) its switch-off.</summary>
        public bool Available(TelecomTechnology technology, int year)
        {
            if (technology == TelecomTechnology.None || !m_Years.TryGetValue(technology, out var y))
            {
                return false;
            }

            return year >= y.from && (y.until == 0 || year < y.until);
        }
    }

    /// <summary>What a premises gets from the telecommunications network.</summary>
    public struct TelecomAccess
    {
        /// <summary>The technology its data comes over, or None.</summary>
        public TelecomTechnology Data;

        /// <summary>Its data speed at the busy hour, kbit/s.</summary>
        public long DataKbps;

        /// <summary>How it gets television, or None.</summary>
        public TelecomTechnology Television;

        /// <summary>It has a telephone (a copper line, or a mobile signal).</summary>
        public bool Telephone;

        /// <summary>Mobile phones in the street around it at the busy hour (<see cref="TelecomPremises.StreetPeople"/> who carry one).</summary>
        public long StreetPhones;

        /// <summary>The generation those phones get (None: no signal in the street).</summary>
        public TelecomTechnology StreetMobile;

        /// <summary>What each of those phones gets at the busy hour, kbit/s (0 with no signal, or voice only).</summary>
        public long StreetKbps;
    }

    /// <summary>What the buildings of the city get from the telecommunications network, after a solve.</summary>
    public struct TelecomTotals
    {
        public int Year;

        /// <summary>What people expect of a line this year, kbit/s.</summary>
        public long ExpectedKbps;

        public int Buildings;

        /// <summary>Buildings whose internet comes over fibre, a telephone line (dial-up or DSL), a mobile cell, cable or a satellite dish.</summary>
        public int OnFibre, OnCopper, OnMobile, OnCable, OnSatellite;

        /// <summary>Buildings slower than expected (or with nothing), and with no television though it is expected.</summary>
        public int Short, NoTelevision;

        /// <summary>Buildings watching analogue, digital, broadband, cable or satellite television.</summary>
        public int AnalogTv, DigitalTv, Iptv, CableTv, SatelliteTv;

        /// <summary>Sum of every building's speed, kbit/s, for the average.</summary>
        public long TotalKbps;

        public readonly long AverageKbps => Buildings == 0 ? 0 : TotalKbps / Buildings;

        /// <summary>Mobile phones in the street at the busy hour, and how many of them have no signal.</summary>
        public long StreetPhones, StreetNoSignal;

        /// <summary>Sum over the phones in the street of what each gets, kbit/s, for the average.</summary>
        public long StreetTotalKbps;

        /// <summary>What a phone in the street gets on average at the busy hour, kbit/s (no signal counts as nothing).</summary>
        public readonly long AverageStreetKbps => StreetPhones == 0 ? 0 : StreetTotalKbps / StreetPhones;

        public void Add(in TelecomAccess a, bool shortOfBroadband, bool noTelevision)
        {
            TelecomTechnologySpec spec = Telecom.SpecOf(a.Data);
            if (a.Data == TelecomTechnology.Fibre) OnFibre++;
            else if (spec != null && spec.Medium == TelecomMedium.Copper) OnCopper++;
            else if (spec != null && spec.Medium == TelecomMedium.Air) OnMobile++;
            else if (spec != null && spec.Medium == TelecomMedium.Coax) OnCable++;
            else if (spec != null && spec.Medium == TelecomMedium.Satellite) OnSatellite++;
            if (shortOfBroadband) Short++;
            if (noTelevision) NoTelevision++;
            switch (a.Television)
            {
                case TelecomTechnology.AnalogTv: AnalogTv++; break;
                case TelecomTechnology.DigitalTv: DigitalTv++; break;
                case TelecomTechnology.Iptv: Iptv++; break;
                case TelecomTechnology.CableTv: CableTv++; break;
                case TelecomTechnology.SatelliteTv: SatelliteTv++; break;
            }

            TotalKbps += a.DataKbps;
            StreetPhones += a.StreetPhones;
            if (a.StreetMobile == TelecomTechnology.None) StreetNoSignal += a.StreetPhones;
            StreetTotalKbps += a.StreetPhones * a.StreetKbps;
        }
    }

    /// <summary>A mast or transmitter in the telecom solve.</summary>
    public struct TelecomMast
    {
        public float X, Z;

        /// <summary>A television transmitter (broadcast only), not a mobile mast.</summary>
        public bool Television;

        /// <summary>A small cell: 4G and 5G only, a few hundred metres, its own capacity.</summary>
        public bool SmallCell;
    }

    /// <summary>
    /// People travelling at one place when the networks are solved (#578): a vehicle or
    /// pedestrian in traffic, or a transit vehicle's riders. Those who carry a phone load
    /// the best cell there at the busy hour, as the people in the street do.
    /// </summary>
    public struct TelecomTraveller
    {
        public float X, Z;

        /// <summary>The real people it stands for (a sampled trip's weight, a vehicle's riders).</summary>
        public long People;
    }

    /// <summary>One building in the telecom solve.</summary>
    public struct TelecomPremises
    {
        public float X, Z;

        /// <summary>Premises in it (lines it would take).</summary>
        public long Lines;

        /// <summary>Its fibre line is lit.</summary>
        public bool Fibre;

        /// <summary>Its copper line works (connected, within the exchange's capacity).</summary>
        public bool Copper;

        /// <summary>Length of its copper line from the exchange, metres (along the cables).</summary>
        public long CopperMetres;

        /// <summary>Its cable television line is lit (connected to a working headend).</summary>
        public bool Coax;

        /// <summary>
        /// People out in the street around it at the busy hour (<see cref="Telecom.StreetPeople"/>):
        /// those who carry a phone load the best cell in reach, whatever the building's own line.
        /// </summary>
        public long StreetPeople;
    }

    /// <summary>
    /// Telecommunications: fibre, copper and the airwaves. Every building takes
    /// the best data it can get, wired first (fibre, else copper whose speed
    /// falls with the line's length), else a mobile cell whose capacity its
    /// users share at the busy hour; television comes from a transmitter in
    /// range, or over a fast enough line. What counts as enough rises with the
    /// years (<see cref="ExpectedKbps"/>).
    /// </summary>
    public static class Telecom
    {
        /// <summary>Share of premises on line at the busy hour, thousandths: what a mobile cell is divided by.</summary>
        public const int BusyHourPermille = 100;

        /// <summary>
        /// Share of the phones in the street using data at the busy hour,
        /// thousandths: fewer than the homes on a mobile line (<see cref="BusyHourPermille"/>),
        /// but enough to fill a busy cell.
        /// </summary>
        public const int StreetBusyHourPermille = 50;

        /// <summary>How far a small cell reaches, metres, whatever it carries.</summary>
        public const int SmallCellRangeM = 250;

        /// <summary>A small cell carries this share of a macro cell's capacity, thousandths (fewer antennas, but few users).</summary>
        public const int SmallCellCapacityPermille = 500;

        /// <summary>A broadband line this fast or faster carries television too (IPTV), kbit/s.</summary>
        public const long IptvMinKbps = 8_000;

        /// <summary>Within this share of its range analogue television is clean; beyond it the picture fades to snow, thousandths.</summary>
        public const int AnalogCleanPermille = 700;

        public static readonly IReadOnlyList<TelecomTechnologySpec> Specs = new List<TelecomTechnologySpec>
        {
            Spec(TelecomTechnology.Telephone, TelecomMedium.Copper, Translations.Mark("Telephone"), "telephone", 1880, 0, 0, 0, 0),
            Spec(TelecomTechnology.DialUp, TelecomMedium.Copper, Translations.Mark("Dial-up modem"), "dial_up", 1991, 0, 56, 0, 0),
            Spec(TelecomTechnology.Adsl, TelecomMedium.Copper, Translations.Mark("ADSL"), "adsl", 1999, 0, 8_000, 0, 5_500),
            Spec(TelecomTechnology.Adsl2, TelecomMedium.Copper, Translations.Mark("ADSL2+"), "adsl2", 2004, 0, 24_000, 0, 5_500),
            Spec(TelecomTechnology.Vdsl, TelecomMedium.Copper, Translations.Mark("VDSL"), "vdsl", 2008, 0, 100_000, 0, 1_500),
            Spec(TelecomTechnology.Fibre, TelecomMedium.Fibre, Translations.Mark("Fibre to the home"), "fibre", 2007, 0, 1_000_000, 0, 20_000),
            Spec(TelecomTechnology.AnalogTv, TelecomMedium.Air, Translations.Mark("Analogue television"), "analog_tv", 1936, 2012, 0, 0, 60_000, tv: true),
            Spec(TelecomTechnology.DigitalTv, TelecomMedium.Air, Translations.Mark("Digital terrestrial television (DVB-T)"), "dvb_t", 2009, 0, 0, 0, 40_000, tv: true),
            Spec(TelecomTechnology.Iptv, TelecomMedium.Fibre, Translations.Mark("Television over broadband"), "iptv", 2006, 0, 0, 0, 0, tv: true),
            Spec(TelecomTechnology.Gsm, TelecomMedium.Air, Translations.Mark("2G (GSM)"), "gsm", 1991, 2030, 40, 200, 8_000),
            Spec(TelecomTechnology.Umts, TelecomMedium.Air, Translations.Mark("3G (UMTS)"), "umts", 2001, 2025, 7_000, 21_000, 3_000),
            Spec(TelecomTechnology.Lte, TelecomMedium.Air, Translations.Mark("4G (LTE)"), "lte", 2009, 0, 75_000, 300_000, 2_000),
            Spec(TelecomTechnology.Nr, TelecomMedium.Air, Translations.Mark("5G (NR)"), "nr", 2019, 0, 1_000_000, 3_000_000, 800),
            Spec(TelecomTechnology.CableTv, TelecomMedium.Coax, Translations.Mark("Cable television"), "cable_tv", 1980, 0, 0, 0, 0, tv: true),
            Spec(TelecomTechnology.Docsis, TelecomMedium.Coax, Translations.Mark("Cable broadband (DOCSIS)"), "docsis", 1998, 0, 1_000_000, 0, 0),
            Spec(TelecomTechnology.SatelliteTv, TelecomMedium.Satellite, Translations.Mark("Satellite television"), "satellite_tv", 1989, 0, 0, 0, 0, tv: true),
            Spec(TelecomTechnology.SatelliteBroadband, TelecomMedium.Satellite, Translations.Mark("Satellite broadband"), "satellite_broadband", 2011, 0, 20_000, 300_000, SatelliteCellM),
            Spec(TelecomTechnology.LeoBroadband, TelecomMedium.Satellite, Translations.Mark("Low-orbit satellite broadband"), "leo_broadband", 2021, 0, 200_000, 2_000_000, SatelliteCellM),
        };

        /// <summary>Cable broadband at the busy hour gives this share of its peak, thousandths: the street shares the coax.</summary>
        public const int DocsisBusyHourPermille = 600;

        /// <summary>Side of the square of ground under one satellite beam or cell, metres: its users share its capacity.</summary>
        public const int SatelliteCellM = 5_000;

        /// <summary>
        /// A geostationary link lags (some 600 ms there and back), so it feels
        /// like this share of its speed, thousandths, when people judge their
        /// broadband (<see cref="NoBroadband"/>).
        /// </summary>
        public const int SatelliteLagPermille = 250;

        /// <summary>Cable broadband's peak in a year: DOCSIS 1 and 2 (10 Mbit/s), 3.0 from 2010 (200 Mbit/s), 3.1 from 2016 (a gigabit).</summary>
        public static long DocsisKbps(int year, TelecomEras eras) =>
            !eras.Available(TelecomTechnology.Docsis, year) ? 0 : year < 2010 ? 10_000 : year < 2016 ? 200_000 : SpecOf(TelecomTechnology.Docsis).PeakKbps;

        static TelecomTechnologySpec Spec(TelecomTechnology t, TelecomMedium m, string name, string key, int from, int until, long peakKbps, long cellKbps, int rangeM, bool tv = false) =>
            new TelecomTechnologySpec { Technology = t, Medium = m, Name = name, Key = key, FromYear = from, UntilYear = until, PeakKbps = peakKbps, CellKbps = cellKbps, RangeM = rangeM, Television = tv };

        public static TelecomTechnologySpec SpecOf(TelecomTechnology technology)
        {
            foreach (TelecomTechnologySpec s in Specs)
            {
                if (s.Technology == technology)
                {
                    return s;
                }
            }

            return null;
        }

        /// <summary>
        /// What people expect of a line in a year, kbit/s: nothing before the
        /// web, then a modem, then always-on broadband that keeps getting
        /// faster. Below it a building counts as without broadband.
        /// </summary>
        public static long ExpectedKbps(int year) =>
            year < 1996 ? 0 : year < 2002 ? 28 : year < 2006 ? 512 : year < 2010 ? 2_000 : year < 2015 ? 8_000 : year < 2020 ? 30_000 : 100_000;

        /// <summary>Whether people expect television at all in a year (once the first transmitters are on the air).</summary>
        public static bool TelevisionExpected(int year, TelecomEras eras) => year >= eras.From(TelecomTechnology.AnalogTv) + 10;

        /// <summary>Fibre's speed in a year: 100 Mbit/s at first, a gigabit from 2015.</summary>
        public static long FibreKbps(int year, TelecomEras eras) =>
            !eras.Available(TelecomTechnology.Fibre, year) ? 0 : year < 2015 ? 100_000 : SpecOf(TelecomTechnology.Fibre).PeakKbps;

        /// <summary>
        /// A copper line's best speed and the technology giving it: VDSL close
        /// to the exchange, ADSL2+ or ADSL falling off with length to nothing
        /// at their reach, else a dial-up modem; voice only before modems.
        /// </summary>
        public static (TelecomTechnology technology, long kbps) CopperKbps(int year, long metres, TelecomEras eras)
        {
            TelecomTechnology best = eras.Available(TelecomTechnology.Telephone, year) ? TelecomTechnology.Telephone : TelecomTechnology.None;
            long kbps = 0;
            void Try(TelecomTechnology t, long k)
            {
                if (eras.Available(t, year) && k > kbps)
                {
                    best = t;
                    kbps = k;
                }
            }

            Try(TelecomTechnology.DialUp, SpecOf(TelecomTechnology.DialUp).PeakKbps);
            Try(TelecomTechnology.Adsl, Falloff(SpecOf(TelecomTechnology.Adsl), metres));
            Try(TelecomTechnology.Adsl2, Falloff(SpecOf(TelecomTechnology.Adsl2), metres));
            Try(TelecomTechnology.Vdsl, Falloff(SpecOf(TelecomTechnology.Vdsl), metres));
            return (best, kbps);
        }

        /// <summary>
        /// DSL over a line of this length: full speed for the first 300 m,
        /// then falling in a straight line to an eighth at its reach, and
        /// nothing beyond.
        /// </summary>
        static long Falloff(TelecomTechnologySpec spec, long metres)
        {
            const long Full = 300;
            if (metres > spec.RangeM)
            {
                return 0;
            }

            if (metres <= Full)
            {
                return spec.PeakKbps;
            }

            long span = Math.Max(1, spec.RangeM - Full);
            long floor = spec.PeakKbps / 8;
            return spec.PeakKbps - (spec.PeakKbps - floor) * (metres - Full) / span;
        }

        /// <summary>How far a mast carries a technology, metres (0: it does not carry it).</summary>
        public static int RangeM(TelecomMast mast, TelecomTechnology technology)
        {
            TelecomTechnologySpec spec = SpecOf(technology);
            if (spec == null || spec.Medium != TelecomMedium.Air || spec.Television != mast.Television)
            {
                return 0;
            }

            if (mast.SmallCell)
            {
                return technology == TelecomTechnology.Lte || technology == TelecomTechnology.Nr ? Math.Min(SmallCellRangeM, spec.RangeM) : 0;
            }

            return spec.RangeM;
        }

        static readonly TelecomTechnology[] Mobile = { TelecomTechnology.Gsm, TelecomTechnology.Umts, TelecomTechnology.Lte, TelecomTechnology.Nr };

        /// <summary>
        /// What each premises gets this year. Wired lines first; where a mobile
        /// cell would do better, the premises goes to the best cell in reach
        /// (5G before 4G before 3G), and each cell's capacity is shared by its
        /// users at the busy hour (<see cref="BusyHourPermille"/>), no one
        /// getting more than the technology's peak. Television comes from the
        /// nearest transmitter's broadcast in reach, or over a fast line.
        /// Deterministic: in the order given.
        /// </summary>
        public static TelecomAccess[] Solve(int year, IReadOnlyList<TelecomPremises> premises, IReadOnlyList<TelecomMast> masts, TelecomEras eras = null,
            Dictionary<(int mast, TelecomTechnology tech), long> cellUsers = null, IReadOnlyList<TelecomTraveller> travellers = null)
        {
            eras ??= TelecomEras.Current;
            var result = new TelecomAccess[premises.Count];

            // Wired.
            for (int i = 0; i < premises.Count; i++)
            {
                TelecomPremises p = premises[i];
                ref TelecomAccess a = ref result[i];
                if (p.Fibre && eras.Available(TelecomTechnology.Fibre, year))
                {
                    a.Data = TelecomTechnology.Fibre;
                    a.DataKbps = FibreKbps(year, eras);
                    a.Telephone = true;
                }
                else if (p.Copper)
                {
                    (TelecomTechnology t, long kbps) = CopperKbps(year, p.CopperMetres, eras);
                    a.Telephone = t != TelecomTechnology.None;
                    if (kbps > 0)
                    {
                        a.Data = t;
                        a.DataKbps = kbps;
                    }
                }

                // Cable broadband where its coax is lit and it beats the line (it carries a telephone too).
                long cable = p.Coax ? DocsisKbps(year, eras) * DocsisBusyHourPermille / 1000 : 0;
                if (cable > a.DataKbps)
                {
                    a.Data = TelecomTechnology.Docsis;
                    a.DataKbps = cable;
                    a.Telephone = true;
                }
            }

            // Mobile: each premises picks its best cell (mast, technology), if it beats the line; the phones in the
            // street around it take their best cell whatever the line. A cell's users at the busy hour, in thousandths.
            var cell = new (int mast, TelecomTechnology tech)[premises.Count];
            var street = new (int mast, TelecomTechnology tech)[premises.Count];
            // The users of each cell at the busy hour, in thousandths; the caller's dictionary keeps them (the street coverage map, #578).
            Dictionary<(int mast, TelecomTechnology tech), long> users = cellUsers ?? new Dictionary<(int mast, TelecomTechnology tech), long>();
            users.Clear();
            int phonePermille = PhonePermille(year, eras);
            for (int i = 0; i < premises.Count; i++)
            {
                TelecomPremises p = premises[i];
                (int mast, TelecomTechnology tech, long bestPeak) best = BestCell(year, masts, p.X, p.Z, eras);
                cell[i] = (best.mast, best.tech);
                long bestPeak = best.bestPeak;
                if (best.mast >= 0)
                {
                    result[i].Telephone = true;   // a mobile signal: at least a telephone
                }

                street[i] = cell[i];
                result[i].StreetPhones = p.StreetPeople <= 0 ? 0 : p.StreetPeople * phonePermille / 1000;
                result[i].StreetMobile = street[i].tech;
                if (street[i].mast >= 0 && bestPeak > 0 && result[i].StreetPhones > 0)
                {
                    users.TryGetValue(street[i], out long su);
                    users[street[i]] = su + result[i].StreetPhones * StreetBusyHourPermille;
                }

                if (cell[i].mast >= 0)
                {
                    if (bestPeak <= result[i].DataKbps)
                    {
                        cell[i] = (-1, TelecomTechnology.None);
                        continue;
                    }

                    users.TryGetValue(cell[i], out long u);
                    users[cell[i]] = u + Math.Max(1, p.Lines) * BusyHourPermille;
                }
            }

            // People travelling (#578): in traffic and on transit, their phones load the best cell where they are, as the street's do.
            if (travellers != null)
            {
                for (int i = 0; i < travellers.Count; i++)
                {
                    TelecomTraveller tr = travellers[i];
                    long phones = tr.People <= 0 ? 0 : tr.People * phonePermille / 1000;
                    if (phones <= 0) continue;
                    (int mast, TelecomTechnology tech, long peak) best = BestCell(year, masts, tr.X, tr.Z, eras);
                    if (best.mast < 0 || best.peak <= 0) continue;
                    users.TryGetValue((best.mast, best.tech), out long tu);
                    users[(best.mast, best.tech)] = tu + phones * StreetBusyHourPermille;
                }
            }

            long CellShare((int mast, TelecomTechnology tech) c) => Telecom.CellShare(year, masts, users, c.mast, c.tech);

            for (int i = 0; i < premises.Count; i++)
            {
                if (street[i].mast >= 0 && result[i].StreetPhones > 0)
                {
                    result[i].StreetKbps = CellShare(street[i]);
                }

                if (cell[i].mast < 0)
                {
                    continue;
                }

                long share = CellShare(cell[i]);
                if (share > result[i].DataKbps)
                {
                    result[i].Data = cell[i].tech;
                    result[i].DataKbps = share;
                }
            }

            // Satellite broadband: a dish where the ground falls short, the beam's capacity shared by its square of ground.
            TelecomTechnology dish = eras.Available(TelecomTechnology.LeoBroadband, year) ? TelecomTechnology.LeoBroadband
                : eras.Available(TelecomTechnology.SatelliteBroadband, year) ? TelecomTechnology.SatelliteBroadband : TelecomTechnology.None;
            if (dish != TelecomTechnology.None)
            {
                TelecomTechnologySpec spec = SpecOf(dish);
                var onDish = new bool[premises.Count];
                var square = new (long, long)[premises.Count];
                var dishUsers = new Dictionary<(long, long), long>();
                for (int i = 0; i < premises.Count; i++)
                {
                    // A last resort: only where the ground gives less than half of what people expect (a dish
                    // costs more and lags; a VDSL line near its exchange keeps its customers), and the dish would do better.
                    long felt = Felt(result[i].Data, result[i].DataKbps);
                    if (felt * 2 >= ExpectedKbps(year) || Felt(dish, spec.PeakKbps) <= felt)
                    {
                        continue;
                    }

                    onDish[i] = true;
                    square[i] = ((long)Math.Floor(premises[i].X / spec.RangeM), (long)Math.Floor(premises[i].Z / spec.RangeM));
                    dishUsers.TryGetValue(square[i], out long u);
                    dishUsers[square[i]] = u + Math.Max(1, premises[i].Lines);
                }

                for (int i = 0; i < premises.Count; i++)
                {
                    if (!onDish[i])
                    {
                        continue;
                    }

                    long active = Math.Max(1, (dishUsers[square[i]] * BusyHourPermille + 999) / 1000);
                    long share = Math.Min(spec.PeakKbps, spec.CellKbps / active);
                    if (Felt(dish, share) > Felt(result[i].Data, result[i].DataKbps))
                    {
                        result[i].Data = dish;
                        result[i].DataKbps = share;
                    }
                }
            }

            // Television, the best in reach: over the line (cable, then broadband), a broadcast, else a satellite dish.
            for (int i = 0; i < premises.Count; i++)
            {
                TelecomPremises p = premises[i];
                if (p.Coax && eras.Available(TelecomTechnology.CableTv, year))
                {
                    result[i].Television = TelecomTechnology.CableTv;
                    continue;
                }

                for (int m = 0; m < masts.Count; m++)
                {
                    if (!masts[m].Television)
                    {
                        continue;
                    }

                    float dx = masts[m].X - p.X, dz = masts[m].Z - p.Z;
                    double d = Math.Sqrt(dx * (double)dx + dz * (double)dz);
                    if (eras.Available(TelecomTechnology.DigitalTv, year) && d <= RangeM(masts[m], TelecomTechnology.DigitalTv))
                    {
                        result[i].Television = TelecomTechnology.DigitalTv;
                        break;
                    }

                    if (eras.Available(TelecomTechnology.AnalogTv, year) && d <= RangeM(masts[m], TelecomTechnology.AnalogTv))
                    {
                        result[i].Television = TelecomTechnology.AnalogTv;
                    }
                }

                if (result[i].Television == TelecomTechnology.None && eras.Available(TelecomTechnology.Iptv, year) &&
                    (result[i].Data == TelecomTechnology.Fibre || result[i].Data == TelecomTechnology.Vdsl || result[i].Data == TelecomTechnology.Adsl2) &&
                    result[i].DataKbps >= IptvMinKbps)
                {
                    result[i].Television = TelecomTechnology.Iptv;
                }

                // Nothing on the ground: a dish, wherever the sky is open.
                if (result[i].Television == TelecomTechnology.None && eras.Available(TelecomTechnology.SatelliteTv, year))
                {
                    result[i].Television = TelecomTechnology.SatelliteTv;
                }
            }

            return result;
        }

        /// <summary>
        /// The best cell in reach of a point (the fastest generation's peak; on a tie the
        /// first mast, then the older generation, as listed): its mast (-1 when none
        /// reaches), the generation, and that generation's peak this year (-1 when none).
        /// </summary>
        public static (int mast, TelecomTechnology tech, long peak) BestCell(int year, IReadOnlyList<TelecomMast> masts, float x, float z, TelecomEras eras = null)
        {
            eras ??= TelecomEras.Current;
            (int mast, TelecomTechnology tech, long peak) best = (-1, TelecomTechnology.None, -1);
            for (int m = 0; m < masts.Count; m++)
            {
                float dx = masts[m].X - x, dz = masts[m].Z - z;
                double d = Math.Sqrt(dx * (double)dx + dz * (double)dz);
                foreach (TelecomTechnology t in Mobile)
                {
                    int range = RangeM(masts[m], t);
                    if (range <= 0 || d > range || !eras.Available(t, year))
                    {
                        continue;
                    }

                    long peak = MobilePeakKbps(t, year);
                    if (peak > best.peak)
                    {
                        best = (m, t, peak);
                    }
                }
            }

            return best;
        }

        /// <summary>
        /// What one user of a cell gets at the busy hour, kbit/s: the cell's capacity (half for a
        /// small cell) shared by its <paramref name="users"/> (thousandths of a user at the busy
        /// hour, as <see cref="Solve"/> counts them), never above the generation's peak.
        /// </summary>
        public static long CellShare(int year, IReadOnlyList<TelecomMast> masts, IReadOnlyDictionary<(int mast, TelecomTechnology tech), long> users, int mast,
            TelecomTechnology tech)
        {
            long capacity = SpecOf(tech).CellKbps;
            if (masts[mast].SmallCell)
            {
                capacity = capacity * SmallCellCapacityPermille / 1000;
            }

            long u = 0;
            if (users != null) users.TryGetValue((mast, tech), out u);
            long active = Math.Max(1, (u + 999) / 1000);
            return Math.Min(MobilePeakKbps(tech, year), capacity / active);
        }

        /// <summary>
        /// People out in the street around a building at the busy hour, by what
        /// it is: half a person per home (of some 2.4 people, those out nearby),
        /// three per shop or office job (the workers and their customers), one per
        /// factory job, two per public job (pupils, patients, visitors).
        /// </summary>
        public static long StreetPeople(ConsumerCategory category, int units) =>
            units <= 0 ? 0 : category switch
            {
                ConsumerCategory.Residential => (units + 1) / 2,
                ConsumerCategory.Commercial => units * 3L,
                ConsumerCategory.Industrial => units,
                _ => units * 2L,
            };

        /// <summary>
        /// Share of people who carry a mobile phone, thousandths, by the years
        /// since the first network (GSM): a few at first, most within ten
        /// years, everyone after twenty.
        /// </summary>
        public static int PhonePermille(int year, TelecomEras eras = null)
        {
            eras ??= TelecomEras.Current;
            int since = year - eras.From(TelecomTechnology.Gsm);
            return since < 0 ? 0 : since < 4 ? 50 : since < 8 ? 300 : since < 12 ? 700 : since < 20 ? 900 : 1000;
        }

        /// <summary>
        /// The mobile generations switched off by a year (2G and 3G by default,
        /// see <see cref="TelecomEras"/>), oldest first: masts stop carrying them,
        /// and phones and premises that had only them lose their signal.
        /// </summary>
        public static List<TelecomTechnology> MobileSwitchedOff(int year, TelecomEras eras = null)
        {
            eras ??= TelecomEras.Current;
            var off = new List<TelecomTechnology>();
            foreach (TelecomTechnology t in Mobile)
            {
                int until = eras.Until(t);
                if (until != 0 && year >= until)
                {
                    off.Add(t);
                }
            }

            return off;
        }

        /// <summary>A mobile technology's peak in a year: GSM carries no data before GPRS (2000), 3G is faster once HSPA comes (2006).</summary>
        public static long MobilePeakKbps(TelecomTechnology technology, int year) => technology switch
        {
            TelecomTechnology.Gsm => year < 2000 ? 0 : SpecOf(technology).PeakKbps,
            TelecomTechnology.Umts => year < 2006 ? 384 : SpecOf(technology).PeakKbps,
            _ => SpecOf(technology)?.PeakKbps ?? 0,
        };

        /// <summary>
        /// Whether a premises falls short of what people expect of broadband in
        /// a year. A geostationary satellite's lag makes it feel slower than it
        /// is (<see cref="SatelliteLagPermille"/>).
        /// </summary>
        public static bool NoBroadband(in TelecomAccess access, int year) => Felt(access.Data, access.DataKbps) < ExpectedKbps(year);

        /// <summary>How fast a link feels, kbit/s: its speed, less for a geostationary satellite's lag. People choose and judge by it.</summary>
        public static long Felt(TelecomTechnology technology, long kbps) =>
            technology == TelecomTechnology.SatelliteBroadband ? kbps * SatelliteLagPermille / 1000 : kbps;

        /// <summary>Whether a premises lacks the television people expect in a year.</summary>
        public static bool NoTelevision(in TelecomAccess access, int year, TelecomEras eras = null) =>
            access.Television == TelecomTechnology.None && TelevisionExpected(year, eras ?? TelecomEras.Current);

        /// <summary>
        /// Length of line from the nearest source along a graph's links, metres,
        /// for every node (long.MaxValue where no source reaches): how far a
        /// copper pair runs from its exchange.
        /// </summary>
        public static long[] LineMetres(UtilityGraph graph)
        {
            var dist = new long[graph.Nodes.Count];
            for (int i = 0; i < dist.Length; i++)
            {
                dist[i] = long.MaxValue;
            }

            var adjacent = new List<(int to, long length)>[dist.Length];
            for (int i = 0; i < adjacent.Length; i++)
            {
                adjacent[i] = new List<(int, long)>();
            }

            foreach (UtilityGraphLink l in graph.Links)
            {
                adjacent[l.A].Add((l.B, Math.Max(0, l.LengthM)));
                adjacent[l.B].Add((l.A, Math.Max(0, l.LengthM)));
            }

            var queue = new SortedSet<(long d, int node)>();
            foreach (UtilitySource s in graph.Sources)
            {
                if (dist[s.Node] != 0)
                {
                    dist[s.Node] = 0;
                    queue.Add((0, s.Node));
                }
            }

            while (queue.Count > 0)
            {
                (long d, int n) = queue.Min;
                queue.Remove(queue.Min);
                foreach ((int to, long length) in adjacent[n])
                {
                    long next = d + length;
                    if (next < dist[to])
                    {
                        if (dist[to] != long.MaxValue)
                        {
                            queue.Remove((dist[to], to));
                        }

                        dist[to] = next;
                        queue.Add((next, to));
                    }
                }
            }

            return dist;
        }
    }
}
