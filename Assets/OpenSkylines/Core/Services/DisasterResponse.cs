using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Services
{
    /// <summary>The services that answer a disaster (issue #359).</summary>
    public enum ResponseService : byte
    {
        /// <summary>Fire and rescue: search and rescue in what fell, hazards made safe, water pumped.</summary>
        Fire = 0,

        /// <summary>Police: the cordon, the evacuation, the traffic round the scene.</summary>
        Police = 1,

        /// <summary>Health: triage and first aid of the hurt on the scene.</summary>
        Health = 2,
    }

    /// <summary>
    /// A disaster as its response sees it: where, how big and how bad, what it
    /// left for the services to do. The disaster system (#342,
    /// docs/design/DISASTERS.md) hands one per disaster it runs to
    /// <see cref="DisasterResponse.Sync"/>; the response needs nothing else of it.
    /// </summary>
    public struct DisasterScene
    {
        /// <summary>The disaster's own id, never 0 (the registry's).</summary>
        public long Id;

        /// <summary>What it is ("earthquake", "flood", "tornado"...), kept for reports.</summary>
        public string Kind;

        /// <summary>Its centre and reach, map metres.</summary>
        public float X;
        public float Z;
        public float RadiusMetres;

        /// <summary>How bad, 0 to 10 000.</summary>
        public int SeverityBp;

        /// <summary>People hurt there, needing care on the scene.</summary>
        public int Casualties;

        /// <summary>Buildings fallen or badly damaged: search and rescue in each.</summary>
        public int Collapsed;

        /// <summary>The hazard still goes on (the water stands, the ground shakes): the police hold the cordon meanwhile.</summary>
        public bool Active;
    }

    /// <summary>
    /// How the city answers disasters, pure arithmetic (issue #359,
    /// docs/design/SERVICES.md "Disaster response"). A disaster leaves work for
    /// each service, in crew-seconds; units are sent as emergency calls on the
    /// service dispatcher, each works its shift on the scene, and the
    /// neighbouring towns send help when the city has none to send.
    /// </summary>
    public static class DisasterResponseRules
    {
        /// <summary>The dispatcher's handler keys of the response's calls, one per service.</summary>
        public const string FireKind = "disaster.fire";
        public const string PoliceKind = "disaster.police";
        public const string HealthKind = "disaster.health";

        /// <summary>The three services, in the order they are answered.</summary>
        public static readonly ResponseService[] Services = { ResponseService.Fire, ResponseService.Police, ResponseService.Health };

        /// <summary>Fire and rescue work at a disaster at full severity, crew-seconds, before what fell.</summary>
        public const int FireSceneSeconds = 1_800;

        /// <summary>Search and rescue in each building fallen, crew-seconds.</summary>
        public const int RescueSecondsPerCollapse = 900;

        /// <summary>The cordon and evacuation at full severity, crew-seconds, and more per 100 m of reach.</summary>
        public const int PoliceSceneSeconds = 900;
        public const int PoliceSecondsPer100Metres = 300;

        /// <summary>Triage and first aid of each person hurt, crew-seconds.</summary>
        public const int TriageSecondsPerCasualty = 300;

        /// <summary>Most buildings searched and people triaged on one scene: past that the work is the region's (and the scene's units are at their most anyway).</summary>
        public const int MaxRescues = 100;
        public const int MaxTriaged = 100;

        /// <summary>
        /// Most of a disaster's hurt who each get an ambulance of their own
        /// (<c>HealthCare.Report</c>); the rest are answered at the month's mean
        /// response time, as sampled emergencies are.
        /// </summary>
        public const int MaxDispatchedCasualties = 200;

        /// <summary>How often, calendar ms, who is hurt is looked at again while a disaster strikes (an hour).</summary>
        public const long CasualtyCheckMs = 3_600_000L;

        /// <summary>A unit's shift on the scene, seconds (the call's service time).</summary>
        public const int FireUnitSeconds = 600;
        public const int PoliceUnitSeconds = 900;
        public const int HealthUnitSeconds = 300;

        /// <summary>Most units of a service at one scene at once (on the way or there).</summary>
        public const int MaxFireUnits = 8;
        public const int MaxPoliceUnits = 6;
        public const int MaxHealthUnits = 8;

        /// <summary>A unit there within this, seconds from the start, is a good response; at four times it counts nothing.</summary>
        public const int TargetArrivalSeconds = 480;

        /// <summary>How long a call waits for a free unit before it gives up (the regional help is then sent), seconds.</summary>
        public const int ExpireSeconds = 900;

        /// <summary>Seconds from the start of the disaster before the neighbouring towns' crews get there.</summary>
        public const int RegionalResponseSeconds = 1_800;

        /// <summary>Crew-seconds the neighbouring towns' crews do a second, per service, once there.</summary>
        public const int RegionalCrewSecondsPerSecond = 2;

        /// <summary>What a service answered only by the neighbouring towns scores for its arrival, 0 to 10 000.</summary>
        public const int RegionalArrivalScoreBp = 2_000;

        /// <summary>The response the city is expected to give, 0 to 10 000: politics compares with it.</summary>
        public const int ExpectedQualityBp = 7_000;

        /// <summary>Disasters of at least this severity are judged by the voters (<see cref="ExpectedQualityBp"/>).</summary>
        public const int JudgedFromSeverityBp = 3_000;

        /// <summary>People hurt, per million, where a disaster hits at its full intensity and nobody was warned.</summary>
        public const int InjuredPerMillionAtFull = 40_000;

        /// <summary>A warned city (sirens, a forecast: people sheltered or left) has this share of the hurt, per cent.</summary>
        public const int WarnedInjuryPercent = 50;

        /// <summary>Random stream of who is hurt ("DIS" 359). Never reuse it for something else.</summary>
        public const uint InjuryStream = 0x44495359u;

        /// <summary>Of the buildings damaged (still standing), one in this many needs search and rescue as a fallen one does.</summary>
        public const int DamagedPerRescue = 4;

        /// <summary>
        /// People hurt per million where a disaster hits at <paramref name="intensity"/>
        /// (0 to 1, <c>Disaster.IntensityAt</c>): the square of it times
        /// <see cref="InjuredPerMillionAtFull"/>, halved for a warned city.
        /// </summary>
        public static int InjuredPerMillion(float intensity, bool warned)
        {
            double i = intensity > 1f ? 1d : intensity > 0f ? intensity : 0d;
            long ppm = (long)Math.Round(i * i * InjuredPerMillionAtFull);
            return (int)(warned ? ppm * WarnedInjuryPercent / 100 : ppm);
        }

        /// <summary>Whether a person is hurt by a disaster: their own draw (seed, disaster, person) against <see cref="InjuredPerMillion"/>.</summary>
        public static bool IsHurt(uint seed, long disasterId, ulong personId, float intensity, bool warned) =>
            FireRules.Roll(seed, InjuryStream, disasterId, personId) < InjuredPerMillion(intensity, warned);

        /// <summary>Buildings needing search and rescue: every one destroyed, and one in <see cref="DamagedPerRescue"/> damaged.</summary>
        public static int RescuesFor(int destroyed, int damaged) => Math.Max(0, destroyed) + Math.Max(0, damaged) / DamagedPerRescue;

        public static string KindOf(ResponseService service) =>
            service == ResponseService.Fire ? FireKind : service == ResponseService.Police ? PoliceKind : HealthKind;

        /// <summary>The service of a call kind (<see cref="KindOf"/>); false for any other kind.</summary>
        public static bool TryServiceOf(string kind, out ResponseService service)
        {
            service = kind == FireKind ? ResponseService.Fire : kind == PoliceKind ? ResponseService.Police : ResponseService.Health;
            return kind == FireKind || kind == PoliceKind || kind == HealthKind;
        }

        /// <summary>The service category whose vehicles answer: fire stations, police, hospitals (their ambulances).</summary>
        public static string CategoryOf(ResponseService service) =>
            service == ResponseService.Fire ? FireRules.Category : service == ResponseService.Police ? PoliceRules.Category : HealthRules.HospitalCategory;

        public static int UnitSeconds(ResponseService service) =>
            service == ResponseService.Fire ? FireUnitSeconds : service == ResponseService.Police ? PoliceUnitSeconds : HealthUnitSeconds;

        public static int MaxUnits(ResponseService service) =>
            service == ResponseService.Fire ? MaxFireUnits : service == ResponseService.Police ? MaxPoliceUnits : MaxHealthUnits;

        /// <summary>The work a scene leaves a service, crew-seconds; 0: the service is not needed.</summary>
        public static int NeedSeconds(ResponseService service, in DisasterScene scene)
        {
            int severity = Clamp(scene.SeverityBp, 0, 10_000);
            switch (service)
            {
                case ResponseService.Fire:
                    return (int)((long)FireSceneSeconds * severity / 10_000 + (long)Clamp(scene.Collapsed, 0, MaxRescues) * RescueSecondsPerCollapse);
                case ResponseService.Police:
                    if (severity == 0) return 0;
                    long reach = (long)Math.Ceiling(Math.Max(0f, scene.RadiusMetres) / 100f);
                    return (int)Math.Min(int.MaxValue / 2, ((long)PoliceSceneSeconds + reach * PoliceSecondsPer100Metres) * severity / 10_000);
                default:
                    return Clamp(scene.Casualties, 0, MaxTriaged) * TriageSecondsPerCasualty;
            }
        }

        /// <summary>
        /// How good a service's arrival was, 0 to 10 000: full within
        /// <see cref="TargetArrivalSeconds"/>, falling straight to nothing at four
        /// times that; negative seconds (none of the city's came) score
        /// <see cref="RegionalArrivalScoreBp"/>.
        /// </summary>
        public static int ArrivalScoreBp(int seconds)
        {
            if (seconds < 0) return RegionalArrivalScoreBp;
            if (seconds <= TargetArrivalSeconds) return 10_000;
            long late = seconds - TargetArrivalSeconds, span = 3L * TargetArrivalSeconds;
            return (int)Math.Max(0, 10_000 - late * 10_000 / span);
        }

        /// <summary>
        /// A service's response, 0 to 10 000: six tenths its arrival
        /// (<see cref="ArrivalScoreBp"/>), four tenths the share of the work the
        /// city's own crews did.
        /// </summary>
        public static int QualityBp(int arrivalSeconds, long cityWork, long regionalWork)
        {
            long total = Math.Max(0, cityWork) + Math.Max(0, regionalWork);
            long share = total <= 0 ? (arrivalSeconds >= 0 ? 10_000 : 0) : Math.Max(0, cityWork) * 10_000 / total;
            return (int)((ArrivalScoreBp(arrivalSeconds) * 6L + share * 4L) / 10);
        }

        static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }

    /// <summary>One service's part at a scene. Read only outside <see cref="DisasterResponse"/>.</summary>
    public sealed class ServiceResponse
    {
        readonly List<long> m_Jobs = new List<long>();

        public ResponseService Service { get; internal set; }

        /// <summary>Work the scene needs of it, crew-seconds (never falls while the scene lasts).</summary>
        public int NeedSeconds { get; internal set; }

        /// <summary>Work done by the city's crews and by the neighbouring towns', crew-seconds.</summary>
        public long CityDone { get; internal set; }
        public long RegionalDone { get; internal set; }

        /// <summary>Movement-clock tick the city's first unit got there, or 0.</summary>
        public ulong FirstArrivalTick { get; internal set; }

        /// <summary>When the neighbouring towns' crews get there (none of the city's could come), or 0.</summary>
        public ulong RegionalTick { get; internal set; }

        /// <summary>Units of the city's called and not yet done (waiting, on the way, on the scene), by job id.</summary>
        public IReadOnlyList<long> Jobs => m_Jobs;

        internal List<long> JobList => m_Jobs;

        /// <summary>Units of the city's called there, all told.</summary>
        public int Sent { get; internal set; }

        public long Done => CityDone + RegionalDone;
        public long Left => Math.Max(0, NeedSeconds - Done);

        /// <summary>Done, 0 to 10 000 (10 000 when nothing is needed).</summary>
        public int ProgressBp => NeedSeconds <= 0 ? 10_000 : (int)Math.Min(10_000, Done * 10_000 / NeedSeconds);
    }

    /// <summary>The response at one disaster. Read only outside <see cref="DisasterResponse"/>.</summary>
    public sealed class SceneResponse
    {
        readonly ServiceResponse[] m_Services = new ServiceResponse[3];

        internal SceneResponse()
        {
            foreach (ResponseService s in DisasterResponseRules.Services) m_Services[(int)s] = new ServiceResponse { Service = s };
        }

        /// <summary>The scene as the disaster system last gave it.</summary>
        public DisasterScene Scene { get; internal set; }

        /// <summary>Movement-clock tick the response started.</summary>
        public ulong OpenedTick { get; internal set; }

        /// <summary>The disaster is over (or gone from the registry); the crews finish what is left.</summary>
        public bool Ended { get; internal set; }

        internal readonly SortedSet<ulong> HurtSet = new SortedSet<ulong>();

        /// <summary>People hurt there so far, by person id (<see cref="DisasterResponse.MarkHurt"/>).</summary>
        public IEnumerable<ulong> HurtPeople => HurtSet;

        public int Hurt => HurtSet.Count;

        /// <summary>
        /// Calendar ms who is hurt was last looked at (the simulation's, saved),
        /// or long.MinValue: not yet (<see cref="DisasterResponseRules.CasualtyCheckMs"/>).
        /// </summary>
        public long CasualtiesCheckedMs { get; set; } = long.MinValue;

        public ServiceResponse Of(ResponseService service) => m_Services[(int)service];

        /// <summary>Seconds from the start to the city's first unit of a service, or -1 when none came (yet).</summary>
        public int ArrivalSeconds(ResponseService service)
        {
            ServiceResponse r = Of(service);
            return r.FirstArrivalTick == 0 ? -1 : (int)((r.FirstArrivalTick - OpenedTick) / SimConstants.TicksPerSecond);
        }

        /// <summary>The response so far, 0 to 10 000: the services needed, each weighed by its work.</summary>
        public int QualityBp
        {
            get
            {
                long weight = 0, sum = 0;
                foreach (ServiceResponse r in m_Services)
                {
                    if (r.NeedSeconds <= 0) continue;
                    weight += r.NeedSeconds;
                    sum += (long)r.NeedSeconds * DisasterResponseRules.QualityBp(ArrivalSeconds(r.Service), r.CityDone, r.RegionalDone);
                }

                return weight <= 0 ? 10_000 : (int)(sum / weight);
            }
        }

        /// <summary>Everything needed is done and no unit is still out: the response can close once the disaster ended.</summary>
        public bool WorkDone
        {
            get
            {
                foreach (ServiceResponse r in m_Services)
                {
                    if (r.Left > 0 || r.JobList.Count > 0) return false;
                }

                return true;
            }
        }
    }

    /// <summary>How the response to a disaster went, once it closed.</summary>
    public struct DisasterResponseOutcome
    {
        public long Id;
        public string Kind;
        public float X;
        public float Z;
        public int SeverityBp;

        /// <summary><see cref="SceneResponse.QualityBp"/> at the close.</summary>
        public int QualityBp;

        /// <summary>Seconds to the city's first fire, police and health unit; -1: none came.</summary>
        public int FireArrivalSeconds;
        public int PoliceArrivalSeconds;
        public int HealthArrivalSeconds;

        /// <summary>Units of the city's called, all services.</summary>
        public int Sent;

        /// <summary>The neighbouring towns had to help with some service.</summary>
        public bool Regional;

        /// <summary>Seconds from the start to the close.</summary>
        public int Seconds;
    }

    /// <summary>What the response has done since the game started (saved).</summary>
    public sealed class DisasterResponseStats
    {
        public int Scenes;
        public int Sent;
        public int Arrivals;
        public int Closed;

        /// <summary>Services the neighbouring towns helped with.</summary>
        public int Regional;

        /// <summary>Quality summed over the closed scenes; with <see cref="Closed"/>, the mean.</summary>
        public long QualitySum;

        public int MeanQualityBp => Closed > 0 ? (int)(QualitySum / Closed) : 0;
    }

    /// <summary>
    /// Fire, police and health answering the city's disasters (issue #359,
    /// docs/design/SERVICES.md "Disaster response"). For each disaster the
    /// disaster system reports (<see cref="Sync"/>) it works out what each
    /// service has to do (<see cref="DisasterResponseRules.NeedSeconds"/>) and
    /// keeps enough units called on the <see cref="ServiceDispatcher"/>, as
    /// emergencies, the nearest free first, by the dispatcher's own rules
    /// (helicopters included). It is also those calls' handler: a unit there
    /// works its shift and its work is counted when done. A service the city
    /// cannot send (no fleet, none free in time) gets the neighbouring towns'
    /// crews, late and slow. Once the disaster is over and the work is done the
    /// response closes with a quality (<see cref="DisasterResponseOutcome"/>)
    /// for politics. Pure and deterministic (fixed orders, the movement clock);
    /// saved (<see cref="Write"/>).
    /// </summary>
    public sealed class DisasterResponse : ServiceJobHandler
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const int SaveVersion = 1;

        readonly SortedDictionary<long, SceneResponse> m_Scenes = new SortedDictionary<long, SceneResponse>();

        // Disasters whose response closed while they are still listed (a long aftermath): not answered again.
        readonly SortedSet<long> m_ClosedIds = new SortedSet<long>();

        public DisasterResponseStats Stats { get; private set; } = new DisasterResponseStats();

        /// <summary>The scenes being answered, by disaster id.</summary>
        public IEnumerable<SceneResponse> Scenes => m_Scenes.Values;

        public int Count => m_Scenes.Count;

        public SceneResponse Scene(long id) => m_Scenes.TryGetValue(id, out SceneResponse s) ? s : null;

        /// <summary>Registers this as the handler of its three call kinds.</summary>
        public void HandleOn(ServiceDispatcher dispatcher)
        {
            if (dispatcher == null) return;
            foreach (ResponseService s in DisasterResponseRules.Services) dispatcher.Handle(DisasterResponseRules.KindOf(s), this);
        }

        public void Clear()
        {
            m_Scenes.Clear();
            m_ClosedIds.Clear();
            Stats = new DisasterResponseStats();
        }

        /// <summary>Whether the response to a disaster has closed (it is not answered again while it is still listed).</summary>
        public bool IsClosed(long id) => m_ClosedIds.Contains(id);

        /// <summary>
        /// A disaster started, or changed: opens its response, or brings what it
        /// needs up to date (needs only grow). Units are called at the next <see cref="Step"/>.
        /// Null when its response has already closed (<see cref="IsClosed"/>).
        /// </summary>
        public SceneResponse Report(in DisasterScene scene, ulong tick)
        {
            if (scene.Id == 0) throw new ArgumentException("a disaster scene needs an id");
            if (m_ClosedIds.Contains(scene.Id)) return null;
            if (!m_Scenes.TryGetValue(scene.Id, out SceneResponse s))
            {
                s = new SceneResponse { OpenedTick = Math.Max(1UL, tick) };
                m_Scenes[scene.Id] = s;
                Stats.Scenes++;
            }

            s.Scene = scene;
            if (!scene.Active) s.Ended = true;
            foreach (ResponseService service in DisasterResponseRules.Services)
            {
                ServiceResponse r = s.Of(service);
                r.NeedSeconds = Math.Max(r.NeedSeconds, DisasterResponseRules.NeedSeconds(service, scene));
            }

            return s;
        }

        /// <summary>The disaster is over: its crews finish the work left, then the response closes.</summary>
        public bool End(long id)
        {
            if (!m_Scenes.TryGetValue(id, out SceneResponse s)) return false;
            s.Ended = true;
            DisasterScene scene = s.Scene;
            scene.Active = false;
            s.Scene = scene;
            return true;
        }

        /// <summary>
        /// The disasters running now, as the disaster system lists them: new ones
        /// open, known ones are brought up to date, and those no longer listed end
        /// (<see cref="End"/>).
        /// </summary>
        public void Sync(IEnumerable<DisasterScene> running, ulong tick)
        {
            var seen = new HashSet<long>();
            if (running != null)
            {
                foreach (DisasterScene scene in running)
                {
                    if (scene.Id == 0) continue;
                    seen.Add(scene.Id);
                    Report(scene, tick);
                }
            }

            foreach (SceneResponse s in m_Scenes.Values)
            {
                if (!s.Ended && !seen.Contains(s.Scene.Id)) End(s.Scene.Id);
            }

            // A closed disaster no longer listed is over for good: forget it.
            m_ClosedIds.RemoveWhere(id => !seen.Contains(id));
        }

        /// <summary>A person was hurt at a scene; false when they already were (or there is no such scene).</summary>
        public bool MarkHurt(long id, ulong person) => m_Scenes.TryGetValue(id, out SceneResponse s) && s.HurtSet.Add(person);

        /// <summary>Drops a scene at once (a loaded game without it, the console): its units are called off.</summary>
        public bool Remove(long id, ServiceDispatcher dispatcher, ulong tick)
        {
            if (!m_Scenes.TryGetValue(id, out SceneResponse s)) return false;
            m_Scenes.Remove(id);
            foreach (ResponseService service in DisasterResponseRules.Services)
            {
                List<long> jobs = s.Of(service).JobList;
                var copy = new List<long>(jobs);
                jobs.Clear();
                foreach (long job in copy) dispatcher?.Cancel(job, tick);
            }

            return true;
        }

        /// <summary>
        /// Moves every response on, on whole seconds of the movement clock (other
        /// ticks do nothing): the neighbouring towns' crews work, more units are
        /// called where work is left (the cordon is kept while the hazard lasts),
        /// and scenes whose disaster is over and whose work is done close, added
        /// to <paramref name="closed"/> in disaster order.
        /// </summary>
        public void Step(ulong tick, ServiceDispatcher dispatcher, List<DisasterResponseOutcome> closed)
        {
            if (m_Scenes.Count == 0 || tick % SimConstants.TicksPerSecond != 0) return;
            var done = new List<SceneResponse>();
            foreach (SceneResponse s in m_Scenes.Values)
            {
                foreach (ResponseService service in DisasterResponseRules.Services)
                {
                    ServiceResponse r = s.Of(service);

                    // The police keep the cordon while the hazard lasts.
                    if (service == ResponseService.Police && !s.Ended && r.NeedSeconds > 0)
                    {
                        r.NeedSeconds = (int)Math.Min(int.MaxValue / 2, Math.Max(r.NeedSeconds, r.Done + DisasterResponseRules.PoliceUnitSeconds));
                    }

                    if (r.RegionalTick > 0 && tick >= r.RegionalTick && r.Left > 0)
                    {
                        r.RegionalDone += Math.Min(r.Left, DisasterResponseRules.RegionalCrewSecondsPerSecond);
                    }

                    CallUnits(s, r, tick, dispatcher);
                }

                if (s.Ended && s.WorkDone) done.Add(s);
            }

            foreach (SceneResponse s in done)
            {
                m_Scenes.Remove(s.Scene.Id);
                m_ClosedIds.Add(s.Scene.Id);
                var outcome = new DisasterResponseOutcome
                {
                    Id = s.Scene.Id, Kind = s.Scene.Kind ?? string.Empty, X = s.Scene.X, Z = s.Scene.Z, SeverityBp = s.Scene.SeverityBp,
                    QualityBp = s.QualityBp,
                    FireArrivalSeconds = s.ArrivalSeconds(ResponseService.Fire),
                    PoliceArrivalSeconds = s.ArrivalSeconds(ResponseService.Police),
                    HealthArrivalSeconds = s.ArrivalSeconds(ResponseService.Health),
                    Seconds = (int)((tick - s.OpenedTick) / SimConstants.TicksPerSecond),
                };
                foreach (ResponseService service in DisasterResponseRules.Services)
                {
                    outcome.Sent += s.Of(service).Sent;
                    outcome.Regional |= s.Of(service).RegionalTick > 0;
                }

                Stats.Closed++;
                Stats.QualitySum += outcome.QualityBp;
                closed?.Add(outcome);
            }
        }

        /// <summary>Calls enough of the city's units for the work left, up to the most a scene takes; with no fleet at all, the neighbours.</summary>
        void CallUnits(SceneResponse s, ServiceResponse r, ulong tick, ServiceDispatcher dispatcher)
        {
            long left = r.Left;
            if (left <= 0) return;
            string category = DisasterResponseRules.CategoryOf(r.Service);
            if (dispatcher == null || !dispatcher.HasFleet(category, true))
            {
                CallRegional(s, r, tick);
                return;
            }

            int unit = DisasterResponseRules.UnitSeconds(r.Service);
            long uncovered = left - (long)r.JobList.Count * unit;
            while (uncovered > 0 && r.JobList.Count < DisasterResponseRules.MaxUnits(r.Service))
            {
                long job = dispatcher.Call(new ServiceCall
                {
                    Category = category, Kind = DisasterResponseRules.KindOf(r.Service), X = s.Scene.X, Z = s.Scene.Z,
                    Emergency = true, ServiceSeconds = unit, Target = s.Scene.Id, Amount = 1,
                    ExpiresAfterTicks = (ulong)DisasterResponseRules.ExpireSeconds * SimConstants.TicksPerSecond,
                }, tick);
                r.JobList.Add(job);
                r.Sent++;
                Stats.Sent++;
                uncovered -= unit;
            }
        }

        void CallRegional(SceneResponse s, ServiceResponse r, ulong tick)
        {
            if (r.RegionalTick > 0) return;
            r.RegionalTick = Math.Max(tick, s.OpenedTick + (ulong)DisasterResponseRules.RegionalResponseSeconds * SimConstants.TicksPerSecond);
            Stats.Regional++;
        }

        ServiceResponse ResponseOf(ServiceJob job, out SceneResponse scene)
        {
            scene = null;
            if (!DisasterResponseRules.TryServiceOf(job.Call.Kind, out ResponseService service) || !m_Scenes.TryGetValue(job.Call.Target, out scene)) return null;
            ServiceResponse r = scene.Of(service);
            return r.JobList.Contains(job.Id) ? r : null;
        }

        // ---------- The units' call handler ----------

        /// <summary>A unit is there: the first of its service sets the arrival time.</summary>
        public override void Arrived(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            ServiceResponse r = ResponseOf(job, out _);
            if (r == null) return;
            Stats.Arrivals++;
            if (r.FirstArrivalTick == 0) r.FirstArrivalTick = Math.Max(1UL, tick);
        }

        /// <summary>A unit's shift is over: its work is counted, and it goes home.</summary>
        public override void Completed(ServiceDispatcher dispatcher, ServiceJob job, ulong tick)
        {
            ServiceResponse r = ResponseOf(job, out _);
            if (r == null) return;
            r.JobList.Remove(job.Id);
            r.CityDone += job.Call.ServiceSeconds > 0 ? job.Call.ServiceSeconds : DisasterResponseRules.UnitSeconds(r.Service);
        }

        /// <summary>No unit came (none in the city, none free in time): the neighbouring towns' crews come.</summary>
        public override void Failed(ServiceDispatcher dispatcher, ServiceJob job, ServiceJobEnd why, ulong tick)
        {
            ServiceResponse r = ResponseOf(job, out SceneResponse scene);
            if (r == null) return;
            r.JobList.Remove(job.Id);
            if (why != ServiceJobEnd.Cancelled) CallRegional(scene, r, tick);
        }

        // ---------- Saves ----------

        /// <summary>The totals, then every scene in disaster order with each service's part, then the disasters whose response closed.</summary>
        public void Write(BinaryWriter w)
        {
            w.Write(Stats.Scenes);
            w.Write(Stats.Sent);
            w.Write(Stats.Arrivals);
            w.Write(Stats.Closed);
            w.Write(Stats.Regional);
            w.Write(Stats.QualitySum);
            w.Write(m_Scenes.Count);
            foreach (SceneResponse s in m_Scenes.Values)
            {
                DisasterScene c = s.Scene;
                w.Write(c.Id);
                w.Write(c.Kind ?? string.Empty);
                w.Write(c.X);
                w.Write(c.Z);
                w.Write(c.RadiusMetres);
                w.Write(c.SeverityBp);
                w.Write(c.Casualties);
                w.Write(c.Collapsed);
                w.Write(c.Active);
                w.Write(s.OpenedTick);
                w.Write(s.Ended);
                w.Write(s.CasualtiesCheckedMs);
                w.Write(s.HurtSet.Count);
                foreach (ulong person in s.HurtSet) w.Write(person);
                foreach (ResponseService service in DisasterResponseRules.Services)
                {
                    ServiceResponse r = s.Of(service);
                    w.Write(r.NeedSeconds);
                    w.Write(r.CityDone);
                    w.Write(r.RegionalDone);
                    w.Write(r.FirstArrivalTick);
                    w.Write(r.RegionalTick);
                    w.Write(r.Sent);
                    w.Write(r.JobList.Count);
                    foreach (long job in r.JobList) w.Write(job);
                }
            }

            w.Write(m_ClosedIds.Count);
            foreach (long id in m_ClosedIds) w.Write(id);
        }

        public void Read(BinaryReader r, int version)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"disaster response: unknown layout {version}");
            m_Scenes.Clear();
            Stats = new DisasterResponseStats
            {
                Scenes = r.ReadInt32(), Sent = r.ReadInt32(), Arrivals = r.ReadInt32(), Closed = r.ReadInt32(), Regional = r.ReadInt32(),
                QualitySum = r.ReadInt64(),
            };
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var s = new SceneResponse();
                s.Scene = new DisasterScene
                {
                    Id = r.ReadInt64(), Kind = r.ReadString(), X = r.ReadSingle(), Z = r.ReadSingle(), RadiusMetres = r.ReadSingle(),
                    SeverityBp = r.ReadInt32(), Casualties = r.ReadInt32(), Collapsed = r.ReadInt32(), Active = r.ReadBoolean(),
                };
                s.OpenedTick = r.ReadUInt64();
                s.Ended = r.ReadBoolean();
                s.CasualtiesCheckedMs = r.ReadInt64();
                int hurt = r.ReadInt32();
                for (int k = 0; k < hurt; k++) s.HurtSet.Add(r.ReadUInt64());
                foreach (ResponseService service in DisasterResponseRules.Services)
                {
                    ServiceResponse sr = s.Of(service);
                    sr.NeedSeconds = r.ReadInt32();
                    sr.CityDone = r.ReadInt64();
                    sr.RegionalDone = r.ReadInt64();
                    sr.FirstArrivalTick = r.ReadUInt64();
                    sr.RegionalTick = r.ReadUInt64();
                    sr.Sent = r.ReadInt32();
                    int jobs = r.ReadInt32();
                    for (int k = 0; k < jobs; k++) sr.JobList.Add(r.ReadInt64());
                }

                m_Scenes[s.Scene.Id] = s;
            }

            m_ClosedIds.Clear();
            int closed = r.ReadInt32();
            for (int i = 0; i < closed; i++) m_ClosedIds.Add(r.ReadInt64());
        }

        /// <summary>
        /// After loading: jobs the loaded dispatcher no longer has (a save without
        /// the dispatcher's section) are forgotten, so their units are called again.
        /// </summary>
        public void Reconcile(ServiceDispatcher dispatcher)
        {
            foreach (SceneResponse s in m_Scenes.Values)
            {
                foreach (ResponseService service in DisasterResponseRules.Services)
                {
                    s.Of(service).JobList.RemoveAll(id => dispatcher == null || dispatcher.Job(id) == null
                        || dispatcher.Job(id).Status == ServiceJobStatus.Done || dispatcher.Job(id).Status == ServiceJobStatus.Cancelled);
                }
            }
        }
    }
}
