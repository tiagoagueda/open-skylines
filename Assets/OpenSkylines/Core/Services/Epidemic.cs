using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Services
{
    /// <summary>
    /// What the city does against an epidemic (issue #353): each level keeps
    /// the ones below it. Set by whoever runs the family doctors
    /// (<c>SetEpidemicResponseCommand</c>); holds for every disease, not only
    /// the epidemic's.
    /// </summary>
    public enum EpidemicResponse : byte
    {
        /// <summary>Nothing beyond the clinics and hospitals.</summary>
        None,

        /// <summary>Public health advice: wash hands, stay home when ill, masks on transport.</summary>
        Advice,

        /// <summary>And the schools and universities shut.</summary>
        SchoolsClosed,

        /// <summary>And the city stays home: shops, bars and outings mostly closed, many work from home.</summary>
        Lockdown,
    }

    /// <summary>The kinds of epidemic the game knows (<see cref="EpidemicRules.Strain"/>).</summary>
    public enum EpidemicType : byte
    {
        /// <summary>A new influenza from abroad: reported days before it arrives, no vaccine yet.</summary>
        Influenza,

        /// <summary>Cholera, brought in by travellers from an outbreak abroad: it spreads through sewage and dirty water, so it starts where the town is dirtiest and dies out where it is clean.</summary>
        Cholera,
    }

    /// <summary>Where an epidemic is.</summary>
    public enum EpidemicPhase : byte
    {
        /// <summary>Reported abroad; not in the city yet.</summary>
        Reported,

        /// <summary>In the city.</summary>
        Spreading,

        /// <summary>Died out; its totals are final.</summary>
        Over,
    }

    /// <summary>What the day's epidemic step has to tell the player.</summary>
    public enum EpidemicNewsKind : byte
    {
        Reported,
        Arrived,
        Over,
    }

    public struct EpidemicNews
    {
        public EpidemicNewsKind Kind;
        public Epidemic Epidemic;
    }

    /// <summary>What a disease has done since it was first counted: cases, deaths, the most ill on one day.</summary>
    public struct DiseaseTotals
    {
        public long Cases;
        public int Deaths;
        public int PeakIll;
    }

    /// <summary>
    /// The numbers of epidemics (issue #353, docs/design/SERVICES.md
    /// "Epidemics"): the diseases they bring, how long the warning is, where
    /// they start, and what the city's response does to contacts and trips.
    /// Integer arithmetic and hashed draws only, so replays agree.
    /// </summary>
    public static class EpidemicRules
    {
        /// <summary>An epidemic's disease id is this and its number (<c>epidemic-1</c>).</summary>
        public const string IdPrefix = "epidemic-";

        /// <summary>Random stream of the epidemics' draws.</summary>
        public const uint StreamId = 0x45504901u; // "EPI" 1

        /// <summary>Severity runs from 1 (mild) to 3 (deadly).</summary>
        public const int MinSeverity = 1;
        public const int MaxSeverity = 3;

        /// <summary>An epidemic still going after this many days is called over (it has become one of the city's diseases).</summary>
        public const int MaxDays = 730;

        /// <summary>
        /// Contacts left under a response, per cent: advice 85, and the
        /// schools' contacts also go when they shut (the step treats every
        /// day as a school holiday), a lockdown 50.
        /// </summary>
        public static int ContactPercent(EpidemicResponse response)
        {
            switch (response)
            {
                case EpidemicResponse.Advice: return 85;
                case EpidemicResponse.SchoolsClosed: return 85;
                case EpidemicResponse.Lockdown: return 50;
                default: return 100;
            }
        }

        /// <summary>Whether the schools and universities are shut.</summary>
        public static bool SchoolsShut(EpidemicResponse response) => response >= EpidemicResponse.SchoolsClosed;

        /// <summary>Per cent of shopping trips that still go ahead (a lockdown keeps food shops open).</summary>
        public static int ShoppingTripPercent(EpidemicResponse response) => response == EpidemicResponse.Lockdown ? 50 : 100;

        /// <summary>Per cent of outings that still go ahead.</summary>
        public static int LeisureTripPercent(EpidemicResponse response)
        {
            switch (response)
            {
                case EpidemicResponse.Advice: return 90;
                case EpidemicResponse.SchoolsClosed: return 85;
                case EpidemicResponse.Lockdown: return 15;
                default: return 100;
            }
        }

        /// <summary>Per cent of journeys to work that still go ahead (key workers and those who cannot work from home).</summary>
        public static int WorkTripPercent(EpidemicResponse response) => response == EpidemicResponse.Lockdown ? 55 : 100;

        /// <summary>Days between the report from abroad and the first cases in the city when nothing else says: 10 to 20.</summary>
        public static int WarningDays(uint seed, int number) => 10 + (int)(DiseaseRules.Hash(seed, StreamId, (ulong)number, 1) % 11);

        /// <summary>The disaster's warning (issue #342: its lead time), days: the national health authority's report comes two weeks ahead.</summary>
        public const int DisasterWarningDays = 14;

        /// <summary>A disaster severity, 0 to 1, as an epidemic's 1 to 3.</summary>
        public static int SeverityOf(double severity) =>
            Clamp(1 + (int)Math.Floor((double.IsNaN(severity) ? 0 : Math.Max(0, Math.Min(0.999, severity))) * 3));

        /// <summary>Per cent of epidemics that are influenza (the rest cholera).</summary>
        public const int InfluenzaPercent = 70;

        /// <summary>Cases the epidemic brings in on its first day: more when it is worse.</summary>
        public static int SeedPeople(EpidemicType kind, int severity) =>
            (kind == EpidemicType.Cholera ? 10 : 20) * Clamp(severity);

        public static int Clamp(int severity) => Math.Max(MinSeverity, Math.Min(MaxSeverity, severity));

        /// <summary>The disease id of epidemic <paramref name="number"/>.</summary>
        public static string IdOf(int number) => IdPrefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public static bool IsEpidemic(string pathogenId) => pathogenId != null && pathogenId.StartsWith(IdPrefix, StringComparison.Ordinal);

        /// <summary>
        /// The disease of epidemic <paramref name="number"/>, of a
        /// <paramref name="severity"/> from 1 to 3, its rates varied a little
        /// by the world's seed:
        /// <list type="bullet">
        /// <item>influenza: R0 2.0 to 2.8, ill for 5 days, immune for 3 years,
        /// no vaccine, 300 / 1 000 / 3 000 deaths per million infections;</item>
        /// <item>cholera: R0 1.0 to 1.4 at an environmental risk of 25, 60 %
        /// more for each 25 points above and less below
        /// (<see cref="Pathogen.RiskContactPercent"/>: it spreads through
        /// sewage and dirty water, so it dies out in a clean town), most
        /// infections mild, 2 000 to 6 000 deaths per million (it kills by
        /// dehydration: care matters).</item>
        /// </list>
        /// </summary>
        public static Pathogen Strain(EpidemicType kind, int number, int severity, uint seed)
        {
            severity = Clamp(severity);
            int jitter = (int)(DiseaseRules.Hash(seed, StreamId, (ulong)number, 2) % 21) - 10; // -10 to +10
            Pathogen p;
            if (kind == EpidemicType.Cholera)
            {
                p = new Pathogen
                {
                    Name = Translations.Mark("Cholera"), Spread = DiseaseSpread.Water,
                    R0Percent = 100 + 10 * severity + jitter, InfectiousDays = 5, ImmunityDays = 1_095, SeasonPercent = 0, ImportPpb = 0,
                    SymptomaticPercent = 25, HospitalPpm = 30_000 * severity, CriticalPpm = 4_000 * severity, FatalityPpm = 2_000 * severity,
                    StayDays = 3, VaccinePercent = 0, EnvironmentPpb = 0, RiskContactPercent = 60,
                };
            }
            else
            {
                p = new Pathogen
                {
                    Name = Translations.Mark("Pandemic influenza"), Spread = DiseaseSpread.Contact,
                    R0Percent = 160 + 40 * severity + jitter, InfectiousDays = 5, ImmunityDays = 1_095, SeasonPercent = 20, ImportPpb = 0,
                    SymptomaticPercent = 65, HospitalPpm = 4_000 * severity, CriticalPpm = 800 * severity,
                    FatalityPpm = severity == 1 ? 300 : severity == 2 ? 1_000 : 3_000, StayDays = 7, VaccinePercent = 0,
                };
            }

            p.Id = IdOf(number);
            p.Clamp();
            return p;
        }

        /// <summary>
        /// The neighbourhood an epidemic starts in: cholera where the
        /// environmental risk is highest (the most people on a tie), influenza
        /// in one drawn by its people (travellers come home to anywhere).
        /// Returns false when nobody lives in the city.
        /// </summary>
        public static bool StartCell(EpidemicType kind, IReadOnlyList<DiseaseCell> cells, uint seed, int number, out long cell)
        {
            cell = 0;
            if (cells == null) return false;
            var sorted = new List<DiseaseCell>();
            long people = 0;
            foreach (DiseaseCell c in cells)
            {
                if (c.People <= 0) continue;
                sorted.Add(c);
                people += c.People;
            }

            if (sorted.Count == 0) return false;
            sorted.Sort((a, b) => a.Cell.CompareTo(b.Cell));
            if (kind == EpidemicType.Cholera)
            {
                DiseaseCell best = sorted[0];
                foreach (DiseaseCell c in sorted)
                {
                    if (c.Risk > best.Risk || (c.Risk == best.Risk && c.People > best.People)) best = c;
                }

                cell = best.Cell;
                return true;
            }

            long pick = (long)(DiseaseRules.Hash(seed, StreamId, (ulong)number, 3) % (ulong)people);
            foreach (DiseaseCell c in sorted)
            {
                if (pick < c.People)
                {
                    cell = c.Cell;
                    return true;
                }

                pick -= c.People;
            }

            cell = sorted[sorted.Count - 1].Cell;
            return true;
        }
    }

    /// <summary>One epidemic (issue #353): its disease, when it was reported and arrived, and what it did.</summary>
    public sealed class Epidemic
    {
        public int Number;
        public EpidemicType Kind;
        public int Severity;
        public EpidemicPhase Phase;

        /// <summary>Its disease's id (<see cref="EpidemicRules.IdOf"/>).</summary>
        public string PathogenId;

        /// <summary>Its disease's English name, marked for translation.</summary>
        public string Name;

        public int ReportedDay;
        public int ArrivalDay;

        /// <summary>The day it was called over; 0 while it is not.</summary>
        public int EndDay;

        /// <summary>The neighbourhood it started in (<see cref="DiseaseRules.CellOf"/>), once it has.</summary>
        public long StartCell;

        /// <summary>Its cases, deaths and most ill on one day; final once <see cref="EpidemicPhase.Over"/>.</summary>
        public DiseaseTotals Totals;

        /// <summary>The player has been told of the report (or it came with no warning).</summary>
        public bool Told;

        /// <summary>The disaster that brought it (the disaster scheduler's id, #342), or 0.</summary>
        public int DisasterId;

        public int DaysToArrival(int today) => Math.Max(0, ArrivalDay - today);

        internal void Write(BinaryWriter w)
        {
            w.Write(Told);
            w.Write(DisasterId);
            w.Write(Number);
            w.Write((byte)Kind);
            w.Write(Severity);
            w.Write((byte)Phase);
            w.Write(PathogenId ?? string.Empty);
            w.Write(Name ?? string.Empty);
            w.Write(ReportedDay);
            w.Write(ArrivalDay);
            w.Write(EndDay);
            w.Write(StartCell);
            w.Write(Totals.Cases);
            w.Write(Totals.Deaths);
            w.Write(Totals.PeakIll);
        }

        internal static Epidemic Read(BinaryReader r) => new Epidemic
        {
            Told = r.ReadBoolean(), DisasterId = r.ReadInt32(), Number = r.ReadInt32(), Kind = (EpidemicType)r.ReadByte(), Severity = r.ReadInt32(), Phase = (EpidemicPhase)r.ReadByte(),
            PathogenId = r.ReadString(), Name = r.ReadString(), ReportedDay = r.ReadInt32(), ArrivalDay = r.ReadInt32(), EndDay = r.ReadInt32(),
            StartCell = r.ReadInt64(), Totals = new DiseaseTotals { Cases = r.ReadInt64(), Deaths = r.ReadInt32(), PeakIll = r.ReadInt32() },
        };
    }

    /// <summary>
    /// The city's epidemics (issue #353, docs/design/SERVICES.md "Epidemics"):
    /// those under way and the ones that are over (the latest
    /// <see cref="KeepFinished"/>). <see cref="Start"/> reports one (its own
    /// <see cref="Pathogen"/>, registered with the <see cref="Epidemics"/>);
    /// <see cref="Day"/> brings it in on its arrival day and calls it over
    /// once nobody is infected. Saved with the epidemics (<c>services.disease</c>).
    /// </summary>
    public sealed class EpidemicLog
    {
        /// <summary>Finished epidemics kept for the record.</summary>
        public const int KeepFinished = 8;

        readonly List<Epidemic> m_All = new List<Epidemic>();

        /// <summary>The number the next epidemic gets (and its disease id).</summary>
        public int NextNumber { get; private set; } = 1;

        /// <summary>Every epidemic kept, oldest first.</summary>
        public IReadOnlyList<Epidemic> All => m_All;

        /// <summary>Whether any is reported or in the city.</summary>
        public bool AnyActive
        {
            get
            {
                foreach (Epidemic e in m_All)
                {
                    if (e.Phase != EpidemicPhase.Over) return true;
                }

                return false;
            }
        }

        public Epidemic Find(int number)
        {
            foreach (Epidemic e in m_All)
            {
                if (e.Number == number) return e;
            }

            return null;
        }

        /// <summary>
        /// Reports a new epidemic on <paramref name="today"/>: its disease is
        /// registered with <paramref name="diseases"/> (nobody has it yet), and
        /// it arrives after <paramref name="warningDays"/> (-1: the kind's own,
        /// <see cref="EpidemicRules.WarningDays"/>; 0: the next morning's step).
        /// </summary>
        public Epidemic Start(Epidemics diseases, EpidemicType kind, int severity, int today, uint seed, int warningDays = -1, int disasterId = 0)
        {
            if (diseases == null) throw new ArgumentNullException(nameof(diseases));
            int number = NextNumber++;
            Pathogen pathogen = diseases.Register(EpidemicRules.Strain(kind, number, severity, seed));
            int warning = warningDays >= 0 ? warningDays : EpidemicRules.WarningDays(seed, number);
            var e = new Epidemic
            {
                Number = number, Kind = kind, Severity = EpidemicRules.Clamp(severity), Phase = EpidemicPhase.Reported,
                PathogenId = pathogen.Id, Name = pathogen.Name, ReportedDay = today, ArrivalDay = today + warning, DisasterId = disasterId,
            };
            m_All.Add(e);
            return e;
        }

        /// <summary>
        /// One morning, before the diseases' step: an epidemic whose day has
        /// come is brought into its neighbourhood (<see cref="EpidemicRules.StartCell"/>;
        /// it waits while nobody lives in the city), one that has died out is
        /// called over, and the totals of those in the city are brought up to
        /// date. What the player should hear goes in <paramref name="news"/>
        /// (null: nothing is told). A report is told by whoever calls
        /// <see cref="Start"/>.
        /// </summary>
        public void Day(Epidemics diseases, int today, IReadOnlyList<DiseaseCell> cells, uint seed, List<EpidemicNews> news)
        {
            if (diseases == null) return;
            foreach (Epidemic e in m_All)
            {
                if (e.Phase == EpidemicPhase.Over) continue;
                Pathogen pathogen = diseases.Find(e.PathogenId);
                if (pathogen == null)
                {
                    // Its disease was lost (a package replaced the diseases): there is nothing left to follow.
                    Finish(e, today, news);
                    continue;
                }

                if (e.Phase == EpidemicPhase.Reported)
                {
                    if (!e.Told)
                    {
                        e.Told = true;
                        if (today < e.ArrivalDay) news?.Add(new EpidemicNews { Kind = EpidemicNewsKind.Reported, Epidemic = e });
                    }

                    if (today < e.ArrivalDay) continue;
                    if (!EpidemicRules.StartCell(e.Kind, cells, seed, e.Number, out long cell)) continue;
                    e.StartCell = cell;
                    e.Phase = EpidemicPhase.Spreading;
                    diseases.Seed(pathogen, cell, EpidemicRules.SeedPeople(e.Kind, e.Severity));
                    news?.Add(new EpidemicNews { Kind = EpidemicNewsKind.Arrived, Epidemic = e });
                    continue;
                }

                e.Totals = diseases.Totals(e.PathogenId);
                bool gone = diseases.Infected(e.PathogenId) == 0 && !diseases.HasInfectedPatch(e.PathogenId) && !diseases.IsSeedPending(e.PathogenId);
                if ((gone && today > e.ArrivalDay + 1) || today - e.ArrivalDay > EpidemicRules.MaxDays) Finish(e, today, news);
            }

            Trim();
        }

        /// <summary>
        /// Ends an epidemic now (its disaster was ended by hand, a scenario):
        /// nobody is infected with its disease any more and it is over, with
        /// its totals so far. False when there is no such epidemic under way.
        /// </summary>
        public bool Stop(Epidemics diseases, int number, int today)
        {
            Epidemic e = Find(number);
            if (e == null || e.Phase == EpidemicPhase.Over) return false;
            if (diseases != null)
            {
                diseases.Eradicate(e.PathogenId);
                e.Totals = diseases.Totals(e.PathogenId);
            }

            Finish(e, today, null);
            Trim();
            return true;
        }

        void Finish(Epidemic e, int today, List<EpidemicNews> news)
        {
            e.Phase = EpidemicPhase.Over;
            e.EndDay = today;
            news?.Add(new EpidemicNews { Kind = EpidemicNewsKind.Over, Epidemic = e });
        }

        void Trim()
        {
            int finished = 0;
            foreach (Epidemic e in m_All)
            {
                if (e.Phase == EpidemicPhase.Over) finished++;
            }

            for (int i = 0; i < m_All.Count && finished > KeepFinished;)
            {
                if (m_All[i].Phase == EpidemicPhase.Over)
                {
                    m_All.RemoveAt(i);
                    finished--;
                }
                else
                {
                    i++;
                }
            }
        }

        public void Clear()
        {
            m_All.Clear();
            NextNumber = 1;
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(NextNumber);
            w.Write(m_All.Count);
            foreach (Epidemic e in m_All) e.Write(w);
        }

        internal void Read(BinaryReader r)
        {
            m_All.Clear();
            NextNumber = Math.Max(1, r.ReadInt32());
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) m_All.Add(Epidemic.Read(r));
        }
    }
}
