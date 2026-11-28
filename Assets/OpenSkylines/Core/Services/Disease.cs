using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Services
{
    /// <summary>How a disease reaches people.</summary>
    public enum DiseaseSpread : byte
    {
        /// <summary>From person to person: at home, at work, at school (influenza).</summary>
        Contact,

        /// <summary>Also from dirty water, sewage and rubbish (gastroenteritis): the place's environmental risk seeds it.</summary>
        Water,
    }

    /// <summary>
    /// A disease the city can catch (issue #290, docs/design/SERVICES.md
    /// "Disease"): how it spreads, how long people stay infectious and
    /// immune, its season, and how often an infection sends someone to
    /// hospital or kills. Rates are for an adult in the health expected for
    /// their age; <see cref="DiseaseRules.SeverityPercent"/> scales them by
    /// age and health. The game's are <see cref="Flu"/> and <see cref="Gastro"/>;
    /// an epidemic (disaster, #M9) may bring its own through
    /// <see cref="Epidemics.Seed(Pathogen, long, int)"/>. Saved with the epidemics.
    /// </summary>
    public sealed class Pathogen
    {
        public string Id;

        /// <summary>English name, marked for translation (shown with <c>Translations.T</c>).</summary>
        public string Name;

        public DiseaseSpread Spread;

        /// <summary>People each case infects in a city where nobody is immune, per cent (140 = 1.4).</summary>
        public int R0Percent = 140;

        /// <summary>Days a case stays infectious (and ill, when symptomatic).</summary>
        public int InfectiousDays = 4;

        /// <summary>Days the immunity lasts after recovery; 0: for life.</summary>
        public int ImmunityDays = 365;

        /// <summary>How much more people pass it on in mid-winter (and less in mid-summer), per cent; 0: no season.</summary>
        public int SeasonPercent;

        /// <summary>
        /// Infections brought in from outside, per billion people a day: in
        /// season only for a seasonal disease (rising to this in mid-winter),
        /// all year otherwise.
        /// </summary>
        public int ImportPpb;

        /// <summary>Per cent of infections ill enough to stay at home (the others hardly notice).</summary>
        public int SymptomaticPercent = 60;

        /// <summary>Infections admitted to hospital, per million.</summary>
        public int HospitalPpm;

        /// <summary>Infections that need an ambulance (life-threatening), per million.</summary>
        public int CriticalPpm;

        /// <summary>Infections that kill, per million, with the care the life table expects.</summary>
        public int FatalityPpm;

        /// <summary>Days in hospital of an admitted case.</summary>
        public int StayDays = 5;

        /// <summary>How well the vaccine protects, per cent; 0: there is none.</summary>
        public int VaccinePercent;

        /// <summary>New infections per billion people a day for each point of a place's environmental risk (<see cref="DiseaseRules.EnvironmentRisk"/>); <see cref="DiseaseSpread.Water"/> only.</summary>
        public int EnvironmentPpb;

        /// <summary>
        /// How much a dirty place spreads it from person to person (cholera,
        /// issue #353): contacts change by this per cent for each 25 points of
        /// the neighbourhood's environmental risk above 25 (and fall as much
        /// below), at least a tenth; 0: the place does not matter.
        /// </summary>
        public int RiskContactPercent;

        /// <summary>Seasonal influenza: winter peaks, a vaccine, harsh on the old.</summary>
        public static Pathogen Flu() => new Pathogen
        {
            Id = DiseaseRules.FluId, Name = Translations.Mark("Influenza"), Spread = DiseaseSpread.Contact,
            R0Percent = 135, InfectiousDays = 4, ImmunityDays = 365, SeasonPercent = 40, ImportPpb = 300,
            SymptomaticPercent = 60, HospitalPpm = 1_500, CriticalPpm = 250, FatalityPpm = 80, StayDays = 5, VaccinePercent = 50,
        };

        /// <summary>Gastroenteritis: caught from sewage, dirty water and rubbish, then from person to person.</summary>
        public static Pathogen Gastro() => new Pathogen
        {
            Id = DiseaseRules.GastroId, Name = Translations.Mark("Gastroenteritis"), Spread = DiseaseSpread.Water,
            R0Percent = 120, InfectiousDays = 3, ImmunityDays = 180, SeasonPercent = 15, ImportPpb = 0,
            SymptomaticPercent = 70, HospitalPpm = 600, CriticalPpm = 60, FatalityPpm = 10, StayDays = 2, EnvironmentPpb = 20,
        };

        /// <summary>The rates within their bounds, so a modded or seeded disease cannot break the arithmetic.</summary>
        public void Clamp()
        {
            if (string.IsNullOrEmpty(Id)) throw new ArgumentException("A disease needs an id.");
            Name = Name ?? Id;
            R0Percent = Math.Max(0, Math.Min(2_000, R0Percent));
            InfectiousDays = Math.Max(1, Math.Min(60, InfectiousDays));
            ImmunityDays = Math.Max(0, Math.Min(36_500, ImmunityDays));
            SeasonPercent = Math.Max(0, Math.Min(90, SeasonPercent));
            ImportPpb = Math.Max(0, Math.Min(1_000_000, ImportPpb));
            SymptomaticPercent = Math.Max(1, Math.Min(100, SymptomaticPercent));
            HospitalPpm = Math.Max(0, Math.Min(1_000_000, HospitalPpm));
            CriticalPpm = Math.Max(0, Math.Min(1_000_000, CriticalPpm));
            FatalityPpm = Math.Max(0, Math.Min(1_000_000, FatalityPpm));
            StayDays = Math.Max(1, Math.Min(90, StayDays));
            VaccinePercent = Math.Max(0, Math.Min(100, VaccinePercent));
            EnvironmentPpb = Math.Max(0, Math.Min(1_000_000, EnvironmentPpb));
            RiskContactPercent = Math.Max(0, Math.Min(200, RiskContactPercent));
        }

        /// <summary>A stable number for the disease's random draws (FNV-1a of the id).</summary>
        public ulong Key
        {
            get
            {
                ulong h = 14695981039346656037UL;
                foreach (char c in Id)
                {
                    h ^= c;
                    h *= 1099511628211UL;
                }

                return h;
            }
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.Write(Name ?? Id);
            w.Write((byte)Spread);
            w.Write(R0Percent);
            w.Write(InfectiousDays);
            w.Write(ImmunityDays);
            w.Write(SeasonPercent);
            w.Write(ImportPpb);
            w.Write(SymptomaticPercent);
            w.Write(HospitalPpm);
            w.Write(CriticalPpm);
            w.Write(FatalityPpm);
            w.Write(StayDays);
            w.Write(VaccinePercent);
            w.Write(EnvironmentPpb);
            w.Write(RiskContactPercent);
        }

        internal static Pathogen Read(BinaryReader r, int version)
        {
            var p = new Pathogen
            {
                Id = r.ReadString(), Name = r.ReadString(), Spread = (DiseaseSpread)r.ReadByte(), R0Percent = r.ReadInt32(), InfectiousDays = r.ReadInt32(),
                ImmunityDays = r.ReadInt32(), SeasonPercent = r.ReadInt32(), ImportPpb = r.ReadInt32(), SymptomaticPercent = r.ReadInt32(),
                HospitalPpm = r.ReadInt32(), CriticalPpm = r.ReadInt32(), FatalityPpm = r.ReadInt32(), StayDays = r.ReadInt32(),
                VaccinePercent = r.ReadInt32(), EnvironmentPpb = r.ReadInt32(),
            };
            if (version >= 2) p.RiskContactPercent = r.ReadInt32();
            p.Clamp();
            return p;
        }
    }

    /// <summary>
    /// The numbers of disease (issue #290): the neighbourhoods it spreads in,
    /// the season, crowding, the family doctor and the vaccine, how age and
    /// poor health make it worse, and the draws that say who falls ill.
    /// Integer arithmetic only, so replays agree.
    /// </summary>
    public static class DiseaseRules
    {
        public const string FluId = "flu";
        public const string GastroId = "gastro";

        /// <summary>The source name of disease's patients in <see cref="HealthCare.SetExtraInpatients"/>.</summary>
        public const string InpatientSource = "disease";

        /// <summary>Side of a neighbourhood, the patch the disease spreads in, metres.</summary>
        public const int CellMetres = 1000;

        /// <summary>Per cent of contacts made across the whole city (work, school, shops) rather than in the neighbourhood.</summary>
        public const int CityMixPercent = 35;

        /// <summary>Per cent of the contacts left during the school holidays.</summary>
        public const int SchoolHolidayContactPercent = 90;

        /// <summary>A billion: shares of people are kept in parts per billion.</summary>
        public const long Billion = 1_000_000_000L;

        /// <summary>The neighbourhood a place is in.</summary>
        public static long CellOf(float x, float z)
        {
            long cx = (long)Math.Floor(x / CellMetres), cz = (long)Math.Floor(z / CellMetres);
            return (cx << 32) | (uint)cz;
        }

        /// <summary>The centre of a neighbourhood, map metres.</summary>
        public static void CentreOf(long cell, out float x, out float z)
        {
            x = ((int)(cell >> 32) + 0.5f) * CellMetres;
            z = ((int)(uint)cell + 0.5f) * CellMetres;
        }

        /// <summary>
        /// How much more people pass a disease on this month, per cent: a
        /// cosine through the year, highest in January (northern winter) by
        /// <paramref name="amplitude"/> and lowest in July.
        /// </summary>
        public static int SeasonPercent(int month, int amplitude)
        {
            // cos(2π (month - 1) / 12), hundredths.
            int[] cos = { 100, 87, 50, 0, -50, -87, -100, -87, -50, 0, 50, 87 };
            int m = ((month - 1) % 12 + 12) % 12;
            return 100 + amplitude * cos[m] / 100;
        }

        /// <summary>People per home against a usual 2.5, per cent, from 70 to 160: crowded homes pass disease on.</summary>
        public static int CrowdingPercent(int people, int homes)
        {
            if (people <= 0) return 100;
            if (homes <= 0) return 160;
            return (int)Math.Max(70, Math.Min(160, (long)people * 40 / homes));
        }

        /// <summary>Per cent fewer contacts passing it on where a family doctor (a clinic) serves: earlier diagnosis and advice to stay home.</summary>
        public const int ClinicContactCut = 15;

        /// <summary>
        /// Contacts in a neighbourhood of environmental <paramref name="risk"/>
        /// for a disease the place spreads (<see cref="Pathogen.RiskContactPercent"/>),
        /// per cent: 100 at a risk of 25, <paramref name="riskContactPercent"/>
        /// more for each 25 above and less below, at least 10.
        /// </summary>
        public static int RiskContactPercent(int risk, int riskContactPercent) =>
            riskContactPercent <= 0 ? 100 : Math.Max(10, 100 + riskContactPercent * (Math.Max(0, Math.Min(100, risk)) - 25) / 25);

        /// <summary>
        /// The environmental risk at a home, 0 to 100: sewage and dirty wells
        /// (the sanitation hazard's health points, <c>HomeHazards.HealthPenalty</c>),
        /// rubbish piling up (<c>WasteRules</c> nuisance, 0 to 100) and polluted
        /// water nearby (raw-sewage ppm of the <c>water-pollution</c> layer).
        /// </summary>
        public static int EnvironmentRisk(int sanitationHealthPenalty, int wasteNuisance, float waterPpm) =>
            Math.Max(0, Math.Min(100, Math.Max(0, sanitationHealthPenalty) * 4 + Math.Max(0, Math.Min(100, wasteNuisance)) / 2 + WaterRisk(waterPpm)));

        /// <summary>Points of risk from polluted water: none under the bathing limit (100 ppm), 10 at it, 40 at heavy treatment (2 000 ppm) and above.</summary>
        public static int WaterRisk(float ppm)
        {
            if (!(ppm >= Utilities.SurfaceWaterPollution.BathingLimitPpm)) return 0;
            if (ppm >= Utilities.SurfaceWaterPollution.HeavyTreatmentPpm) return 40;
            return 10 + (int)(30f * (ppm - Utilities.SurfaceWaterPollution.BathingLimitPpm)
                / (Utilities.SurfaceWaterPollution.HeavyTreatmentPpm - Utilities.SurfaceWaterPollution.BathingLimitPpm));
        }

        /// <summary>
        /// Chronic ill health from living by polluted water (issue #290): health
        /// points off what people drift towards, none under the bathing limit,
        /// up to 5 at heavy treatment levels.
        /// </summary>
        public static int WaterHealthPenalty(float ppm) => (WaterRisk(ppm) + 7) / 8;

        /// <summary>
        /// How much worse than an adult in good health an infection is, per cent:
        /// by age (infants and the old), times their health against their age
        /// (<paramref name="healthMortalityPercent"/>, <c>Demography.HealthMortalityPercent</c>,
        /// 40 to 400): chronic illness makes disease dangerous.
        /// </summary>
        public static int SeverityPercent(int age, int healthMortalityPercent)
        {
            int byAge = age < 5 ? 150 : age < 15 ? 30 : age < 50 ? 60 : age < 65 ? 150 : age < 75 ? 500 : age < 85 ? 1_200 : 2_500;
            return byAge * Math.Max(0, Math.Min(400, healthMortalityPercent)) / 100;
        }

        /// <summary>
        /// Deaths against the care the life table expects, per cent, from the
        /// home's healthcare (0 to 100): 100 at the region's 60 points, 70 with
        /// full care, up to 160 with none; an overcrowded hospital system
        /// (<paramref name="cityOccupancyBp"/> over 10 000) adds up to half again.
        /// </summary>
        public static int CarePercent(int healthcare, int cityOccupancyBp)
        {
            int care = Math.Max(70, Math.Min(160, 160 - healthcare));
            if (cityOccupancyBp > 10_000) care = care * (100 + Math.Min(50, (cityOccupancyBp - 10_000) / 200)) / 100;
            return care;
        }

        /// <summary>
        /// Per cent of people who have this season's flu vaccine: the old most,
        /// more where a family doctor serves the home, more again with a
        /// vaccination campaign.
        /// </summary>
        public static int VaccineUptakePercent(int age, bool clinic, bool campaign)
        {
            int uptake = age >= 65 ? clinic ? 70 : 40 : clinic ? 15 : 5;
            return Math.Min(95, uptake + (campaign ? 15 : 0));
        }

        /// <summary>The flu season a day falls in: from October, the year it starts.</summary>
        public static int SeasonYear(int year, int month) => month >= 10 ? year : year - 1;

        /// <summary>Whether a person had this season's vaccine (one draw for the season).</summary>
        public static bool Vaccinated(uint seed, ulong personId, int seasonYear, int uptakePercent) =>
            uptakePercent > 0 && Hash(seed, 0x5641u, (ulong)(uint)seasonYear, personId) % 100 < (ulong)uptakePercent;

        /// <summary>
        /// Whether a person is ill with <paramref name="pathogen"/> on <paramref name="day"/>:
        /// their own episodes of <see cref="Pathogen.InfectiousDays"/> days
        /// (offset by person), each ill with the chance of the symptomatic share
        /// in their neighbourhood (<paramref name="infectedPpb"/>), raised for
        /// the unvaccinated so the ill come to that share
        /// (<paramref name="protectedPpm"/>: people the vaccine protects).
        /// <paramref name="startsToday"/>: today is the first day of the illness.
        /// </summary>
        public static bool IsIll(uint seed, Pathogen pathogen, ulong personId, int day, long infectedPpb, bool vaccinated, int protectedPpm, out bool startsToday)
        {
            startsToday = false;
            if (infectedPpb <= 0) return false;
            if (vaccinated && pathogen.VaccinePercent > 0 && Hash(seed, 0x5650u, pathogen.Key, personId) % 100 < (ulong)pathogen.VaccinePercent) return false;
            int days = Math.Max(1, pathogen.InfectiousDays);
            ulong key = pathogen.Key;
            int phase = (int)(Hash(seed, 0x5048u, key, personId) % (ulong)days);
            long shifted = (long)day + phase;
            long episode = shifted >= 0 ? shifted / days : (shifted - days + 1) / days;
            long chance = IllChancePpb(infectedPpb, pathogen.SymptomaticPercent, pathogen.VaccinePercent > 0 ? protectedPpm : 0);
            if ((long)(Hash(seed, 0x4550u, key ^ (ulong)episode, personId) % (ulong)Billion) >= chance) return false;
            startsToday = shifted - episode * days == 0;
            return true;
        }

        /// <summary>The chance, per billion, that someone not protected by the vaccine is ill: the symptomatic share, over the unprotected.</summary>
        public static long IllChancePpb(long infectedPpb, int symptomaticPercent, int protectedPpm)
        {
            long ill = Math.Max(0, Math.Min(Billion, infectedPpb)) * Math.Max(0, Math.Min(100, symptomaticPercent)) / 100;
            long open = 1_000_000 - Math.Max(0, Math.Min(900_000, protectedPpm));
            return Math.Min(Billion, ill * 1_000_000 / open);
        }

        /// <summary>
        /// What a new case comes to, from its own draws: <paramref name="dies"/>
        /// (fatality times severity times care), else <paramref name="critical"/>
        /// (an ambulance), else <paramref name="admitted"/> (a hospital bed).
        /// The rates are of infections; only the symptomatic are cases, so
        /// they are divided by <see cref="Pathogen.SymptomaticPercent"/>.
        /// </summary>
        public static void Outcome(uint seed, Pathogen pathogen, ulong personId, int day, int severityPercent, int carePercent,
            out bool dies, out bool critical, out bool admitted)
        {
            long perCase = 100L * Math.Max(0, severityPercent) / Math.Max(1, pathogen.SymptomaticPercent);
            long deathPpm = (long)pathogen.FatalityPpm * perCase / 100 * Math.Max(0, carePercent) / 100;
            long criticalPpm = (long)pathogen.CriticalPpm * perCase / 100;
            long hospitalPpm = (long)pathogen.HospitalPpm * perCase / 100;
            ulong key = pathogen.Key ^ ((ulong)(uint)day << 20);
            dies = (long)(Hash(seed, 0x4446u, key, personId) % 1_000_000UL) < deathPpm;
            critical = !dies && (long)(Hash(seed, 0x4443u, key, personId) % 1_000_000UL) < criticalPpm;
            admitted = !dies && !critical && (long)(Hash(seed, 0x4441u, key, personId) % 1_000_000UL) < hospitalPpm;
        }

        /// <summary>A well-mixed 64-bit draw of its inputs (SplitMix64).</summary>
        public static ulong Hash(uint seed, uint stream, ulong a, ulong b)
        {
            ulong x = Mix(((ulong)seed << 32) ^ stream);
            x = Mix(x ^ a);
            return Mix(x ^ b);
        }

        static ulong Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>One neighbourhood as the day's step sees it: its people, homes, family doctor, vaccine and environment.</summary>
    public struct DiseaseCell
    {
        public long Cell;
        public int People;

        /// <summary>Distinct homes (crowding is people per home).</summary>
        public int Homes;

        /// <summary>People whose home a clinic (category <c>health</c>) serves.</summary>
        public int ClinicPeople;

        /// <summary>People with this season's flu vaccine.</summary>
        public int VaccinatedPeople;

        /// <summary>Sum over people of the environmental risk at their home (<see cref="DiseaseRules.EnvironmentRisk"/>).</summary>
        public long RiskPoints;

        /// <summary>The mean environmental risk, 0 to 100.</summary>
        public int Risk => People > 0 ? (int)Math.Min(100, RiskPoints / People) : 0;

        /// <summary>Per million, the share of people the vaccine protects.</summary>
        public int ProtectedPpm(int vaccinePercent) =>
            People > 0 ? (int)((long)Math.Max(0, Math.Min(VaccinatedPeople, People)) * 1_000_000 / People * Math.Max(0, Math.Min(100, vaccinePercent)) / 100) : 0;
    }

    /// <summary>A disease in one neighbourhood: shares of its people infected and immune, and today's new infections.</summary>
    public struct DiseasePatch
    {
        public int People;
        public long InfectedPpb;
        public long RecoveredPpb;
        public long NewPpb;
    }

    /// <summary>A month of disease in numbers.</summary>
    public sealed class DiseaseStats
    {
        /// <summary>Infections, in billionths of a person (see <see cref="Infections"/>).</summary>
        public long InfectionsPpb;

        /// <summary>People who fell ill (the symptomatic).</summary>
        public int Cases;

        /// <summary>Working days missed by the ill.</summary>
        public int WorkAbsences;

        /// <summary>School and university days missed by the ill.</summary>
        public int SchoolAbsences;

        /// <summary>Cases that needed an ambulance.</summary>
        public int Critical;

        /// <summary>Cases admitted to a bed without an ambulance.</summary>
        public int Admitted;

        public int Deaths;

        /// <summary>Most people ill on one day.</summary>
        public int PeakIll;

        public long Infections => InfectionsPpb / DiseaseRules.Billion;

        internal void Write(BinaryWriter w)
        {
            w.Write(InfectionsPpb);
            w.Write(Cases);
            w.Write(WorkAbsences);
            w.Write(SchoolAbsences);
            w.Write(Critical);
            w.Write(Admitted);
            w.Write(Deaths);
            w.Write(PeakIll);
        }

        internal static DiseaseStats Read(BinaryReader r) => new DiseaseStats
        {
            InfectionsPpb = r.ReadInt64(), Cases = r.ReadInt32(), WorkAbsences = r.ReadInt32(), SchoolAbsences = r.ReadInt32(),
            Critical = r.ReadInt32(), Admitted = r.ReadInt32(), Deaths = r.ReadInt32(), PeakIll = r.ReadInt32(),
        };
    }

    /// <summary>
    /// The city's infectious disease as state (issue #290, docs/design/SERVICES.md
    /// "Disease"): for each disease, an SIR model per neighbourhood of
    /// <see cref="DiseaseRules.CellMetres"/> (shares infected and recovered),
    /// mixing within it and, for <see cref="DiseaseRules.CityMixPercent"/> of
    /// contacts, across the city (work and school). Stepped once a day by the
    /// simulation with each neighbourhood's people (<see cref="Step"/>);
    /// deterministic, pure and saved (<c>Simulation/Services/DiseaseSystem.cs</c>,
    /// section <c>services.disease</c>).
    /// <para>For epidemics (#M9): <see cref="Seed(Pathogen, long, int)"/> brings
    /// in cases of any disease (registering it).</para>
    /// </summary>
    public sealed class Epidemics
    {
        /// <summary>2: each disease's totals, the epidemic response and the epidemics (issue #353).</summary>
        public const int SaveVersion = 2;

        sealed class Track
        {
            public Pathogen Pathogen;
            public bool Announced;
            public DiseaseTotals Totals;
            public readonly SortedDictionary<long, DiseasePatch> Patches = new SortedDictionary<long, DiseasePatch>();
        }

        struct SeedOrder
        {
            public string Pathogen;
            public long Cell;
            public int People;
        }

        readonly SortedDictionary<string, Track> m_Tracks = new SortedDictionary<string, Track>(StringComparer.Ordinal);
        readonly List<SeedOrder> m_Seeds = new List<SeedOrder>();
        readonly SortedDictionary<int, int> m_Inpatients = new SortedDictionary<int, int>();

        public Epidemics() => AddBuiltins();

        /// <summary>A vaccination campaign is running: more people take the flu vaccine (<see cref="DiseaseRules.VaccineUptakePercent"/>).</summary>
        public bool Campaign;

        /// <summary>The city's response to epidemics (issue #353): fewer contacts, schools shut, a lockdown (<see cref="EpidemicRules"/>).</summary>
        public EpidemicResponse Response;

        /// <summary>The epidemics, under way and over (issue #353).</summary>
        public EpidemicLog Outbreaks { get; } = new EpidemicLog();

        public DiseaseStats Month { get; private set; } = new DiseaseStats();
        public DiseaseStats LastMonth { get; private set; } = new DiseaseStats();

        void AddBuiltins()
        {
            foreach (Pathogen p in new[] { Pathogen.Flu(), Pathogen.Gastro() })
            {
                if (!m_Tracks.ContainsKey(p.Id)) m_Tracks[p.Id] = new Track { Pathogen = p };
            }
        }

        /// <summary>The diseases, by id.</summary>
        public IEnumerable<Pathogen> Pathogens
        {
            get
            {
                foreach (Track t in m_Tracks.Values) yield return t.Pathogen;
            }
        }

        public Pathogen Find(string id) => id != null && m_Tracks.TryGetValue(id, out Track t) ? t.Pathogen : null;

        /// <summary>Adds a disease (or replaces the rates of one with its id, keeping where it is).</summary>
        public Pathogen Register(Pathogen pathogen)
        {
            if (pathogen == null) throw new ArgumentNullException(nameof(pathogen));
            pathogen.Clamp();
            if (m_Tracks.TryGetValue(pathogen.Id, out Track t)) t.Pathogen = pathogen;
            else m_Tracks[pathogen.Id] = new Track { Pathogen = pathogen };
            return pathogen;
        }

        /// <summary>
        /// Brings <paramref name="people"/> cases of <paramref name="pathogen"/>
        /// into a neighbourhood (<see cref="DiseaseRules.CellOf"/>), registering
        /// it; they count from the next day's step (into the most populous
        /// neighbourhood when nobody lives in that one). For the epidemic
        /// disaster (#M9) and the console.
        /// </summary>
        public void Seed(Pathogen pathogen, long cell, int people)
        {
            if (pathogen == null) throw new ArgumentNullException(nameof(pathogen));
            if (people <= 0) return;
            if (Find(pathogen.Id) != pathogen) Register(pathogen);
            m_Seeds.Add(new SeedOrder { Pathogen = pathogen.Id, Cell = cell, People = people });
        }

        /// <summary>As above, at a place.</summary>
        public void Seed(Pathogen pathogen, float x, float z, int people) => Seed(pathogen, DiseaseRules.CellOf(x, z), people);

        /// <summary>Cases waiting for the next step.</summary>
        public int SeedsPending => m_Seeds.Count;

        /// <summary>Whether cases of a disease wait for the next step.</summary>
        public bool IsSeedPending(string pathogen)
        {
            foreach (SeedOrder s in m_Seeds)
            {
                if (s.Pathogen == pathogen) return true;
            }

            return false;
        }

        /// <summary>Whether anyone anywhere is infected with a disease (even a fraction of a person).</summary>
        public bool HasInfectedPatch(string pathogen)
        {
            if (pathogen == null || !m_Tracks.TryGetValue(pathogen, out Track t)) return false;
            foreach (DiseasePatch p in t.Patches.Values)
            {
                if (p.InfectedPpb > 0) return true;
            }

            return false;
        }

        /// <summary>Nobody is infected with a disease any more (those who had it stay immune), and no cases of it wait (issue #353: an epidemic ended by hand).</summary>
        public void Eradicate(string pathogen)
        {
            m_Seeds.RemoveAll(s => s.Pathogen == pathogen);
            if (pathogen == null || !m_Tracks.TryGetValue(pathogen, out Track t)) return;
            var cells = new List<long>(t.Patches.Keys);
            foreach (long cell in cells)
            {
                DiseasePatch p = t.Patches[cell];
                p.RecoveredPpb = Math.Min(DiseaseRules.Billion, p.RecoveredPpb + p.InfectedPpb);
                p.InfectedPpb = 0;
                p.NewPpb = 0;
                t.Patches[cell] = p;
            }
        }

        /// <summary>A disease's cases, deaths and most ill on one day since it was registered (or the save that began counting).</summary>
        public DiseaseTotals Totals(string pathogen) =>
            pathogen != null && m_Tracks.TryGetValue(pathogen, out Track t) ? t.Totals : default;

        /// <summary>Someone fell ill with a disease.</summary>
        public void CountCase(string pathogen)
        {
            if (pathogen != null && m_Tracks.TryGetValue(pathogen, out Track t)) t.Totals.Cases++;
        }

        /// <summary>Someone died of a disease.</summary>
        public void CountDeath(string pathogen)
        {
            if (pathogen != null && m_Tracks.TryGetValue(pathogen, out Track t)) t.Totals.Deaths++;
        }

        /// <summary>So many are ill with a disease today (keeps the most).</summary>
        public void NoteIll(string pathogen, long ill)
        {
            if (pathogen != null && m_Tracks.TryGetValue(pathogen, out Track t)) t.Totals.PeakIll = (int)Math.Max(t.Totals.PeakIll, Math.Min(int.MaxValue, ill));
        }

        public bool TryPatch(string pathogen, long cell, out DiseasePatch patch)
        {
            patch = default;
            return pathogen != null && m_Tracks.TryGetValue(pathogen, out Track t) && t.Patches.TryGetValue(cell, out patch);
        }

        /// <summary>The share of a neighbourhood infected, per billion (0 when it has none).</summary>
        public long InfectedPpb(string pathogen, long cell) => TryPatch(pathogen, cell, out DiseasePatch p) ? p.InfectedPpb : 0;

        /// <summary>The neighbourhoods where a disease is or was, with their state.</summary>
        public IEnumerable<KeyValuePair<long, DiseasePatch>> Patches(string pathogen)
        {
            if (pathogen == null || !m_Tracks.TryGetValue(pathogen, out Track t)) yield break;
            foreach (KeyValuePair<long, DiseasePatch> kv in t.Patches) yield return kv;
        }

        /// <summary>People infected across the city now.</summary>
        public long Infected(string pathogen)
        {
            if (pathogen == null || !m_Tracks.TryGetValue(pathogen, out Track t)) return 0;
            long sum = 0;
            foreach (DiseasePatch p in t.Patches.Values) sum += p.InfectedPpb * p.People;
            return sum / DiseaseRules.Billion;
        }

        /// <summary>People who are or were infected and are still immune, across the city.</summary>
        public long Immune(string pathogen)
        {
            if (pathogen == null || !m_Tracks.TryGetValue(pathogen, out Track t)) return 0;
            long sum = 0;
            foreach (DiseasePatch p in t.Patches.Values) sum += p.RecoveredPpb * p.People;
            return sum / DiseaseRules.Billion;
        }

        /// <summary>
        /// One day of every disease. <paramref name="cells"/>: the
        /// neighbourhoods where people live today (any order; those not listed
        /// lose their state). <paramref name="month"/> 1 to 12 sets the season.
        /// </summary>
        public void Step(int month, bool schoolHoliday, IReadOnlyList<DiseaseCell> cells)
        {
            var byCell = new SortedDictionary<long, DiseaseCell>();
            if (cells != null)
            {
                foreach (DiseaseCell c in cells)
                {
                    if (c.People <= 0) continue;
                    if (byCell.TryGetValue(c.Cell, out DiseaseCell had))
                    {
                        had.People += c.People;
                        had.Homes += c.Homes;
                        had.ClinicPeople += c.ClinicPeople;
                        had.VaccinatedPeople += c.VaccinatedPeople;
                        had.RiskPoints += c.RiskPoints;
                        byCell[c.Cell] = had;
                    }
                    else
                    {
                        byCell[c.Cell] = c;
                    }
                }
            }

            long biggest = 0;
            int most = 0;
            long cityPeople = 0;
            foreach (DiseaseCell c in byCell.Values)
            {
                cityPeople += c.People;
                if (c.People > most)
                {
                    most = c.People;
                    biggest = c.Cell;
                }
            }

            // The epidemic response (issue #353): shut schools mix as in the holidays.
            bool schoolsOut = schoolHoliday || EpidemicRules.SchoolsShut(Response);
            foreach (Track t in m_Tracks.Values)
            {
                StepOne(t, month, schoolsOut, byCell, cityPeople, biggest);
            }

            m_Seeds.Clear();
        }

        void StepOne(Track t, int month, bool schoolHoliday, SortedDictionary<long, DiseaseCell> cells, long cityPeople, long biggest)
        {
            Pathogen p = t.Pathogen;

            // The share of the city infected yesterday, which work and school mix.
            long infectedPeoplePpb = 0;
            foreach (KeyValuePair<long, DiseasePatch> kv in t.Patches)
            {
                if (cells.ContainsKey(kv.Key)) infectedPeoplePpb += kv.Value.InfectedPpb * kv.Value.People;
            }

            long cityInfected = cityPeople > 0 ? infectedPeoplePpb / cityPeople : 0;

            // Cases brought in by hand, as shares of their neighbourhood today.
            var seeded = new Dictionary<long, long>();
            foreach (SeedOrder s in m_Seeds)
            {
                if (s.Pathogen != p.Id || cityPeople <= 0) continue;
                long cell = cells.ContainsKey(s.Cell) ? s.Cell : biggest;
                long share = Math.Min(DiseaseRules.Billion, (long)s.People * DiseaseRules.Billion / cells[cell].People);
                seeded[cell] = Math.Min(DiseaseRules.Billion, (seeded.TryGetValue(cell, out long had) ? had : 0) + share);
            }

            int season = DiseaseRules.SeasonPercent(month, p.SeasonPercent);
            long importPpb = p.SeasonPercent > 0
                ? (long)p.ImportPpb * Math.Max(0, season - 100) / p.SeasonPercent
                : p.ImportPpb;
            long betaPpm = (long)p.R0Percent * 10_000 / Math.Max(1, p.InfectiousDays);
            var next = new SortedDictionary<long, DiseasePatch>();
            foreach (DiseaseCell c in cells.Values)
            {
                t.Patches.TryGetValue(c.Cell, out DiseasePatch was);
                long i = was.InfectedPpb, r = was.RecoveredPpb;
                if (seeded.TryGetValue(c.Cell, out long add))
                {
                    long room = Math.Max(0, DiseaseRules.Billion - i - r);
                    i += Math.Min(room, add);
                }

                long s = Math.Max(0, DiseaseRules.Billion - i - r);
                if (p.VaccinePercent > 0) s = s * (1_000_000 - Math.Min(1_000_000, c.ProtectedPpm(p.VaccinePercent))) / 1_000_000;

                int contact = season * DiseaseRules.CrowdingPercent(c.People, c.Homes) / 100;
                int clinicPercent = (int)((long)Math.Min(c.ClinicPeople, c.People) * 100 / c.People);
                contact = contact * (100 - DiseaseRules.ClinicContactCut * clinicPercent / 100) / 100;
                if (schoolHoliday) contact = contact * DiseaseRules.SchoolHolidayContactPercent / 100;
                contact = contact * EpidemicRules.ContactPercent(Response) / 100;
                contact = contact * DiseaseRules.RiskContactPercent(c.Risk, p.RiskContactPercent) / 100;
                long force = ((100 - DiseaseRules.CityMixPercent) * i + DiseaseRules.CityMixPercent * cityInfected) / 100;
                long fresh = s * force / DiseaseRules.Billion * betaPpm / 1_000_000 * contact / 100;
                if (p.Spread == DiseaseSpread.Water) fresh += s * c.Risk * p.EnvironmentPpb / DiseaseRules.Billion;
                fresh += s * importPpb / DiseaseRules.Billion;
                fresh = Math.Min(s, Math.Max(0, fresh));

                long recover = i / Math.Max(1, p.InfectiousDays);
                // Under a tenth of a person left infected and nobody new: it has died out here.
                if (fresh == 0 && i * c.People < DiseaseRules.Billion / 10) recover = i;
                long wane = p.ImmunityDays > 0 ? r / p.ImmunityDays : 0;
                if (wane == 0 && r > 0 && p.ImmunityDays > 0 && r * c.People < DiseaseRules.Billion / 10) wane = r;
                var now = new DiseasePatch
                {
                    People = c.People,
                    InfectedPpb = i + fresh - recover,
                    RecoveredPpb = r + recover - wane,
                    NewPpb = fresh,
                };
                Month.InfectionsPpb += fresh * c.People;
                if (now.InfectedPpb > 0 || now.RecoveredPpb > 0) next[c.Cell] = now;
            }

            t.Patches.Clear();
            foreach (KeyValuePair<long, DiseasePatch> kv in next) t.Patches[kv.Key] = kv.Value;
        }

        /// <summary>
        /// Whether to tell the player about <paramref name="pathogen"/> now:
        /// true once when the ill pass <paramref name="outbreakPpm"/> of the city,
        /// again only after they fell under a fifth of it.
        /// </summary>
        public bool Announce(string pathogen, long ill, long people, int outbreakPpm = 5_000)
        {
            if (pathogen == null || !m_Tracks.TryGetValue(pathogen, out Track t) || people <= 0) return false;
            long ppm = ill * 1_000_000 / people;
            if (!t.Announced && ppm >= outbreakPpm)
            {
                t.Announced = true;
                return true;
            }

            if (t.Announced && ppm < outbreakPpm / 5) t.Announced = false;
            return false;
        }

        /// <summary>A case was admitted to a bed (without an ambulance) until <paramref name="untilDay"/>.</summary>
        public void Admit(int untilDay) => m_Inpatients[untilDay] = (m_Inpatients.TryGetValue(untilDay, out int n) ? n : 0) + 1;

        /// <summary>Sends home those whose stay is over by <paramref name="today"/>; returns the cases still in hospital.</summary>
        public int Discharge(int today)
        {
            var over = new List<int>();
            foreach (int day in m_Inpatients.Keys)
            {
                if (day <= today) over.Add(day);
            }

            foreach (int day in over) m_Inpatients.Remove(day);
            return Inpatients;
        }

        /// <summary>Disease's patients in the city's hospitals (admitted without an ambulance).</summary>
        public int Inpatients
        {
            get
            {
                long n = 0;
                foreach (int v in m_Inpatients.Values) n += v;
                return (int)Math.Min(int.MaxValue, n);
            }
        }

        /// <summary>A new month: this month's numbers become last month's.</summary>
        public void StartMonth()
        {
            LastMonth = Month;
            Month = new DiseaseStats();
        }

        public void Clear()
        {
            m_Tracks.Clear();
            m_Seeds.Clear();
            m_Inpatients.Clear();
            Campaign = false;
            Response = EpidemicResponse.None;
            Outbreaks.Clear();
            Month = new DiseaseStats();
            LastMonth = new DiseaseStats();
            AddBuiltins();
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Campaign);
            Month.Write(w);
            LastMonth.Write(w);
            w.Write(m_Tracks.Count);
            foreach (Track t in m_Tracks.Values)
            {
                t.Pathogen.Write(w);
                w.Write(t.Announced);
                w.Write(t.Totals.Cases);
                w.Write(t.Totals.Deaths);
                w.Write(t.Totals.PeakIll);
                w.Write(t.Patches.Count);
                foreach (KeyValuePair<long, DiseasePatch> kv in t.Patches)
                {
                    w.Write(kv.Key);
                    w.Write(kv.Value.People);
                    w.Write(kv.Value.InfectedPpb);
                    w.Write(kv.Value.RecoveredPpb);
                    w.Write(kv.Value.NewPpb);
                }
            }

            w.Write(m_Seeds.Count);
            foreach (SeedOrder s in m_Seeds)
            {
                w.Write(s.Pathogen);
                w.Write(s.Cell);
                w.Write(s.People);
            }

            w.Write(m_Inpatients.Count);
            foreach (KeyValuePair<int, int> kv in m_Inpatients)
            {
                w.Write(kv.Key);
                w.Write(kv.Value);
            }

            w.Write((byte)Response);
            Outbreaks.Write(w);
        }

        public void Read(BinaryReader r, int version = SaveVersion)
        {
            m_Tracks.Clear();
            m_Seeds.Clear();
            m_Inpatients.Clear();
            Campaign = r.ReadBoolean();
            Month = DiseaseStats.Read(r);
            LastMonth = DiseaseStats.Read(r);
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                var t = new Track { Pathogen = Pathogen.Read(r, version), Announced = r.ReadBoolean() };
                if (version >= 2) t.Totals = new DiseaseTotals { Cases = r.ReadInt64(), Deaths = r.ReadInt32(), PeakIll = r.ReadInt32() };
                int patches = r.ReadInt32();
                for (int j = 0; j < patches; j++)
                {
                    long cell = r.ReadInt64();
                    t.Patches[cell] = new DiseasePatch { People = r.ReadInt32(), InfectedPpb = r.ReadInt64(), RecoveredPpb = r.ReadInt64(), NewPpb = r.ReadInt64() };
                }

                m_Tracks[t.Pathogen.Id] = t;
            }

            n = r.ReadInt32();
            for (int k = 0; k < n; k++) m_Seeds.Add(new SeedOrder { Pathogen = r.ReadString(), Cell = r.ReadInt64(), People = r.ReadInt32() });
            n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                int day = r.ReadInt32();
                m_Inpatients[day] = r.ReadInt32();
            }

            // Version 1 had no epidemics: no response, none under way.
            Response = EpidemicResponse.None;
            Outbreaks.Clear();
            if (version >= 2)
            {
                Response = (EpidemicResponse)Math.Min((int)EpidemicResponse.Lockdown, (int)r.ReadByte());
                Outbreaks.Read(r);
            }

            AddBuiltins();
        }
    }
}
