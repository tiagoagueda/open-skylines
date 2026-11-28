using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Core.Disasters
{
    /// <summary>
    /// The hazards a warning is about (issue #357): the disasters' kind ids
    /// (<see cref="DisasterIds"/>). A warning facility's <c>senses</c> lists
    /// kinds, or a family ("flood" senses "flood.river" and "flood.coastal");
    /// any other valid id (a mod's disaster) is accepted and gets no lead of
    /// its own.
    /// </summary>
    public static class HazardKinds
    {
        // The kinds by name (the disasters' ids; Flood is the family of both floods: test it with Covers).
        public const string Flood = "flood";
        public const string RiverFlood = DisasterIds.RiverFlood;
        public const string CoastalFlood = DisasterIds.CoastalFlood;
        public const string DamBreak = DisasterIds.DamBreak;
        public const string Storm = DisasterIds.Storm;
        public const string Tornado = DisasterIds.Tornado;
        public const string Earthquake = DisasterIds.Earthquake;
        public const string Tsunami = DisasterIds.Tsunami;
        public const string Landslide = DisasterIds.Landslide;
        public const string Volcano = DisasterIds.Volcano;
        public const string Wildfire = DisasterIds.Wildfire;
        public const string Meteor = DisasterIds.Meteor;
        public const string SeaCreature = DisasterIds.Monster;
        public const string Epidemic = DisasterIds.Epidemic;
        public const string Drought = DisasterIds.Drought;

        /// <summary>The base game's kinds, in the order the UI lists them.</summary>
        public static readonly string[] All =
        {
            DisasterIds.RiverFlood, DisasterIds.CoastalFlood, DisasterIds.DamBreak, DisasterIds.Storm, DisasterIds.Tornado,
            DisasterIds.Earthquake, DisasterIds.Tsunami, DisasterIds.Landslide, DisasterIds.Volcano, DisasterIds.Wildfire,
            DisasterIds.Meteor, DisasterIds.Monster, DisasterIds.Epidemic, DisasterIds.Drought,
        };

        /// <summary>Lower case letters, digits, '.', '_' and '-', up to 64 characters.</summary>
        public static bool IsValid(string kind) => ServiceType.IsValidId(kind);

        /// <summary>Whether <paramref name="sensed"/> (a kind or a family) covers <paramref name="kind"/>.</summary>
        public static bool Covers(string sensed, string kind) =>
            sensed != null && kind != null && (sensed == kind || kind.Length > sensed.Length && kind[sensed.Length] == '.' && kind.StartsWith(sensed, StringComparison.Ordinal));
    }

    /// <summary>
    /// Lead time by kind (issue #357): how long before the impact people can
    /// be warned. Without the city's own sensors only the national services'
    /// notice comes (the weather service's forecasts, the river authority's
    /// flood bulletins); a working sensor of the kind within its range gives
    /// the longer, sensed lead. Never more than the disaster can be foreseen
    /// (its warning phase, <see cref="DisasterKind.LeadTimeMs"/>): a warning
    /// due before that goes out as soon as the disaster is scheduled. A
    /// disaster with no warning phase (an earthquake) is warned only by a
    /// sensor's early detection. Seconds of the warning's clock. Figures from
    /// practice: earthquake early warning gives seconds, a near-field tsunami
    /// tens of minutes, river gauges hours, tornado warnings about nine
    /// minutes (the US mean), volcano monitoring days.
    /// </summary>
    public static class WarningRules
    {
        /// <summary>Beyond the sirens, the share warned by radio, television and phones, basis points.</summary>
        public const int BroadcastBp = 4000;

        /// <summary>The same with a working civil protection centre.</summary>
        public const int CentreBroadcastBp = 8000;

        /// <summary>Where a working siren is heard: everyone.</summary>
        public const int SirenBp = 10_000;

        /// <summary>After the hazard's last arrival, a warning with no disaster behind it (<see cref="DisasterWarning.DisasterId"/> 0) stays out this long, seconds; a disaster's warning stays out until the disaster ends it (its aftermath).</summary>
        public const int HoldSeconds = 3600;

        /// <summary>A lead this short is too little to do more than take cover (a disaster may count it as no warning), seconds.</summary>
        public const int UsefulLeadSeconds = 60;

        /// <summary>Whether warnings apply at all: not to slow hazards with no moment of impact (an epidemic, a drought).</summary>
        public static bool Applies(string kind) => HazardKinds.IsValid(kind) && kind != DisasterIds.Epidemic && kind != DisasterIds.Drought;

        /// <summary>The national services' notice without the city's sensors, seconds (0: none).</summary>
        public static int NoticeLeadSeconds(string kind)
        {
            switch (kind)
            {
                case DisasterIds.RiverFlood: return 1800;
                case DisasterIds.CoastalFlood: return 6 * 3600;
                case DisasterIds.Storm: return 6 * 3600;
                case DisasterIds.Tornado: return 60;
                case DisasterIds.Wildfire: return 900;
                case DisasterIds.Volcano: return 3600;
                case DisasterIds.Monster: return 300;
                default: return 0; // earthquake, tsunami, dam break, landslide, meteor: no notice
            }
        }

        /// <summary>The lead with a working sensor of the kind in range, seconds (never less than the notice).</summary>
        public static int SensedLeadSeconds(string kind)
        {
            int sensed;
            switch (kind)
            {
                case DisasterIds.RiverFlood: sensed = 6 * 3600; break;
                case DisasterIds.CoastalFlood: sensed = 12 * 3600; break;
                case DisasterIds.DamBreak: sensed = 15 * 60; break;
                case DisasterIds.Storm: sensed = 12 * 3600; break;
                case DisasterIds.Tornado: sensed = 540; break;
                case DisasterIds.Earthquake: sensed = 10; break;
                case DisasterIds.Tsunami: sensed = 20 * 60; break;
                case DisasterIds.Landslide: sensed = 3600; break;
                case DisasterIds.Volcano: sensed = 3 * 24 * 3600; break;
                case DisasterIds.Wildfire: sensed = 3600; break;
                case DisasterIds.Monster: sensed = 30 * 60; break;
                default: sensed = 0; break; // a meteor, a mod's kind
            }

            return Math.Max(sensed, NoticeLeadSeconds(kind));
        }

        /// <summary>The kind's name, English (translate when shown): its registered kind's, else the id.</summary>
        public static string KindName(string kind) => DisasterRegistry.Default.Get(kind)?.Name ?? kind ?? string.Empty;
    }

    /// <summary>Which clock a warning's times are on: the calendar (floods, storms, dam breaks) or the movement clock (a tornado), ms.</summary>
    public enum WarningClock : byte
    {
        Calendar = 0,
        Movement = 1,
    }

    public enum WarningStage : byte
    {
        /// <summary>Announced by the disaster; the warning goes out at <see cref="DisasterWarning.IssueMs"/> (or never, without lead).</summary>
        Pending = 0,

        /// <summary>The sirens and alerts are out; the hazard has not struck yet.</summary>
        Issued = 1,

        /// <summary>The hazard has struck; the warning is still out.</summary>
        Struck = 2,

        /// <summary>All clear.</summary>
        Over = 3,
    }

    /// <summary>A point a travelling hazard reaches (a dam break's wave down the valley, a tsunami along the coast, a tornado's track), with the time after the impact it gets there.</summary>
    public struct WarningPoint
    {
        public float X, Z, RadiusM;

        /// <summary>After <see cref="DisasterWarning.ImpactMs"/>, ms (0 or more).</summary>
        public long AfterMs;
    }

    /// <summary>A siren that sounded for a warning: its building id, where it stands and how far it is heard.</summary>
    public struct WarningSiren
    {
        public int Id;
        public float X, Z, Metres;
    }

    /// <summary>What a warning did at one place (<see cref="WarningCentre.ReachAt"/>): for the shelters and evacuation (#358) and the disasters' casualties.</summary>
    public readonly struct WarningReach
    {
        /// <summary>The warning's id; 0 for none at that place.</summary>
        public readonly int WarningId;
        public readonly string Kind;

        /// <summary>The share of the people there it reached, basis points.</summary>
        public readonly int ShareBp;

        /// <summary>A siren is heard there.</summary>
        public readonly bool Siren;

        /// <summary>When the hazard gets there, ms of the warning's clock.</summary>
        public readonly long ArrivalMs;

        /// <summary>From the warning to the hazard's arrival there, ms (0 when not warned).</summary>
        public readonly long LeadMs;

        public WarningReach(int warningId, string kind, int shareBp, bool siren, long arrivalMs, long leadMs)
        {
            WarningId = warningId;
            Kind = kind;
            ShareBp = shareBp;
            Siren = siren;
            ArrivalMs = arrivalMs;
            LeadMs = leadMs;
        }

        public bool Any => WarningId != 0 && ShareBp > 0;
    }

    /// <summary>
    /// One warning (issue #357): a disaster announced ahead of its impact,
    /// the time it goes out (the impact less its lead), the sensor that
    /// detected it, and, once out, the sirens that sounded and the share the
    /// alerts reach beyond them.
    /// </summary>
    public sealed class DisasterWarning
    {
        public int Id;
        public string Kind = string.Empty;

        /// <summary>The disaster's own id (its scheduler's, or its works'), 0 for none; with <see cref="Kind"/> it names the disaster.</summary>
        public long DisasterId;

        public WarningClock Clock;

        /// <summary>The hazard's origin and the area it threatens, world X/Z and metres.</summary>
        public float X, Z, RadiusM;

        /// <summary>Further places a travelling hazard reaches, with their times; empty for a hazard that strikes its whole area at once.</summary>
        public readonly List<WarningPoint> Path = new List<WarningPoint>();

        public long AnnouncedMs, IssueMs, ImpactMs;

        /// <summary>
        /// Lead beyond the disaster's own timeline, ms: a sensor's early
        /// detection of a hazard with no warning phase (an earthquake's first,
        /// faster waves), which goes out the moment it strikes. 0 otherwise.
        /// </summary>
        public long EarlyMs;

        /// <summary>Whether it goes out at all (some lead, or raised by its source): false for a hazard that strikes unwarned.</summary>
        public bool Planned;

        /// <summary>The service building whose sensor detected it; 0 for the national notice; -1 raised by its source itself (a dam's own plan).</summary>
        public int SensorId;

        public WarningStage Stage;

        /// <summary>Set when it goes out: the share reached beyond the sirens, basis points, and the sirens that sounded.</summary>
        public int BroadcastBp;
        public readonly List<WarningSiren> Sirens = new List<WarningSiren>();

        /// <summary>It went out (it may since be over).</summary>
        public bool WasIssued;

        /// <summary>When it was over, ms; long.MaxValue while it is not.</summary>
        public long EndedMs = long.MaxValue;

        /// <summary>From the warning to the impact, seconds (0 unwarned).</summary>
        public double LeadSeconds => Planned ? (Math.Max(0, ImpactMs - IssueMs) + EarlyMs) / 1000d : 0;

        /// <summary>The last time the hazard reaches anywhere, ms.</summary>
        public long LastArrivalMs
        {
            get
            {
                long last = ImpactMs;
                foreach (WarningPoint p in Path) last = Math.Max(last, ImpactMs + p.AfterMs);
                return last;
            }
        }

        /// <summary>When the hazard gets to (x, z), ms; long.MinValue when it does not threaten that place.</summary>
        public long ArrivalAt(float x, float z)
        {
            long best = long.MinValue;
            if (Within(X, Z, RadiusM, x, z)) best = ImpactMs;
            foreach (WarningPoint p in Path)
            {
                if (!Within(p.X, p.Z, p.RadiusM, x, z)) continue;
                long at = ImpactMs + p.AfterMs;
                if (best == long.MinValue || at < best) best = at;
            }

            return best;
        }

        /// <summary>Whether a siren that sounded for it is heard at (x, z).</summary>
        public bool SirenAt(float x, float z)
        {
            foreach (WarningSiren s in Sirens)
            {
                if (Within(s.X, s.Z, s.Metres, x, z)) return true;
            }

            return false;
        }

        /// <summary>What it did at (x, z): none outside its area or before it went out.</summary>
        public WarningReach ReachAt(float x, float z)
        {
            long arrival = ArrivalAt(x, z);
            if (arrival == long.MinValue) return default;
            if (!WasIssued) return new WarningReach(Id, Kind, 0, false, arrival, 0);
            bool siren = SirenAt(x, z);
            return new WarningReach(Id, Kind, siren ? WarningRules.SirenBp : BroadcastBp, siren, arrival, Math.Max(0, arrival - IssueMs) + EarlyMs);
        }

        static bool Within(float cx, float cz, float r, float x, float z)
        {
            double dx = cx - x, dz = cz - z;
            return dx * dx + dz * dz <= (double)r * r;
        }
    }

    public enum WarningEventKind : byte
    {
        /// <summary>The warning went out: sirens and alerts.</summary>
        Issued = 0,

        /// <summary>The hazard struck after its warning.</summary>
        Struck = 1,

        /// <summary>The hazard struck with no warning at all.</summary>
        Unwarned = 2,

        /// <summary>All clear.</summary>
        AllClear = 3,
    }

    public struct WarningEvent
    {
        public WarningEventKind Kind;
        public int WarningId;
    }

    /// <summary>
    /// The city's warnings (issue #357, docs/design/DISASTERS.md "Warning
    /// systems"). A disaster announces itself ahead of its impact
    /// (<see cref="Announce"/>); the warning goes out its lead before
    /// (the national notice, or the longer lead of a working sensor of the
    /// kind in range, <see cref="WarningNetwork.LeadFor"/>), sounding the
    /// working sirens over its area and alerting a share of the rest by
    /// radio, television and phones, more with a civil protection centre.
    /// <see cref="ReachAt"/> tells the shelters and evacuation (#358) and
    /// the disasters' casualties who was warned and how long before.
    /// Pure, deterministic and saved (<see cref="Write"/>).
    /// </summary>
    public sealed class WarningCentre
    {
        /// <summary>Layout of <see cref="Write"/>.</summary>
        public const byte FormatVersion = 1;

        /// <summary>Warnings over that are kept for the record.</summary>
        public const int KeepRecent = 16;

        readonly List<DisasterWarning> m_Active = new List<DisasterWarning>();
        readonly List<DisasterWarning> m_Recent = new List<DisasterWarning>();
        readonly List<WarningEvent> m_Events = new List<WarningEvent>();

        public int NextId { get; private set; } = 1;

        /// <summary>Warnings that went out, and hazards that struck with none, all told.</summary>
        public int IssuedCount { get; private set; }
        public int UnwarnedCount { get; private set; }

        /// <summary>Changes whenever a warning is added, goes out, strikes or ends (for the UI).</summary>
        public int Version { get; private set; }

        /// <summary>Warnings pending, out or struck, oldest first.</summary>
        public IReadOnlyList<DisasterWarning> Active => m_Active;

        /// <summary>The last <see cref="KeepRecent"/> warnings over, oldest first.</summary>
        public IReadOnlyList<DisasterWarning> Recent => m_Recent;

        public List<WarningEvent> TakeEvents()
        {
            var list = new List<WarningEvent>(m_Events);
            m_Events.Clear();
            return list;
        }

        public DisasterWarning Get(int id)
        {
            foreach (DisasterWarning w in m_Active)
            {
                if (w.Id == id) return w;
            }

            foreach (DisasterWarning w in m_Recent)
            {
                if (w.Id == id) return w;
            }

            return null;
        }

        /// <summary>The active warning of a disaster, or null.</summary>
        public DisasterWarning Find(string kind, long disasterId)
        {
            foreach (DisasterWarning w in m_Active)
            {
                if (w.Kind == kind && w.DisasterId == disasterId) return w;
            }

            return null;
        }

        /// <summary>
        /// A disaster of <paramref name="kind"/> will strike (x, z) and
        /// <paramref name="radiusM"/> round it at <paramref name="impactMs"/>
        /// (and the <paramref name="path"/>'s places after). Its lead is the
        /// network's (<see cref="WarningNetwork.LeadFor"/>), unless
        /// <paramref name="issueNow"/>: its source raised the alarm itself
        /// (a dam's own warning plan) and it goes out at once. A warning
        /// announced later than its lead goes out at once with what is left.
        /// Null for a kind warnings do not apply to (<see cref="WarningRules.Applies"/>);
        /// a disaster announced again while its warning is pending is worked
        /// out again (clock, lead and all); once out, only its area and times move.
        /// </summary>
        public DisasterWarning Announce(string kind, long disasterId, WarningClock clock, float x, float z, float radiusM,
            long impactMs, long nowMs, WarningNetwork network, IReadOnlyList<WarningPoint> path = null, bool issueNow = false)
        {
            if (!WarningRules.Applies(kind)) return null;
            network ??= WarningNetwork.None;
            DisasterWarning w = disasterId != 0 ? Find(kind, disasterId) : null;
            if (w != null && w.Stage != WarningStage.Pending)
            {
                // Already out: only the area and times move.
                SetArea(w, x, z, radiusM, impactMs, path);
                Version++;
                return w;
            }

            if (w == null)
            {
                w = new DisasterWarning { Id = NextId++, Kind = kind, DisasterId = disasterId, Clock = clock, AnnouncedMs = nowMs };
                m_Active.Add(w);
            }

            w.Clock = clock;
            SetArea(w, x, z, radiusM, impactMs, path);
            if (issueNow)
            {
                w.Planned = true;
                w.SensorId = -1;
                w.EarlyMs = 0;
                w.IssueMs = nowMs;
            }
            else
            {
                WarningLead lead = network.LeadFor(kind, x, z);
                w.SensorId = lead.SensorId;
                w.EarlyMs = 0;
                if (impactMs <= nowMs)
                {
                    // No warning phase (it strikes as it is scheduled): only a sensor's early detection warns.
                    w.Planned = lead.Any && lead.Sensed;
                    w.EarlyMs = w.Planned ? lead.Seconds * 1000L : 0;
                    w.IssueMs = nowMs;
                }
                else
                {
                    w.Planned = lead.Any;
                    w.IssueMs = lead.Any ? Math.Max(nowMs, impactMs - lead.Seconds * 1000L) : impactMs;
                }
            }

            Version++;
            if (w.Planned && w.IssueMs <= nowMs) Issue(w, network);
            return w;
        }

        static void SetArea(DisasterWarning w, float x, float z, float radiusM, long impactMs, IReadOnlyList<WarningPoint> path)
        {
            w.X = x;
            w.Z = z;
            w.RadiusM = Math.Max(0f, radiusM);
            w.ImpactMs = impactMs;
            w.Path.Clear();
            if (path != null)
            {
                foreach (WarningPoint p in path)
                {
                    w.Path.Add(new WarningPoint { X = p.X, Z = p.Z, RadiusM = Math.Max(0f, p.RadiusM), AfterMs = Math.Max(0, p.AfterMs) });
                }
            }
        }

        void Issue(DisasterWarning w, WarningNetwork network)
        {
            w.Stage = WarningStage.Issued;
            w.WasIssued = true;
            w.BroadcastBp = network.HasCentre ? WarningRules.CentreBroadcastBp : WarningRules.BroadcastBp;
            w.Sirens.Clear();
            var seen = new HashSet<int>();
            AddSirens(w, network.SirensOver(w.X, w.Z, w.RadiusM), seen);
            foreach (WarningPoint p in w.Path) AddSirens(w, network.SirensOver(p.X, p.Z, p.RadiusM), seen);
            w.Sirens.Sort((a, b) => a.Id.CompareTo(b.Id));
            IssuedCount++;
            Version++;
            m_Events.Add(new WarningEvent { Kind = WarningEventKind.Issued, WarningId = w.Id });
        }

        static void AddSirens(DisasterWarning w, List<WarningFacility> sirens, HashSet<int> seen)
        {
            foreach (WarningFacility f in sirens)
            {
                if (seen.Add(f.Id)) w.Sirens.Add(new WarningSiren { Id = f.Id, X = f.X, Z = f.Z, Metres = f.Spec.SirenMetres });
            }
        }

        /// <summary>
        /// Moves the warnings on: those due go out (with the sirens working
        /// then), hazards strike, and warnings with no disaster behind them
        /// <see cref="WarningRules.HoldSeconds"/> past the last arrival are
        /// over (a disaster's are ended by <see cref="End"/>). Each warning on
        /// its own clock.
        /// </summary>
        public void Step(long calendarMs, long movementMs, WarningNetwork network)
        {
            network ??= WarningNetwork.None;
            for (int k = 0; k < m_Active.Count; k++)
            {
                DisasterWarning w = m_Active[k];
                long now = w.Clock == WarningClock.Movement ? movementMs : calendarMs;
                if (w.Stage == WarningStage.Pending && w.Planned && now >= w.IssueMs) Issue(w, network);
                if (w.Stage <= WarningStage.Issued && now >= w.ImpactMs)
                {
                    bool warned = w.Stage == WarningStage.Issued;
                    w.Stage = WarningStage.Struck;
                    if (warned) m_Events.Add(new WarningEvent { Kind = WarningEventKind.Struck, WarningId = w.Id });
                    else
                    {
                        UnwarnedCount++;
                        m_Events.Add(new WarningEvent { Kind = WarningEventKind.Unwarned, WarningId = w.Id });
                    }

                    Version++;
                }

                if (w.Stage == WarningStage.Struck && w.DisasterId == 0 && now >= w.LastArrivalMs + WarningRules.HoldSeconds * 1000L)
                {
                    Close(w, now);
                    k--;
                }
            }
        }

        /// <summary>
        /// Puts a pending warning out now: the disaster's own source raised
        /// the alarm (a dam's warning plan, a scenario). False when it has no
        /// pending warning.
        /// </summary>
        public bool IssueNow(string kind, long disasterId, long nowMs, WarningNetwork network)
        {
            DisasterWarning w = Find(kind, disasterId);
            if (w == null || w.Stage != WarningStage.Pending) return false;
            if (!w.Planned || w.IssueMs > nowMs)
            {
                if (w.SensorId == 0) w.SensorId = -1;
                w.Planned = true;
                w.IssueMs = nowMs;
            }

            Issue(w, network ?? WarningNetwork.None);
            return true;
        }

        /// <summary>
        /// The disaster is over (or stood down before it struck): all clear.
        /// False when it has no active warning.
        /// </summary>
        public bool End(string kind, long disasterId, long nowMs)
        {
            DisasterWarning w = Find(kind, disasterId);
            if (w == null) return false;
            Close(w, nowMs);
            return true;
        }

        void Close(DisasterWarning w, long nowMs)
        {
            bool wasOut = w.Stage != WarningStage.Pending;
            if (w.Stage == WarningStage.Pending) w.Planned = false; // stood down before it went out
            w.Stage = WarningStage.Over;
            w.EndedMs = nowMs;
            m_Active.Remove(w);
            m_Recent.Add(w);
            while (m_Recent.Count > KeepRecent) m_Recent.RemoveAt(0);
            Version++;
            if (wasOut) m_Events.Add(new WarningEvent { Kind = WarningEventKind.AllClear, WarningId = w.Id });
        }

        /// <summary>
        /// The warning out at (x, z) that reached most people there (then the
        /// earliest arrival, then the lowest id); <c>default</c> where none is.
        /// </summary>
        public WarningReach ReachAt(float x, float z)
        {
            WarningReach best = default;
            foreach (DisasterWarning w in m_Active)
            {
                WarningReach r = w.ReachAt(x, z);
                if (r.WarningId == 0) continue;
                if (best.WarningId == 0 || r.ShareBp > best.ShareBp || r.ShareBp == best.ShareBp && r.ArrivalMs < best.ArrivalMs) best = r;
            }

            return best;
        }

        /// <summary>Forget everything (a new game).</summary>
        public void Clear()
        {
            m_Active.Clear();
            m_Recent.Clear();
            m_Events.Clear();
            NextId = 1;
            IssuedCount = 0;
            UnwarnedCount = 0;
            Version++;
        }

        // ------------------------------------------------------------------ saving

        public void Write(BinaryWriter w)
        {
            w.Write(FormatVersion);
            w.Write(NextId);
            w.Write(IssuedCount);
            w.Write(UnwarnedCount);
            WriteList(w, m_Active);
            WriteList(w, m_Recent);
        }

        static void WriteList(BinaryWriter w, List<DisasterWarning> list)
        {
            w.Write(list.Count);
            foreach (DisasterWarning d in list)
            {
                w.Write(d.Id);
                w.Write(d.Kind ?? string.Empty);
                w.Write(d.DisasterId);
                w.Write((byte)d.Clock);
                w.Write(d.X);
                w.Write(d.Z);
                w.Write(d.RadiusM);
                w.Write(d.Path.Count);
                foreach (WarningPoint p in d.Path)
                {
                    w.Write(p.X);
                    w.Write(p.Z);
                    w.Write(p.RadiusM);
                    w.Write(p.AfterMs);
                }

                w.Write(d.AnnouncedMs);
                w.Write(d.IssueMs);
                w.Write(d.ImpactMs);
                w.Write(d.EarlyMs);
                w.Write(d.Planned);
                w.Write(d.WasIssued);
                w.Write(d.SensorId);
                w.Write((byte)d.Stage);
                w.Write(d.EndedMs);
                w.Write(d.BroadcastBp);
                w.Write(d.Sirens.Count);
                foreach (WarningSiren s in d.Sirens)
                {
                    w.Write(s.Id);
                    w.Write(s.X);
                    w.Write(s.Z);
                    w.Write(s.Metres);
                }
            }
        }

        public void Read(BinaryReader r)
        {
            Clear();
            byte version = r.ReadByte();
            if (version < 1 || version > FormatVersion) throw new InvalidDataException($"warnings layout {version} is newer than this game");
            NextId = r.ReadInt32();
            IssuedCount = r.ReadInt32();
            UnwarnedCount = r.ReadInt32();
            ReadList(r, m_Active);
            ReadList(r, m_Recent);
            Version++;
        }

        static void ReadList(BinaryReader r, List<DisasterWarning> list)
        {
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var d = new DisasterWarning
                {
                    Id = r.ReadInt32(),
                    Kind = r.ReadString(),
                    DisasterId = r.ReadInt64(),
                    Clock = (WarningClock)r.ReadByte(),
                    X = r.ReadSingle(),
                    Z = r.ReadSingle(),
                    RadiusM = r.ReadSingle(),
                };
                int points = r.ReadInt32();
                for (int p = 0; p < points; p++)
                {
                    d.Path.Add(new WarningPoint { X = r.ReadSingle(), Z = r.ReadSingle(), RadiusM = r.ReadSingle(), AfterMs = r.ReadInt64() });
                }

                d.AnnouncedMs = r.ReadInt64();
                d.IssueMs = r.ReadInt64();
                d.ImpactMs = r.ReadInt64();
                d.EarlyMs = r.ReadInt64();
                d.Planned = r.ReadBoolean();
                d.WasIssued = r.ReadBoolean();
                d.SensorId = r.ReadInt32();
                d.Stage = (WarningStage)r.ReadByte();
                d.EndedMs = r.ReadInt64();
                d.BroadcastBp = r.ReadInt32();
                int sirens = r.ReadInt32();
                for (int s = 0; s < sirens; s++)
                {
                    d.Sirens.Add(new WarningSiren { Id = r.ReadInt32(), X = r.ReadSingle(), Z = r.ReadSingle(), Metres = r.ReadSingle() });
                }

                list.Add(d);
            }
        }
    }
}
