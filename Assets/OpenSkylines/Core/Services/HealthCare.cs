using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Services
{
    /// <summary>What sent someone to hospital (issue #289).</summary>
    public enum EmergencyCause : byte
    {
        /// <summary>A fall, a crash, an injury at work: every age alike.</summary>
        Accident,

        /// <summary>A heart attack, a stroke, a bad turn: rises with age and poor health.</summary>
        Illness,

        /// <summary>Heat stroke or cold (issue #339): only the extra calls a heat wave or hard frost brings, among the old.</summary>
        HeatCold,

        /// <summary>An outbreak's patients (issue #290 reports them through <see cref="HealthCare.Report"/>).</summary>
        Disease,

        /// <summary>Hurt in a disaster: a quake, a flood, a storm (issue #359, the disaster response reports them).</summary>
        Disaster,
    }

    /// <summary>Where a patient was treated.</summary>
    public enum HospitalCare : byte
    {
        /// <summary>Treated by the crew and sent home, no admission.</summary>
        Released,

        /// <summary>Admitted to a bed in one of the city's hospitals.</summary>
        Bed,

        /// <summary>Admitted to a full hospital: a trolley in the corridor.</summary>
        Corridor,

        /// <summary>Taken to the region's hospital: the city has none, or none with an ambulance came.</summary>
        Regional,
    }

    /// <summary>
    /// The numbers of the health service (issue #289, docs/design/SERVICES.md
    /// "Health"): how often people need an ambulance, how the time it takes
    /// and the hospital they reach decide how well they come out of it, and
    /// how full the hospitals are. Integer arithmetic only, so replays agree.
    /// </summary>
    public static class HealthRules
    {
        /// <summary>The category of health centres and clinics (primary care): the <c>healthcare</c> effect.</summary>
        public const string ClinicCategory = "health";

        /// <summary>The category of hospitals: beds, ambulances and the <c>healthcare</c> effect. Ruleset entry <c>hospitals</c>.</summary>
        public const string HospitalCategory = "hospitals";

        /// <summary>The dispatcher's handler key of ambulance calls.</summary>
        public const string AmbulanceCall = "health.emergency";

        /// <summary>
        /// Accidents needing an ambulance, per million people a day, leaving out
        /// road crashes (issue #580): falls, at work, at home, sport (about 3 %
        /// of people a year with the road's). The road's share,
        /// <see cref="RoadAccidentPpm"/>, is drawn by the traffic's own crashes
        /// (<c>RoadIncidentRules</c>), so it is not counted twice.
        /// </summary>
        public const int AccidentPpm = TotalAccidentPpm - RoadAccidentPpm;

        /// <summary>All accidents needing an ambulance, per million people a day, the road's among them.</summary>
        public const int TotalAccidentPpm = 90;

        /// <summary>
        /// The road's share of <see cref="TotalAccidentPpm"/>: about 11 hurt in
        /// road crashes per million people a day (some 4 000 per million a year,
        /// Portugal's rate, rounded), now the traffic's crashes'.
        /// </summary>
        public const int RoadAccidentPpm = 11;

        /// <summary>
        /// Illness needing an ambulance, per million people a day, at the
        /// health expected for the age. All causes together come to about
        /// 0.13 calls a person a year, Portugal's INEM rate.
        /// </summary>
        public static int IllnessPpm(int age) =>
            age < 15 ? 60 : age < 45 ? 110 : age < 65 ? 220 : age < 80 ? 550 : 1200;

        /// <summary>
        /// Extra calls from heat or cold among people of 65 and over: twice the
        /// excess mortality (<c>WeatherEffects.HeatColdMortalityPercent</c>) of
        /// their illness rate, as many more are taken ill than die.
        /// </summary>
        public static int HeatColdPpm(int age, int illnessPpm, int heatColdPercent) =>
            age < 65 || heatColdPercent <= 100 ? 0 : illnessPpm * (heatColdPercent - 100) * 2 / 100;

        /// <summary>
        /// The chance of an emergency today, per million: accidents, illness
        /// scaled by the person's health against their age
        /// (<paramref name="healthMortalityPercent"/>, <c>Demography.HealthMortalityPercent</c>),
        /// and heat or cold.
        /// </summary>
        public static int EmergencyPpm(int age, int healthMortalityPercent, int heatColdPercent)
        {
            int illness = IllnessPpm(age) * Math.Max(0, healthMortalityPercent) / 100;
            return AccidentPpm + illness + HeatColdPpm(age, IllnessPpm(age), heatColdPercent);
        }

        /// <summary>Which cause an emergency had, by a draw spread over the three rates.</summary>
        public static EmergencyCause CauseOf(int age, int healthMortalityPercent, int heatColdPercent, uint draw)
        {
            int illness = IllnessPpm(age) * Math.Max(0, healthMortalityPercent) / 100;
            int heat = HeatColdPpm(age, IllnessPpm(age), heatColdPercent);
            int total = AccidentPpm + illness + heat;
            int pick = (int)(draw % (uint)Math.Max(1, total));
            if (pick < AccidentPpm) return EmergencyCause.Accident;
            return pick < AccidentPpm + illness ? EmergencyCause.Illness : EmergencyCause.HeatCold;
        }

        /// <summary>The share, in per cent, of emergencies that are life-threatening.</summary>
        public static int CriticalPercent(EmergencyCause cause, int age) => cause switch
        {
            EmergencyCause.Accident => 15,
            EmergencyCause.Illness => age < 65 ? 15 : 30,
            EmergencyCause.HeatCold => 35,
            EmergencyCause.Disaster => 30,
            _ => 25,
        };

        /// <summary>The response time aimed for (8 minutes, movement clock): full marks up to it.</summary>
        public const int TargetResponseSeconds = 8 * 60;

        /// <summary>From this response time on, the crew can do little more.</summary>
        public const int LateResponseSeconds = 30 * 60;

        /// <summary>The region's ambulance (from a neighbouring town), when the city's do not come.</summary>
        public const int RegionalResponseSeconds = 20 * 60;

        /// <summary>How long a call waits for one of the city's ambulances before the region's is sent.</summary>
        public const int ExpireSeconds = 15 * 60;

        /// <summary>0 to 100: what the response time leaves of the care (100 to 30).</summary>
        public static int ResponseQuality(int seconds)
        {
            if (seconds <= TargetResponseSeconds) return 100;
            if (seconds >= LateResponseSeconds) return 30;
            return 100 - 70 * (seconds - TargetResponseSeconds) / (LateResponseSeconds - TargetResponseSeconds);
        }

        /// <summary>Per cent of the care a place of treatment gives: a bed 100, a corridor 70, the regional hospital 85.</summary>
        public static int HospitalPercent(HospitalCare care) => care switch
        {
            HospitalCare.Corridor => 70,
            HospitalCare.Regional => 85,
            _ => 100,
        };

        /// <summary>0 to 100: how good the care was, from the response time and where the patient was treated.</summary>
        public static int CareQuality(int responseSeconds, HospitalCare care) =>
            ResponseQuality(responseSeconds) * HospitalPercent(care) / 100;

        /// <summary>Health points an emergency takes: 25 when life-threatening, 8 otherwise.</summary>
        public static int HealthHit(bool critical) => critical ? 25 : 8;

        /// <summary>The health points the patient does not get back: the hit, less what the care restored.</summary>
        public static int LastingHarm(bool critical, int quality) =>
            HealthHit(critical) * (100 - Math.Max(0, Math.Min(100, quality))) / 100;

        /// <summary>
        /// The care the life table already assumes (Portugal's): a
        /// life-threatening emergency cared for worse than this dies more often.
        /// </summary>
        public const int ExpectedQuality = 75;

        /// <summary>
        /// Basis points of extra deaths among life-threatening emergencies:
        /// 0.4 % for each point of care below <see cref="ExpectedQuality"/>, so a
        /// late ambulance and a crowded hospital (quality 30) kill about one in five.
        /// Better care than expected saves nobody the life table would not have.
        /// </summary>
        public static int ExcessDeathBp(bool critical, int quality) =>
            critical ? Math.Max(0, ExpectedQuality - quality) * 40 : 0;

        /// <summary>Per cent of emergencies that are not life-threatening but still admitted.</summary>
        public const int AdmittedPercent = 30;

        /// <summary>Days in hospital: a week when it was life-threatening, two otherwise.</summary>
        public static int StayDays(bool critical) => critical ? 7 : 2;

        /// <summary>
        /// Beds taken by everyone else (planned surgery, chronic illness, births)
        /// per 100 000 people in a hospital's catchment: Portugal has about 3.2
        /// beds per 1 000 at 85 % occupancy.
        /// </summary>
        public const int BackgroundInpatientsPer100k = 270;

        public static int BackgroundInpatients(int residents) => (int)((long)Math.Max(0, residents) * BackgroundInpatientsPer100k / 100_000);

        /// <summary>Beds a hospital has now: its type's at full staff, times its staffing; none while closed.</summary>
        public static int BedsOf(ServiceType type, int staffingBp, bool open) =>
            type == null || !open || staffingBp <= 0 ? 0 : (int)((long)type.Beds * Math.Min(staffingBp, 10_000) / 10_000);

        /// <summary>Occupied beds over beds, basis points (10 000 = full); a hospital without beds and with patients counts as twice full.</summary>
        public static int OccupancyBp(int occupied, int beds)
        {
            if (beds <= 0) return occupied > 0 ? 20_000 : 0;
            return (int)Math.Min(100_000L, (long)Math.Max(0, occupied) * 10_000 / beds);
        }

        /// <summary>
        /// Healthcare points an overcrowded hospital loses for the homes it
        /// serves: none up to full, all of them at twice full.
        /// </summary>
        public static int CrowdingPenalty(int hospitalPoints, int occupancyBp) =>
            occupancyBp <= 10_000 ? 0 : hospitalPoints * Math.Min(10_000, occupancyBp - 10_000) / 10_000;
    }

    /// <summary>One person needing an ambulance.</summary>
    public sealed class Emergency
    {
        public long Id;
        public uint HouseholdId;
        public ulong PersonId;
        public int Age;
        public EmergencyCause Cause;
        public bool Critical;

        /// <summary>Where it happens (the home), map metres.</summary>
        public float X;
        public float Z;

        /// <summary>Calendar time the call is made.</summary>
        public long DueMs;

        /// <summary>A random draw made when it was reported: admission and survival come from it.</summary>
        public uint Draw;

        /// <summary>False: answered by estimate, not by a vehicle (a sampled pace, <see cref="HealthCare.Resolve"/>).</summary>
        public bool Dispatch = true;

        /// <summary>The dispatcher's job while an ambulance is on it, else 0.</summary>
        public long Job;

        /// <summary>Seconds (movement clock) until the ambulance got there; 0 until it did.</summary>
        public int ResponseSeconds;
    }

    /// <summary>A patient in one of the city's hospitals.</summary>
    public struct Inpatient
    {
        public int Hospital;
        public uint HouseholdId;
        public ulong PersonId;
        public int UntilDay;
        public bool Corridor;
    }

    /// <summary>What an emergency did to a person, applied to the household by the simulation.</summary>
    public struct HealthOutcome
    {
        public uint HouseholdId;
        public ulong PersonId;

        /// <summary>Health points lost for good.</summary>
        public int HealthLoss;

        /// <summary>They did not survive it.</summary>
        public bool Dies;

        public EmergencyCause Cause;
    }

    /// <summary>A hospital as the health service sees it: beds now and the patients from its catchment.</summary>
    public struct HospitalBeds
    {
        public int Id;
        public int Beds;

        /// <summary>Beds taken by everyone else (<see cref="HealthRules.BackgroundInpatients"/>).</summary>
        public int Background;
    }

    /// <summary>A month of the health service in numbers.</summary>
    public sealed class HealthStats
    {
        public int Emergencies;

        /// <summary>Answered by one of the city's ambulances.</summary>
        public int ByAmbulance;

        /// <summary>Answered by the region's (no fleet, none free in time).</summary>
        public int ByRegion;

        /// <summary>Sum of response times of the city's ambulances, seconds.</summary>
        public long ResponseSeconds;

        /// <summary>How many of those were within <see cref="HealthRules.TargetResponseSeconds"/>.</summary>
        public int OnTime;

        public int Admitted;
        public int Corridor;
        public int Regional;
        public int Deaths;
        public int Critical;

        public int MeanResponseSeconds => ByAmbulance > 0 ? (int)(ResponseSeconds / ByAmbulance) : 0;

        internal void Write(BinaryWriter w)
        {
            w.Write(Emergencies);
            w.Write(ByAmbulance);
            w.Write(ByRegion);
            w.Write(ResponseSeconds);
            w.Write(OnTime);
            w.Write(Admitted);
            w.Write(Corridor);
            w.Write(Regional);
            w.Write(Deaths);
            w.Write(Critical);
        }

        internal static HealthStats Read(BinaryReader r) => new HealthStats
        {
            Emergencies = r.ReadInt32(),
            ByAmbulance = r.ReadInt32(),
            ByRegion = r.ReadInt32(),
            ResponseSeconds = r.ReadInt64(),
            OnTime = r.ReadInt32(),
            Admitted = r.ReadInt32(),
            Corridor = r.ReadInt32(),
            Regional = r.ReadInt32(),
            Deaths = r.ReadInt32(),
            Critical = r.ReadInt32(),
        };
    }

    /// <summary>
    /// The city's health service as state (issue #289): emergencies waiting
    /// to be called, those an ambulance is on, the patients in the hospitals,
    /// what came of each emergency (for the households), the beds of each
    /// hospital and the month's numbers. Pure and saved
    /// (<c>Simulation/Services/HealthSystem.cs</c>, section <c>services.health</c>).
    /// <para>Hook for disease (#290): <see cref="Report"/> an outbreak's
    /// patients who need an ambulance, and <see cref="SetExtraInpatients"/>
    /// for the beds its patients take; <see cref="Occupied"/> and
    /// <see cref="CityOccupancyBp"/> say how full the hospitals are.</para>
    /// </summary>
    public sealed class HealthCare
    {
        public const int SaveVersion = 1;

        long m_NextId = 1;
        readonly List<Emergency> m_Pending = new List<Emergency>();
        readonly SortedDictionary<long, Emergency> m_OnCall = new SortedDictionary<long, Emergency>();
        readonly List<Inpatient> m_Inpatients = new List<Inpatient>();
        readonly List<HealthOutcome> m_Outcomes = new List<HealthOutcome>();
        readonly SortedDictionary<int, HospitalBeds> m_Hospitals = new SortedDictionary<int, HospitalBeds>();
        readonly SortedDictionary<string, int> m_Extra = new SortedDictionary<string, int>(StringComparer.Ordinal);

        /// <summary>The calendar day number, set by the simulation each day: stays are counted from it.</summary>
        public int Today;

        public HealthStats Month { get; private set; } = new HealthStats();
        public HealthStats LastMonth { get; private set; } = new HealthStats();

        /// <summary>Emergencies not yet called, by time.</summary>
        public IReadOnlyList<Emergency> Pending => m_Pending;

        /// <summary>Emergencies an ambulance is on, by id.</summary>
        public IEnumerable<Emergency> OnCall => m_OnCall.Values;

        public IReadOnlyList<Inpatient> Inpatients => m_Inpatients;

        /// <summary>Outcomes not yet applied to the households.</summary>
        public IReadOnlyList<HealthOutcome> Outcomes => m_Outcomes;

        public IEnumerable<HospitalBeds> Hospitals => m_Hospitals.Values;

        /// <summary>
        /// Adds an emergency, to be called at <paramref name="dueMs"/>. The
        /// people simulation reports illness and accidents; disease (#290) its
        /// own patients, with <see cref="EmergencyCause.Disease"/>.
        /// </summary>
        public Emergency Report(uint householdId, ulong personId, int age, EmergencyCause cause, bool critical, float x, float z, long dueMs, uint draw, bool dispatch = true)
        {
            var e = new Emergency
            {
                Id = m_NextId++, HouseholdId = householdId, PersonId = personId, Age = age, Cause = cause, Critical = critical,
                X = x, Z = z, DueMs = dueMs, Draw = draw, Dispatch = dispatch,
            };
            Insert(e);
            return e;
        }

        void Insert(Emergency e)
        {
            int i = m_Pending.Count;
            while (i > 0 && (m_Pending[i - 1].DueMs > e.DueMs || m_Pending[i - 1].DueMs == e.DueMs && m_Pending[i - 1].Id > e.Id)) i--;
            m_Pending.Insert(i, e);
        }

        /// <summary>Takes the emergencies due by <paramref name="nowMs"/>, in time order.</summary>
        public List<Emergency> TakeDue(long nowMs)
        {
            int n = 0;
            while (n < m_Pending.Count && m_Pending[n].DueMs <= nowMs) n++;
            List<Emergency> due = m_Pending.GetRange(0, n);
            m_Pending.RemoveRange(0, n);
            return due;
        }

        /// <summary>An ambulance call was made for it.</summary>
        public void Called(Emergency e, long job)
        {
            e.Job = job;
            m_OnCall[e.Id] = e;
        }

        Emergency ByJob(long job)
        {
            foreach (Emergency e in m_OnCall.Values)
            {
                if (e.Job == job) return e;
            }

            return null;
        }

        /// <summary>The ambulance of <paramref name="job"/> got there after <paramref name="seconds"/>.</summary>
        public void Arrived(long job, int seconds)
        {
            Emergency e = ByJob(job);
            if (e != null) e.ResponseSeconds = Math.Max(1, seconds);
        }

        /// <summary>
        /// The ambulance of <paramref name="job"/> takes its patient to its own
        /// hospital (<paramref name="building"/>), or the one with most free beds
        /// if that has none; <paramref name="regional"/>: no city ambulance came,
        /// the region's took over after <paramref name="regionalSeconds"/>.
        /// </summary>
        public void Finish(long job, int building, bool regional = false, int regionalSeconds = HealthRules.RegionalResponseSeconds)
        {
            Emergency e = ByJob(job);
            if (e == null) return;
            m_OnCall.Remove(e.Id);
            if (regional || e.ResponseSeconds <= 0) Resolve(e, regionalSeconds, 0, false);
            else Resolve(e, e.ResponseSeconds, building, true);
        }

        /// <summary>
        /// Decides what came of an emergency: where the patient was treated,
        /// how good the care was, the health they keep and whether they survive
        /// (from its <see cref="Emergency.Draw"/>). Queues the outcome and
        /// admits the patient. <paramref name="byAmbulance"/>: one of the city's
        /// came (else the region's); <paramref name="hospital"/>: the ambulance's
        /// building, or 0.
        /// </summary>
        public HealthOutcome Resolve(Emergency e, int responseSeconds, int hospital, bool byAmbulance)
        {
            Month.Emergencies++;
            if (e.Critical) Month.Critical++;
            if (byAmbulance)
            {
                Month.ByAmbulance++;
                Month.ResponseSeconds += responseSeconds;
                if (responseSeconds <= HealthRules.TargetResponseSeconds) Month.OnTime++;
            }
            else
            {
                Month.ByRegion++;
            }

            bool admit = e.Critical || (e.Draw >> 8) % 100 < HealthRules.AdmittedPercent;
            HospitalCare care = HospitalCare.Released;
            int at = 0;
            if (admit)
            {
                at = PickHospital(hospital);
                if (at == 0) care = HospitalCare.Regional;
                else care = Occupied(at) >= m_Hospitals[at].Beds ? HospitalCare.Corridor : HospitalCare.Bed;
            }

            int quality = HealthRules.CareQuality(responseSeconds, care);
            var outcome = new HealthOutcome
            {
                HouseholdId = e.HouseholdId,
                PersonId = e.PersonId,
                Cause = e.Cause,
                HealthLoss = HealthRules.LastingHarm(e.Critical, quality),
                Dies = (e.Draw >> 16) % 10_000 < (uint)HealthRules.ExcessDeathBp(e.Critical, quality),
            };
            m_Outcomes.Add(outcome);
            if (outcome.Dies) Month.Deaths++;
            switch (care)
            {
                case HospitalCare.Bed:
                    Month.Admitted++;
                    break;
                case HospitalCare.Corridor:
                    Month.Admitted++;
                    Month.Corridor++;
                    break;
                case HospitalCare.Regional:
                    Month.Regional++;
                    break;
            }

            if ((care == HospitalCare.Bed || care == HospitalCare.Corridor) && !outcome.Dies)
            {
                m_Inpatients.Add(new Inpatient
                {
                    Hospital = at, HouseholdId = e.HouseholdId, PersonId = e.PersonId,
                    UntilDay = Today + HealthRules.StayDays(e.Critical), Corridor = care == HospitalCare.Corridor,
                });
            }

            return outcome;
        }

        /// <summary>The ambulance's own hospital when it has beds, else the one with most beds free (ties: lowest id), else 0.</summary>
        int PickHospital(int preferred)
        {
            if (preferred != 0 && m_Hospitals.TryGetValue(preferred, out HospitalBeds own) && own.Beds > 0) return preferred;
            int best = 0, bestFree = int.MinValue;
            foreach (HospitalBeds h in m_Hospitals.Values)
            {
                if (h.Beds <= 0) continue;
                int free = h.Beds - Occupied(h.Id);
                if (free > bestFree)
                {
                    best = h.Id;
                    bestFree = free;
                }
            }

            return best;
        }

        /// <summary>Sends home the patients whose stay is over by <paramref name="today"/>, and those of hospitals that are gone.</summary>
        public int Discharge(int today)
        {
            Today = today;
            return m_Inpatients.RemoveAll(p => p.UntilDay <= today || !m_Hospitals.ContainsKey(p.Hospital));
        }

        /// <summary>The outcomes to apply to the households, oldest first; the list is emptied.</summary>
        public List<HealthOutcome> TakeOutcomes()
        {
            var list = new List<HealthOutcome>(m_Outcomes);
            m_Outcomes.Clear();
            return list;
        }

        /// <summary>The hospitals as they are now (beds from staffing, background from coverage).</summary>
        public void SetHospitals(IEnumerable<HospitalBeds> hospitals)
        {
            m_Hospitals.Clear();
            if (hospitals == null) return;
            foreach (HospitalBeds h in hospitals) m_Hospitals[h.Id] = h;
        }

        public bool TryHospital(int id, out HospitalBeds beds) => m_Hospitals.TryGetValue(id, out beds);

        /// <summary>
        /// Inpatients from another source, city-wide (disease, #290: an
        /// outbreak's patients); shared out over the hospitals by their beds.
        /// 0 removes it. Saved.
        /// </summary>
        public void SetExtraInpatients(string source, int patients)
        {
            if (string.IsNullOrEmpty(source)) throw new ArgumentNullException(nameof(source));
            if (patients <= 0) m_Extra.Remove(source);
            else m_Extra[source] = patients;
        }

        public int ExtraInpatients
        {
            get
            {
                long n = 0;
                foreach (int v in m_Extra.Values) n += v;
                return (int)Math.Min(int.MaxValue, n);
            }
        }

        int TotalBeds
        {
            get
            {
                long n = 0;
                foreach (HospitalBeds h in m_Hospitals.Values) n += Math.Max(0, h.Beds);
                return (int)Math.Min(int.MaxValue, n);
            }
        }

        /// <summary>Beds taken at a hospital: everyone else's, the emergencies admitted there, and its share of the extra inpatients.</summary>
        public int Occupied(int hospital)
        {
            if (!m_Hospitals.TryGetValue(hospital, out HospitalBeds h)) return 0;
            int n = h.Background;
            foreach (Inpatient p in m_Inpatients)
            {
                if (p.Hospital == hospital) n++;
            }

            int extra = ExtraInpatients, beds = TotalBeds;
            if (extra > 0 && beds > 0) n += (int)((long)extra * Math.Max(0, h.Beds) / beds);
            return n;
        }

        public int OccupancyBp(int hospital) =>
            m_Hospitals.TryGetValue(hospital, out HospitalBeds h) ? HealthRules.OccupancyBp(Occupied(hospital), h.Beds) : 0;

        /// <summary>All the city's hospitals together, basis points; 0 with none.</summary>
        public int CityOccupancyBp
        {
            get
            {
                long occupied = 0;
                foreach (HospitalBeds h in m_Hospitals.Values) occupied += Occupied(h.Id);
                return m_Hospitals.Count == 0 ? 0 : HealthRules.OccupancyBp((int)Math.Min(int.MaxValue, occupied), TotalBeds);
            }
        }

        /// <summary>A response time to use for an emergency not sent to a vehicle: this or last month's mean, else the target plus half.</summary>
        public int EstimatedResponseSeconds =>
            Month.ByAmbulance >= 5 ? Month.MeanResponseSeconds
            : LastMonth.ByAmbulance > 0 ? LastMonth.MeanResponseSeconds
            : Month.ByAmbulance > 0 ? Month.MeanResponseSeconds
            : HealthRules.TargetResponseSeconds * 3 / 2;

        /// <summary>A new month: this month's numbers become last month's.</summary>
        public void StartMonth()
        {
            LastMonth = Month;
            Month = new HealthStats();
        }

        public void Clear()
        {
            m_NextId = 1;
            m_Pending.Clear();
            m_OnCall.Clear();
            m_Inpatients.Clear();
            m_Outcomes.Clear();
            m_Hospitals.Clear();
            m_Extra.Clear();
            Today = 0;
            Month = new HealthStats();
            LastMonth = new HealthStats();
        }

        public void Write(BinaryWriter w)
        {
            w.Write(m_NextId);
            w.Write(Today);
            Month.Write(w);
            LastMonth.Write(w);
            w.Write(m_Pending.Count);
            foreach (Emergency e in m_Pending) WriteEmergency(w, e);
            w.Write(m_OnCall.Count);
            foreach (Emergency e in m_OnCall.Values) WriteEmergency(w, e);
            w.Write(m_Inpatients.Count);
            foreach (Inpatient p in m_Inpatients)
            {
                w.Write(p.Hospital);
                w.Write(p.HouseholdId);
                w.Write(p.PersonId);
                w.Write(p.UntilDay);
                w.Write(p.Corridor);
            }

            w.Write(m_Outcomes.Count);
            foreach (HealthOutcome o in m_Outcomes)
            {
                w.Write(o.HouseholdId);
                w.Write(o.PersonId);
                w.Write(o.HealthLoss);
                w.Write(o.Dies);
                w.Write((byte)o.Cause);
            }

            w.Write(m_Hospitals.Count);
            foreach (HospitalBeds h in m_Hospitals.Values)
            {
                w.Write(h.Id);
                w.Write(h.Beds);
                w.Write(h.Background);
            }

            w.Write(m_Extra.Count);
            foreach (KeyValuePair<string, int> x in m_Extra)
            {
                w.Write(x.Key);
                w.Write(x.Value);
            }
        }

        public void Read(BinaryReader r, int version = SaveVersion)
        {
            Clear();
            m_NextId = r.ReadInt64();
            Today = r.ReadInt32();
            Month = HealthStats.Read(r);
            LastMonth = HealthStats.Read(r);
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) m_Pending.Add(ReadEmergency(r));
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                Emergency e = ReadEmergency(r);
                m_OnCall[e.Id] = e;
            }

            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                m_Inpatients.Add(new Inpatient
                {
                    Hospital = r.ReadInt32(), HouseholdId = r.ReadUInt32(), PersonId = r.ReadUInt64(), UntilDay = r.ReadInt32(), Corridor = r.ReadBoolean(),
                });
            }

            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                m_Outcomes.Add(new HealthOutcome
                {
                    HouseholdId = r.ReadUInt32(), PersonId = r.ReadUInt64(), HealthLoss = r.ReadInt32(), Dies = r.ReadBoolean(), Cause = (EmergencyCause)r.ReadByte(),
                });
            }

            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var h = new HospitalBeds { Id = r.ReadInt32(), Beds = r.ReadInt32(), Background = r.ReadInt32() };
                m_Hospitals[h.Id] = h;
            }

            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                string key = r.ReadString();
                m_Extra[key] = r.ReadInt32();
            }
        }

        static void WriteEmergency(BinaryWriter w, Emergency e)
        {
            w.Write(e.Id);
            w.Write(e.HouseholdId);
            w.Write(e.PersonId);
            w.Write(e.Age);
            w.Write((byte)e.Cause);
            w.Write(e.Critical);
            w.Write(e.X);
            w.Write(e.Z);
            w.Write(e.DueMs);
            w.Write(e.Draw);
            w.Write(e.Dispatch);
            w.Write(e.Job);
            w.Write(e.ResponseSeconds);
        }

        static Emergency ReadEmergency(BinaryReader r) => new Emergency
        {
            Id = r.ReadInt64(), HouseholdId = r.ReadUInt32(), PersonId = r.ReadUInt64(), Age = r.ReadInt32(), Cause = (EmergencyCause)r.ReadByte(),
            Critical = r.ReadBoolean(), X = r.ReadSingle(), Z = r.ReadSingle(), DueMs = r.ReadInt64(), Draw = r.ReadUInt32(), Dispatch = r.ReadBoolean(),
            Job = r.ReadInt64(), ResponseSeconds = r.ReadInt32(),
        };
    }

    /// <summary>
    /// Hears the ambulance calls (<see cref="HealthRules.AmbulanceCall"/>) for
    /// a <see cref="HealthCare"/>: the response time when the crew gets there,
    /// the patient taken to its hospital when it sets off back, the region's
    /// ambulance when none of the city's could come.
    /// </summary>
    public sealed class AmbulanceHandler : ServiceJobHandler
    {
        readonly HealthCare m_Care;

        public AmbulanceHandler(HealthCare care) => m_Care = care ?? throw new ArgumentNullException(nameof(care));

        public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick) =>
            m_Care.Arrived(job.Id, (int)((tick - job.CalledTick) / SimConstants.TicksPerSecond));

        public override void Completed(ServiceDispatcher dispatcher, ServiceJob job, ulong tick) =>
            m_Care.Finish(job.Id, job.Building);

        public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick)
        {
            int waited = (int)((tick - job.CalledTick) / SimConstants.TicksPerSecond);
            m_Care.Finish(job.Id, 0, true, HealthRules.RegionalResponseSeconds + (why == ServiceJobEnd.NoFleet ? 0 : waited));
        }
    }
}
